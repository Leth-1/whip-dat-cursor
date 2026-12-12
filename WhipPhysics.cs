using System.Numerics;

namespace WhipCursor;

internal sealed class Strand
{
    public readonly Vector2[] P = new Vector2[WhipPhysics.Points];
    public readonly Vector2[] Prev = new Vector2[WhipPhysics.Points];
    public float BaseLength, Seg, Offset, Fan, Phase, WidthMul;
    public int Shade;
}

/// <summary>
/// Whip simulation in screen pixels.
/// Handle: rigid rod pivoting at the cursor (the hotspot is the pommel tip). Its far end is a
/// Verlet particle pulled towards a rest direction by an under-damped spring, so it lags behind
/// fast moves and swings back (inertia + overshoot).
/// Strands: Verlet chains with gravity, air drag, distance + soft bending constraints, rooted in
/// the handle's collar.
/// </summary>
internal enum WhipStyle
{
    /// <summary>Black leather flogger with many straps.</summary>
    Leather,
    /// <summary>Golden master whip: ornate handle, one thick braided lash, serpent head at the tip.</summary>
    Master,
}

internal sealed class WhipPhysics
{
    public const int Points = 16;

    const float Gravity = 2600f;                // px/s² at scale 1
    const float BaseDrag = 2.6f;                // 1/s, always
    const float SlowDrag = 6f;                  // 1/s extra near rest, so the whip settles quickly
    const float SlowSpeed = 160f;               // px/s below which SlowDrag fades in
    const float QuadDrag = 0.0009f;             // 1/px, flat leather straps have a lot of air drag
    const float HandleStiffness = 1150f;        // spring constant (1/s²)
    const float HandleDamping = 21f;            // 1/s
    internal static float BendStiffness = 0.25f; // per solver iteration
    static readonly float[] BendProfile = Enumerable.Range(0, Points).Select(j => 1.25f - 0.75f * j / (Points - 1f)).ToArray();
    const int Iterations = 6;
    const float SubstepRate = 240f;

    public static readonly Vector2 RestDir = Vector2.Normalize(new Vector2(0.45f, 1f));

    public readonly Strand[] Strands;
    public Vector2 Butt, HandleTip;
    Vector2 handlePrev;
    float accumulator;

    public readonly WhipStyle Style;
    public readonly float BaseHandle;       // handle length at scale 1
    public readonly float MaxStrandLength;  // longest strand at scale 1
    readonly float dragMul = 1f, bendMul = 1f; // a round braided lash: less air drag, stiffer near the handle
    public float Scale { get; private set; } = 1f;
    public float HandleLength => BaseHandle * Scale;

    // Per-frame outputs
    public float Motion;        // largest per-substep displacement in the last substep (px)
    public float CrackMetric;   // max over the frame of |v_tip| - |v_root| (px/s)
    public Vector2 CrackPos, CrackVel;

    public WhipPhysics(WhipStyle style = WhipStyle.Leather)
    {
        Style = style;
        if (style == WhipStyle.Master)
        {
            BaseHandle = 92f;
            dragMul = 0.55f;
            bendMul = 1.35f;
            Strands = new[] { new Strand { BaseLength = 300f, Offset = 0f, Fan = 0f, Phase = 0f, WidthMul = 1f, Shade = 0 } };
        }
        else
        {
            const int count = 10;
            BaseHandle = 74f;
            var r = new Random(7);
            Strands = new Strand[count];
            for (int i = 0; i < count; i++)
            {
                float u = i / (float)(count - 1) * 2f - 1f; // -1..1 across the collar
                Strands[i] = new Strand
                {
                    BaseLength = 172f + (1f - MathF.Abs(u)) * 26f + (float)r.NextDouble() * 20f,
                    Offset = u * 5.2f,
                    Fan = u,
                    Phase = (float)r.NextDouble() * MathF.Tau,
                    WidthMul = 0.9f + (float)r.NextDouble() * 0.2f,
                    Shade = 9 + r.Next(12),
                };
            }
        }
        MaxStrandLength = Strands.Max(s => s.BaseLength);
        SetScale(1f);
    }

    public void SetScale(float s)
    {
        Scale = s;
        foreach (var st in Strands) st.Seg = st.BaseLength * s / (Points - 1);
    }

    /// <summary>Places the whip hanging at rest from <paramref name="butt"/>.</summary>
    public void Reset(Vector2 butt)
    {
        Butt = butt;
        HandleTip = handlePrev = butt + RestDir * HandleLength;
        var perp = new Vector2(-RestDir.Y, RestDir.X);
        foreach (var st in Strands)
        {
            var root = butt + RestDir * (HandleLength - 2f * Scale) + perp * (st.Offset * Scale);
            var p = root;
            for (int j = 0; j < Points; j++)
            {
                if (j > 0)
                {
                    var dir = Vector2.Normalize(Vector2.Lerp(RestDir, Vector2.UnitY, Math.Min(1f, j / 4f)) + perp * (st.Fan * 0.12f));
                    p += dir * st.Seg;
                }
                st.P[j] = st.Prev[j] = p;
            }
        }
        accumulator = 0f;
    }

