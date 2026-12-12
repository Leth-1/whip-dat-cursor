using System.Drawing.Drawing2D;
using System.Numerics;

namespace WhipCursor;

/// <summary>
/// Draws the black leather flogger with GDI+: soft drop shadow, tapered strap strands that
/// twist (width changes as flat leather turns), lit-side sheen, cut-edge rim, and a braided
/// leather handle with a pointed pommel at the hotspot. Allocation-free per frame.
/// </summary>
internal sealed partial class WhipRenderer : IDisposable
{
    const int N = WhipPhysics.Points;
    public const double FlashDuration = 0.17;
    static readonly Vector2 LightDir = Vector2.Normalize(new Vector2(-0.55f, -1f));

    const int M = 2 * N - 1; // centerline points after Catmull-Rom subdivision
    PointF[][] body, rim, sheen, shadowPoly; // rim/sheen/shadow use the coarse centerline (cheaper unions)
    readonly Vector2[] center = new Vector2[M];
    readonly PointF[] handleQuad = new PointF[4];

    readonly GraphicsPath shadowPath = new(FillMode.Winding);
    readonly GraphicsPath rimPath = new(FillMode.Winding);
    readonly GraphicsPath sheenPath = new(FillMode.Winding);
    readonly SolidBrush shadowBrush = new(Color.FromArgb(54, 0, 0, 0));
    readonly SolidBrush strandBrush = new(Color.Black);
    readonly SolidBrush specBrush = new(Color.FromArgb(70, 255, 255, 255));
    readonly SolidBrush rimBrush = new(Color.FromArgb(185, 92, 83, 75));
    readonly SolidBrush sheenBrush = new(Color.FromArgb(72, 215, 205, 190));
    readonly Pen flashPen = new(Color.White, 1f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
    readonly Matrix shadowMatrix = new();

    readonly List<Flash> flashes = new();
    readonly struct Flash
    {
        public readonly Vector2 Pos; public readonly float Angle; public readonly double T0; public readonly float Power;
        public Flash(Vector2 pos, float angle, double t0, float power) { Pos = pos; Angle = angle; T0 = t0; Power = power; }
    }

    // handle parts in handle-local coordinates (x along the handle from the hotspot, y across)
    float builtScale = -1, builtHandleLen;
    GraphicsPath pommelCone, gripPath, collarPath, neckPath, braidDark, braidLight, stitchPath;
    LinearGradientBrush gripBrush, collarBrush, pommelBrush;
    Pen braidDarkPen, braidLightPen, stitchPen;
    RectangleF pommelBall, pommelSpec;

    float shadowDx, shadowDy;

    public static int RequiredSurface(WhipPhysics ph, float scale)
    {
        float extra = ph.Style == WhipStyle.Master ? 140f : 95f; // feathers + serpent head
        int s = (int)(2f * (ph.BaseHandle + ph.MaxStrandLength + extra) * scale) + 64;
        return (s + 63) & ~63;
    }

    public void AddFlash(Vector2 pos, Vector2 vel, double now, float power)
    {
        flashes.Add(new Flash(pos, MathF.Atan2(vel.Y, vel.X), now, power));
        if (flashes.Count > 6) flashes.RemoveAt(0);
    }

    public bool HasFlashes(double now)
    {
        flashes.RemoveAll(f => now - f.T0 > FlashDuration);
        return flashes.Count > 0;
    }

    /// <summary>Screen-space bounds of everything <see cref="Draw"/> will paint.</summary>
    public RectangleF ComputeBounds(WhipPhysics ph, double now)
    {
        float s = ph.Scale;
        float minX = MathF.Min(ph.Butt.X, ph.HandleTip.X), maxX = MathF.Max(ph.Butt.X, ph.HandleTip.X);
        float minY = MathF.Min(ph.Butt.Y, ph.HandleTip.Y), maxY = MathF.Max(ph.Butt.Y, ph.HandleTip.Y);
        foreach (var st in ph.Strands)
        {
            foreach (var p in st.P)
            {
                if (p.X < minX) minX = p.X; else if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y; else if (p.Y > maxY) maxY = p.Y;
            }
        }
        if (ph.Style == WhipStyle.Master)
        {
            // feathers around the upper handle, golden head at the lash tip
            Grow(ref minX, ref minY, ref maxX, ref maxY, ph.HandleTip, 95f * s);
            Grow(ref minX, ref minY, ref maxX, ref maxY, ph.Butt, 14f * s);
            Grow(ref minX, ref minY, ref maxX, ref maxY, ph.Strands[0].P[^1], 62f * s);
        }
        foreach (var f in flashes)
        {
            if (now - f.T0 > FlashDuration) continue;
            float r = 75f * s;
            minX = MathF.Min(minX, f.Pos.X - r); maxX = MathF.Max(maxX, f.Pos.X + r);
            minY = MathF.Min(minY, f.Pos.Y - r); maxY = MathF.Max(maxY, f.Pos.Y + r);
        }
        float m = 10f * s + 3f;
        return RectangleF.FromLTRB(minX - m, minY - m, maxX + m + 5f * s, maxY + m + 7f * s);
    }

    static void Grow(ref float minX, ref float minY, ref float maxX, ref float maxY, Vector2 c, float r)
    {
        minX = MathF.Min(minX, c.X - r); maxX = MathF.Max(maxX, c.X + r);
        minY = MathF.Min(minY, c.Y - r); maxY = MathF.Max(maxY, c.Y + r);
    }

    public void Draw(Graphics g, WhipPhysics ph, double now)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighSpeed;
        g.CompositingMode = CompositingMode.SourceOver;
        if (ph.Style == WhipStyle.Master) DrawMaster(g, ph, now);
        else DrawLeather(g, ph);
        DrawFlashes(g, ph.Scale, now, ph.Style == WhipStyle.Master);
    }

