using System.Numerics;

namespace SMSM.Dalamud;

/// <summary>
/// Decoded snapshot of FF14 weather.shpk VS0 b3 (g_GeometryParam, 64 bytes = 16 floats).
/// cb3[0].xyz is the world-space raindrop trajectory direction; cb3[0].w and cb3[3].w carry fall phases;
/// cb3[3].xyz carries near streak scale, far streak scale, and max view distance (~30 m).
/// </summary>
public readonly record struct NativeRainGeometrySample(
    Vector3 TrajectoryDir,
    Vector2 TiltXZ,
    float FastPhase,
    float SlowPhase,
    float NearStreak,
    float FarStreak,
    float MaxDistance,
    bool Valid);

/// <summary>
/// Unified wind-field &amp; dynamic gust integrator combining live FF14 native VS0 b3 rain trajectory data
/// (when available during rainfall) with smooth synthetic weather baselines and multi-band gust turbulence.
/// Pure managed logic so it is covered by offline tests.
/// </summary>
public sealed class WindRainSimulation
{
    public const double NativeFreshTimeoutSeconds = 2.5;

    public Vector2 BaseWindXZ { get; private set; }
    public Vector2 GustWindXZ { get; private set; }
    public Vector2 RainTiltXZ { get; private set; }
    public float GustPulse { get; private set; }
    public float RainClock { get; private set; }
    public Vector2 WindTransportOffsetXZ { get; private set; }
    public bool UsingNativeWind { get; private set; }
    public Vector3 LastNativeTrajectoryDir { get; private set; } = new(0f, -1f, 0f);

    private double _clock;
    private double _nativeFreshRemaining;
    private Vector2 _nativeTiltSmoothed;
    private Vector2 _nativeWindSmoothed;

    /// <summary>
    /// Decodes a 64-byte (16-float) weather.shpk VS0 b3 constant buffer capture.
    /// Rejects non-finite, degenerate, or out-of-range buffers so unrelated shaders never poison the wind field.
    /// </summary>
    public static bool TryDecodeGeometryParam(ReadOnlySpan<float> f16, out NativeRainGeometrySample sample)
    {
        sample = default;
        if (f16.Length < 16)
            return false;

        for (var i = 0; i < 16; i++)
        {
            if (!float.IsFinite(f16[i]))
                return false;
        }

        var rawDir = new Vector3(f16[0], f16[1], f16[2]);
        var lenSq = rawDir.LengthSquared();
        if (lenSq < 0.25f || lenSq > 2.25f)
            return false;

        var nearStreak = f16[12];
        var farStreak = f16[13];
        var maxDist = f16[14];
        if (maxDist < 5f || maxDist > 200f || nearStreak < 0.001f || nearStreak > 2f || farStreak < 0.001f || farStreak > 2f)
            return false;

        var dir = rawDir / MathF.Sqrt(lenSq);
        if (MathF.Abs(dir.Y) < 0.25f)
            return false;

        // Canonical downward fall convention (dir.Y < 0): horizontal drift per vertical meter of fall.
        if (dir.Y > 0f)
            dir = -dir;

        var tiltXZ = new Vector2(dir.X, dir.Z) / MathF.Max(-dir.Y, 0.25f);
        var tiltLen = tiltXZ.Length();
        if (tiltLen > 1.25f)
            tiltXZ *= 1.25f / tiltLen;

        sample = new NativeRainGeometrySample(
            TrajectoryDir: dir,
            TiltXZ: tiltXZ,
            FastPhase: f16[3],
            SlowPhase: f16[15],
            NearStreak: nearStreak,
            FarStreak: farStreak,
            MaxDistance: maxDist,
            Valid: true);
        return true;
    }

