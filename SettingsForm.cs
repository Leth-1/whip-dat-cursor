namespace WhipCursor;

/// <summary>Small dark control panel: on/off, volume, sensitivity, size, test crack, quit.</summary>
internal sealed class SettingsForm : Form
{
    static readonly Color Bg = Color.FromArgb(22, 20, 19);
    static readonly Color Fg = Color.FromArgb(234, 228, 220);
    static readonly Color Muted = Color.FromArgb(150, 142, 134);
    static readonly Color OnColor = Color.FromArgb(158, 30, 25);
    static readonly Color OffColor = Color.FromArgb(58, 53, 50);
    static readonly Color ButtonColor = Color.FromArgb(46, 42, 39);

    readonly AppSettings settings;
    readonly Action onChanged, onToggle, onTest, onQuit, onWhipChanged, onResetSound;
    readonly Func<string, string> onPickSound;
    readonly Label soundName;
    readonly Button resetSound;
    readonly CheckBox toggle;
    readonly Button leatherButton, masterButton;
    readonly Label crackCount;
    static readonly Color GoldColor = Color.FromArgb(168, 120, 28);
    readonly TrackBar volume, sensitivity, size;
    readonly Label volumeValue, sensitivityValue, sizeValue;
    bool syncing;

    public SettingsForm(AppSettings settings, Icon icon, bool hotkeyOk, bool customSounds, bool audioOk,
        Action onChanged, Action onToggle, Action onTest, Action onQuit, Action onWhipChanged,
        Func<string, string> onPickSound, Action onResetSound)
    {
        this.onPickSound = onPickSound; this.onResetSound = onResetSound;
        this.settings = settings;
        this.onChanged = onChanged; this.onToggle = onToggle; this.onTest = onTest; this.onQuit = onQuit; this.onWhipChanged = onWhipChanged;

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "WHIP CURSOR";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Bg;
        ForeColor = Fg;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(400, 668);

        Controls.Add(new Label
        {
            Text = "WHIP CURSOR", Font = new Font("Segoe UI", 20f, FontStyle.Bold), ForeColor = Fg,
            Location = new Point(20, 14), AutoSize = true,
        });
        Controls.Add(new Label
        {
            Text = "Systemweiter Peitschen-Mauszeiger", ForeColor = Muted,
            Location = new Point(23, 56), AutoSize = true,
        });

        toggle = new CheckBox
        {
            Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold), ForeColor = Color.White,
            Location = new Point(20, 92), Size = new Size(360, 48), Cursor = Cursors.Hand,
        };
        toggle.FlatAppearance.BorderSize = 0;
        toggle.CheckedChanged += (_, _) => { UpdateToggleLook(); if (!syncing) onToggle(); };
        Controls.Add(toggle);

        Controls.Add(new Label { Text = "Peitsche", Location = new Point(20, 156), Size = new Size(160, 24), ForeColor = Fg });
        crackCount = new Label { Location = new Point(170, 156), Size = new Size(210, 24), TextAlign = ContentAlignment.TopRight, ForeColor = Muted };
        Controls.Add(crackCount);
        leatherButton = MakeButton("Leder", new Point(20, 184), new Size(175, 40));
        leatherButton.Click += (_, _) => SelectWhip("Leather");
        masterButton = MakeButton("Meister", new Point(205, 184), new Size(175, 40));
        masterButton.Click += (_, _) => SelectWhip("Master");

        volume = AddSlider("Lautstärke", 244, 0, 100, out volumeValue);
        sensitivity = AddSlider("Empfindlichkeit", 322, 0, 100, out sensitivityValue);
        size = AddSlider("Größe", 400, 50, 200, out sizeValue);

        Controls.Add(new Label { Text = "Knall-Sound", Location = new Point(20, 478), Size = new Size(120, 24), ForeColor = Fg });
        soundName = new Label { Location = new Point(140, 478), Size = new Size(240, 24), TextAlign = ContentAlignment.TopRight, ForeColor = Muted, AutoEllipsis = true };
        Controls.Add(soundName);
        var pick = MakeButton("Eigener Sound…", new Point(20, 504), new Size(175, 36));
        pick.Click += (_, _) => PickSound();
        resetSound = MakeButton("Standard-Knall", new Point(205, 504), new Size(175, 36));
        resetSound.Click += (_, _) => onResetSound();

        var test = MakeButton("Knall testen", new Point(20, 552), new Size(175, 40));
        test.Click += (_, _) => onTest();
        var quit = MakeButton("Beenden", new Point(205, 552), new Size(175, 40));
        quit.Click += (_, _) => onQuit();

        string hint = hotkeyOk ? "Strg + Alt + W schaltet die Peitsche ein/aus." : "Hotkey Strg + Alt + W ist von einem anderen Programm belegt.";
        hint += "\nFenster schließen: läuft im Infobereich (Tray) weiter.";
        if (!audioOk) hint += "\nKein Audiogerät gefunden – Sound deaktiviert.";
        else if (customSounds) hint += "\nEigene Sounds aus dem Ordner „sounds“ aktiv.";
        Controls.Add(new Label
        {
            Text = hint, ForeColor = Muted, Font = new Font("Segoe UI", 9f),
            Location = new Point(20, 602), Size = new Size(360, 64),
        });

