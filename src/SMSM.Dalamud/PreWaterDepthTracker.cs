namespace SMSM.Dalamud;

/// <summary>
/// Tracks pre-water depth snapshot pairing against G-Buffer capture sequences (F06 / F07).
/// Guarantees:
/// 1. Zero depth copies occur when no feature/debug mode requires water comparison (F06).
/// 2. A stale pre-water snapshot from a prior priority capture is NEVER paired with a newer
///    auto-captured live depth frame after camera motion (F07).
/// </summary>
public sealed class PreWaterDepthTracker
{
    public ulong CopyCount { get; private set; }
    public uint SnapshotCaptureSeq { get; private set; }
    public bool HasSnapshot { get; private set; }

    public bool ShouldCopy(bool needSnapshot, bool isPriorityLighting) =>
        needSnapshot && isPriorityLighting;

    public void RecordCopySuccess(uint captureSeq)
    {
        if (captureSeq == 0)
        {
            Invalidate();
            return;
        }
        SnapshotCaptureSeq = captureSeq;
        HasSnapshot = true;
        CopyCount++;
    }

    public void Invalidate()
    {
        SnapshotCaptureSeq = 0;
        HasSnapshot = false;
    }

    /// <summary>
    /// Returns true strictly when a snapshot is requested, 3D capture is active,
    /// and the snapshot was taken on the exact same G-Buffer capture sequence as the current live depth.
    /// </summary>
    public bool IsPairedWith(uint currentCaptureSeq, bool canUse3D, bool needSnapshot) =>
        needSnapshot &&
        canUse3D &&
        HasSnapshot &&
        SnapshotCaptureSeq != 0 &&
        currentCaptureSeq != 0 &&
        SnapshotCaptureSeq == currentCaptureSeq;
}
