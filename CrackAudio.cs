using System.Runtime.InteropServices;

namespace WhipCursor;

/// <summary>
/// Low-latency polyphonic playback through WinMM waveOut (several pre-opened voices so quick
/// successive cracks overlap instead of cutting each other off). Uses WAV files from the
/// "sounds" folder next to the exe if present, otherwise synthesized crack variants.
/// </summary>
internal sealed class CrackAudio : IDisposable
{
    public const int Rate = 44100;
    const int VoiceCount = 6;

    readonly List<float[]> clips = new();
    readonly Voice[] voices;
    readonly Random rng = new();
    int next, lastClip = -1;

    public bool UsingCustomSounds { get; }
    /// <summary>The sound picked in the settings window loaded fine and is in use.</summary>
    public bool CustomFileLoaded { get; }
    public bool HasOutput => voices.Length > 0;

    /// <param name="customFile">Sound chosen in the settings window (mp3/wav/…); wins over the folder.</param>
    public CrackAudio(string customDir, string customFile = null)
    {
        try
        {
            if (!string.IsNullOrEmpty(customFile) && File.Exists(customFile))
            {
                var c = SoundLoader.Load(customFile, Rate);
                if (c != null && c.Length > 0) { clips.Add(c); CustomFileLoaded = true; }
            }
            if (clips.Count == 0 && Directory.Exists(customDir))
            {
                foreach (var f in Directory.GetFiles(customDir).Where(x => SoundLoader.Extensions.Contains(Path.GetExtension(x).ToLowerInvariant())).OrderBy(x => x))
                {
                    var c = SoundLoader.Load(f, Rate);
                    if (c != null && c.Length > 0) clips.Add(c);
                }
            }
        }
        catch { /* fall back to synthesized sounds */ }

        UsingCustomSounds = clips.Count > 0;
        if (clips.Count == 0)
            for (int i = 0; i < 6; i++) clips.Add(CrackSynth.Create(1000 + i * 7919));

        int maxLen = clips.Max(c => c.Length);
        var list = new List<Voice>();
        for (int i = 0; i < VoiceCount; i++)
        {
            var v = Voice.TryOpen(maxLen);
            if (v == null) break;
            list.Add(v);
        }
        voices = list.ToArray();
    }

    /// <summary>Plays a random crack variant at <paramref name="gain"/> (0..1).</summary>
    public void Play(float gain)
    {
        if (voices.Length == 0 || gain <= 0.0005f) return;
        int ci;
        do ci = rng.Next(clips.Count); while (clips.Count > 1 && ci == lastClip);
        lastClip = ci;

        Voice v = null;
        for (int i = 0; i < voices.Length; i++)
        {
            var c = voices[(next + i) % voices.Length];
            if (c.IsIdle) { v = c; next = (next + i + 1) % voices.Length; break; }
        }
        if (v == null) { v = voices[next]; next = (next + 1) % voices.Length; }
        v.Play(clips[ci], gain);
    }

    public void Dispose()
    {
        foreach (var v in voices) v.Dispose();
    }

    sealed class Voice : IDisposable
    {
        static readonly int HdrSize = Marshal.SizeOf<Native.WAVEHDR>();
        static readonly int FlagsOffset = (int)Marshal.OffsetOf<Native.WAVEHDR>(nameof(Native.WAVEHDR.dwFlags));

        IntPtr hwo, hdr, data;
        int capacity;
        bool prepared;

