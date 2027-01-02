using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SMSM.Dalamud;

// Read-only sampling of FF14 shader constant buffers (weather.shpk VS b0..b5 / PS b0..b2).
// Pure managed state: the native CopySubresourceRegion/Map happens in Dx11ShaderHook.Engine.cs.
internal sealed class EngineDataProbe
{
    internal const int Duration = 120;
    internal const int Limit = 16384;
    internal const int ThrottleMs = 250;
    internal const int MaxBytes = 64;
    internal const int FloatCount = MaxBytes / 4;
    internal const int VsSlotCount = 6;
    internal const int PsSlotCount = 3;

    internal readonly record struct EnvironmentSample(uint Zone, int Weather, float Rain, float Progress);
    private readonly record struct Key(int Second, uint Zone, int Weather, int Stage, int Slot, int ByteWidth, ulong Hash);

    private sealed class Row
    {
        public EnvironmentSample Env;
        public readonly float[] Values = new float[FloatCount];
        public int Count;
    }

    internal sealed class Session
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<int, long> lastSample = new();
        private readonly Dictionary<Key, Row> rows = new();
        private EnvironmentSample env = new(0, -1, float.NaN, float.NaN);
        private bool closed;
        internal int Samples, Errors, Dropped;
        internal int Second => (int)clock.Elapsed.TotalSeconds;
        internal long NowMs => (long)clock.Elapsed.TotalMilliseconds;
        internal int RowCount { get { lock (rows) return rows.Count; } }
        internal bool Full => Volatile.Read(ref Dropped) > 0;

        internal static int SlotLimit(int stage) => stage == 1 ? PsSlotCount : stage == 0 ? VsSlotCount : 0;

        internal bool Due(int stage, int slot, long nowMs)
        {
            if (closed || Full || slot < 0 || slot >= SlotLimit(stage)) return false;
            lock (rows)
                return !lastSample.TryGetValue(stage * 8 + slot, out long last) || nowMs - last >= ThrottleMs;
        }

        internal bool AnyDue(long nowMs)
        {
            for (int stage = 0; stage < 2; stage++)
                for (int slot = 0; slot < SlotLimit(stage); slot++)
                    if (Due(stage, slot, nowMs)) return true;
            return false;
        }

        internal void Tick(EnvironmentSample sample)
        {
            lock (rows)
            {
                env = sample;
                if (!closed && !Full) AddEnvironment();
            }
        }

        internal bool Record(int stage, int slot, int byteWidth, ReadOnlySpan<byte> data, long nowMs)
        {
            if (stage is < 0 or > 1 || slot < 0 || slot >= SlotLimit(stage) || byteWidth <= 0 || data.Length == 0)
                return false;
            int length = Math.Min(Math.Min(data.Length, MaxBytes), byteWidth);
            if (length <= 0) return false;
            lock (rows)
            {
                if (!Due(stage, slot, nowMs)) return false;
                lastSample[stage * 8 + slot] = nowMs;
                ulong hash = Fnv1a(data[..length]);
                var key = new Key(Second, env.Zone, env.Weather, stage, slot, byteWidth, hash);
                if (rows.TryGetValue(key, out var row))
                {
                    row.Count++;
                    Samples++;
                    return true;
                }
                if (rows.Count >= Limit) { Dropped++; return false; }
                row = new Row { Env = env, Count = 1 };
                for (int i = 0; i < FloatCount; i++)
                    row.Values[i] = (i + 1) * 4 <= length ? BinaryPrimitives.ReadSingleLittleEndian(data.Slice(i * 4, 4)) : 0f;
                rows.Add(key, row);
                Samples++;
                return true;
            }
        }

        private void AddEnvironment()
        {
            var key = new Key(Second, env.Zone, env.Weather, -1, -1, 0, 0);
            if (rows.TryGetValue(key, out var row)) { row.Count++; return; }
            if (rows.Count >= Limit) { Dropped++; return; }
            rows.Add(key, new Row { Env = env, Count = 1 });
        }

        internal static ulong Fnv1a(ReadOnlySpan<byte> data)
        {
            ulong hash = 14695981039346656037UL;
            foreach (byte b in data)
            {
                hash ^= b;
                hash *= 1099511628211UL;
            }
            return hash;
        }

        internal void Close() { lock (rows) closed = true; }

        internal string Save(string directory)
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"engine-data-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(file, new UTF8Encoding(false));
            WriteCsv(writer);
            return path;
        }

        internal void WriteCsv(TextWriter writer)
        {
            var header = new StringBuilder("second,zone,weather,rain,progress,stage,slot,byte_width,hash,count");
            for (int i = 0; i < FloatCount; i++) header.Append(",v").Append(i);
            writer.WriteLine(header.ToString());
            foreach (var (k, r) in rows)
            {
                var line = new StringBuilder(256);
                line.Append(FormattableString.Invariant(
                    $"{k.Second},{k.Zone},{k.Weather},{r.Env.Rain:G9},{r.Env.Progress:G9},{k.Stage},{k.Slot},{k.ByteWidth},{k.Hash:x16},{r.Count}"));
                for (int i = 0; i < FloatCount; i++)
                    line.Append(',').Append(r.Values[i].ToString("G9", CultureInfo.InvariantCulture));
                writer.WriteLine(line.ToString());
            }
        }
    }

    internal volatile Session? Active;
    private Session? pending;
    private Task<string>? export;
    private string directory = "";
    internal string Status { get; private set; } = "等待采集";
    internal string? LastPath { get; private set; }
    internal bool Saving => export != null;
    internal bool Failed => pending != null && !Saving;

    internal void Start(string folder)
    {
        if (Active != null || pending != null) return;
        directory = folder;
        LastPath = null;
        Status = "采集中";
        Active = new();
    }

    internal void Tick(EnvironmentSample sample)
    {
        if (export is { IsCompleted: true } done)
        {
            export = null;
            try { LastPath = done.GetAwaiter().GetResult(); Status = pending!.Full ? "达到容量，已提前导出" : "已导出"; pending = null; }
            catch (Exception ex) { Status = $"导出失败，数据仍保留 · {ex.Message}"; }
        }
        if (Active is not { } session) return;
        session.Tick(sample);
        if (session.Second >= Duration || session.Full) Stop();
    }

    internal void Stop()
    {
        if (Active is not { } session) return;
        Active = null;
        session.Close();
        pending = session;
        Retry();
    }

    internal void Retry()
    {
        if (pending is not { } session || Saving) return;
        Status = "正在导出…";
        var folder = directory;
        export = Task.Run(() => session.Save(folder));
    }
}
