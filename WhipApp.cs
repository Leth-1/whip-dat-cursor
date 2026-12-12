using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WhipCursor;

/// <summary>
/// Owns the tray icon, settings window, overlay and the frame loop.
/// The loop runs on the UI thread inside Application.Idle: while the whip moves it renders once
/// per display refresh (paced by DwmFlush); once everything is at rest it only polls the cursor
/// position every ~12 ms and draws nothing, so CPU use drops to near zero.
/// </summary>
internal sealed class WhipApp : ApplicationContext
{
    const int HotkeyId = 0x5748;

    readonly AppSettings settings = AppSettings.Load();
    readonly OverlayWindow overlay = new();
    WhipPhysics physics;
    readonly WhipRenderer renderer = new();
    readonly CrackDetector detector = new();
    static readonly string SoundsDir = Path.Combine(AppContext.BaseDirectory, "sounds");
    CrackAudio audio;   // rebuilt when the crack sound changes
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem trayToggle;
    readonly Icon appIcon;
    readonly SettingsForm form;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly bool hotkeyOk;

    bool enabled, visible, needReset = true, timerBoosted, exiting, countDirty;
    double lastCountSave;
    double lastT, lastTopmost, lastDpiCheck = -10, lastFrameT;
    Vector2 lastCursor;
    int idleFrames;
    float scale = -1;

    public WhipApp()
    {
        physics = new WhipPhysics(settings.Style);
        audio = new CrackAudio(SoundsDir, settings.CustomSound);
        appIcon = IconArt.CreateIcon(32);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Einstellungen…", null, (_, _) => ShowSettings());
        trayToggle = new ToolStripMenuItem("Peitsche aktiv", null, (_, _) => Toggle());
        menu.Items.Add(trayToggle);
        menu.Items.Add("Knall testen", null, (_, _) => TestCrack());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => Quit());

        tray = new NotifyIcon { Icon = appIcon, Text = "WHIP CURSOR", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

        hotkeyOk = Native.RegisterHotKey(overlay.Handle, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 'W');
        overlay.HotKey += id => { if (id == HotkeyId) Toggle(); };

        form = new SettingsForm(settings, appIcon, hotkeyOk, audio.UsingCustomSounds, audio.HasOutput,
            onChanged: OnSettingsChanged,
            onToggle: () => SetEnabled(form.ToggleChecked),
            onTest: TestCrack,
            onQuit: Quit,
            onWhipChanged: ApplyWhip,
            onPickSound: PickSound,
            onResetSound: ResetSound);
        UpdateSoundUi();

        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Application.Idle += OnIdle;

        SetEnabled(settings.Enabled);
        ShowSettings();
    }

    // ------------------------------------------------------------------ state

    void Toggle() => SetEnabled(!enabled);

    void SetEnabled(bool on)
    {
        if (exiting) return;
        if (settings.Enabled != on) { settings.Enabled = on; settings.Save(); }
        trayToggle.Checked = on;
        if (form.ToggleChecked != on) form.SyncFromSettings();
        if (on == enabled) return;
        enabled = on;

        if (on)
        {
            CursorHider.Hide();
            if (!timerBoosted) { Native.timeBeginPeriod(1); timerBoosted = true; }
            needReset = true;
            idleFrames = 0;
            lastT = clock.Elapsed.TotalSeconds;
        }
        else
        {
            CursorHider.Restore();
            overlay.Hide();
            visible = false;
            if (timerBoosted) { Native.timeEndPeriod(1); timerBoosted = false; }
        }
        tray.Text = on ? "WHIP CURSOR – aktiv" : "WHIP CURSOR – aus";
    }

    void OnSettingsChanged()
    {
        settings.Save();
        lastDpiCheck = -10; // re-evaluate size immediately
        idleFrames = 0;
    }

    // ------------------------------------------------------------------ crack sound