        public static Voice TryOpen(int maxSamples)
        {
            var fmt = new Native.WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, wBitsPerSample = 16,
                nBlockAlign = 2, nAvgBytesPerSec = Rate * 2, cbSize = 0,
            };
            if (Native.waveOutOpen(out var h, new IntPtr(-1) /*WAVE_MAPPER*/, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                return null;
            return new Voice
            {
                hwo = h,
                hdr = Marshal.AllocHGlobal(HdrSize),
                data = Marshal.AllocHGlobal(maxSamples * 2),
                capacity = maxSamples,
            };
        }

        public bool IsIdle => !prepared || ((uint)Marshal.ReadInt32(hdr, FlagsOffset) & Native.WHDR_DONE) != 0;

        public unsafe void Play(float[] clip, float gain)
        {
            Native.waveOutReset(hwo);
            if (prepared) { Native.waveOutUnprepareHeader(hwo, hdr, HdrSize); prepared = false; }

            int n = Math.Min(clip.Length, capacity);
            short* p = (short*)data;
            for (int i = 0; i < n; i++)
            {
                float x = clip[i] * gain;
                if (x > 1f) x = 1f; else if (x < -1f) x = -1f;
                p[i] = (short)(x * 32767f);
            }

            var h = new Native.WAVEHDR { lpData = data, dwBufferLength = (uint)(n * 2) };
            Marshal.StructureToPtr(h, hdr, false);
            if (Native.waveOutPrepareHeader(hwo, hdr, HdrSize) == 0)
            {
                prepared = true;
                Native.waveOutWrite(hwo, hdr, HdrSize);
            }
        }

        public void Dispose()
        {
            if (hwo != IntPtr.Zero)
            {
                Native.waveOutReset(hwo);
                if (prepared) Native.waveOutUnprepareHeader(hwo, hdr, HdrSize);
                Native.waveOutClose(hwo);
                hwo = IntPtr.Zero;
            }
            if (hdr != IntPtr.Zero) { Marshal.FreeHGlobal(hdr); hdr = IntPtr.Zero; }
            if (data != IntPtr.Zero) { Marshal.FreeHGlobal(data); data = IntPtr.Zero; }
        }
    }
}

/// <summary>
/// Physically-inspired whip crack: the crack is a small sonic boom (an N-shaped pressure wave
/// a fraction of a millisecond long) from the tip breaking the sound barrier, followed by a
/// bright crackle, a short leather body, and room reflections.
/// </summary>
internal static class CrackSynth
{
    public static float[] Create(int seed, int rate = CrackAudio.Rate)
    {
        var r = new Random(seed);
        float Rnd() => (float)(r.NextDouble() * 2.0 - 1.0);

        int n = (int)(rate * 0.75);
        var dry = new float[n];
        int t0 = (int)(rate * 0.0008);

        // 1) main shock (N-wave) + one or two weaker secondary shocks from the strand tips
        int nd = Math.Max(8, (int)(rate * (0.00026 + r.NextDouble() * 0.00014)));
        AddNWave(dry, t0, nd, 1.0f);
        int t1 = t0 + (int)(rate * (0.0010 + r.NextDouble() * 0.0028));
        AddNWave(dry, t1, Math.Max(6, (int)(nd * 0.7)), 0.35f + 0.3f * (float)r.NextDouble());
        if (r.NextDouble() < 0.6)
            AddNWave(dry, t1 + (int)(rate * (0.0008 + r.NextDouble() * 0.002)), Math.Max(5, (int)(nd * 0.6)), 0.18f + 0.12f * (float)r.NextDouble());

        // 2) crackle + body + low leather thump
        float hp = 0, xp = 0, lp = 0;
        float bodyTau = 0.010f + (float)r.NextDouble() * 0.010f;
        float brightTau = 0.0032f + (float)r.NextDouble() * 0.0022f;
        float thumpF = 140f + (float)r.NextDouble() * 80f;
        for (int i = t0; i < n; i++)
        {
            float t = (i - t0) / (float)rate;
            float x = Rnd();
            hp = 0.80f * (hp + x - xp); xp = x;
            float eBright = (1f - MathF.Exp(-t / 0.00008f)) * MathF.Exp(-t / brightTau);
            lp += (Rnd() - lp) * 0.16f;
            float eBody = (1f - MathF.Exp(-t / 0.0003f)) * MathF.Exp(-t / bodyTau);
            float thump = MathF.Sin(MathF.Tau * thumpF * t) * MathF.Exp(-t / 0.009f) * (1f - MathF.Exp(-t / 0.0005f));
            dry[i] += hp * eBright * 0.9f + lp * eBody * 1.5f + thump * 0.22f;
        }

        // 3) room reflections
        var wet = Reverb(dry, rate);
        float dryPeak = Peak(dry), wetPeak = Peak(wet);
        float wetGain = wetPeak > 0 ? 0.22f * dryPeak / wetPeak : 0f;

        var outp = new float[n];
        for (int i = 0; i < n; i++) outp[i] = dry[i] + wet[i] * wetGain;

        // soft saturation for punch, then normalize
        float peak = Peak(outp);
        const float drive = 1.8f;
        float norm = MathF.Tanh(drive);
        for (int i = 0; i < n; i++) outp[i] = MathF.Tanh(outp[i] / peak * drive) / norm * 0.95f;

        // trim the silent tail and fade out
        int end = n - 1;
        while (end > rate / 10 && MathF.Abs(outp[end]) < 0.0015f) end--;
        int len = Math.Min(n, end + rate / 50);
        int fade = Math.Min(len, rate / 20);
        for (int i = 0; i < fade; i++) outp[len - 1 - i] *= i / (float)fade;
        Array.Resize(ref outp, len);
        return outp;
    }

    static void AddNWave(float[] buf, int start, int len, float amp)
    {
        for (int i = 0; i < len && start + i < buf.Length; i++)
        {
            float x = i / (float)(len - 1);
            buf[start + i] += (1f - 2f * x) * amp;
        }
    }

    static float Peak(float[] a)
    {
        float m = 0;
        foreach (var v in a) { float x = MathF.Abs(v); if (x > m) m = x; }
        return m;
    }

