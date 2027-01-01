using System.Text;

namespace SMSM.Dalamud;

// Observation only. Never use the raw environment fields as normalized shader inputs.
internal sealed class WeatherProbe
{
    internal readonly record struct Sample(double Seconds, uint Zone, byte Weather, float Rain,
        float ActiveTime, float CurrentTime, float Progress, float Precip, float Wetness, bool SegmentStart);

    public const int Capacity = 2400;
    private readonly Sample[] history = new Sample[Capacity];
    private int next;
    private double elapsed, due;
    public bool Recording { get; private set; }
    public bool Available { get; private set; }
    public int Count { get; private set; }
    public int SegmentCount { get; private set; }
    public float MinRain { get; private set; }
    public float MaxRain { get; private set; }
    public Sample Latest => history[(next + Capacity - 1) % Capacity];

    public void Start()
    {
        next = Count = SegmentCount = 0;
        elapsed = due = 0;
        Available = false;
        Recording = true;
    }

    public void Stop() => Recording = false;

    public void Gap(double dt)
    {
        if (!Recording) return;
        if (double.IsFinite(dt) && dt > 0) elapsed += dt;
        Available = false;
        SegmentCount = 0;
        due = elapsed;
    }

    public void Observe(double dt, uint zone, byte weather, float rain, float activeTime,
        float currentTime, float progress, float precip, float wetness)
    {
        if (!Recording) return;
        if (!double.IsFinite(dt) || dt <= 0 || zone == 0 || !float.IsFinite(rain) ||
            !float.IsFinite(activeTime) || !float.IsFinite(currentTime) || !float.IsFinite(progress))
        {
            Gap(dt);
            return;
        }

        elapsed += dt;
        bool changed = !Available || Latest.Zone != zone || Latest.Weather != weather || dt > 1;
        if (!changed && elapsed < due) return;
        // Never fill dropped frames with synthetic data.
        due = (changed || elapsed - due >= 0.25 ? elapsed : due) + 0.25;
        if (changed)
        {
            SegmentCount = 0;
            MinRain = MaxRain = rain;
        }
        MinRain = Math.Min(MinRain, rain);
        MaxRain = Math.Max(MaxRain, rain);
        SegmentCount++;
        Available = true;
        history[next] = new(elapsed, zone, weather, rain, activeTime, currentTime, progress, precip, wetness, changed);
        next = (next + 1) % Capacity;
        Count = Math.Min(Count + 1, Capacity);
    }

    public string Csv()
    {
        var csv = new StringBuilder("seconds,territory,weather,rainRaw,activeTime,currentTime,progress,smsmPrecip,smsmWetness,segmentStart\n");
        for (int i = 0; i < Count; i++)
        {
            var s = history[(next + Capacity - Count + i) % Capacity];
            csv.AppendLine(FormattableString.Invariant(
                $"{s.Seconds:F4},{s.Zone},{s.Weather},{s.Rain:R},{s.ActiveTime:R},{s.CurrentTime:R},{s.Progress:R},{s.Precip:R},{s.Wetness:R},{(s.SegmentStart ? 1 : 0)}"));
        }
        return csv.ToString();
    }
}
