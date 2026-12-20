using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>
/// Tram tracks (D19). A track is a chain like a road, so it bends, is cut and goes over bridges like one. This works out
/// what the beds on one sheet claim, and which track each bit of bed belongs to.
/// </summary>
internal sealed class Tracks
{
    /// <summary>A lowered kerb or lawn beside a bed has its full height again this far away.</summary>
    private const double Slope = 1;
    /// <summary>Slits between beds up to this wide become bed.</summary>
    private const double Slit = 1.5;

    public IReadOnlyList<Chain> Chains { get; }
    /// <summary>The number of each chain: different for chains whose beds touch, or nearly.</summary>
    private readonly int[] _number;
    private readonly Grid<(int Chain, int Segment)> _near = new(8);

    public Tracks(IReadOnlyList<Chain> chains)
    {
        Chains = chains;
        _number = new int[chains.Count];
        const double room = 8;
        for (int c = 0; c < chains.Count; c++)
            for (int i = 0; i + 1 < chains[c].Points.Count; i++)
            {
                P2 a = chains[c].Points[i], b = chains[c].Points[i + 1], m = new(room, room);
                _near.Add(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)) - m, new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)) + m, (c, i));
            }
        for (int c = 0; c < chains.Count; c++)
        {
            var taken = new HashSet<int>();
            for (double s = 0; ; s = Math.Min(s + 1, chains[c].Length))
            {
                P2 p = chains[c].PointAt(s);
                foreach (var (o, i) in _near.In(p, p))
                    if (o < c && !taken.Contains(_number[o]) && p.ToSegment(chains[o].Points[i], chains[o].Points[i + 1], out _) < chains[c].Half(s) + chains[o].Half(chains[o].At[i]) + Slit + 1) taken.Add(_number[o]);
                if (s >= chains[c].Length) break;
            }
            _number[c] = Enumerable.Range(1, int.MaxValue - 1).First(n => !taken.Contains(n));
        }
    }

    /// <summary>The recipe's tracks as chains: what ends on one point goes on, switches are ends.</summary>
    public static List<Chain> Read(Recipe recipe)
    {
        if (recipe.Tracks.Count == 0) return [];
        // the same drawing rules as for roads, with a made-up road type for each width
        var r = new Recipe();
        var nodes = new Grid<Node>(8);
        Node At(P2 p)
        {
            P2 m = new(0.1, 0.1);
            var n = nodes.In(p - m, p + m).ToList().OrderBy(n => P2.Distance(n.At, p)).FirstOrDefault();
            if (n != null) return n;
            n = new() { Id = "t" + r.Nodes.Count, At = p, Kind = NodeKind.OpenEnd, CornerRadius = 0.5 };
            r.Nodes.Add(n);
            nodes.Add(p, p, n);
            return n;
        }
        foreach (var t in recipe.Tracks)
        {
            string type = FormattableString.Invariant($"track_{t.Width}");
            if (r.Types.All(q => q.Id != type)) r.Types.Add(new() { Id = type, LaneWidth = t.Width / 2 });
            var road = new Road { Id = t.Id, From = At(t.Points[0]).Id, To = At(t.Points[^1]).Id, Type = type, Via = t.Points.Skip(1).Take(t.Points.Count - 2).ToList(), BendRadius = 80, Structure = t.Structure, Rise = t.Rise, Layer = t.Layer };
            r.Roads.Add(road);
        }
        return ChainBuilder.Build(r);
    }

    /// <summary>What the beds claim, every piece of them, and lines along both sides where the ground beside them must have corners.</summary>
    /// <param name="track">The recipe's track with an id.</param>
    /// <param name="onSquare">Whether a spot lies on a square, where beds are paved.</param>
    public (List<Claim> Claims, List<P2[]> Pieces) Beds(Func<string, Track> track, Func<P2, bool> onSquare, List<(P2, P2)> pins)
    {
        var beds = new SortedDictionary<(Surface, int), List<P2[]>>();
        var all = new List<P2[]>();
        for (int k = 0; k < Chains.Count; k++)
        {
            var c = Chains[k];
            foreach (var (from, to, surface) in Runs(c, track, onSquare))
            {
                if (!beds.TryGetValue((surface, _number[k]), out var l)) beds[(surface, _number[k])] = l = [];
                int first = l.Count;
                c.Strip(l, from, to, s => -c.Half(s), c.Half);
                all.AddRange(l.Skip(first));
            }
            var st = c.Stations(0, c.Length);
            for (int i = 0; i + 1 < st.Count; i++)
                foreach (int side in new[] { -1, 1 })
                    pins.Add((c.Beside(st[i], side * (c.Half(st[i]) + Slope)), c.Beside(st[i + 1], side * (c.Half(st[i + 1]) + Slope))));
        }
        var claims = beds.Select(b => new Claim(new(Kind.Track, b.Key.Item1, b.Key.Item2), Shapes.Union(b.Value))).ToList();
        if (all.Count > 1)
        {
            var slits = Shapes.Pockets(all, Slit / 2, 1);
            all.AddRange(slits);
            claims.Add(new(new(Kind.Track, Surface.Gravel), Shapes.Union(slits), Undecided: true));
        }
        return (claims, all);
    }

    /// <summary>Stretches of one kind of bed. A square decides about the whole width at once, by the track's middle.</summary>
    private static List<(double From, double To, Surface Surface)> Runs(Chain c, Func<string, Track> track, Func<P2, bool> onSquare)
    {
        var runs = new List<(double From, double To, Surface Surface)>();
        foreach (var s in c.Sections)
        {
            double a = Math.Max(0, s.Start), b = Math.Min(c.Length, s.End);
            if (b - a < 1e-3) continue;
            int n = track(s.Road.Id).Bed == null ? Math.Max(1, (int)Math.Ceiling(b - a)) : 1;
            for (int i = 0; i < n; i++)
                Add(a + (b - a) * i / n, a + (b - a) * (i + 1) / n, track(s.Road.Id).Bed switch
                {
                    TrackBed.Grass => Surface.Grass, TrackBed.Paving => Surface.Paving, TrackBed.Gravel => Surface.Gravel,
                    _ => onSquare(c.PointAt(a + (b - a) * (i + 0.5) / n)) ? Surface.Paving : Surface.Gravel,
                });
        }
        // a patch of a few metres is no bed of its own
        while (runs.Count > 1 && runs.FindIndex(r => r.To - r.From < 4) is >= 0 and var small)
        {
            var old = runs.ToList();
            old[small] = old[small] with { Surface = old[small > 0 ? small - 1 : 1].Surface };
            runs.Clear();
            foreach (var (from, to, surface) in old) Add(from, to, surface);
        }
        return runs;

        void Add(double from, double to, Surface surface)
        {
            if (runs.Count > 0 && runs[^1].Surface == surface) runs[^1] = (runs[^1].From, to, surface);
            else runs.Add((from, to, surface));
        }
    }

    /// <summary>The track a bit of bed belongs to, and where along it the bit lies.</summary>
    public (int Chain, double At)? Of(int number, P2 p)
    {
        (int, double)? best = null;
        double least = double.MaxValue;
        void Try(int c, int i)
        {
            if (_number[c] != number) return;
            double d = p.ToSegment(Chains[c].Points[i], Chains[c].Points[i + 1], out double t);
            if (d >= least) return;
            least = d;
            best = (c, Chains[c].At[i] + t * (Chains[c].At[i + 1] - Chains[c].At[i]));
        }
        foreach (var (c, i) in _near.In(p, p)) Try(c, i);
        if (best == null) for (int c = 0; c < Chains.Count; c++) for (int i = 0; i + 1 < Chains[c].Points.Count; i++) Try(c, i);
        return best;
    }

    /// <summary>A spot seen from a track: metres to the right of its middle, metres along it. Only the stretch around a place on it counts.</summary>
    public Vector2 Along(int chain, double near, double reach, P2 p)
    {
        var c = Chains[chain];
        double least = double.MaxValue, side = 0, along = near;
        for (int i = 0; i + 1 < c.Points.Count; i++)
        {
            if (c.At[i + 1] < near - reach || c.At[i] > near + reach) continue;
            P2 a = c.Points[i], d = (c.Points[i + 1] - a).Unit();
            double far = p.ToSegment(a, c.Points[i + 1], out double t);
            if (far >= least) continue;
            least = far;
            side = P2.Cross(d, p - a);
            along = c.At[i] + t * (c.At[i + 1] - c.At[i]);
        }
        return new((float)side, (float)along);
    }
}
