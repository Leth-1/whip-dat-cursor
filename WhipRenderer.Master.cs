using System.Drawing.Drawing2D;
using System.Numerics;

namespace WhipCursor;

/// <summary>
/// The golden master whip (unlocked after 10,000 cracks): carved gold handle with a pointed
/// pommel, jade scales and a claw gripping one thick braided leather lash, red feathers hanging
/// from the collar, and a golden serpent-bird head with a green eye and a feather crest at the tip.
/// All shapes are built once per scale in local coordinates and drawn through transforms.
/// </summary>
internal sealed partial class WhipRenderer
{
    float masterScale = -1, masterLen, headFlip = 1f;
    GraphicsPath mShaft, mBands, mGlyphs, mWrap, mPommel, mPommelCarve, mClaws;
    GraphicsPath[] mScales;
    GraphicsPath mNeck, mHead, mHeadCarve, mBeak, mJaw, featherPath, featherQuill;
    LinearGradientBrush mGoldHandle, mGoldHead, mJade, mFeather, mFeatherDark;
    Pen mCarvePen, mScaleRimPen, mBraidPen, mQuillPen;

    readonly SolidBrush mLashRim = new(Color.FromArgb(255, 34, 16, 7));
    readonly SolidBrush mLash = new(Color.FromArgb(255, 150, 80, 36));
    readonly SolidBrush mLashShade = new(Color.FromArgb(120, 38, 14, 4));
    readonly SolidBrush mLashSheen = new(Color.FromArgb(78, 255, 190, 125));
    readonly SolidBrush mEye = new(Color.FromArgb(255, 46, 235, 160));
    readonly SolidBrush mEyeDark = new(Color.FromArgb(255, 12, 40, 24));
    readonly GraphicsPath braidPath = new();
    readonly PointF[] lashBody = new PointF[2 * M], lashRim = new PointF[2 * M];
    readonly PointF[] lashShade = new PointF[2 * N], lashSheen = new PointF[2 * N], lashShadow = new PointF[2 * N];
    readonly Vector2[] lashN = new Vector2[M];
    readonly float[] lashHw = new float[M];

    const float HeadSize = 1.55f;
    static readonly float RestAngle = MathF.Atan2(WhipPhysics.RestDir.Y, WhipPhysics.RestDir.X);