    /// <summary>Uses <paramref name="path"/> (mp3, wav, m4a, …) as the crack sound.</summary>
    /// <returns>An error message, or null on success.</returns>
    string PickSound(string path)
    {
        if (SoundLoader.Load(path, CrackAudio.Rate) == null)
            return "Diese Datei konnte nicht als Sound gelesen werden.\nUnterstützt: MP3, WAV, M4A/AAC, WMA, FLAC.";
        try
        {
            // keep a private copy, so the sound still works if the original is moved or deleted
            Directory.CreateDirectory(AppSettings.Dir);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string dest = Path.Combine(AppSettings.Dir, "custom-sound" + ext);
            string tmp = dest + ".tmp";
            File.Copy(path, tmp, overwrite: true);
            DeleteCustomSoundFiles();
            File.Move(tmp, dest);
            settings.CustomSound = dest;
            settings.CustomSoundName = Path.GetFileName(path);
            settings.Save();
        }
        catch (Exception e) { return "Der Sound konnte nicht gespeichert werden:\n" + e.Message; }
        RebuildAudio();
        audio.Play(settings.Gain);  // preview
        return null;
    }

    void ResetSound()
    {
        DeleteCustomSoundFiles();
        settings.CustomSound = null;
        settings.CustomSoundName = null;
        settings.Save();
        RebuildAudio();
        audio.Play(settings.Gain);
    }

    static void DeleteCustomSoundFiles()
    {
        try
        {
            foreach (var old in Directory.GetFiles(AppSettings.Dir, "custom-sound.*"))
                if (!old.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) File.Delete(old);
        }
        catch { /* a leftover file does no harm */ }
    }

    void RebuildAudio()
    {
        audio.Dispose();
        audio = new CrackAudio(SoundsDir, settings.CustomSound);
        UpdateSoundUi();
    }

    void UpdateSoundUi()
    {
        if (audio.CustomFileLoaded) form.UpdateSoundUi(settings.CustomSoundName ?? "eigener Sound", true);
        else form.UpdateSoundUi(audio.UsingCustomSounds ? "Ordner „sounds“" : "Standard", false);
    }

    /// <summary>Switches between the leather and the master whip.</summary>
    void ApplyWhip()
    {
        settings.Save();
        countDirty = false;
        if (physics.Style == settings.Style) return;
        physics = new WhipPhysics(settings.Style);
        scale = -1;           // forces SetScale + a surface big enough for this whip
        lastDpiCheck = -10;
        needReset = true;
        idleFrames = 0;
    }

    /// <summary>Counts a real crack; the master whip unlocks at 10,000.</summary>
    void CountCrack(double now)
    {
        bool wasLocked = !settings.IsMasterUnlocked;
        settings.TotalCracks++;
        if (wasLocked && settings.IsMasterUnlocked)
        {
            settings.MasterUnlocked = true;
            settings.Save();
            countDirty = false;
            tray.ShowBalloonTip(6000, "Meisterpeitsche freigeschaltet!",
                $"{AppSettings.Fmt(AppSettings.MasterUnlockCracks)} Knalle geschafft. Wähle sie in den Einstellungen unter „Peitsche“.", ToolTipIcon.Info);
        }
        else
        {
            countDirty = true;
            if (now - lastCountSave > 10) { settings.Save(); countDirty = false; lastCountSave = now; }
        }
        if (form.Visible) form.UpdateWhipUi();
    }

    void ShowSettings()
    {
        if (!form.Visible) form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    void TestCrack()
    {
        audio.Play(settings.Gain);
        if (enabled)
        {
            var mid = physics.Strands[physics.Strands.Length / 2];
            renderer.AddFlash(mid.P[^1], new Vector2(1, 0), clock.Elapsed.TotalSeconds, 1f);
            idleFrames = 0;
        }
    }

    void Quit()
    {
        if (exiting) return;
        exiting = true;
        if (countDirty) settings.Save();
        Application.Idle -= OnIdle;
        SystemEvents.SessionEnding -= OnSessionEnding;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        CursorHider.Restore();
        if (timerBoosted) { Native.timeEndPeriod(1); timerBoosted = false; }
        if (hotkeyOk) Native.UnregisterHotKey(overlay.Handle, HotkeyId);
        tray.Visible = false;
        tray.Dispose();
        audio.Dispose();
        renderer.Dispose();
        overlay.Dispose();
        form.Dispose();
        ExitThread();
    }

    void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        CursorHider.Restore();
        if (countDirty) { settings.Save(); countDirty = false; }
    }
    void OnDisplayChanged(object sender, EventArgs e) { lastDpiCheck = -10; needReset = true; }

