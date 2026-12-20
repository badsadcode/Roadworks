using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>A stretch of a chain that has one road type.</summary>
internal sealed record Section(Road Road, RoadType Type, bool Reversed, double Start, double End)
{
    public double Length => End - Start;
    public RoadSide Side(bool right) => Type.Side(right != Reversed);
    /// <summary>The divide between directions, metres to the right of the chain's own direction.</summary>
    public double Divide => Reversed ? -Type.Divide : Type.Divide;
}

/// <summary>What lies outside the carriageway's edge at one spot: distances from that edge, 0 where a strip is missing.</summary>
internal readonly record struct Edging(double Shoulder, double Kerb, double Verge, double Pavement, double Height)
{
    public static Edging Of(RoadSide s)
    {
        double k = s.Shoulder + s.Kerb, v = k + s.Verge, p = v + s.Pavement;
        return new(s.Shoulder, s.Kerb > 0 ? k : 0, s.Verge > 0 ? v : 0, s.Pavement > 0 ? p : 0, s.Kerb > 0 ? s.KerbHeight : 0);
    }
    public double Outermost => Math.Max(Math.Max(Shoulder, Kerb), Math.Max(Verge, Pavement));
}

/// <summary>
/// Roads joined end to end through every node where only two meet, as one line with one running distance. Bends,
/// pavements, medians and lane lines then pass such nodes without noticing them (D5).
/// </summary>
internal sealed class Chain
{
    public required int Index { get; init; }
    public required Node From { get; init; }
    public required Node To { get; init; }
    public required List<Section> Sections { get; init; }
    public required List<P2> Points { get; init; }
    public required List<double> At { get; init; }
    public double Length => At[^1];
    /// <summary>Whether the road simply stops at its first or last point.</summary>
    public bool DeadStart { get; init; }
    public bool DeadEnd { get; init; }
    /// <summary>Whether it is cut straight off there, because the map goes on in another piece.</summary>
    public bool CutStart { get; init; }
    public bool CutEnd { get; init; }

    // ---- the line

    private int Segment(double s)
    {
        int i = At.BinarySearch(s);
        if (i < 0) i = ~i - 1;
        return Math.Clamp(i, 0, Points.Count - 2);
    }

    public P2 PointAt(double s)
    {
        int i = Segment(s);
        return P2.Lerp(Points[i], Points[i + 1], (s - At[i]) / (At[i + 1] - At[i]));
    }

    /// <summary>At a cut the sideways direction of the whole road counts, so that both sides of the cut end on the same line.</summary>
    private P2? _acrossStart, _acrossEnd;
    private readonly Dictionary<double, P2> _slanted = [];

    /// <summary>Gives a place where the chain will be cut another sideways direction, so that several chains can be cut along one line.</summary>
    public void Slant(double s, P2 across) => _slanted[s] = across;

    /// <summary>The part between two distances, as a chain of its own that still knows the road it came from.</summary>
    public Chain Slice(int index, double from, double to, Node start, Node end)
    {
        var at = Stations(from, to);
        bool first = from < 1e-6, last = to > Length - 1e-6;
        return new Chain
        {
            Index = index, From = first ? From : start, To = last ? To : end,
            Sections = Sections.Select(s => s with { Start = s.Start - from, End = s.End - from }).ToList(),
            Points = at.Select(PointAt).ToList(), At = at.Select(s => s - from).ToList(),
            DeadStart = first && DeadStart, DeadEnd = last && DeadEnd, CutStart = !first || CutStart, CutEnd = !last || CutEnd,
            _acrossStart = first ? _acrossStart : Across(from), _acrossEnd = last ? _acrossEnd : Across(to),
        };
    }

    private P2 Direction(int i) => (Points[i + 1] - Points[i]).Unit();

    /// <summary>The direction to the right of the line at s, lengthened at a bend so that strips keep their width.</summary>
    public P2 Across(double s)
    {
        if (s <= 1e-6 && _acrossStart is { } a) return a;
        if (s >= Length - 1e-6 && _acrossEnd is { } b) return b;
        if (_slanted.Count > 0 && _slanted.TryGetValue(s, out var slanted)) return slanted;
        int i = Segment(s);
        if (s <= At[i] + 1e-6 && i > 0) return Mitre(Direction(i - 1), Direction(i));
        if (s >= At[i + 1] - 1e-6 && i + 2 < Points.Count) return Mitre(Direction(i), Direction(i + 1));
        return Direction(i).Right;
    }

    internal static P2 Mitre(P2 d1, P2 d2)
    {
        var m = (d1 + d2).Unit();
        if (m == default) return d1.Right;
        return m.Right * Math.Min(2, 1 / Math.Max(0.5, P2.Dot(m, d1)));
    }

    public P2 Beside(double s, double right) => PointAt(s) + Across(s) * right;

    public P2 DirectionAt(double s) => Direction(Segment(s));

