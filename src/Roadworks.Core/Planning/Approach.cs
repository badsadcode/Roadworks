using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>
/// The ground's height for roads that lead onto a bridge whose deck height is known (D22). A game's ground often drops
/// away just where the bridge begins, to the road below. There the deck decides: the road on the ground comes to the deck's
/// height at the seam, follows the known deck across holes in the ground, and then fades back to the ground along its own
/// line. Only roads and tracks that go onto the bridge do so; everything else stays on the ground.
/// </summary>
internal sealed class Approach
{
    /// <summary>A place where a road on the ground goes onto a bridge.</summary>
    /// <param name="Chain">The road on the ground side.</param>
    /// <param name="AtStart">Whether the seam is at its first point.</param>
    /// <param name="Deck">Height of the bridge's surface.</param>
    public sealed record Seam(Chain Chain, bool AtStart, Func<double, double, double> Deck);

    /// <summary>The road's line for one seam on one chain, once a metre: its height, and how far past the last hole it is.</summary>
    private sealed class Stretch
    {
        public required Chain Chain;
        public required double[] Line, Off, Past;
        /// <summary>The seam itself is on this chain.</summary>
        public bool First, Reversed;

        private double Read(double[] v, double s)
        {
            double at = Math.Clamp(s / Chain.Length, 0, 1) * (v.Length - 1);
            int i = Math.Min((int)at, v.Length - 2);
            // outside the stretch there is nothing to read
            return double.IsInfinity(v[i]) || double.IsInfinity(v[i + 1]) ? double.PositiveInfinity : v[i] + (v[i + 1] - v[i]) * (at - i);
        }
        public (double Line, double Off, double Past) At(double s) => (Read(Line, s), Read(Off, s), Read(Past, s));
    }

    private sealed record Zone(Seam Seam, double Over, P2 Place, P2 Into, double Slant, double Height, Dictionary<Chain, Stretch> Stretches);

    /// <summary>At least this far past the last hole the road is back on the ground; farther when it has more to make up, at 4 cm a metre.</summary>
    private const double Fade = 12;
    /// <summary>
    /// But never farther than this, however steep that gets: a game builds in pieces that know 60 m around them, and a ramp
    /// that reaches out of one piece into the next would end there in a step (D24). Holds for the deck's side too.
    /// </summary>
    public const double LongestRamp = 40;
    /// <summary>A ramp behind a hole is shorter, so that both together stay within this, if <see cref="Fade"/> allows.</summary>
    private const double HoleAndRamp = 55;
    /// <summary>Beside the road's own strip the change fades over this distance.</summary>
    private const double Edge = 3;
    /// <summary>No road follows a known deck farther than this over ground that is not there.</summary>
    private const double Farthest = 200;

    private readonly Func<double, double, double> _ground;
    private readonly Func<double, double, double?> _deck;
    private readonly List<Zone> _zones = [];
    private readonly Grid<(Chain Chain, int Segment)> _near = new(16);

