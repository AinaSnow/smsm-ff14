namespace SMSM.Dalamud;

/// <summary>
/// Tracks pre-water depth snapshot pairing against G-Buffer capture sequences (F06 / F07 / F09).
/// Guarantees:
/// 1. Zero depth copies occur when no feature/debug mode requires water comparison (F06).
/// 2. A stale pre-water snapshot from a prior priority capture is NEVER paired with a newer
///    auto-captured live depth frame after camera motion (F07).
/// 3. Completely missed capture frames (freshGBuffer=false during the 2-frame general 3D grace window)
///    NEVER pair an older snapshot with live depth that the game may have overwritten in-place (F09).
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
    /// Returns true strictly when a snapshot is requested, this frame has a fresh G-Buffer capture,
    /// 3D capture is active, and the snapshot was taken on the exact same capture sequence.
    /// </summary>
    public bool IsPairedWith(uint currentCaptureSeq, bool freshGBuffer, bool canUse3D, bool needSnapshot) =>
        needSnapshot &&
        freshGBuffer &&
        canUse3D &&
        HasSnapshot &&
        SnapshotCaptureSeq != 0 &&
        currentCaptureSeq != 0 &&
        SnapshotCaptureSeq == currentCaptureSeq;
}

/// <summary>
/// Atomic render-thread snapshot of the exact Snow Mask input flags dispatched to StudioFX (F10).
/// Ensures the diagnostic panel reflects the exact same material, shader-type table, roof map,
/// and water-compare depth validity used by the shader on the latest dispatch.
/// </summary>
public readonly record struct SnowMaskDiagnosticSnapshot(
    bool Requested,
    bool Dispatched,
    bool HasMaterialBuffer,
    bool HasShaderTypeTable,
    bool HasRoofMap,
    bool HasWaterCompareDepth)
{
    public bool HasValidMaterialClassify => HasMaterialBuffer && HasShaderTypeTable;
    public bool IsComplete => Requested && Dispatched && HasValidMaterialClassify && HasRoofMap && HasWaterCompareDepth;

    public int ToBits() =>
        (Requested ? 1 : 0) |
        (Dispatched ? 2 : 0) |
        (HasMaterialBuffer ? 4 : 0) |
        (HasShaderTypeTable ? 8 : 0) |
        (HasRoofMap ? 16 : 0) |
        (HasWaterCompareDepth ? 32 : 0);

    public static SnowMaskDiagnosticSnapshot FromBits(int bits) => new(
        Requested: (bits & 1) != 0,
        Dispatched: (bits & 2) != 0,
        HasMaterialBuffer: (bits & 4) != 0,
        HasShaderTypeTable: (bits & 8) != 0,
        HasRoofMap: (bits & 16) != 0,
        HasWaterCompareDepth: (bits & 32) != 0);

    public string FormatStatusText()
    {
        if (!Requested)
            return "未请求（开启覆雪遮罩或下雪积雪时启用）";
        if (!Dispatched)
            return "等待 3D 渲染帧";

        var missing = new List<string>(3);
        if (!HasMaterialBuffer && !HasShaderTypeTable)
            missing.Add("缺材质与分类表(黄)");
        else if (!HasMaterialBuffer)
            missing.Add("缺材质缓冲(黄)");
        else if (!HasShaderTypeTable)
            missing.Add("缺材质分类表(黄)");

        if (!HasRoofMap)
            missing.Add("缺屋顶图(洋红)");
        if (!HasWaterCompareDepth)
            missing.Add("缺水面快照(青)");

        return missing.Count == 0 ? "四项齐全" : string.Join("、", missing);
    }
}
