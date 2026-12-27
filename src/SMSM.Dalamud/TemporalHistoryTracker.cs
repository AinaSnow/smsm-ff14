namespace SMSM.Dalamud;

/// <summary>
/// Tracks strict frame-to-frame continuity for Temporal SSGI history and previous-frame camera snapshots (S01).
/// Any skipped pass, perf-guard throttle, bypass, resolution change, or non-consecutive frame immediately invalidates
/// history so the first frame after resuming uses 100% fresh current-frame data without stale-history ghosting.
/// </summary>
public sealed class TemporalHistoryTracker
{
    public bool HasValidHistory { get; private set; }
    public bool HasValidPrevCamera { get; private set; }
    public uint LastHistoryFrame { get; private set; }
    public uint LastPrevCameraFrame { get; private set; }
    public uint HistoryWidth { get; private set; }
    public uint HistoryHeight { get; private set; }
    public long ResetCount { get; private set; }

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

    public void RecordPrevCameraWritten(uint frame)
    {
        LastPrevCameraFrame = frame;
        HasValidPrevCamera = true;
    }

    public void InvalidateHistory()
    {
        if (HasValidHistory)
            ResetCount++;
        HasValidHistory = false;
        HistoryWidth = 0;
        HistoryHeight = 0;
    }

    public void InvalidateAll()
    {
        if (HasValidHistory || HasValidPrevCamera)
            ResetCount++;
        HasValidHistory = false;
        HasValidPrevCamera = false;
        HistoryWidth = 0;
        HistoryHeight = 0;
    }
}