    // ------------------------------------------------------------------ loop

    void OnIdle(object sender, EventArgs e)
    {
        while (enabled && !exiting && !MessagePending())
        {
            if (Frame())
            {
                if (Native.DwmFlush() != 0) Thread.Sleep(4); // no compositor: fall back to ~200 Hz
                double t = clock.Elapsed.TotalSeconds;
                if (t - lastFrameT < 0.002) Thread.Sleep(1);  // never spin
                lastFrameT = t;
            }
            else
            {
                // at rest: wake on any window message or after 12 ms to poll the cursor again
                Native.MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 12, Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
            }
        }
    }

    static bool MessagePending() => Native.PeekMessage(out _, IntPtr.Zero, 0, 0, 0 /*PM_NOREMOVE*/);

    /// <returns>true if a frame was rendered (keep vsync pacing), false when idle.</returns>
    bool Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(now - lastT, 0.05);
        lastT = now;

        var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci)) return false;
        var cur = new Vector2(ci.ptScreenPos.X, ci.ptScreenPos.Y);

        // An app (video player, game, "hide pointer while typing") hid the pointer: hide the whip too.
        if ((ci.flags & Native.CURSOR_SHOWING) == 0)
        {
            if (visible) { overlay.Hide(); visible = false; }
            needReset = true;
            return false;
        }

        if (now - lastDpiCheck > 0.5)
        {
            lastDpiCheck = now;
            UpdateScale(ci.ptScreenPos);
        }

        if (needReset)
        {
            physics.Reset(cur);
            lastCursor = cur;
            needReset = false;
            idleFrames = 0;
            dt = 1f / 120f;
        }

        bool moved = cur != lastCursor;
        bool flashing = renderer.HasFlashes(now);
        if (!moved && !flashing && idleFrames > 4) return false;

        float handSpeed = dt > 0f ? Vector2.Distance(cur, lastCursor) / dt : 0f;
        physics.Step(lastCursor, cur, dt);
        lastCursor = cur;

        float power = detector.Update(physics.CrackMetric, CrackDetector.Threshold(settings.Sensitivity, scale), now, handSpeed);
        if (power > 0f)
        {
            audio.Play(settings.Gain * power);
            renderer.AddFlash(physics.CrackPos, physics.CrackVel, now, power);
            flashing = true;
            CountCrack(now);
        }

        bool active = moved || flashing || physics.Motion > 0.015f * scale;
        idleFrames = active ? 0 : idleFrames + 1;

        Render(ci.ptScreenPos, now);
        if (!visible) { overlay.Show(); visible = true; lastTopmost = now; }
        if (now - lastTopmost > 1.5) { lastTopmost = now; overlay.BringToTop(); }
        return true;
    }

    void UpdateScale(Native.POINT pt)
    {
        float dpi = 96f;
        var mon = Native.MonitorFromPoint(pt, 2 /*MONITOR_DEFAULTTONEAREST*/);
        if (mon != IntPtr.Zero && Native.GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) dpi = dx;
        float s = settings.SizePercent / 100f * dpi / 96f;
        if (MathF.Abs(s - scale) < 0.001f) return;
        scale = s;
        physics.SetScale(s);
        overlay.EnsureSurface(WhipRenderer.RequiredSurface(physics, s));
        idleFrames = 0;
    }

    void Render(Native.POINT cursor, double now)
    {
        int size = overlay.SurfaceSize;
        int ox = cursor.X - size / 2, oy = cursor.Y - size / 2;
        var b = renderer.ComputeBounds(physics, now);
        var r = Rectangle.FromLTRB(
            (int)MathF.Floor(b.Left) - ox, (int)MathF.Floor(b.Top) - oy,
            (int)MathF.Ceiling(b.Right) - ox, (int)MathF.Ceiling(b.Bottom) - oy);
        r.Intersect(new Rectangle(0, 0, size, size));
        if (r.Width <= 0 || r.Height <= 0) return;

        var g = overlay.Graphics;
        g.ResetTransform();
        g.SetClip(r);
        g.Clear(Color.Transparent);
        g.TranslateTransform(-ox, -oy);
        renderer.Draw(g, physics, now);
        g.ResetClip();
        g.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
        overlay.Present(r, ox, oy);
    }
}