    void DrawLeather(Graphics g, WhipPhysics ph)
    {
        float s = ph.Scale;
        EnsureResources(ph);

        var strands = ph.Strands;
        for (int i = 0; i < strands.Length; i++) BuildStrand(strands[i], i, s);

        // ---- soft drop shadow (one union path so overlaps don't darken) ----
        shadowPath.Reset();
        for (int i = 0; i < strands.Length; i++) shadowPath.AddPolygon(shadowPoly[i]);
        var dir = Vector2.Normalize(ph.HandleTip - ph.Butt);
        var nrm = new Vector2(-dir.Y, dir.X);
        handleQuad[0] = ToPt(ph.Butt + nrm * (4.5f * s));
        handleQuad[1] = ToPt(ph.HandleTip + nrm * (5.6f * s));
        handleQuad[2] = ToPt(ph.HandleTip - nrm * (5.6f * s));
        handleQuad[3] = ToPt(ph.Butt - nrm * (4.5f * s));
        shadowPath.AddPolygon(handleQuad);
        shadowPath.Transform(shadowMatrix);
        g.SmoothingMode = SmoothingMode.None;      // faint layer: aliasing is invisible, and it is much cheaper
        g.FillPath(shadowBrush, shadowPath);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // ---- strands: rim silhouette (one union fill), bodies, lit-side sheen (one union fill) ----
        rimPath.Reset(); sheenPath.Reset();
        for (int i = 0; i < strands.Length; i++) { rimPath.AddPolygon(rim[i]); sheenPath.AddPolygon(sheen[i]); }
        g.FillPath(rimBrush, rimPath);
        for (int i = 0; i < strands.Length; i++)
        {
            int c = strands[i].Shade;
            strandBrush.Color = Color.FromArgb(255, c + 2, c, Math.Max(0, c - 2));
            g.FillPolygon(strandBrush, body[i], FillMode.Winding);
        }
        g.SmoothingMode = SmoothingMode.None;
        g.FillPath(sheenBrush, sheenPath);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // ---- handle ----
        var state = g.Save();
        g.TranslateTransform(ph.Butt.X, ph.Butt.Y);
        g.RotateTransform(MathF.Atan2(dir.Y, dir.X) * 180f / MathF.PI);
        g.FillPath(gripBrush, neckPath);
        g.FillPath(gripBrush, gripPath);
        g.DrawPath(braidDarkPen, braidDark);
        g.DrawPath(braidLightPen, braidLight);
        g.FillPath(collarBrush, collarPath);
        g.DrawPath(stitchPen, stitchPath);
        g.FillPath(pommelBrush, pommelCone);
        g.FillEllipse(pommelBrush, pommelBall);
        g.FillEllipse(specBrush, pommelSpec);
        g.Restore(state);
    }