    void DrawMaster(Graphics g, WhipPhysics ph, double now)
    {
        float s = ph.Scale;
        EnsureMaster(ph);
        var st = ph.Strands[0];
        BuildLash(st, s);

        var dir = Vector2.Normalize(ph.HandleTip - ph.Butt);
        var nrm = new Vector2(-dir.Y, dir.X);
        float handleAngle = MathF.Atan2(dir.Y, dir.X);

        var tip = st.P[N - 1];
        var tdir = tip - st.P[N - 3];
        tdir = tdir.LengthSquared() > 1e-6f ? Vector2.Normalize(tdir) : Vector2.UnitY;
        float perpY = tdir.X; // (-tdir.Y, tdir.X).Y
        if (perpY * headFlip < -0.3f) headFlip = -headFlip; // keep the crest up, with hysteresis

        // ---- soft drop shadow ----
        shadowPath.Reset();
        shadowPath.AddPolygon(lashShadow);
        handleQuad[0] = ToPt(ph.Butt + nrm * (6f * s));
        handleQuad[1] = ToPt(ph.HandleTip + nrm * (10f * s));
        handleQuad[2] = ToPt(ph.HandleTip - nrm * (10f * s));
        handleQuad[3] = ToPt(ph.Butt - nrm * (6f * s));
        shadowPath.AddPolygon(handleQuad);
        var hc = tip + tdir * (8f * HeadSize * s);
        float hr = 11f * HeadSize * s;
        shadowPath.AddEllipse(hc.X - hr, hc.Y - hr, 2f * hr, 2f * hr);
        shadowPath.Transform(shadowMatrix);
        g.SmoothingMode = SmoothingMode.None;
        g.FillPath(shadowBrush, shadowPath);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // ---- red feathers hanging from the collar (behind everything) ----
        var anchor = ph.Butt + dir * (ph.HandleLength - 24f * s);
        var hangDir = Vector2.Normalize(new Vector2(0f, 0.7f) + dir * 0.3f);
        float sway = Wrap(handleAngle - RestAngle) * 0.35f;
        float hang = MathF.Atan2(hangDir.Y, hangDir.X) + sway;
        for (int i = 0; i < 7; i++)
        {
            float u = i / 6f * 2f - 1f;
            float len = (66f - 12f * MathF.Abs(u) + (i * 7 % 5) * 1.5f) * s;
            var a = anchor + nrm * (u * 5.5f * s);
            DrawFeather(g, a.X, a.Y, hang + u * 0.62f, len, (i & 1) == 0);
        }

        // ---- braided lash ----
        g.FillPolygon(mLashRim, lashRim);
        g.FillPolygon(mLash, lashBody);
        g.FillPolygon(mLashShade, lashShade);
        g.DrawPath(mBraidPen, braidPath);
        g.FillPolygon(mLashSheen, lashSheen);

        // ---- golden handle ----
        var state = g.Save();
        g.TranslateTransform(ph.Butt.X, ph.Butt.Y);
        g.RotateTransform(handleAngle * 180f / MathF.PI);
        g.FillPath(mGoldHandle, mShaft);
        g.FillPath(mGoldHandle, mBands);
        g.FillPath(mGoldHandle, mWrap);
        g.DrawPath(mCarvePen, mGlyphs);
        g.FillPath(mGoldHandle, mPommel);
        g.DrawPath(mCarvePen, mPommelCarve);
        foreach (var sc in mScales) { g.FillPath(mJade, sc); g.DrawPath(mScaleRimPen, sc); }
        g.FillPath(mGoldHandle, mClaws);
        g.Restore(state);

        // ---- golden serpent-bird head at the tip ----
        state = g.Save();
        g.TranslateTransform(tip.X, tip.Y);
        g.RotateTransform(MathF.Atan2(tdir.Y, tdir.X) * 180f / MathF.PI);
        g.ScaleTransform(s * HeadSize, s * HeadSize * headFlip);
        for (int i = 0; i < 5; i++)
        {
            float ang = (-160f + i * 17f) * MathF.PI / 180f;
            DrawFeather(g, 1.5f + i * 1.2f, -6f, ang, 20f + 6f * MathF.Sin(i * 0.9f + 0.6f), (i & 1) == 1);
        }
        g.FillPath(mGoldHead, mNeck);
        g.FillPath(mGoldHead, mJaw);
        g.FillPath(mGoldHead, mHead);
        g.FillPath(mGoldHead, mBeak);
        g.DrawPath(mCarvePen, mHeadCarve);
        g.FillEllipse(mEyeDark, 6.6f, -3.2f, 5.2f, 4f);
        g.FillEllipse(mEye, 7.2f, -2.7f, 4f, 3f);
        g.FillEllipse(specBrush, 8.2f, -2.5f, 1.4f, 1f);
        g.Restore(state);
    }

    void DrawFeather(Graphics g, float x, float y, float angle, float len, bool dark)
    {
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.RotateTransform(angle * 180f / MathF.PI);
        g.ScaleTransform(len, len);
        g.FillPath(dark ? mFeatherDark : mFeather, featherPath);
        g.DrawPath(mQuillPen, featherQuill);
        g.Restore(state);
    }

