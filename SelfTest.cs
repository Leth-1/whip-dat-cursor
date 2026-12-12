using System.Diagnostics;
using System.Drawing.Imaging;
using System.Numerics;
using System.Text;

namespace WhipCursor;

/// <summary>
/// Offscreen test (no cursor hiding, no overlay): drives the physics with a scripted mouse path
/// at 144 Hz, logs crack events / rest detection / render cost, and writes a contact sheet of
/// frames on light and dark backgrounds plus a sample crack WAV.  Usage: --self-test &lt;dir&gt;
/// </summary>
internal static class SelfTest
{
    static Vector2 PathAt(float t)
    {
        var a = new Vector2(500, 300);
        if (t < 0.6f) return a;                                                     // rest
        if (t < 1.0f) return a + new Vector2((t - 0.6f) / 0.4f * 400f, 0);          // steady drag 1000 px/s
        var b = a + new Vector2(400, 0);
        if (t < 1.6f) return b;                                                     // rest
        if (t < 1.68f) { float u = (t - 1.6f) / 0.08f; u = u * u * (3 - 2 * u); return b + new Vector2(-420f * u, -60f * u); } // hard flick
        var c = b + new Vector2(-420, -60);
        if (t < 2.4f) return c;                                                     // rest
        if (t < 3.4f) { float w = (t - 2.4f) * MathF.Tau * 1.4f; return c + new Vector2(MathF.Sin(w) * 130f, (1 - MathF.Cos(w)) * 70f); } // circles
        var d = c + new Vector2(MathF.Sin(1.4f * MathF.Tau) * 130f, (1 - MathF.Cos(1.4f * MathF.Tau)) * 70f);
        if (t < 4.0f) return d;
        if (t < 4.6f) { float w = (t - 4.0f) * MathF.Tau * 3f; return d + new Vector2(MathF.Sin(w) * 22f, 0); } // gentle wiggle
        var e2 = d + new Vector2(MathF.Sin(1.8f * MathF.Tau) * 22f, 0);
        return e2;                                                                  // final rest until 7 s
    }