    /// <summary>Crack shock: radial streaks and an expanding ring (golden sparks for the master whip).</summary>
    void DrawFlashes(Graphics g, float s, double now, bool golden)
    {
        var line = golden ? Color.FromArgb(255, 214, 120) : Color.FromArgb(245, 242, 236);
        var ring = golden ? Color.FromArgb(255, 190, 90) : Color.FromArgb(230, 228, 222);
        foreach (var f in flashes)
        {
            float p = (float)((now - f.T0) / FlashDuration);
            if (p < 0f || p > 1f) continue;
            float fade = (1f - p) * (1f - p);
            flashPen.Width = (1.6f - 0.8f * p) * s;
            flashPen.Color = Color.FromArgb((int)(210 * fade * f.Power), line);
            for (int k = 0; k < 8; k++)
            {
                float a = f.Angle + k * (MathF.Tau / 8f) + 0.3f * MathF.Sin(k * 2.7f);
                float r1 = (5f + 26f * p) * s, r2 = (12f + (40f + 10f * (k & 1)) * p) * s * f.Power;
                var c = new Vector2(MathF.Cos(a), MathF.Sin(a));
                g.DrawLine(flashPen, f.Pos.X + c.X * r1, f.Pos.Y + c.Y * r1, f.Pos.X + c.X * r2, f.Pos.Y + c.Y * r2);
            }
            flashPen.Color = Color.FromArgb((int)(120 * fade), ring);
            float rr = (6f + 44f * p) * s;
            g.DrawEllipse(flashPen, f.Pos.X - rr, f.Pos.Y - rr, rr * 2, rr * 2);
        }
    }

    void BuildStrand(Strand st, int i, float s)
    {
        var P = st.P;
        // smooth centerline: original points + Catmull-Rom midpoints
        for (int j = 0; j < N; j++)
        {
            center[2 * j] = P[j];
            if (j < N - 1)
            {
                var a = P[Math.Max(0, j - 1)]; var b = P[j]; var c = P[j + 1]; var d = P[Math.Min(N - 1, j + 2)];
                center[2 * j + 1] = (b + c) * (9f / 16f) - (a + d) * (1f / 16f);
            }
        }
        var B = body[i]; var R = rim[i]; var S = sheen[i]; var D = shadowPoly[i];
        float rimExtra = 0.75f * s;
        for (int k = 0; k < M; k++)
        {
            var t = k == 0 ? center[1] - center[0] : k == M - 1 ? center[M - 1] - center[M - 2] : center[k + 1] - center[k - 1];
            float tl = t.Length();
            t = tl > 1e-5f ? t / tl : Vector2.UnitY;
            var n = new Vector2(-t.Y, t.X);
            float u = k / (float)(M - 1);
            float w = (5.6f - 2.6f * u) * s * st.WidthMul;
            // flat leather strap turning: apparent width varies with orientation
            float ang = MathF.Atan2(t.Y, t.X);
            w *= 0.58f + 0.42f * MathF.Abs(MathF.Cos(ang * 1.4f + st.Phase + k * 0.105f));
            float hw = w * 0.5f;
            var p = center[k];
            int back = 2 * M - 1 - k;
            B[k] = ToPt(p + n * hw); B[back] = ToPt(p - n * hw);
            if ((k & 1) == 0)
            {
                int j = k >> 1, jb = 2 * N - 1 - j;
                D[j] = B[k]; D[jb] = B[back];
                R[j] = ToPt(p + n * (hw + rimExtra)); R[jb] = ToPt(p - n * (hw + rimExtra));
                float side = Vector2.Dot(n, LightDir) >= 0 ? 1f : -1f;
                S[j] = ToPt(p + n * (side * hw * 0.12f)); S[jb] = ToPt(p + n * (side * hw * 0.55f));
            }
        }
    }
    void EnsureResources(WhipPhysics ph)
    {
        int count = ph.Strands.Length;
        if (body == null || body.Length != count)
        {
            body = new PointF[count][]; rim = new PointF[count][]; sheen = new PointF[count][]; shadowPoly = new PointF[count][];
            for (int i = 0; i < count; i++) { body[i] = new PointF[2 * M]; rim[i] = new PointF[2 * N]; sheen[i] = new PointF[2 * N]; shadowPoly[i] = new PointF[2 * N]; }
        }
        float s = ph.Scale;
        if (MathF.Abs(s - builtScale) < 1e-4f && MathF.Abs(ph.HandleLength - builtHandleLen) < 1e-3f) return;
        builtScale = s; builtHandleLen = ph.HandleLength;
        DisposeHandleParts();

        float L = ph.HandleLength;
        shadowDx = 3f * s; shadowDy = 5f * s;
        shadowMatrix.Reset(); shadowMatrix.Translate(shadowDx, shadowDy);

        // gradient across the handle gives a rounded, leather-wrapped look
        gripBrush = MakeAcross(6.5f * s, new[] { Color.FromArgb(255, 42, 38, 35), Color.FromArgb(255, 96, 89, 82), Color.FromArgb(255, 30, 27, 25), Color.FromArgb(255, 9, 8, 8), Color.FromArgb(255, 22, 20, 19) });
        collarBrush = MakeAcross(7f * s, new[] { Color.FromArgb(255, 58, 54, 50), Color.FromArgb(255, 150, 141, 130), Color.FromArgb(255, 44, 41, 38), Color.FromArgb(255, 10, 10, 10), Color.FromArgb(255, 32, 30, 28) });
        pommelBrush = MakeAcross(7f * s, new[] { Color.FromArgb(255, 50, 46, 43), Color.FromArgb(255, 118, 110, 101), Color.FromArgb(255, 34, 31, 29), Color.FromArgb(255, 8, 8, 8), Color.FromArgb(255, 24, 22, 21) });

        pommelCone = new GraphicsPath();
        pommelCone.AddPolygon(new[] { new PointF(0, 0), new PointF(6.5f * s, -4.6f * s), new PointF(9f * s, 0), new PointF(6.5f * s, 4.6f * s) });
        pommelBall = new RectangleF(3.2f * s, -6f * s, 12f * s, 12f * s);
        pommelSpec = new RectangleF(6.2f * s, -4.6f * s, 4.2f * s, 2.3f * s);

        neckPath = RoundRect(13.5f * s, -3.3f * s, 4f * s, 6.6f * s, 1.2f * s);
        float gx0 = 16.5f * s, gx1 = L - 9.5f * s;
        gripPath = RoundRect(gx0, -4.7f * s, gx1 - gx0, 9.4f * s, 2.2f * s);
        collarPath = RoundRect(L - 10f * s, -5.7f * s, 11f * s, 11.4f * s, 1.6f * s);

        braidDark = new GraphicsPath(); braidLight = new GraphicsPath();
        for (float x = gx0 + 1.5f * s; x < gx1 - 3.5f * s; x += 4.3f * s)
        {
            braidDark.StartFigure();
            braidDark.AddLines(new[] { new PointF(x, -4.3f * s), new PointF(x + 2.5f * s, 0), new PointF(x, 4.3f * s) });
            braidLight.StartFigure();
            braidLight.AddLines(new[] { new PointF(x + 1.0f * s, -3.9f * s), new PointF(x + 3.3f * s, 0), new PointF(x + 1.0f * s, 3.9f * s) });
        }
        braidDarkPen = new Pen(Color.FromArgb(170, 0, 0, 0), 1.1f * s) { LineJoin = LineJoin.Round };
        braidLightPen = new Pen(Color.FromArgb(40, 255, 238, 215), 0.75f * s) { LineJoin = LineJoin.Round };

        stitchPath = new GraphicsPath();
        stitchPath.StartFigure(); stitchPath.AddLine(L - 8.3f * s, -5f * s, L - 8.3f * s, 5f * s);
        stitchPath.StartFigure(); stitchPath.AddLine(L - 1.2f * s, -5f * s, L - 1.2f * s, 5f * s);
        stitchPen = new Pen(Color.FromArgb(120, 20, 18, 16), 0.8f * s) { DashStyle = DashStyle.Dot };
    }

