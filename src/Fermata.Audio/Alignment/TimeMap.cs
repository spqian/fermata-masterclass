namespace Fermata.Audio.Alignment;

internal sealed class TimeMap
{
    internal const double MinSlope = 0.25;
    internal const double MaxSlope = 10.0;
    private readonly Knot[] knots;

    internal readonly record struct Knot(double ScoreTime, double PlayedTime);

    private TimeMap(Knot[] knots, double tempoRatio)
    {
        this.knots = knots;
        TempoRatio = tempoRatio;
    }

    public double TempoRatio { get; }

    public static TimeMap Linear(double ratio, double offset) => new([new(0, offset)], ratio);

    public double At(double scoreTime)
    {
        int segment = Segment(scoreTime, inverse: false);
        var knot = knots[segment];
        return knot.PlayedTime + (scoreTime - knot.ScoreTime) * Slope(segment);
    }

    public double InverseAt(double playedTime)
    {
        int segment = Segment(playedTime, inverse: true);
        var knot = knots[segment];
        return knot.ScoreTime + (playedTime - knot.PlayedTime) / Slope(segment);
    }

    public double SlopeAt(double scoreTime) => Slope(Segment(scoreTime, inverse: false));

    public TimeMap Refit(IReadOnlyList<Knot> anchors)
    {
        if (anchors.Count < 2) return this;

        // Both coordinates are ordered, so the middle anchor(s) give the window medians.
        int windowSize = Math.Min(8, anchors.Count / 2);
        var fitted = new List<Knot>();
        for (int first = 0; first < anchors.Count;)
        {
            int next = first + 1;
            while (next < anchors.Count && next - first < windowSize &&
                   anchors[next].ScoreTime - anchors[first].ScoreTime <= 5) next++;
            var a = anchors[first + (next - first - 1) / 2];
            var b = anchors[first + (next - first) / 2];
            double x = (a.ScoreTime + b.ScoreTime) / 2;
            double y = (a.PlayedTime + b.PlayedTime) / 2;
            if (fitted.Count > 0)
            {
                var previous = fitted[^1];
                double dx = x - previous.ScoreTime;
                y = previous.PlayedTime + Math.Clamp(y - previous.PlayedTime, MinSlope * dx, MaxSlope * dx);
            }
            fitted.Add(new(x, y));
            first = next;
        }
        // Use the fitted span: adjacent DSP attacks and ornaments can disproportionately skew local slopes.
        double ratio = Math.Clamp(SlopeBetween(fitted[0], fitted[^1]), MinSlope, MaxSlope);
        return new(fitted.ToArray(), ratio);
    }

    private int Segment(double time, bool inverse)
    {
        int lo = 0, hi = knots.Length - 1;
        while (hi - lo > 1)
        {
            int mid = lo + (hi - lo) / 2;
            if (time < (inverse ? knots[mid].PlayedTime : knots[mid].ScoreTime)) hi = mid;
            else lo = mid;
        }
        return lo;
    }

    private double Slope(int segment) =>
        knots.Length == 1 ? TempoRatio : SlopeBetween(knots[segment], knots[segment + 1]);

    private static double SlopeBetween(Knot left, Knot right) =>
        (right.PlayedTime - left.PlayedTime) / (right.ScoreTime - left.ScoreTime);
}