    /// <summary>Advances the simulation by <paramref name="dt"/> while the cursor moved from → to.</summary>
    /// <remarks>
    /// Fixed 1/240 s substeps with a time accumulator: the result does not depend on frame-timing
    /// jitter, so the whip settles to an exactly still pose (which lets the app go idle).
    /// </remarks>
    public void Step(Vector2 from, Vector2 to, float dt)
    {
        const float h = 1f / SubstepRate;
        accumulator += Math.Clamp(dt, 0f, 0.1f);
        int n = (int)(accumulator / h);
        if (n < 1) n = 1;                 // always advance at least once per rendered frame
        if (n > 16) { n = 16; accumulator = 0f; }
        accumulator = Math.Clamp(accumulator - n * h, -h, h);
        const float ratio = 1f;
        float slowSpeed = SlowSpeed * Scale, quad = QuadDrag * dragMul / Scale;
        float handleRet = MathF.Exp(-HandleDamping * h);
        float gStep = Gravity * Scale * h * h;
        float invH = 1f / h;

        CrackMetric = float.MinValue;
        Motion = 0f;

        for (int k = 0; k < n; k++)
        {
            var butt = Vector2.Lerp(from, to, (k + 1f) / n);
            Butt = butt;

            // --- handle (spring-damped pendulum around the hotspot) ---
            var target = butt + RestDir * HandleLength;
            var hv = (HandleTip - handlePrev) * (ratio * handleRet);
            handlePrev = HandleTip;
            HandleTip += hv + (target - HandleTip) * (HandleStiffness * h * h);
            var d = HandleTip - butt;
            float len = d.Length();
            var dir = len > 1e-4f ? d / len : RestDir;
            HandleTip = butt + dir * HandleLength;
            var perp = new Vector2(-dir.Y, dir.X);
            var rootBase = butt + dir * (HandleLength - 2f * Scale);

            // --- strands ---
            bool last = k == n - 1;
            foreach (var st in Strands)
            {
                var P = st.P; var Prev = st.Prev;
                var root = rootBase + perp * (st.Offset * Scale);
                var rootVel = (root - P[0]) * invH;
                Prev[0] = P[0];
                P[0] = root;

                for (int j = 1; j < Points; j++)
                {
                    var v = (P[j] - Prev[j]) * ratio;
                    float speed = v.Length() * invH;
                    float drag = BaseDrag + SlowDrag * MathF.Max(0f, 1f - speed / slowSpeed) + quad * speed;
                    v *= MathF.Exp(-drag * h);
                    Prev[j] = P[j];
                    P[j] += v;
                    P[j].Y += gStep;
                }

                var guide = Vector2.Normalize(dir + perp * (st.Fan * 0.3f));
                float seg = st.Seg;

                for (int it = 0; it < Iterations; it++)
                {
                    // the first segment leaves the collar along the handle axis
                    P[1] += (root + guide * seg - P[1]) * 0.55f;

                    // leather stiffness: symmetric 3-point bending constraint (momentum-conserving,
                    // so it can't pump energy); stiffer near the handle, softer at the tips
                    for (int j = 1; j < Points - 1; j++)
                    {
                        var C = P[j] - (P[j - 1] + P[j + 1]) * 0.5f;
                        bool prevFree = j > 1;
                        float sum = prevFree ? 1.5f : 1.25f;
                        var corr = C * (MathF.Min(0.6f, BendStiffness * bendMul * BendProfile[j]) / sum);
                        P[j] -= corr;
                        if (prevFree) P[j - 1] += corr * 0.5f;
                        P[j + 1] += corr * 0.5f;
                    }

                    for (int j = 0; j < Points - 1; j++)
                    {
                        var e = P[j + 1] - P[j];
                        float l = e.Length();
                        if (l < 1e-5f) continue;
                        float diff = (l - seg) / l;
                        if (j == 0) P[1] -= e * diff;
                        else
                        {
                            var c = e * (diff * 0.5f);
                            P[j] += c;
                            P[j + 1] -= c;
                        }
                    }

                }

                int tip = Points - 1;
                var tipVel = (P[tip] - Prev[tip]) * invH;
                float metric = tipVel.Length() - rootVel.Length();
                if (metric > CrackMetric)
                {
                    CrackMetric = metric;
                    CrackPos = P[tip];
                    CrackVel = tipVel;
                }

                if (last)
                {
                    for (int j = 1; j < Points; j++)
                    {
                        float m = (P[j] - Prev[j]).LengthSquared();
                        if (m > Motion) Motion = m;
                    }
                }
            }
        }
        Motion = MathF.Sqrt(Motion);
    }
}

/// <summary>Turns the physics crack metric into discrete "crack" events (threshold + hysteresis + cooldown).</summary>
internal sealed class CrackDetector
{
    bool armed = true;
    double lastCrack = -10, lastFastHand = -10;

    /// <summary>Tip-overtakes-hand speed (px/s) needed for a crack. Higher sensitivity = lower threshold.</summary>
    public static float Threshold(int sensitivity, float scale) =>
        (5600f + (1300f - 5600f) * Math.Clamp(sensitivity, 0, 100) / 100f) * scale;

    /// <param name="handSpeed">Cursor speed this frame (px/s). A crack needs an actual striking
    /// motion of the hand shortly before it, so strands rebounding on their own stay silent.</param>
    /// <returns>Crack power 0.7..1, or 0 when there is no crack.</returns>
    public float Update(float metric, float threshold, double now, float handSpeed)
    {
        if (handSpeed > threshold * 0.5f) lastFastHand = now;
        if (armed && metric > threshold && now - lastCrack > 0.25 && now - lastFastHand < 0.18)
        {
            armed = false;
            lastCrack = now;
            return Math.Clamp(0.7f + (metric / threshold - 1f) * 0.6f, 0.7f, 1f);
        }
        if (metric < threshold * 0.45f) armed = true;
        return 0f;
    }
}