    public static int Run(string outDir, WhipStyle style = WhipStyle.Leather)
    {
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        const float fps = 144f, dt = 1f / fps;
        const float scale = 1.25f;

        var ph = new WhipPhysics(style);
        ph.SetScale(scale);
        bool big = style == WhipStyle.Master;
        int TW = big ? 560 : 420, TH = big ? 640 : 470, CX = big ? 210 : 150, CY = big ? 80 : 70;
        using var rd = new WhipRenderer();
        var det = new CrackDetector();
        float thr = CrackDetector.Threshold(55, scale);
        log.AppendLine($"threshold(sens=55, scale={scale}) = {thr:F0} px/s");

        int S = WhipRenderer.RequiredSurface(ph, scale);
        using var surf = new Bitmap(S, S, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(surf);

        float[] snaps = { 0.55f, 0.75f, 0.95f, 1.15f, 1.62f, 1.66f, 1.69f, 1.73f, 1.80f, 1.95f, 2.75f, 3.05f, 3.3f, 4.3f, 6.9f };
        int snap = 0;
        var tiles = new List<(Bitmap bmp, string label)>();
        var sw = new Stopwatch();
        double renderMs = 0, maxRenderMs = 0; int renders = 0;
        float windowMax = float.MinValue; int windowFrames = 0;
        double restAt = -1;

        var start = PathAt(0);
        ph.Reset(start);
        var prev = start; var prevHand = start;
        int frames = (int)(7f * fps);
        for (int f = 0; f < frames; f++)
        {
            float t = f * dt;
            var cur = PathAt(t);
            ph.Step(prev, cur, dt);
            bool moved = cur != prev;
            prev = cur;

            float power = det.Update(ph.CrackMetric, thr, t, Vector2.Distance(cur, prevHand) / dt);
            prevHand = cur;
            if (power > 0)
            {
                log.AppendLine($"CRACK t={t:F3}s metric={ph.CrackMetric:F0} power={power:F2}");
                rd.AddFlash(ph.CrackPos, ph.CrackVel, t, power);
            }
            windowMax = MathF.Max(windowMax, ph.CrackMetric);
            if (++windowFrames == 14)
            {
                log.AppendLine($"t={t:F2}s  maxMetric={windowMax,7:F0}  motion={ph.Motion:F4}");
                windowMax = float.MinValue; windowFrames = 0;
            }
            if (t > 4.6f && restAt < 0 && !moved && ph.Motion < 0.015f * scale) restAt = t;

            // render exactly like the app does (bbox clear + draw)
            int ox = (int)cur.X - S / 2, oy = (int)cur.Y - S / 2;
            sw.Restart();
            var b = rd.ComputeBounds(ph, t);
            var r = Rectangle.FromLTRB((int)MathF.Floor(b.Left) - ox, (int)MathF.Floor(b.Top) - oy, (int)MathF.Ceiling(b.Right) - ox, (int)MathF.Ceiling(b.Bottom) - oy);
            r.Intersect(new Rectangle(0, 0, S, S));
            g.ResetTransform(); g.SetClip(r); g.Clear(Color.Transparent);
            g.TranslateTransform(-ox, -oy);
            rd.Draw(g, ph, t);
            g.ResetClip(); g.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
            sw.Stop();
            if (f > 20) { renderMs += sw.Elapsed.TotalMilliseconds; maxRenderMs = Math.Max(maxRenderMs, sw.Elapsed.TotalMilliseconds); renders++; }

            if (snap < snaps.Length && t >= snaps[snap])
            {
                g.ResetTransform(); g.Clear(Color.Transparent); g.TranslateTransform(-ox, -oy); rd.Draw(g, ph, t); g.ResetTransform();
                var tile = new Bitmap(TW, TH, PixelFormat.Format32bppArgb);
                using (var tg = Graphics.FromImage(tile))
                {
                    bool dark = (snap & 1) == 1;
                    tg.Clear(dark ? Color.FromArgb(32, 33, 36) : Color.FromArgb(238, 236, 231));
                    // place the cursor at (150, 70) inside the tile
                    tg.DrawImage(surf, new Rectangle(0, 0, TW, TH), new Rectangle(S / 2 - CX, S / 2 - CY, TW, TH), GraphicsUnit.Pixel);
                    using var font = new Font("Segoe UI", 10f);
                    tg.DrawString($"t = {t:F2}s", font, dark ? Brushes.White : Brushes.Black, 6, 6);
                }
                tiles.Add((tile, $"{t:F2}"));
                snap++;
            }
        }

        log.AppendLine($"render avg {renderMs / renders:F3} ms, max {maxRenderMs:F3} ms over {renders} frames (surface {S}px)");
        log.AppendLine(restAt > 0 ? $"whip at rest (rendering stops) at t={restAt:F2}s (motion stopped at 4.60s)" : "WARNING: never came to rest");

        // contact sheet
        const int cols = 5;
        int rows = (tiles.Count + cols - 1) / cols;
        using (var sheet = new Bitmap(cols * TW, rows * TH))
        {
            using (var sg = Graphics.FromImage(sheet))
            {
                sg.Clear(Color.Gray);
                for (int i = 0; i < tiles.Count; i++) sg.DrawImage(tiles[i].bmp, (i % cols) * TW, (i / cols) * TH);
            }
            sheet.Save(Path.Combine(outDir, "contact.png"), ImageFormat.Png);
        }
        foreach (var t in tiles) t.bmp.Dispose();

        // close-up of the rest pose at 2x for detail checking
        var ph2 = new WhipPhysics(style); ph2.SetScale(big ? 1.9f : 2.4f); ph2.Reset(new Vector2(200, 80));
        for (int i = 0; i < 600; i++) ph2.Step(new Vector2(200, 80), new Vector2(200, 80), dt);
        using (var close = new Bitmap(700, 1250, PixelFormat.Format32bppPArgb))
        using (var cg = Graphics.FromImage(close))
        {
            cg.Clear(Color.FromArgb(238, 236, 231));
            rd.Draw(cg, ph2, 100);
            close.Save(Path.Combine(outDir, "closeup.png"), ImageFormat.Png);
        }

        IconArt.Render(256).Save(Path.Combine(outDir, "icon.png"), ImageFormat.Png);

        // progress file: round trip, tamper detection
        string pf = Path.Combine(outDir, "progress_test.dat");
        Progress.Save(pf, 9_876, false);
        bool ok1 = Progress.TryLoad(pf, out long c1, out bool u1);
        log.AppendLine($"progress round trip: ok={ok1} cracks={c1} unlocked={u1} (expect True 9876 False)");
        log.AppendLine($"progress file contains plain number: {File.ReadAllText(pf).Contains("9876")}");
        var raw = File.ReadAllBytes(pf); raw[raw.Length / 2] ^= 0x5A; File.WriteAllBytes(pf, raw);
        bool ok2 = Progress.TryLoad(pf, out long c2, out bool u2);
        log.AppendLine($"progress after tampering: ok={ok2} cracks={c2} unlocked={u2} (expect False 0 False)");
        File.WriteAllText(pf, "WCP1;99999;1");
        bool ok3 = Progress.TryLoad(pf, out long c3, out bool u3);
        log.AppendLine($"progress hand-written plain text: ok={ok3} cracks={c3} unlocked={u3} (expect False 0 False)");
        File.Delete(pf);
        var cheat = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"TotalCracks\":99999,\"MasterUnlocked\":true,\"Whip\":\"Master\"}");
        log.AppendLine($"settings.json cheat: cracks={cheat.TotalCracks} unlocked={cheat.IsMasterUnlocked} style={cheat.Style} (expect 0 False Leather)");
        log.AppendLine($"settings.json written fields: {System.Text.Json.JsonSerializer.Serialize(new AppSettings { TotalCracks = 5, MasterUnlocked = true })}");

        // settings window (offscreen), locked and unlocked
        foreach (var (name, cracks) in new[] { ("settings_locked.png", 3412L), ("settings_master.png", 10_000L) })
        {
            var st = new AppSettings { TotalCracks = cracks, Whip = "Master" };
            using var form = new SettingsForm(st, IconArt.CreateIcon(32), true, false, true, () => { }, () => { }, () => { }, () => { }, () => { }, _ => null, () => { });
            form.UpdateSoundUi(name == "settings_master.png" ? "peitsche_knall.mp3" : "Standard", name == "settings_master.png");
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            using var shot = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(shot, new Rectangle(0, 0, form.Width, form.Height));
            shot.Save(Path.Combine(outDir, name), ImageFormat.Png);
        }
        var clip = CrackSynth.Create(1000);
        CrackSynth.SaveWav(Path.Combine(outDir, "crack_sample.wav"), clip);
        log.AppendLine($"crack sample: {clip.Length} samples ({clip.Length / (float)CrackAudio.Rate:F2}s)");

        File.WriteAllText(Path.Combine(outDir, "log.txt"), log.ToString());
        return 0;
    }
}