    static LinearGradientBrush MakeAcross(float halfWidth, Color[] colors)
    {
        var b = new LinearGradientBrush(new PointF(0, -halfWidth), new PointF(0, halfWidth), colors[0], colors[^1])
        {
            InterpolationColors = new ColorBlend { Colors = colors, Positions = new[] { 0f, 0.24f, 0.5f, 0.82f, 1f } },
            WrapMode = WrapMode.TileFlipXY,
        };
        return b;
    }

    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static PointF ToPt(Vector2 v) => new(v.X, v.Y);

    void DisposeHandleParts()
    {
        pommelCone?.Dispose(); gripPath?.Dispose(); collarPath?.Dispose(); neckPath?.Dispose();
        braidDark?.Dispose(); braidLight?.Dispose(); stitchPath?.Dispose();
        gripBrush?.Dispose(); collarBrush?.Dispose(); pommelBrush?.Dispose();
        braidDarkPen?.Dispose(); braidLightPen?.Dispose(); stitchPen?.Dispose();
    }

    public void Dispose()
    {
        DisposeHandleParts();
        DisposeMaster();
        mLashRim.Dispose(); mLash.Dispose(); mLashShade.Dispose(); mLashSheen.Dispose(); mEye.Dispose(); mEyeDark.Dispose(); braidPath.Dispose();
        shadowPath.Dispose(); rimPath.Dispose(); sheenPath.Dispose(); rimBrush.Dispose(); sheenBrush.Dispose(); shadowBrush.Dispose(); strandBrush.Dispose(); specBrush.Dispose();
        flashPen.Dispose(); shadowMatrix.Dispose();
    }
}
