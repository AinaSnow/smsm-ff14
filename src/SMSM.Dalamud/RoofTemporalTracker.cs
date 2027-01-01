namespace SMSM.Dalamud;

public enum RoofCaptureRank : byte
{
    None = 0,
    PreGBuffer = 1,
    AfterAutoGBuffer = 2,
    AfterPriorityDL = 3,
}

public enum RoofCameraPairing : byte
{
    CurrentCamera = 0,
    PrevCamera = 1,
    OutOfRange = 2,
}

public readonly record struct RoofTemporalDecision(
    bool CanDispatch,
    bool UsePrevCameraForRoof,
    bool CanUseHistory,
    bool CanWriteHistory,
    float EffectiveBlend,
    RoofCameraPairing Pairing,
    string Reason);

/// <summary>
/// Pure-logic state machine for r17 RoofMap temporal stabilization (F11 + F13):
/// - F11: Allows multiple G-Buffer captures within one frame (deltaSeq >= 1) while enforcing strict
///   ToneMapping frame continuity, shared previous-frame final captureSeq between RoofHistory and PrevCamera,
///   fresh current-frame G-Buffer capture, and instant invalidation on camera cuts / resolution changes / idle release.
/// - F13: Tracks 3-tier weather.shpk capture rank (PreGBuffer < AfterAutoGBuffer < AfterPriorityDL) and RoofMap age
///   so out-of-range stale RoofMaps (age >= 2 or 2-frame-old PreDL) never pollute temporal history.
/// </summary>
public sealed class RoofTemporalTracker
{
    public const float TargetTimeConstantSeconds = 0.14f;
    public const float MinBlend = 0.75f;
    public const float MaxBlend = 0.975f;

    private bool _hasValidHistory;
    private uint _lastHistoryFrame;
    private uint _lastHistoryCaptureSeq;

    private long _totalDispatches;
    private long _historyHits;
    private uint _lastCaptureSeqDelta;
    private float _lastBlend;
    private int _lastRoofAge;
    private RoofCaptureRank _lastRank;
    private RoofCameraPairing _lastPairing;
    private string _lastReason = "待机";

    public bool HasValidHistory => _hasValidHistory;
    public long TotalDispatches => Volatile.Read(ref _totalDispatches);
    public long HistoryHits => Volatile.Read(ref _historyHits);
    public uint LastCaptureSeqDelta => _lastCaptureSeqDelta;
    public string LastReason => _lastReason;

    // Thin lines cannot tolerate the two-frame grace period used for soft masks.
    // Several GBuffer captures can occur within one tone frame.
    public static bool CanDrawEaves(bool fresh, RoofCameraPairing pairing, uint frame, uint prevFrame) =>
        fresh && (pairing == RoofCameraPairing.CurrentCamera ||
                  (pairing == RoofCameraPairing.PrevCamera && frame == unchecked(prevFrame + 1u)));

    public static RoofCameraPairing ResolveCameraPairing(int roofAgeFrames, RoofCaptureRank rank, bool hasPrevCamera)
    {
        if (rank == RoofCaptureRank.None || roofAgeFrames < 0)
            return RoofCameraPairing.OutOfRange;

        if (roofAgeFrames == 0)
        {
            if (rank == RoofCaptureRank.AfterPriorityDL)
                return RoofCameraPairing.CurrentCamera;
            return hasPrevCamera ? RoofCameraPairing.PrevCamera : RoofCameraPairing.OutOfRange;
        }

        if (roofAgeFrames == 1 && rank == RoofCaptureRank.AfterPriorityDL)
            return hasPrevCamera ? RoofCameraPairing.PrevCamera : RoofCameraPairing.OutOfRange;

        return RoofCameraPairing.OutOfRange;
    }

    public static float ComputeBlend(float dtSeconds)
    {
        var clampedDt = Math.Clamp(dtSeconds, 0.001f, 0.1f);
        return Math.Clamp(MathF.Exp(-clampedDt / TargetTimeConstantSeconds), MinBlend, MaxBlend);
    }