    public void Update(byte weatherId, float dt, in NativeRainGeometrySample nativeSample = default, bool nativeFresh = false)
    {
        if (dt <= 0f || !float.IsFinite(dt))
            return;

        var clampedDt = Math.Clamp(dt, 0f, 0.25f);
        _clock += clampedDt;

        var synth = WindRainPreview.At(weatherId, _clock);
        var windAlpha = 1f - MathF.Exp(-clampedDt * 1.4f);

        if (nativeFresh && nativeSample.Valid)
        {
            _nativeFreshRemaining = NativeFreshTimeoutSeconds;
            LastNativeTrajectoryDir = nativeSample.TrajectoryDir;

            var natAlpha = 1f - MathF.Exp(-clampedDt * 3.0f);
            _nativeTiltSmoothed = Vector2.Lerp(_nativeTiltSmoothed, nativeSample.TiltXZ, natAlpha);

            // Convert dimensionless rain tilt (dx/dy, dz/dy) to a normalized [0..1] world wind vector.
            var targetNativeWind = nativeSample.TiltXZ * 2.2f;
            var mag = targetNativeWind.Length();
            if (mag > 1f)
                targetNativeWind /= mag;
            _nativeWindSmoothed = Vector2.Lerp(_nativeWindSmoothed, targetNativeWind, natAlpha);
        }
        else if (_nativeFreshRemaining > 0.0)
        {
            _nativeFreshRemaining = Math.Max(0.0, _nativeFreshRemaining - clampedDt);
        }

        var nativeBlend = Math.Clamp((float)(_nativeFreshRemaining / 0.8), 0f, 1f);
        UsingNativeWind = nativeBlend > 0.05f;

        // Multi-band coherent gust pulse [0..1] shared across rain sheets, eave sway, and surface ripples.
        var gustWave = 0.5f + 0.5f * MathF.Sin((float)(_clock * 0.41) + 0.65f * MathF.Sin((float)(_clock * 0.17)));
        var gustRipple = 0.5f + 0.5f * MathF.Sin((float)(_clock * 1.07 + 1.3));
        GustPulse = Math.Clamp(0.68f * gustWave + 0.32f * gustRipple, 0f, 1f);

        var targetBase = Vector2.Lerp(synth.WindXZ, _nativeWindSmoothed, nativeBlend);
        BaseWindXZ = Vector2.Lerp(BaseWindXZ, targetBase, windAlpha);

        // Coherent directional sway + gust surge on top of BaseWindXZ (bounded to <= 1.0 magnitude).
        var swayAngle = 0.18f * MathF.Sin((float)(_clock * 0.53)) * (0.4f + 0.6f * GustPulse);
        var c = MathF.Cos(swayAngle);
        var s = MathF.Sin(swayAngle);
        var rotated = new Vector2(BaseWindXZ.X * c - BaseWindXZ.Y * s, BaseWindXZ.X * s + BaseWindXZ.Y * c);
        var gustVec = rotated * (0.82f + 0.34f * GustPulse);
        var gustMag = gustVec.Length();
        if (gustMag > 1f)
            gustVec /= gustMag;
        GustWindXZ = gustVec;

        // Unified rain trajectory slope (dx/dy, dz/dy): follows native VS0 b3 when fresh, else synthetic wind.
        var synthTilt = synth.WindXZ * 0.24f;
        var baseTilt = Vector2.Lerp(synthTilt, _nativeTiltSmoothed, nativeBlend);
        RainTiltXZ = baseTilt * (0.88f + 0.26f * GustPulse);

        RainClock = (float)_clock;
        WindTransportOffsetXZ += GustWindXZ * (0.85f + 0.55f * GustPulse) * clampedDt;
    }

    public void Reset()
    {
        _clock = 0;
        _nativeFreshRemaining = 0;
        _nativeTiltSmoothed = Vector2.Zero;
        _nativeWindSmoothed = Vector2.Zero;
        BaseWindXZ = Vector2.Zero;
        GustWindXZ = Vector2.Zero;
        RainTiltXZ = Vector2.Zero;
        GustPulse = 0f;
        RainClock = 0f;
        WindTransportOffsetXZ = Vector2.Zero;
        UsingNativeWind = false;
        LastNativeTrajectoryDir = new(0f, -1f, 0f);
    }
}