    public Approach(List<Seam> seams, List<Chain> all, Func<double, double, double> ground, Func<double, double, double?> deck)
    {
        (_ground, _deck) = (ground, deck);
        var ends = new Dictionary<Recipes.Node, List<(Chain, bool)>>();
        foreach (var c in all)
            foreach (var (n, start) in new[] { (c.From, true), (c.To, false) })
                if (ends.TryGetValue(n, out var l)) l.Add((c, start)); else ends[n] = [(c, start)];
        foreach (var s in seams) _zones.Add(Walk(s, ends));
        foreach (var c in all)
            for (int i = 0; i + 1 < c.Points.Count; i++)
            {
                double room = Math.Max(Reach(c, c.At[i], false), Reach(c, c.At[i], true)) + Edge + 3;
                P2 a = c.Points[i], b = c.Points[i + 1], m = new(room, room);
                _near.Add(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)) - m, new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)) + m, (c, i));
            }
    }

    /// <summary>From the road's middle to the outer edge of what lies beside it.</summary>
    private static double Reach(Chain c, double s, bool right) => c.Half(s) + c.Edge(s, right).Outermost;

    private static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    // ---- along the roads

    private double Ground(P2 p) => _ground(p.X, p.Z);
    private double? Deck(P2 p) => _deck(p.X, p.Z) is { } h && double.IsFinite(h) ? h : null;

    /// <summary>Follows the roads away from a seam, through junctions, until they are back on the ground.</summary>
    private Zone Walk(Seam seam, Dictionary<Recipes.Node, List<(Chain, bool)>> ends)
    {
        var c = seam.Chain;
        P2 place = c.PointAt(seam.AtStart ? 0 : c.Length), into = seam.AtStart ? c.DirectionAt(0) : -c.DirectionAt(c.Length);
        // how far along the road the seam's line moves for every metre to the right
        P2 across = c.Across(seam.AtStart ? 0 : c.Length);
        double side = P2.Dot(across, into.Right), slant = Math.Abs(side) < 0.1 ? 0 : P2.Dot(across, into) / side;
        double height = seam.Deck(place.X, place.Z), over = Fade;
        var stretches = new Dictionary<Chain, Stretch>();
        // Past: below 0 while the known deck is still followed
        var todo = new Queue<(Chain Chain, bool AtStart, bool Follow, double Off, double Past, double Far)>();
        todo.Enqueue((c, seam.AtStart, true, height - Ground(place), 0, 0));
        while (todo.TryDequeue(out var t))
        {
            if (stretches.ContainsKey(t.Chain)) continue;
            int n = Math.Max(2, (int)Math.Ceiling(t.Chain.Length));
            double step = t.Chain.Length / n;
            P2 At(int i) => t.Chain.PointAt(t.AtStart ? i * step : t.Chain.Length - i * step);
            double[] line = new double[n + 1], off = new double[n + 1], past = new double[n + 1];
            Array.Fill(past, double.PositiveInfinity); Array.Fill(line, double.PositiveInfinity); Array.Fill(off, double.PositiveInfinity);
            int last = t.Follow && t.Far < Farthest ? Holes(At, n, step) : 0;
            double gap = t.Off, beyond = t.Past;
            int k = 0;
            if (last > 0)
            {
                for (; k <= last; k++) { line[k] = Deck(At(k))!.Value; off[k] = past[k] = 0; }
                gap = line[last] - Ground(At(last));
                beyond = 0;
            }
            over = Math.Max(over, Math.Min(Math.Abs(gap) * 1.5 / 0.04, Math.Clamp(HoleAndRamp - t.Far - last * step, Fade, LongestRamp)));
            for (; k <= n; k++)
            {
                past[k] = beyond + (k - last) * step;
                off[k] = gap * (1 - Smooth(past[k] / over));
                line[k] = Ground(At(k)) + off[k];
            }
            double end = past[n]; // read before the lists are turned round
            stretches[t.Chain] = new() { Chain = t.Chain, First = t.Far == 0, Reversed = !t.AtStart, Line = t.AtStart ? line : Back(line), Off = t.AtStart ? off : Back(off), Past = t.AtStart ? past : Back(past) };
            if (end >= over) continue;
            foreach (var (next, start) in ends[t.AtStart ? t.Chain.To : t.Chain.From].Where(e => e.Item1 != t.Chain))
                todo.Enqueue((next, start, last == n, gap, end, t.Far + t.Chain.Length));
        }
        return new(seam, over, place, into, slant, height, stretches);

        static double[] Back(double[] v) { Array.Reverse(v); return v; }
    }

    /// <summary>
    /// The last place, counted in steps from the seam, up to which the road has to follow the known deck because the ground
    /// is broken; 0 for none. Broken means: more than a metre below the deck after a sudden drop, or steeper than any road. A
    /// road that merely runs downhill beside its bridge is not broken.
    /// </summary>
    private int Holes(Func<int, P2> at, int n, double step)
    {
        int last = 0;
        bool dropped = false;
        double before = 0;
        var gaps = new List<double>();
        for (int i = 0; i <= n && Deck(at(i)) is { } d; i++)
        {
            double g = Ground(at(i)), slope = i == 0 ? 0 : Math.Abs(g - before) / step;
            gaps.Add(d - g);
            if (i == 0 ? d - g > 1 : slope > 0.4) dropped = true;
            if ((dropped && d - g > 1) || slope > 0.18) last = i;
            before = g;
        }
        if (last == 0) return 0;
        // the best place to leave the deck is a little farther on, where the two are closest
        return Enumerable.Range(last, Math.Min(5, gaps.Count - last)).MinBy(i => Math.Abs(gaps[i]));
    }

    // ---- anywhere

    public double At(double x, double z)
    {
        var p = new P2(x, z);
        double ground = _ground(x, z);
        var near = _near.In(p, p).ToList();
        if (near.Count == 0) return ground;
        // the nearest place on each chain nearby
        var spots = new List<(Chain Chain, double S, double Far, double Right)>();
        foreach (var (c, i) in near)
        {
            double far = p.ToSegment(c.Points[i], c.Points[i + 1], out double t);
            int k = spots.FindIndex(q => q.Chain == c);
            if (k >= 0 && spots[k].Far <= far) continue;
            var spot = (c, c.At[i] + t * (c.At[i + 1] - c.At[i]), far, P2.Cross((c.Points[i + 1] - c.Points[i]).Unit(), p - c.Points[i]));
            if (k < 0) spots.Add(spot); else spots[k] = spot;
        }
        double sum = 0, weight = 0, most = 0;
        // a road that goes onto no bridge here keeps what lies nearer to it; one that did, and is back on the ground, only
        // where it runs far below (a ramp that turns round under its own bridge)
        double other = double.PositiveInfinity, below = double.PositiveInfinity;
        foreach (var (c, s, far, right) in spots)
        {
            var with = _zones.Where(z => z.Stretches.ContainsKey(c)).ToList();
            if (with.Any(z => z.Stretches[c].At(s).Past < z.Over)) continue;
            double outside = far - Reach(c, s, right > 0);
            below = Math.Min(below, outside);
            if (with.Count == 0) other = Math.Min(other, outside);
        }
        foreach (var zone in _zones)
        {
            var mine = new List<(Chain Chain, double Out, double Far, double Past, double Height, double Seam)>();
            foreach (var (c, s, far, right) in spots)
            {
                double outside = far - Reach(c, s, right > 0);
                if (!zone.Stretches.TryGetValue(c, out var stretch) || stretch.At(s) is not { Past: < double.PositiveInfinity } road || road.Past >= zone.Over) continue;
                double seam = double.PositiveInfinity, level = 0;
                if (stretch.First && (stretch.Reversed ? c.Length - s : s) < 25)
                {
                    // distance from the seam's own line, which may lie at a slant
                    double along = P2.Dot(p - zone.Place, zone.Into), r = P2.Dot(p - zone.Place, zone.Into.Right);
                    double onRoad = stretch.Reversed ? c.Length - s : s;
                    if (onRoad > 1) along = onRoad;
                    seam = along - zone.Slant * r * Math.Clamp(1 - along / 20, 0, 1);
                    if (seam < -0.06) continue; // beyond it, under the bridge
                    seam = Math.Max(0, seam);
                    var on = p - zone.Into * seam;
                    level = (zone.Seam.Deck(on.X, on.Z) - zone.Height) * (1 - Smooth(seam / 6));
                }
                // across, the road is level where the deck decides, and like the ground farther on; a hole beside it does not count
                double back = Smooth(road.Past / Fade), d = ground - (road.Line - road.Off);
                double clean = d * (1 - Smooth((Math.Abs(d) - 0.5) / 0.5));
                clean += (d - clean) * back;
                mine.Add((c, outside, far, road.Past, road.Line + clean * back + level, seam));
            }
            foreach (var m in mine)
            {
                // how far the spot belongs to this road: not beyond its edge, and not where another road is nearer. Between
                // roads of nearly the same height that goes over gradually; above a road far below it does not
                double share = Math.Abs(m.Height - ground) < 0.5 ? Smooth((other - m.Out + 1) / 2) : below < m.Out ? 0 : 1;
                share *= 1 - Smooth(m.Out / Edge);
                // of several roads that go onto bridges, the one whose strip the spot lies in has the say
                foreach (var (c, s, far, right) in spots) if (c != m.Chain) share *= Smooth(far - Reach(c, s, right > 0) - m.Out + 1);
                double w = share * (1 - Smooth(m.Past / zone.Over)) / ((m.Far * m.Far + 0.25) * (Math.Min(m.Seam, 25) + 1e-4));
                if (w <= 0) continue;
                sum += w * (m.Height - ground);
                weight += w;
                most = Math.Max(most, share);
            }
        }
        return weight > 0 ? ground + sum / weight * most : ground;
    }
}
