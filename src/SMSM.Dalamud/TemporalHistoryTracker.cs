using System.Numerics;

namespace SMSM.Dalamud;

public readonly record struct CameraPoseSample(
    Vector3 Position,
    Vector3 Forward,
    uint TerritoryId,
    bool IsInCutscene);

/// <summary>
/// Tracks strict frame-to-frame continuity for Temporal SSGI history, G-Buffer capture freshness,
/// camera cut detection, constant-buffer write status, and previous-frame camera snapshots (S01).
/// Any skipped pass, stale G-Buffer capture, camera cut/teleport, CB Map failure, perf-guard throttle,
/// bypass, resolution change, or non-consecutive frame immediately invalidates history so the first
/// frame after resuming uses 100% fresh current-frame data without stale-history ghosting.
/// </summary>
public sealed class TemporalHistoryTracker
{
    public const float DefaultMaxPositionJump = 6.0f;
    public const float DefaultMinForwardDot = 0.70710678f; // cos(45 deg)

    private bool _hasLastCameraPose;
    private CameraPoseSample _lastCameraPose;

    public bool HasValidHistory { get; private set; }
    public bool HasValidPrevCamera { get; private set; }
    public uint LastHistoryFrame { get; private set; }
    public uint LastPrevCameraFrame { get; private set; }
    public uint LastHistoryCaptureSeq { get; private set; }
    public uint LastPrevCameraCaptureSeq { get; private set; }
    public uint HistoryWidth { get; private set; }
    public uint HistoryHeight { get; private set; }
    public long ResetCount { get; private set; }
    public long CameraCutCount { get; private set; }
    public long StaleCaptureRejectCount { get; private set; }
    public long CbWriteFailureCount { get; private set; }

    public bool CanUseHistory(uint currentFrame, uint width, uint height)
    {
        if (!HasValidHistory || !HasValidPrevCamera)
            return false;
        if (width == 0 || height == 0 || HistoryWidth != width || HistoryHeight != height)
            return false;
        if (currentFrame == 0)
            return false;
        return currentFrame == unchecked(LastHistoryFrame + 1u) &&
               currentFrame == unchecked(LastPrevCameraFrame + 1u);
    }

    public bool CanUseHistory(
        uint currentFrame,
        uint captureSeq,
        uint width,
        uint height,
        bool freshCapture,
        bool cameraCutDetected = false)
    {
        if (!freshCapture || cameraCutDetected || captureSeq == 0)
            return false;
        if (!CanUseHistory(currentFrame, width, height))
            return false;
        return captureSeq == unchecked(LastHistoryCaptureSeq + 1u) &&
               captureSeq == unchecked(LastPrevCameraCaptureSeq + 1u);
    }

    public void RecordHistoryWritten(uint frame, uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            InvalidateHistory();
            return;
        }
        HistoryWidth = width;
        HistoryHeight = height;
        LastHistoryFrame = frame;
        HasValidHistory = true;
    }

    public void RecordHistoryWritten(uint frame, uint captureSeq, uint width, uint height)
    {
        if (captureSeq == 0 || width == 0 || height == 0)
        {
            InvalidateHistory();
            return;
        }
        HistoryWidth = width;
        HistoryHeight = height;
        LastHistoryFrame = frame;
        LastHistoryCaptureSeq = captureSeq;
        HasValidHistory = true;
    }

    public void RecordPrevCameraWritten(uint frame)
    {
        LastPrevCameraFrame = frame;
        HasValidPrevCamera = true;
    }

    public void RecordPrevCameraWritten(uint frame, uint captureSeq)
    {
        if (captureSeq == 0)
        {
            InvalidateAll();
            return;
        }
        LastPrevCameraFrame = frame;
        LastPrevCameraCaptureSeq = captureSeq;
        HasValidPrevCamera = true;
    }

    public static bool IsCameraCut(
        in CameraPoseSample previous,
        in CameraPoseSample current,
        float maxPositionJump = DefaultMaxPositionJump,
        float minForwardDot = DefaultMinForwardDot)
    {
        if (current.TerritoryId != previous.TerritoryId ||
            current.IsInCutscene != previous.IsInCutscene)
        {
            return true;
        }

        if (!IsFinite(previous.Position) || !IsFinite(current.Position) ||
            !IsFinite(previous.Forward) || !IsFinite(current.Forward))
        {
            return true;
        }

        var jumpLimit = MathF.Max(maxPositionJump, 0f);
        if (Vector3.DistanceSquared(previous.Position, current.Position) > jumpLimit * jumpLimit)
            return true;

        var prevLenSq = previous.Forward.LengthSquared();
        var curLenSq = current.Forward.LengthSquared();
        if (prevLenSq < 1e-8f || curLenSq < 1e-8f)
            return true;

        var dot = Vector3.Dot(previous.Forward, current.Forward) / MathF.Sqrt(prevLenSq * curLenSq);
        return dot < minForwardDot;
    }

    public bool EvaluateCameraPose(
        in CameraPoseSample sample,
        float maxPositionJump = DefaultMaxPositionJump,
        float minForwardDot = DefaultMinForwardDot)
    {
        if (!_hasLastCameraPose)
        {
            _lastCameraPose = sample;
            _hasLastCameraPose = true;
            return false;
        }

        var isCut = IsCameraCut(in _lastCameraPose, in sample, maxPositionJump, minForwardDot);
        _lastCameraPose = sample;
        if (isCut)
            NotifyCameraCut();
        return isCut;
    }

    public void ResetCameraPose()
    {
        _hasLastCameraPose = false;
        _lastCameraPose = default;
        InvalidateAll();
    }

    public void NotifyCameraCut()
    {
        CameraCutCount++;
        InvalidateAll();
    }

    public void RecordStaleCapture()
    {
        StaleCaptureRejectCount++;
        InvalidateAll();
    }

    public void RecordCbWriteFailure()
    {
        CbWriteFailureCount++;
        InvalidateHistory();
    }

    public void InvalidateHistory()
    {
        if (HasValidHistory)
            ResetCount++;
        HasValidHistory = false;
        LastHistoryCaptureSeq = 0;
        HistoryWidth = 0;
        HistoryHeight = 0;
    }

    public void InvalidateAll()
    {
        if (HasValidHistory || HasValidPrevCamera)
            ResetCount++;
        HasValidHistory = false;
        HasValidPrevCamera = false;
        LastHistoryCaptureSeq = 0;
        LastPrevCameraCaptureSeq = 0;
        HistoryWidth = 0;
        HistoryHeight = 0;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
