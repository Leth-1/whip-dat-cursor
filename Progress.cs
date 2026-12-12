using System.Runtime.InteropServices;
using System.Text;

namespace WhipCursor;

/// <summary>
/// Crack counter and master-whip unlock, stored apart from settings.json in progress.dat,
/// encrypted and integrity-protected with Windows DPAPI (CryptProtectData, current-user scope).
/// Editing the file by hand makes it unreadable, and a file copied from another Windows account
/// can't be decrypted; in both cases progress starts again at 0.
/// This stops casual editing. It is not cheat-proof: anything running as the same Windows user
/// can call DPAPI too, and every client-side counter shares that limit.
/// </summary>
internal static class Progress
{
    const string Magic = "WCP1";
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WhipCursor.Progress.v1");

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WhipCursor", "progress.dat");

    /// <returns>false if the file is missing, tampered with, or from another account.</returns>
    public static bool TryLoad(string path, out long cracks, out bool unlocked)
    {
        cracks = 0; unlocked = false;
        try
        {
            if (!File.Exists(path)) return false;
            var plain = Unprotect(File.ReadAllBytes(path));
            if (plain == null) return false;
            var parts = Encoding.UTF8.GetString(plain).Split(';');
            if (parts.Length != 3 || parts[0] != Magic) return false;
            if (!long.TryParse(parts[1], out cracks) || cracks < 0) { cracks = 0; return false; }
            unlocked = parts[2] == "1";
            return true;
        }
        catch { cracks = 0; unlocked = false; return false; }
    }

    public static void Save(string path, long cracks, bool unlocked)
    {
        try
        {
            var data = Protect(Encoding.UTF8.GetBytes($"{Magic};{cracks};{(unlocked ? 1 : 0)}"));
            if (data == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* never crash over the counter */ }
    }

    // ------------------------------------------------------------------ DPAPI

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);

    const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    static byte[] Protect(byte[] plain) => Transform(plain, protect: true);
    static byte[] Unprotect(byte[] cipher) => Transform(cipher, protect: false);

    static byte[] Transform(byte[] input, bool protect)
    {
        var inH = GCHandle.Alloc(input, GCHandleType.Pinned);
        var entH = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new DATA_BLOB { cbData = input.Length, pbData = inH.AddrOfPinnedObject() };
            var entBlob = new DATA_BLOB { cbData = Entropy.Length, pbData = entH.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref inBlob, "WhipCursor progress", ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob);
            if (!ok) return null;
            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally { LocalFree(outBlob.pbData); }
        }
        finally { inH.Free(); entH.Free(); }
    }
}
