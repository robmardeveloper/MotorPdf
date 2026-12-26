namespace MotorPdf.Graphics.Raster;

/// <summary>
/// Cuts polylines into dashes. Lengths are in the same space as the points (user space), as the PDF dash array is.
/// Each subpath starts the pattern again from the phase. A zero-length dash is kept: with round or square caps it
/// paints a dot, which is how dotted lines are made.
/// </summary>
internal static class Dasher
{
    /// <summary>More dashes than this on one path would only paint a solid-looking line very slowly, so the line is drawn solid.</summary>
    public const int MaxDashes = 1_000_000;

    public static List<Polyline> Apply(List<Polyline> input, IReadOnlyList<double> array, double phase)
    {
        if (!IsUsable(array)) return input;

        double sum = 0;
        foreach (var d in array) sum += d;
        double total = 0;
        foreach (var p in input) total += Length(p);
        if (total / sum > MaxDashes) return input;

        // With an odd count the pattern only repeats after going through the array twice (on and off swap).
        double cycle = array.Count % 2 == 0 ? sum : 2 * sum;
        phase = double.IsFinite(phase) ? phase % cycle : 0;
        if (phase < 0) phase += cycle;

        int startIndex = 0;
        bool startOn = true;
        while (phase > 0 && phase >= array[startIndex])
        {
            phase -= array[startIndex];
            startIndex = (startIndex + 1) % array.Count;
            startOn = !startOn;
        }

        double startRemaining = array[startIndex] - phase;

        var output = new List<Polyline>();
        foreach (var line in input)
        {
            if (!DashOne(line, array, startIndex, startOn, startRemaining, output)) return input;
        }

        return output;
    }

    private static bool IsUsable(IReadOnlyList<double> array)
    {
        if (array.Count == 0) return false;
        double sum = 0;
        foreach (var d in array)
        {
            if (!double.IsFinite(d) || d < 0) return false;
            sum += d;
        }

        return sum > 0 && double.IsFinite(sum);
    }

    private static double Length(Polyline p)
    {
        double len = 0;
        var pts = p.Points;
        for (int i = 1; i < pts.Count; i++) len += Distance(pts[i - 1], pts[i]);
        if (p.Closed && pts.Count > 1) len += Distance(pts[^1], pts[0]);
        return len;
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static bool DashOne(Polyline line, IReadOnlyList<double> array, int index, bool on, double remaining,
        List<Polyline> output)
    {
        var pts = line.Points;
        if (Length(line) == 0)
        {
            // A dot (zero-length subpath) is painted if the pattern starts with a dash.
            if (on) output.Add(line);
            return true;
        }

        int segments = line.Closed ? pts.Count : pts.Count - 1;
        Polyline? dash = null;

        if (on)
        {
            dash = new Polyline { Direction = line.Direction };
            dash.Add(pts[0].X, pts[0].Y);
        }

        for (int s = 0; s < segments; s++)
        {
            var a = pts[s];
            var b = pts[(s + 1) % pts.Count];
            double len = Distance(a, b);
            if (len == 0) continue;
            var dir = ((b.X - a.X) / len, (b.Y - a.Y) / len);
            if (dash is not null && dash.Points.Count == 1) dash.Direction = dir;

            double pos = 0;
            while (len - pos >= remaining)
            {
                pos += remaining;
                double x = a.X + (b.X - a.X) * (pos / len), y = a.Y + (b.Y - a.Y) * (pos / len);
                if (on)
                {
                    dash!.Add(x, y);
                    output.Add(dash);
                    if (output.Count > MaxDashes) return false;
                    dash = null;
                }
                else
                {
                    dash = new Polyline { Direction = dir };
                    dash.Add(x, y);
                }

                on = !on;
                index = (index + 1) % array.Count;
                remaining = array[index];
            }

            remaining -= len - pos;
            if (on) dash!.Add(b.X, b.Y);
        }

        if (on && dash is not null && dash.Points.Count > 1) output.Add(dash);
        return true;
    }
}
