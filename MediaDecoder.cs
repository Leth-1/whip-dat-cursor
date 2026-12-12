using System.Runtime.InteropServices;

namespace WhipCursor;

/// <summary>
/// Decodes compressed audio (MP3, M4A/AAC, WMA, FLAC, …) with Windows Media Foundation's
/// source reader into 16-bit PCM, then hands it to <see cref="WavLoader.Finish"/>.
/// The COM interfaces are called through their vtables, so no extra package is needed.
/// </summary>
internal static unsafe class MediaDecoder
{
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    const int MF_VERSION = 0x00020070;
    const uint FirstAudioStream = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;
    const uint ReaderError = 0x1, ReaderEndOfStream = 0x2;

    static readonly Guid MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid MT_AUDIO_BITS = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid MT_AUDIO_RATE = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid MT_AUDIO_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid MediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71");
    static readonly Guid AudioFormat_PCM = new("00000001-0000-0010-8000-00aa00389b71");

    // vtable slots (IUnknown = 0..2, IMFAttributes = 3..32)
    const int Release_ = 2, GetUINT32 = 7, SetUINT32 = 21, SetGUID = 24;
    const int SR_SetStreamSelection = 4, SR_GetCurrentMediaType = 6, SR_SetCurrentMediaType = 7, SR_ReadSample = 9;
    const int Sample_ConvertToContiguousBuffer = 41;
    const int Buffer_Lock = 3, Buffer_Unlock = 4;

    static void** V(IntPtr p) => *(void***)p;
    static void Release(IntPtr p) { if (p != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(p)[Release_])(p); }

    static int SetGuid(IntPtr attrs, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)V(attrs)[SetGUID])(attrs, &key, &value);
    static int SetU32(IntPtr attrs, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)V(attrs)[SetUINT32])(attrs, &key, value);
    static uint GetU32(IntPtr attrs, Guid key)
    {
        uint v = 0;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)V(attrs)[GetUINT32])(attrs, &key, &v) < 0 ? 0 : v;
    }

    /// <summary>Decodes up to <paramref name="maxSeconds"/> of audio; null if Windows can't read the file.</summary>
    public static float[] Load(string path, int targetRate, float maxSeconds = 20f)
    {
        if (MFStartup(MF_VERSION, 0) < 0) return null;
        IntPtr reader = IntPtr.Zero, wanted = IntPtr.Zero, actual = IntPtr.Zero;
        try
        {
            if (MFCreateSourceReaderFromURL(Path.GetFullPath(path), IntPtr.Zero, out reader) < 0) return null;
            var sr = V(reader);
            var select = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)sr[SR_SetStreamSelection];
            select(reader, AllStreams, 0);
            if (select(reader, FirstAudioStream, 1) < 0) return null;

            // ask the reader to decode to 16-bit PCM (keeps the file's own rate and channel count)
            if (MFCreateMediaType(out wanted) < 0) return null;
            SetGuid(wanted, MT_MAJOR_TYPE, MediaType_Audio);
            SetGuid(wanted, MT_SUBTYPE, AudioFormat_PCM);
            SetU32(wanted, MT_AUDIO_BITS, 16);
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)sr[SR_SetCurrentMediaType])(reader, FirstAudioStream, IntPtr.Zero, wanted) < 0) return null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)sr[SR_GetCurrentMediaType])(reader, FirstAudioStream, &actual) < 0) return null;
            int ch = (int)GetU32(actual, MT_AUDIO_CHANNELS), rate = (int)GetU32(actual, MT_AUDIO_RATE), bits = (int)GetU32(actual, MT_AUDIO_BITS);
            if (ch < 1 || rate < 8000 || bits != 16) return null;

            int maxFrames = (int)(rate * maxSeconds);
            var mono = new float[Math.Min(maxFrames, rate * 2)];
            int frames = 0;
            var read = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)sr[SR_ReadSample];
            while (frames < maxFrames)
            {
                uint stream, flags; long time; IntPtr sample = IntPtr.Zero;
                if (read(reader, FirstAudioStream, 0, &stream, &flags, &time, &sample) < 0) break;
                if (sample != IntPtr.Zero)
                {
                    IntPtr buf = IntPtr.Zero;
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)V(sample)[Sample_ConvertToContiguousBuffer])(sample, &buf) >= 0)
                        {
                            byte* data; uint maxLen, curLen;
                            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)V(buf)[Buffer_Lock])(buf, &data, &maxLen, &curLen) >= 0)
                            {
                                var pcm = (short*)data;
                                int n = (int)(curLen / 2 / ch);
                                n = Math.Min(n, maxFrames - frames);
                                if (frames + n > mono.Length) Array.Resize(ref mono, Math.Min(maxFrames, Math.Max(mono.Length * 2, frames + n)));
                                for (int f = 0; f < n; f++)
                                {
                                    int sum = 0;
                                    for (int c = 0; c < ch; c++) sum += pcm[f * ch + c];
                                    mono[frames + f] = sum / (32768f * ch);
                                }
                                frames += n;
                                ((delegate* unmanaged[Stdcall]<IntPtr, int>)V(buf)[Buffer_Unlock])(buf);
                            }
                        }
                    }
                    finally { Release(buf); Release(sample); }
                }
                if ((flags & (ReaderEndOfStream | ReaderError)) != 0) break;
            }
            if (frames == 0) return null;
            Array.Resize(ref mono, frames);
            return WavLoader.Finish(mono, rate, targetRate);
        }
        catch { return null; }
        finally
        {
            Release(actual); Release(wanted); Release(reader);
            MFShutdown();
        }
    }
}

/// <summary>Loads a crack sound from WAV (built-in reader) or anything Media Foundation decodes (MP3, M4A, WMA, FLAC).</summary>
internal static class SoundLoader
{
    public static readonly string[] Extensions = { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac" };
    public const string DialogFilter = "Audiodateien (*.mp3;*.wav;*.m4a;*.aac;*.wma;*.flac)|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.flac|Alle Dateien (*.*)|*.*";

    public static float[] Load(string path, int targetRate)
    {
        float[] clip = null;
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            try { clip = WavLoader.Load(path, targetRate); } catch { }
        }
        clip ??= MediaDecoder.Load(path, targetRate);  // also handles compressed WAVs
        return clip;
    }
}