    /// <summary>The distances of all line points between two distances, with the two ends.</summary>
    public List<double> Stations(double from, double to)
    {
        var list = new List<double> { from };
        for (int i = Segment(from); i < At.Count && At[i] < to - 1e-6; i++) if (At[i] > from + 1e-6) list.Add(At[i]);
        list.Add(to);
        return list;
    }

    // ---- what is along it

    public Section SectionAt(double s)
    {
        foreach (var q in Sections) if (s < q.End) return q;
        return Sections[^1];
    }

    /// <summary>
    /// A width along the chain: each section's own value, with a ramp where two sections differ. With
    /// <paramref name="mayEnd"/>, a strip that one of the two does not have simply ends instead.
    /// </summary>
    private double Along(double s, Func<Section, double> value, double ramp, bool mayEnd)
    {
        int i = Sections.FindIndex(q => s < q.End);
        if (i < 0) i = Sections.Count - 1;
        double v = value(Sections[i]);
        for (int j = i - 1; j <= i; j++)
        {
            if (j < 0 || j + 1 >= Sections.Count) continue;
            double a = value(Sections[j]), b = value(Sections[j + 1]), w = Ramp(j, a, b, ramp, mayEnd), at = Sections[j].End;
            if (w > 0 && Math.Abs(s - at) < w) return a + (b - a) * (s - at + w) / (2 * w);
        }
        return v;
    }

    private double Ramp(int j, double a, double b, double ramp, bool mayEnd)
    {
        if (a == b || (mayEnd && (a == 0 || b == 0))) return 0;
        return Math.Min(Math.Abs(a - b) * ramp, 0.45 * Math.Min(Sections[j].Length, Sections[j + 1].Length));
    }

    private const double RoadRamp = 5, StripRamp = 3;

    public double Half(double s) => Along(s, q => q.Type.Half, RoadRamp, false);
    public double Bike(double s, bool right) => Along(s, q => q.Side(right).BikeLane, StripRamp, true);
    public double Median(double s) => Along(s, q => q.Type.Median, RoadRamp, true);
    public double Divide(double s) => Along(s, q => q.Divide, RoadRamp, false);

    public Edging Edge(double s, bool right) => new(
        Along(s, q => Edging.Of(q.Side(right)).Shoulder, StripRamp, true),
        Along(s, q => Edging.Of(q.Side(right)).Kerb, StripRamp, true),
        Along(s, q => Edging.Of(q.Side(right)).Verge, StripRamp, true),
        Along(s, q => Edging.Of(q.Side(right)).Pavement, StripRamp, true),
        Along(s, q => Edging.Of(q.Side(right)).Height, 20, true));

    /// <summary>The distances where something begins to change, besides the two ends.</summary>
    public IEnumerable<double> Changes() => AllChanges().Where(s => s > 0 && s < Length);

    private IEnumerable<double> AllChanges()
    {
        for (int j = 0; j + 1 < Sections.Count; j++)
        {
            var a = Sections[j]; var b = Sections[j + 1];
            yield return a.End;
            if (a.Type == b.Type && a.Reversed == b.Reversed) continue;
            var widths = new List<double> { Ramp(j, a.Type.Half, b.Type.Half, RoadRamp, false), Ramp(j, a.Divide, b.Divide, RoadRamp, false), Ramp(j, a.Type.Median, b.Type.Median, RoadRamp, true) };
            foreach (bool right in new[] { false, true })
            {
                var p = Edging.Of(a.Side(right)); var q = Edging.Of(b.Side(right));
                widths.Add(Ramp(j, a.Side(right).BikeLane, b.Side(right).BikeLane, StripRamp, true));
                widths.Add(Ramp(j, p.Shoulder, q.Shoulder, StripRamp, true)); widths.Add(Ramp(j, p.Kerb, q.Kerb, StripRamp, true));
                widths.Add(Ramp(j, p.Verge, q.Verge, StripRamp, true)); widths.Add(Ramp(j, p.Pavement, q.Pavement, StripRamp, true));
                widths.Add(Ramp(j, p.Height, q.Height, 20, true));
            }
            foreach (var w in widths.Where(w => w > 0.05).Distinct()) { yield return a.End - w; yield return a.End + w; }
        }
    }

    // ---- strips of it

    /// <summary>Pieces covering the strip between two offsets (metres to the right) from one distance to another.</summary>
    public void Strip(List<P2[]> to, double from, double until, Func<double, double> left, Func<double, double> right)
    {
        if (until - from < 1e-6) return;
        var st = Stations(from, until);
        P2 a = Beside(st[0], left(st[0])), b = Beside(st[0], right(st[0]));
        var ribbon = new Shapes.Ribbon(to);
        for (int i = 1; i < st.Count; i++)
        {
            P2 c = Beside(st[i], left(st[i])), d = Beside(st[i], right(st[i]));
            ribbon.Add(a, b, c, d);
            a = c; b = d;
        }
        ribbon.Flush();
    }
}
