namespace SMSM.Dalamud;

public readonly record struct WorldRoofDecision(
    bool Ready,
    bool Clear,
    bool Recentered,
    float OriginX,
    float OriginZ,
    uint Frame);

/// <summary>
/// Pure-logic state for the r18.5 self-built world-anchored top-down occlusion map.
/// The 2048x2048 grid (0.05 m per cell, 102.4 m window) follows the camera by recentering
/// when the camera drifts more than <see cref="RecenterDistance"/> from the window center;
/// any recenter, camera cut or zone change clears the grid so stale heights never leak.
/// </summary>
public sealed class WorldRoofTracker
{
    public const int GridSize = 2048;
    public const float CellSize = 0.05f;
    public const float HalfExtent = GridSize * CellSize * 0.5f; // 51.2 m
    public const float RecenterDistance = 16f;
    public const uint MaxAgeFrames = 300;
    public const float HeightBias = 8192f;
    public const float MaxDist = 90f;

    private bool _hasOrigin;
    private bool _pendingClear = true;
    private float _originX;
    private float _originZ;
    private uint _frame;
    private long _recenters;
    private long _clears;

    public bool HasOrigin => _hasOrigin;
    public float OriginX => _originX;
    public float OriginZ => _originZ;
    public long RecenterCount => Volatile.Read(ref _recenters);
    public long ClearCount => Volatile.Read(ref _clears);

    public void Invalidate()
    {
        _hasOrigin = false;
        _pendingClear = true;
    }

    public void NotifyCameraCut()
    {
        _hasOrigin = false;
        _pendingClear = true;
    }

    public WorldRoofDecision BeginFrame(float camX, float camZ)
    {
        _frame = unchecked(_frame + 1u);
        if (_frame == 0u) _frame = 1u;

        var recentered = false;
        var clear = false;
        if (!_hasOrigin)
        {
            _originX = camX - HalfExtent;
            _originZ = camZ - HalfExtent;
            _hasOrigin = true;
            recentered = true;
        }
        else
        {
            var cx = _originX + HalfExtent;
            var cz = _originZ + HalfExtent;
            if (MathF.Abs(camX - cx) > RecenterDistance || MathF.Abs(camZ - cz) > RecenterDistance)
            {
                _originX = camX - HalfExtent;
                _originZ = camZ - HalfExtent;
                recentered = true;
            }
        }

        if (recentered || _pendingClear)
        {
            clear = true;
            _pendingClear = false;
            Interlocked.Increment(ref _clears);
        }
        if (recentered)
            Interlocked.Increment(ref _recenters);

        return new WorldRoofDecision(true, clear, recentered, _originX, _originZ, _frame);
    }

    public string FormatDiagSummary() =>
        _hasOrigin
            ? $"原点 ({_originX:F1}, {_originZ:F1}) 帧 {_frame} 清空 {ClearCount} 重定心 {RecenterCount}"
            : "尚未运行";
}