        volume.ValueChanged += (_, _) => { settings.Volume = volume.Value; UpdateValueLabels(); if (!syncing) onChanged(); };
        sensitivity.ValueChanged += (_, _) => { settings.Sensitivity = sensitivity.Value; UpdateValueLabels(); if (!syncing) onChanged(); };
        size.ValueChanged += (_, _) => { settings.SizePercent = size.Value; UpdateValueLabels(); if (!syncing) onChanged(); };

        ResumeLayout(true);
        SyncFromSettings();
    }

    public void SyncFromSettings()
    {
        syncing = true;
        toggle.Checked = settings.Enabled;
        volume.Value = settings.Volume;
        sensitivity.Value = settings.Sensitivity;
        size.Value = settings.SizePercent;
        syncing = false;
        UpdateToggleLook();
        UpdateValueLabels();
        UpdateWhipUi();
    }

    void SelectWhip(string whip)
    {
        if (whip == "Master" && !settings.IsMasterUnlocked)
        {
            long left = AppSettings.MasterUnlockCracks - settings.TotalCracks;
            MessageBox.Show(this, $"Die Meisterpeitsche wird nach {AppSettings.Fmt(AppSettings.MasterUnlockCracks)} Peitschenknallen freigeschaltet.\nNoch {AppSettings.Fmt(left)} Knalle.",
                "Meisterpeitsche gesperrt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (settings.Whip == whip) return;
        settings.Whip = whip;
        UpdateWhipUi();
        onWhipChanged();
    }

    void PickSound()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Eigenen Knall-Sound wählen", Filter = SoundLoader.DialogFilter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Cursor = Cursors.WaitCursor;
        string error = onPickSound(dlg.FileName);
        Cursor = Cursors.Default;
        if (error != null) MessageBox.Show(this, error, "Sound nicht übernommen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Shows which crack sound is in use.</summary>
    public void UpdateSoundUi(string label, bool custom)
    {
        soundName.Text = label;
        soundName.ForeColor = custom ? Fg : Muted;
        resetSound.Enabled = custom;
    }

    /// <summary>Refreshes the whip buttons and the crack counter.</summary>
    public void UpdateWhipUi()
    {
        bool unlocked = settings.IsMasterUnlocked, master = settings.Style == WhipStyle.Master;
        crackCount.Text = unlocked
            ? $"{AppSettings.Fmt(settings.TotalCracks)} Knalle"
            : $"{AppSettings.Fmt(settings.TotalCracks)} / {AppSettings.Fmt(AppSettings.MasterUnlockCracks)} Knalle";
        leatherButton.BackColor = master ? ButtonColor : OnColor;
        leatherButton.ForeColor = master ? Fg : Color.White;
        masterButton.Text = unlocked ? "★ Meister" : "Meister (gesperrt)";
        masterButton.BackColor = master ? GoldColor : ButtonColor;
        masterButton.ForeColor = master ? Color.White : unlocked ? Fg : Muted;
    }

    public bool ToggleChecked => toggle.Checked;

    TrackBar AddSlider(string caption, int y, int min, int max, out Label valueLabel)
    {
        var caption_ = new Label { Text = caption, Location = new Point(20, y), Size = new Size(240, 24), ForeColor = Fg };
        valueLabel = new Label
        {
            Location = new Point(250, y), Size = new Size(130, 24), TextAlign = ContentAlignment.TopRight, ForeColor = Muted,
        };
        var tb = new TrackBar
        {
            Minimum = min, Maximum = max, TickStyle = TickStyle.None, SmallChange = 1, LargeChange = 10,
            Location = new Point(14, y + 28), Size = new Size(372, 40), BackColor = Bg, AutoSize = false,
        };
        Controls.Add(tb);
        Controls.Add(caption_);
        Controls.Add(valueLabel);
        caption_.BringToFront();
        valueLabel.BringToFront();
        return tb;
    }

    Button MakeButton(string text, Point loc, Size sz)
    {
        var b = new Button
        {
            Text = text, Location = loc, Size = sz, FlatStyle = FlatStyle.Flat, BackColor = ButtonColor,
            ForeColor = Fg, Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(80, 74, 69);
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(64, 58, 54);
        Controls.Add(b);
        return b;
    }

    void UpdateToggleLook()
    {
        bool on = toggle.Checked;
        toggle.Text = on ? "●  PEITSCHE AKTIV" : "○  PEITSCHE AUS";
        toggle.BackColor = on ? OnColor : OffColor;
        toggle.FlatAppearance.CheckedBackColor = OnColor;
        toggle.FlatAppearance.MouseOverBackColor = on ? Color.FromArgb(180, 40, 33) : Color.FromArgb(72, 66, 62);
    }

    void UpdateValueLabels()
    {
        volumeValue.Text = volume.Value == 0 ? "stumm" : $"{volume.Value} %";
        sensitivityValue.Text = sensitivity.Value switch { < 25 => "nur harte Schläge", < 60 => "normal", < 85 => "empfindlich", _ => "sehr empfindlich" };
        sizeValue.Text = $"{size.Value} %";
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        Native.DwmSetWindowAttribute(Handle, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref dark, sizeof(int));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }
}
