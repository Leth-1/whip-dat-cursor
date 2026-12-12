using System.Diagnostics;

namespace WhipCursor;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";

        // Helper modes
        if (cmd == "--watchdog" && args.Length > 1 && int.TryParse(args[1], out int pid)) { RunWatchdog(pid); return 0; }
        if (cmd == "--restore-cursor") { CursorHider.Restore(); return 0; }
        if (cmd == "--make-icon" && args.Length > 1) { IconArt.SaveIco(args[1]); return 0; }
        if (cmd == "--decode" && args.Length > 2)
        {
            // dev: decode any supported sound exactly like the app does and save the result as WAV
            var clip = SoundLoader.Load(args[1], CrackAudio.Rate);
            if (clip == null) { Console.WriteLine("FAILED"); return 1; }
            CrackSynth.SaveWav(args[2], clip);
            Console.WriteLine($"OK {clip.Length} samples ({clip.Length / (float)CrackAudio.Rate:F3} s)");
            return 0;
        }
        if (cmd == "--self-test" && args.Length > 1) return SelfTest.Run(args[1], args.Length > 2 && args[2] == "master" ? WhipStyle.Master : WhipStyle.Leather);

        // If a previous run was killed while the pointer was hidden, bring it back first.
        CursorHider.Restore();

        using var mutex = new Mutex(true, @"Local\WhipCursor.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("WHIP CURSOR läuft bereits.\nDu findest es im Infobereich der Taskleiste.", "WHIP CURSOR",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Fatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, _) => CursorHider.Restore();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CursorHider.Restore();

        StartWatchdog();
        try
        {
            Application.Run(new WhipApp());
        }
        finally
        {
            CursorHider.Restore();
        }
        return 0;
    }

    static void Fatal(Exception ex)
    {
        CursorHider.Restore();
        MessageBox.Show("WHIP CURSOR wurde wegen eines Fehlers beendet. Der normale Mauszeiger ist wiederhergestellt.\n\n" + ex.Message,
            "WHIP CURSOR", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Environment.Exit(1);
    }

    /// <summary>
    /// A tiny second process that waits for the main process to end – however it ends
    /// (crash, Task Manager) – and then restores the user's normal mouse pointer.
    /// </summary>
    static void StartWatchdog()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            Process.Start(new ProcessStartInfo(exe, $"--watchdog {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch { /* best effort */ }
    }

    static void RunWatchdog(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit();
        }
        catch { /* already gone */ }
        CursorHider.Restore();
    }
}