    static float Wrap(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    void BuildLash(Strand st, float s)
    {
        var P = st.P;
        for (int j = 0; j < N; j++)
        {
            center[2 * j] = P[j];
            if (j < N - 1)
            {
                var a = P[Math.Max(0, j - 1)]; var b = P[j]; var c = P[j + 1]; var d = P[Math.Min(N - 1, j + 2)];
                center[2 * j + 1] = (b + c) * (9f / 16f) - (a + d) * (1f / 16f);
            }
        }
        float rimExtra = 1.1f * s;
        for (int k = 0; k < M; k++)
        {
            var t = k == 0 ? center[1] - center[0] : k == M - 1 ? center[M - 1] - center[M - 2] : center[k + 1] - center[k - 1];
            float tl = t.Length();
            t = tl > 1e-5f ? t / tl : Vector2.UnitY;
            var n = new Vector2(-t.Y, t.X);
            float u = k / (float)(M - 1);
            float hw = (7f - 3.2f * u) * s;
            lashN[k] = n; lashHw[k] = hw;
            var p = center[k];
            int back = 2 * M - 1 - k;
            lashBody[k] = ToPt(p + n * hw); lashBody[back] = ToPt(p - n * hw);
            lashRim[k] = ToPt(p + n * (hw + rimExtra)); lashRim[back] = ToPt(p - n * (hw + rimExtra));
            if ((k & 1) == 0)
            {
                int j = k >> 1, jb = 2 * N - 1 - j;
                lashShadow[j] = lashBody[k]; lashShadow[jb] = lashBody[back];
                float side = Vector2.Dot(n, LightDir) >= 0 ? 1f : -1f;
                lashSheen[j] = ToPt(p + n * (side * hw * 0.12f)); lashSheen[jb] = ToPt(p + n * (side * hw * 0.62f));
                lashShade[j] = ToPt(p - n * (side * hw * 0.3f)); lashShade[jb] = ToPt(p - n * (side * hw));
            }
        }

        // herringbone braid: V-shaped strokes pointing towards the tip, two per centerline segment
        braidPath.Reset();
        for (int k = 0; k < M - 1; k++)
        {
            for (int half = 0; half < 2; half++)
            {
                float f0 = half * 0.5f, f1 = f0 + 0.5f;
                var pa = Vector2.Lerp(center[k], center[k + 1], f0);
                var na = Vector2.Normalize(Vector2.Lerp(lashN[k], lashN[k + 1], f0));
                float hwa = (lashHw[k] + (lashHw[k + 1] - lashHw[k]) * f0) * 0.9f;
                var pb = Vector2.Lerp(center[k], center[k + 1], f1);
                var e1 = pa + na * hwa; var e2 = pa - na * hwa;
                braidPath.StartFigure();
                braidPath.AddLine(e1.X, e1.Y, pb.X, pb.Y);
                braidPath.AddLine(pb.X, pb.Y, e2.X, e2.Y);
            }
        }
    }

    void EnsureMaster(WhipPhysics ph)
    {
        float s = ph.Scale;
        if (MathF.Abs(s - masterScale) < 1e-4f && MathF.Abs(ph.HandleLength - masterLen) < 1e-3f) return;
        masterScale = s; masterLen = ph.HandleLength;
        DisposeMaster();
        shadowMatrix.Reset(); shadowMatrix.Translate(3f * s, 5f * s);

        float L = ph.HandleLength;
        var gold = new[] { Color.FromArgb(255, 122, 78, 16), Color.FromArgb(255, 255, 222, 128), Color.FromArgb(255, 220, 160, 46), Color.FromArgb(255, 140, 88, 16), Color.FromArgb(255, 86, 50, 8) };
        mGoldHandle = MakeAcross(7f * s, gold);
        mGoldHead = MakeAcross(10f, gold);
        mJade = MakeAcross(12f * s, new[] { Color.FromArgb(255, 20, 96, 74), Color.FromArgb(255, 96, 230, 180), Color.FromArgb(255, 40, 170, 130), Color.FromArgb(255, 18, 110, 84), Color.FromArgb(255, 10, 64, 50) });

        mCarvePen = new Pen(Color.FromArgb(170, 70, 38, 4), 0.9f * s) { LineJoin = LineJoin.Miter };
        mScaleRimPen = new Pen(Color.FromArgb(255, 226, 170, 60), 1.1f * s) { LineJoin = LineJoin.Round };
        mBraidPen = new Pen(Color.FromArgb(190, 42, 18, 6), 0.95f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        mQuillPen = new Pen(Color.FromArgb(150, 60, 8, 4), 0.016f);

        // pointed pommel (the hotspot) + carved block
        mPommel = new GraphicsPath(FillMode.Winding);
        mPommel.AddPolygon(new[] { P(0, 0, s), P(5, -4.2f, s), P(12, -5.6f, s), P(12, 5.6f, s), P(5, 4.2f, s) });
        mPommel.AddPath(RoundRect(11f * s, -7.2f * s, 11f * s, 14.4f * s, 1.8f * s), false);
        mPommelCarve = new GraphicsPath();
        mPommelCarve.AddRectangle(new RectangleF(13.6f * s, -4.4f * s, 5.8f * s, 8.8f * s));
        mPommelCarve.StartFigure();
        mPommelCarve.AddLines(new[] { P(16.5f, -4.4f, s), P(16.5f, 1.4f, s), P(18f, 1.4f, s) });

        // shaft with raised bands and carved glyphs
        float shaftEnd = L - 30f * s;
        mShaft = RoundRect(21f * s, -4.6f * s, shaftEnd - 21f * s, 9.2f * s, 2f * s);
        mBands = new GraphicsPath(FillMode.Winding);
        mGlyphs = new GraphicsPath();
        for (float x = 26f * s; x < shaftEnd - 8f * s; x += 11.5f * s)
        {
            mBands.AddPath(RoundRect(x, -5.7f * s, 3.2f * s, 11.4f * s, 1f * s), false);
            mGlyphs.StartFigure();
            mGlyphs.AddRectangle(new RectangleF(x + 5.2f * s, -2.6f * s, 4f * s, 5.2f * s));
            mGlyphs.StartFigure();
            mGlyphs.AddLine(x + 7.2f * s, -2.6f * s, x + 7.2f * s, 0.6f * s);
        }
        mWrap = new GraphicsPath(FillMode.Winding);
        for (int i = 0; i < 2; i++)
        {
            float x = shaftEnd - 6f * s + i * 5f * s;
            mWrap.AddPolygon(new[] { new PointF(x - 2f * s, -5.8f * s), new PointF(x + 1.5f * s, -5.8f * s), new PointF(x + 4f * s, 5.8f * s), new PointF(x + 0.5f * s, 5.8f * s) });
        }

        // jade scales, layered from the collar down towards the pommel
        var scales = new List<GraphicsPath>();
        (float x, float[] ys, float size)[] rows =
        {
            (L - 9f * s, new[] { -7.5f, 0f, 7.5f }, 1.05f),
            (L - 15.5f * s, new[] { -4f, 4f }, 1f),
            (L - 21.5f * s, new[] { -6.5f, 0f, 6.5f }, 0.92f),
            (L - 27f * s, new[] { -3.2f, 3.2f }, 0.82f),
        };
        foreach (var (rx, ys, size) in rows)
            foreach (var y in ys) scales.Add(Scale(rx, y * s, s * size));
        mScales = scales.ToArray();

        // golden claw gripping the lash
        mClaws = new GraphicsPath(FillMode.Winding);
        mClaws.AddPath(RoundRect(L - 6f * s, -6.4f * s, 5f * s, 12.8f * s, 1.5f * s), false);
        for (int sign = -1; sign <= 1; sign += 2)
        {
            float f = sign;
            mClaws.AddPolygon(new[] { P(-6, -4.5f * f, s, L), P(-1, -10.5f * f, s, L), P(6, -10f * f, s, L), P(9, -6f * f, s, L), P(5, -7f * f, s, L), P(1, -6.2f * f, s, L), P(-1, -3f * f, s, L) });
        }

        // head (head-local units = unscaled px; x forward, -y = crest side)
        mNeck = RoundRect(-9f, -5.4f, 7.5f, 10.8f, 1.6f);
        mHead = new GraphicsPath(FillMode.Winding);
        mHead.AddPath(RoundRect(-3f, -8.5f, 15.5f, 15.5f, 2.6f), false);
        mHead.AddPath(RoundRect(-1f, -12.5f, 10f, 5f, 1.2f), false);
        mBeak = new GraphicsPath();
        mBeak.AddPolygon(new[] { new PointF(10.5f, -5f), new PointF(17f, -4.2f), new PointF(22.5f, -1.2f), new PointF(25.5f, 3.2f), new PointF(24f, 8f), new PointF(21.6f, 5f), new PointF(19f, 2.4f), new PointF(11.5f, 2.6f) });
        mJaw = new GraphicsPath();
        mJaw.AddPolygon(new[] { new PointF(10.5f, 3f), new PointF(18f, 3.8f), new PointF(20.5f, 6.5f), new PointF(16f, 9f), new PointF(9.5f, 7.5f) });
        mHeadCarve = new GraphicsPath();
        mHeadCarve.AddRectangle(new RectangleF(-1f, -6f, 6f, 8f));
        mHeadCarve.StartFigure();
        mHeadCarve.AddLines(new[] { new PointF(1f, -6f), new PointF(1f, 0f), new PointF(3f, 0f), new PointF(3f, -3.5f) });
        mHeadCarve.StartFigure();
        mHeadCarve.AddLine(1.5f, -11f, 7.5f, -11f);
        mHeadCarve.StartFigure();
        mHeadCarve.AddLine(12f, 2.8f, 20f, 3.4f);

        // unit-length feather (x along the quill)
        featherPath = new GraphicsPath();
        const int K = 18;
        var pts = new PointF[2 * (K + 1)];
        for (int i = 0; i <= K; i++)
        {
            float u = i / (float)K;
            float w = 0.15f * MathF.Pow(MathF.Max(0f, MathF.Sin(MathF.PI * MathF.Min(1f, 0.08f + u * 0.92f))), 0.6f);
            bool notch = (i & 1) == 1 && i < K;
            float wt = notch ? w * 0.7f : w, wb = notch ? w * 0.62f : w * 0.85f;
            float ut = notch ? u - 0.025f : u;
            pts[i] = new PointF(ut, -wt);
            pts[2 * (K + 1) - 1 - i] = new PointF(notch ? u - 0.015f : u, wb);
        }
        featherPath.AddPolygon(pts);
        featherQuill = new GraphicsPath();
        featherQuill.AddLine(0f, 0f, 0.9f, 0f);
        mFeather = new LinearGradientBrush(new PointF(0, 0), new PointF(1, 0), Color.Black, Color.Black)
        {
            InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(255, 92, 14, 8), Color.FromArgb(255, 196, 42, 16), Color.FromArgb(255, 238, 96, 34) }, Positions = new[] { 0f, 0.45f, 1f } },
        };
        mFeatherDark = new LinearGradientBrush(new PointF(0, 0), new PointF(1, 0), Color.Black, Color.Black)
        {
            InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(255, 64, 10, 8), Color.FromArgb(255, 150, 26, 12), Color.FromArgb(255, 205, 60, 22) }, Positions = new[] { 0f, 0.5f, 1f } },
        };
    }

    static PointF P(float x, float y, float s) => new(x * s, y * s);
    static PointF P(float x, float y, float s, float offsetX) => new(offsetX + x * s, y * s);

    /// <summary>A scale pointing towards the pommel (-x), centered at (cx, cy).</summary>
    static GraphicsPath Scale(float cx, float cy, float k)
    {
        var p = new GraphicsPath();
        p.AddPolygon(new[]
        {
            new PointF(cx - 6.5f * k, cy), new PointF(cx - 2.5f * k, cy - 3.3f * k), new PointF(cx + 1.5f * k, cy - 3.9f * k),
            new PointF(cx + 4.5f * k, cy - 2.4f * k), new PointF(cx + 5.3f * k, cy), new PointF(cx + 4.5f * k, cy + 2.4f * k),
            new PointF(cx + 1.5f * k, cy + 3.9f * k), new PointF(cx - 2.5f * k, cy + 3.3f * k),
        });
        return p;
    }

    void DisposeMaster()
    {
        foreach (var d in new IDisposable[] { mShaft, mBands, mGlyphs, mWrap, mPommel, mPommelCarve, mClaws, mNeck, mHead, mHeadCarve, mBeak, mJaw, featherPath, featherQuill, mGoldHandle, mGoldHead, mJade, mFeather, mFeatherDark, mCarvePen, mScaleRimPen, mBraidPen, mQuillPen })
            d?.Dispose();
        if (mScales != null) foreach (var sc in mScales) sc.Dispose();
        mScales = null;
    }
}
