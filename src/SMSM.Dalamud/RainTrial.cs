using System.Numerics;

namespace SMSM.Dalamud;

internal enum RainTrialMode { Native, Hidden, Custom, Layered, Complete }

// Short-lived diagnostic only. Never persisted in a preset or configuration.
internal sealed class RainTrial(RainTrialMode mode, int weather, long start)
{
    internal const int DurationMs = 15000;
    internal const string PackageSha = "23865C6EB89DD4278EEC63520AC45D613610C6DBD0F8045300AC6BE2D24A18B0";
    internal RainTrialMode Mode => mode;
    internal long Deadline => start + Mode switch
    {
        RainTrialMode.Complete => 45000,
        RainTrialMode.Layered => 30000,
        _ => DurationMs,
    };
    internal bool UsesCustom => Mode is RainTrialMode.Custom or RainTrialMode.Layered or RainTrialMode.Complete;
    private long lastStep;
    private Vector2 displacement;
    private Vector2 previousVelocity;
    internal int Matched = 0, Masked = 0, Rejected = 0;
    internal string Label => Mode switch
    {
        RainTrialMode.Native => "A",
        RainTrialMode.Hidden => "B",
        RainTrialMode.Custom => "C",
        RainTrialMode.Layered => "D",
        _ => "E",
    };
    internal string Counts => $"匹配 {Matched}   屏蔽 {Masked}   不符 {Rejected}";
    private long lastCustom = -1;
    internal bool Valid(long now, int currentWeather) => now >= start && now < Deadline &&
        currentWeather == weather && weather is 7 or 8 or 10;
    internal bool Alive(long now) => Valid(now, weather);
    internal void MarkCustom(long time) => Interlocked.Exchange(ref lastCustom, time);
    internal bool CanHide(long now)
    {
        if (!Alive(now) || Mode == RainTrialMode.Native) return false;
        long last = Interlocked.Read(ref lastCustom);
        return Mode == RainTrialMode.Hidden || (last >= start && now >= last && now - last <= 80);
    }
    internal static bool CountMatches(uint count) => count is >= 1200 and <= 2000 && (count & 1) == 0;
    internal static bool Matches(RainDrawProbe.State s) =>
        s is { Vs: 0, Topology: 2, RtMask: 1, Rt0: 10, Rt1: 0, Dsv: 45, WriteMask: 15,
            Blend: 1, Src: 5, Dst: 6, Independent: 0, DepthWrite: 0, Stencil: 0 } &&
        RoofRedirectPlan.IsAcceptableTrialRoof(s.RoofWidth, s.RoofFormat);
    // PS1 variant active when FF14 native Depth-of-Field is enabled (o0 = HDR color, o1 = DoF CoC, RoofMap at t1).
    internal static bool MatchesDof(RainDrawProbe.State s) =>
        s is { Vs: 0, Topology: 2, RtMask: 3, Rt0: 10, Dsv: 45, WriteMask: 15,
            Blend: 1, Src: 5, Dst: 6, DepthWrite: 0, Stencil: 0 } &&
        s.Rt1 > 0 && RoofRedirectPlan.IsAcceptableTrialRoof(s.RoofWidth, s.RoofFormat);
    internal void Apply(ref StudioAtmoSettings cfg, long now = 0)
    {
        var savedEaveAmt = cfg.EaveDripAmount;
        cfg.RainHaze = cfg.EaveDripAmount = cfg.LensRainAmount = 0;
        cfg.EaveDripDebug = false;
        cfg.RainCurtain = Mode == RainTrialMode.Custom ? 1.0f : 0;
        cfg.LayerTime = 0;
        cfg.LayerOffset = default;
        if (Mode is not (RainTrialMode.Layered or RainTrialMode.Complete) || !Alive(now)) return;

        // Render lock serializes this integration. Keep coordinates continuous when wind changes.
        var t = (now - start) * .001f;
        var pulse = .5f + .5f * MathF.Sin(1.13f * t + .72f * MathF.Sin(.67f * t));
        var wind = cfg.EaveWindXZ;
        if (!float.IsFinite(wind.X) || !float.IsFinite(wind.Y)) wind = default;
        var velocity = wind * ((.72f + .68f * pulse) / MathF.Max(1f, wind.Length()));
        var dt = lastStep == 0 ? 0f : Math.Clamp((now - lastStep) * .001f, 0f, .1f);
        displacement += .5f * dt * (previousVelocity + velocity);
        previousVelocity = velocity;
        lastStep = now;
        cfg.LayerTime = t + 1; // zero selects the original shader path
        cfg.LayerOffset = displacement;
        cfg.EaveWindXZ = velocity * .25f;
        var strength = float.IsFinite(cfg.LayerRain) ? Math.Clamp(cfg.LayerRain, 0f, 1f) : 0f;
        var baseDensity = weather switch { 8 => .52f, 10 => .42f, _ => .19f };
        cfg.RainCurtain = Math.Clamp(baseDensity + .46f * strength + .13f * pulse, .15f, 1f);
        if (Mode == RainTrialMode.Complete)
        {
            // E-mode: full porch experience (3D layered rain + outdoor ground splashes + world-locked eave drips + gentle courtyard veil).
            cfg.EaveDripAmount = Math.Clamp(Math.Max(savedEaveAmt, 0.85f * cfg.RainCurtain + 0.15f), 0.25f, 1.15f);
            cfg.RainHaze = 0.26f * cfg.RainCurtain;
        }
    }
}