    /// <summary>Small Freeverb-style mono reverb (8 damped combs + 4 allpasses).</summary>
    static float[] Reverb(float[] input, int rate)
    {
        int[] combs = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
        int[] aps = { 556, 441, 341, 225 };
        double k = rate / 44100.0;
        const float feedback = 0.80f, damp = 0.30f;
        var outp = new float[input.Length];

        foreach (var c in combs)
        {
            int d = Math.Max(1, (int)(c * k));
            var buf = new float[d];
            int idx = 0; float store = 0;
            for (int i = 0; i < input.Length; i++)
            {
                float o = buf[idx];
                store = o * (1f - damp) + store * damp;
                buf[idx] = input[i] * 0.015f + store * feedback;
                if (++idx == d) idx = 0;
                outp[i] += o;
            }
        }
        foreach (var a in aps)
        {
            int d = Math.Max(1, (int)(a * k));
            var buf = new float[d];
            int idx = 0;
            for (int i = 0; i < outp.Length; i++)
            {
                float bo = buf[idx];
                float o = -outp[i] + bo;
                buf[idx] = outp[i] + bo * 0.5f;
                if (++idx == d) idx = 0;
                outp[i] = o;
            }
        }
        return outp;
    }

    /// <summary>Writes a mono 16-bit WAV (used by the self-test so the sound can be checked).</summary>
    public static void SaveWav(string path, float[] samples, int rate = CrackAudio.Rate)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var s in samples) w.Write((short)(Math.Clamp(s, -1f, 1f) * 32767f));
    }
}

/// <summary>Minimal WAV reader: PCM 8/16/24/32-bit or 32-bit float, any channel count/rate → mono float at the target rate.</summary>
internal static class WavLoader
{
    public static float[] Load(string path, int targetRate)
    {
        byte[] b = File.ReadAllBytes(path);
        if (b.Length < 44 || Tag(b, 0) != "RIFF" || Tag(b, 8) != "WAVE") return null;
        int pos = 12, fmtTag = 0, ch = 0, rate = 0, bits = 0, dataOff = -1, dataLen = 0;
        while (pos + 8 <= b.Length)
        {
            string id = Tag(b, pos);
            int len = BitConverter.ToInt32(b, pos + 4);
            int body = pos + 8;
            if (len < 0 || body + len > b.Length) len = b.Length - body;
            if (id == "fmt ")
            {
                fmtTag = BitConverter.ToUInt16(b, body);
                ch = BitConverter.ToUInt16(b, body + 2);
                rate = BitConverter.ToInt32(b, body + 4);
                bits = BitConverter.ToUInt16(b, body + 14);
                if (fmtTag == 0xFFFE && len >= 26) fmtTag = BitConverter.ToUInt16(b, body + 24);
            }
            else if (id == "data") { dataOff = body; dataLen = len; break; }
            pos = body + len + (len & 1);
        }
        if (dataOff < 0 || ch < 1 || rate < 8000 || bits < 8) return null;

        int bps = bits / 8;
        int frames = dataLen / (bps * ch);
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++)
            {
                int o = dataOff + (f * ch + c) * bps;
                float v;
                if (fmtTag == 1 && bits == 16) v = BitConverter.ToInt16(b, o) / 32768f;
                else if (fmtTag == 1 && bits == 24) v = (b[o] | (b[o + 1] << 8) | ((sbyte)b[o + 2] << 16)) / 8388608f;
                else if (fmtTag == 1 && bits == 32) v = BitConverter.ToInt32(b, o) / 2147483648f;
                else if (fmtTag == 1 && bits == 8) v = (b[o] - 128) / 128f;
                else if (fmtTag == 3 && bits == 32) v = BitConverter.ToSingle(b, o);
                else return null;
                sum += v;
            }
            mono[f] = sum / ch;
        }

        return Finish(mono, rate, targetRate);
    }

    /// <summary>
    /// Shared clean-up for every loaded sound: resample to <paramref name="targetRate"/>, normalize,
    /// cut leading silence so the crack starts instantly, cap at 3 s with a short fade-out.
    /// </summary>
    public static float[] Finish(float[] mono, int rate, int targetRate)
    {
        int frames = mono.Length;
        if (frames == 0) return null;
        if (rate != targetRate)
        {
            int outLen = (int)((long)frames * targetRate / rate);
            var rs = new float[outLen];
            double step = rate / (double)targetRate;
            for (int i = 0; i < outLen; i++)
            {
                double x = i * step; int i0 = (int)x; double fr = x - i0;
                float a = mono[Math.Min(i0, frames - 1)], c = mono[Math.Min(i0 + 1, frames - 1)];
                rs[i] = (float)(a + (c - a) * fr);
            }
            mono = rs;
        }

        float peak = 0;
        foreach (var v in mono) peak = MathF.Max(peak, MathF.Abs(v));
        if (peak < 1e-4f) return null;
        int start = 0;
        while (start < mono.Length && MathF.Abs(mono[start]) < peak * 0.02f) start++;
        start = Math.Max(0, start - targetRate / 500);
        int len2 = Math.Min(mono.Length - start, targetRate * 3);
        var outp = new float[len2];
        float g = 0.97f / peak;
        for (int i = 0; i < len2; i++) outp[i] = mono[start + i] * g;
        if (mono.Length - start > len2)
        {
            int fade = Math.Min(len2, targetRate / 20); // 50 ms, so a cut-off long file doesn't click
            for (int i = 0; i < fade; i++) outp[len2 - 1 - i] *= i / (float)fade;
        }
        return outp;
    }
    static string Tag(byte[] b, int o) => System.Text.Encoding.ASCII.GetString(b, o, 4);
}
