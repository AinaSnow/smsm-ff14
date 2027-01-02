using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace SMSM.Dalamud;

// R0 records observations only. Never store COM objects or serialize native addresses.
internal sealed class RainDrawProbe
{
    internal const int Duration = 300;
    internal const int Limit = 32768;
    internal readonly record struct EnvironmentSample(uint Zone, int Weather, float Rain, float Progress, int RoofAge, bool Bypass, long Tone = 0);
    internal readonly record struct Binding(int Context, int Serial, int Ps, int Coverage);
    internal readonly record struct State(int Vs, int Topology, int RtMask, int Rt0, int Rt1, int Dsv,
        int WriteMask, int Blend, int Src, int Dst, int Independent, int DepthWrite, int Stencil, int RoofWidth, int RoofFormat);
    internal readonly record struct Draw(int Context, bool Immediate, int Ps, int Slot, long Count, long Instances,
        long Offset, int Coverage, State Pipeline, long ToneDelta);
    private readonly record struct Key(int Second, uint Zone, int Weather, bool Bypass, Draw Draw);
    private struct Stats
    {
        public EnvironmentSample Env;
        public int Calls, FirstBind, LastBind, Repeats;
    }

    internal sealed class Session
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<Key, Stats> rows = new();
        private readonly Dictionary<nint, int> contexts = new();
        private readonly ConcurrentDictionary<nint, Binding> bindings = new();
        private readonly HashSet<int> seen = new();
        private EnvironmentSample env = new(0, -1, float.NaN, float.NaN, -1, false);
        private int serial;
        private bool closed;
        internal int Calls, Candidates, Dropped, Errors = 0, Mismatches = 0;
        internal int Second => (int)clock.Elapsed.TotalSeconds;
        internal bool Full => Volatile.Read(ref Dropped) > 0;
        internal void Bind(nint context, int ps, int coverage)
        {
            if (ps < 0) { bindings.TryRemove(context, out _); return; }
            lock (rows)
            {
                if (closed || Full) return;
                if (serial >= 250000 || contexts.Count >= 1024) { Dropped++; return; }
                if (!contexts.TryGetValue(context, out int id)) contexts.Add(context, id = contexts.Count + 1);
                bindings[context] = new(id, ++serial, ps, coverage);
            }
        }
        internal bool Bound(nint context, out Binding binding) => bindings.TryGetValue(context, out binding);

        internal void Tick(EnvironmentSample sample)
        {
            lock (rows)
            {
                env = sample;
                if (!closed && !Full) Add(default, 0);
            }
        }
        internal void Record(Binding binding, bool immediate, int slot, long count, long instances, long offset, State state, long tone = 0)
        {
            lock (rows)
            {
                if (!closed && !Full)
                    Add(new(binding.Context, immediate, binding.Ps, slot, count, instances, offset, binding.Coverage, state, immediate ? tone - env.Tone : -1), binding.Serial);
            }
        }
        private void Add(Draw draw, int bind)
        {
            var key = new Key(Second, env.Zone, env.Weather, env.Bypass, draw);
            if (!rows.TryGetValue(key, out var value))
            {
                if (rows.Count >= Limit) { Dropped++; return; }
                value.FirstBind = bind;
                value.Env = env;
            }
            if (bind != 0)
            {
                value.LastBind = bind;
                value.Calls++;
                if (!seen.Add(bind)) value.Repeats++;
                Calls++;
                if (draw.Immediate && draw.Ps is 0 or 1 && draw.Pipeline.Vs == 0) Candidates++;
            }
            rows[key] = value;
        }
        internal void Close() { lock (rows) closed = true; }
        internal string Save(string directory)
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"rain-r0-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(file, new UTF8Encoding(false));
            WriteCsv(writer);
            return path;
        }
        internal void WriteCsv(TextWriter writer)
        {
            writer.WriteLine("second,zone,weather,rain,progress,roof_age,bypass,mode,context,ps,vs,draw_slot,count,instances,args_offset,coverage,topology,rt_mask,rt0,rt1,dsv,write_mask,blend,src,dst,independent,depth_write,stencil,roof_width,roof_format,calls,repeat_draws,first_bind,last_bind,errors,mismatches,truncated,tone_delta,weather_binds");
            foreach (var (k, v) in rows)
            {
                var d = k.Draw;
                var s = d.Pipeline;
                var mode = d.Context == 0 ? "sample" : d.Immediate ? "immediate" : "record_hint";
                writer.WriteLine(FormattableString.Invariant($"{k.Second},{k.Zone},{k.Weather},{v.Env.Rain:G9},{v.Env.Progress:G9},{v.Env.RoofAge},{k.Bypass},{mode},{d.Context},{(d.Context == 0 ? -1 : d.Ps)},{(d.Immediate ? s.Vs : -1)},{d.Slot},{d.Count},{d.Instances},{d.Offset},{d.Coverage},{s.Topology},{s.RtMask},{s.Rt0},{s.Rt1},{s.Dsv},{s.WriteMask},{s.Blend},{s.Src},{s.Dst},{s.Independent},{s.DepthWrite},{s.Stencil},{s.RoofWidth},{s.RoofFormat},{v.Calls},{v.Repeats},{v.FirstBind},{v.LastBind},{Errors},{Mismatches},{Dropped},{d.ToneDelta},{serial}"));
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