    public RoofTemporalDecision Evaluate(
        uint currentFrame,
        uint currentCaptureSeq,
        bool freshGBuffer,
        bool hasPrevCamera,
        uint lastPrevCameraFrame,
        uint lastPrevCameraCaptureSeq,
        int roofAgeFrames,
        RoofCaptureRank roofRank,
        float dtSeconds,
        bool targetRecreated)
    {
        if (targetRecreated)
            Invalidate();

        var pairing = ResolveCameraPairing(roofAgeFrames, roofRank, hasPrevCamera);
        var blend = ComputeBlend(dtSeconds);
        _lastRoofAge = roofAgeFrames;
        _lastRank = roofRank;
        _lastPairing = pairing;
        _lastBlend = blend;

        if (pairing == RoofCameraPairing.OutOfRange)
        {
            Invalidate();
            _lastCaptureSeqDelta = 0;
            _lastReason = $"屋顶超龄(age={roofAgeFrames},{FormatRank(roofRank)})";
            return new RoofTemporalDecision(
                CanDispatch: false,
                UsePrevCameraForRoof: false,
                CanUseHistory: false,
                CanWriteHistory: false,
                EffectiveBlend: 0f,
                Pairing: pairing,
                Reason: _lastReason);
        }

        var seqDelta = _lastHistoryCaptureSeq != 0 && currentCaptureSeq >= _lastHistoryCaptureSeq
            ? currentCaptureSeq - _lastHistoryCaptureSeq
            : 0u;
        _lastCaptureSeqDelta = seqDelta;

        string reason;
        var canUseHistory = false;
        if (!_hasValidHistory)
        {
            reason = "冷启动";
        }
        else if (!freshGBuffer)
        {
            reason = "G-Buffer漏采";
        }
        else if (!hasPrevCamera)
        {
            reason = "切镜/无前帧相机";
        }
        else if (currentFrame != unchecked(_lastHistoryFrame + 1u) ||
                 currentFrame != unchecked(lastPrevCameraFrame + 1u))
        {
            reason = "主帧不连续";
        }
        else if (_lastHistoryCaptureSeq == 0 ||
                 _lastHistoryCaptureSeq != lastPrevCameraCaptureSeq)
        {
            reason = "前帧序号未对齐";
        }
        else if (currentCaptureSeq == 0 || currentCaptureSeq == _lastHistoryCaptureSeq)
        {
            reason = "捕获未推进(Δseq=0)";
        }
        else
        {
            canUseHistory = true;
            reason = "命中";
        }

        _lastReason = reason;
        var canWriteHistory = freshGBuffer && currentCaptureSeq != 0;
        return new RoofTemporalDecision(
            CanDispatch: true,
            UsePrevCameraForRoof: pairing == RoofCameraPairing.PrevCamera,
            CanUseHistory: canUseHistory,
            CanWriteHistory: canWriteHistory,
            EffectiveBlend: canUseHistory ? blend : 0f,
            Pairing: pairing,
            Reason: reason);
    }

    public void RecordDispatch(uint currentFrame, uint currentCaptureSeq, in RoofTemporalDecision decision, bool historyCopied)
    {
        Interlocked.Increment(ref _totalDispatches);
        if (decision.CanUseHistory)
            Interlocked.Increment(ref _historyHits);

        if (decision.CanWriteHistory && historyCopied && currentCaptureSeq != 0)
        {
            _hasValidHistory = true;
            _lastHistoryFrame = currentFrame;
            _lastHistoryCaptureSeq = currentCaptureSeq;
        }
        else
        {
            Invalidate();
        }
    }

    public void Invalidate()
    {
        _hasValidHistory = false;
        _lastHistoryFrame = 0;
        _lastHistoryCaptureSeq = 0;
    }

    public string FormatDiagSummary()
    {
        var total = TotalDispatches;
        var hits = HistoryHits;
        if (total == 0)
            return $"时域稳像：待机（{_lastReason}）";

        var pct = hits * 100.0 / total;
        var pairStr = _lastPairing switch
        {
            RoofCameraPairing.CurrentCamera => "CurCam",
            RoofCameraPairing.PrevCamera => "PrevCam",
            _ => "OutOfRange",
        };
        return $"时域稳像：命中 {hits}/{total} ({pct:F0}%) | Δseq=+{_lastCaptureSeqDelta} | {FormatRank(_lastRank)} age={_lastRoofAge} ({pairStr}) | α={_lastBlend:F2} | {_lastReason}";
    }

    public static string FormatRank(RoofCaptureRank rank) => rank switch
    {
        RoofCaptureRank.AfterPriorityDL => "PostDL",
        RoofCaptureRank.AfterAutoGBuffer => "PostAuto",
        RoofCaptureRank.PreGBuffer => "PreDL",
        _ => "None",
    };
}
