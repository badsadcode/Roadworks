using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>
/// Takes bridges and tunnels out of the network: every chain is cut where it leaves the ground, and what follows goes
/// on a sheet of its own. Both sides of a cut are planned from the same line, so they end on the same points (D15).
/// </summary>
internal static class Structures
{
    /// <summary>Clear height inside a tunnel, the depth from which one gets a ceiling, and the thickness of a bridge.</summary>
    public const double Clear = 5, Covered = 5.8, Deck = 1.1;

    /// <summary>
    /// A line across everything a road has at one place, where two sheets meet, with the points of the road's own cross
    /// section on it. Both sheets get those points before anything else, and the first points on a sheet never move.
    /// </summary>
    public sealed record Cut(P2 A, P2 B, List<P2> Points);

    private sealed record Part(Chain Chain, Structure Kind, double Rise);

    private static bool IsCut(Node n) => n.Id == "cut" && n.Kind == NodeKind.OpenEnd;
    private static Node Stop(Chain c, double s) => new() { Id = "cut", At = c.PointAt(s), Kind = NodeKind.OpenEnd };

    public static (List<Layer> Layers, List<Cut> Cuts) Split(Recipe recipe, List<Chain> chains, Func<double, double, double> ground, bool flat, List<string> remarks)
    {
        var cuts = new List<Cut>();
        int index = chains.Count;
        var parts = new List<Part>();
        foreach (var c in chains) parts.AddRange(CutUp(c, chains, cuts, ref index, remarks));
        var layers = new List<Layer>
        {
            new()
            {
                Name = "ground", Kind = LayerKind.Ground, Height = ground, Flat = flat,
                Chains = parts.Where(p => p.Kind == Structure.Ground).Select(p => p.Chain).ToList(),
                Areas = recipe.Areas, Crossings = recipe.Crossings, KerbDrops = recipe.KerbDrops, Driveways = ChainBuilder.Build(recipe, true),
            },
        };
        int n = 0;
        foreach (var group in Connected(parts.Where(p => p.Kind == Structure.Bridge).ToList()))
            layers.Add(new() { Name = $"bridge_{++n}", Kind = LayerKind.Bridge, Chains = group.Select(p => p.Chain).ToList(), Height = new Profile(group, 1, ground).At });
        n = 0;
        foreach (var group in Connected(parts.Where(p => p.Kind == Structure.Tunnel).ToList()))
        {
            n++;
            var height = new Profile(group, -1, ground);
            // a tunnel begins as an open cutting and gets its ceiling where it is deep enough
            var open = new List<Part>();
            var closed = new List<Part>();
            foreach (var p in group)
            {
                var runs = height.Deep(p.Chain);
                var before = p.Chain.From;
                for (int i = 0; i < runs.Count; i++)
                {
                    var (a, b, deep) = runs[i];
                    var after = i == runs.Count - 1 ? p.Chain.To : Stop(p.Chain, b);
                    if (i > 0) cuts.Add(LineAt(p.Chain, a));
                    (deep ? closed : open).Add(runs.Count == 1 ? p : p with { Chain = p.Chain.Slice(index++, a, b, before, after) });
                    before = after;
                }
            }
            int k = 0;
            foreach (var g in Connected(open)) layers.Add(new() { Name = $"cutting_{n}_{++k}", Kind = LayerKind.Trench, Chains = g.Select(p => p.Chain).ToList(), Height = height.At });
            k = 0;
            foreach (var g in Connected(closed)) layers.Add(new() { Name = $"tunnel_{n}_{++k}", Kind = LayerKind.Tunnel, Chains = g.Select(p => p.Chain).ToList(), Height = height.At });
        }
        foreach (var l in layers) l.SeamPoints = cuts.SelectMany(c => c.Points).ToList();
        return (layers, cuts);
    }

    private static Cut LineAt(Chain c, double s)
    {
        double half = c.Half(s), before = Math.Max(0, s - 1e-4), after = Math.Min(c.Length, s + 1e-4);
        double Out(bool right) => half + Math.Max(c.Edge(before, right).Outermost, c.Edge(after, right).Outermost) + 0.5;
        var at = new List<double>();
        foreach (double q in new[] { before, after })
            foreach (bool right in new[] { false, true })
            {
                int sign = right ? 1 : -1;
                var e = c.Edge(q, right);
                at.Add(sign * half);
                foreach (double w in new[] { e.Shoulder, e.Kerb, e.Verge, e.Pavement }) if (w > 0) at.Add(sign * (half + w));
                if (c.Bike(q, right) > 0) at.Add(sign * (half - c.Bike(q, right)));
                if (c.Median(q) > 0)
                {
                    double m = c.Median(q) / 2, k = c.SectionAt(q).Type.MedianKerb;
                    at.Add(c.Divide(q) + sign * m);
                    if (m - k > 0.25) at.Add(c.Divide(q) + sign * (m - k));
                }
            }
        at.Sort();
        for (int i = 1; i < at.Count;) if (at[i] - at[i - 1] < 0.03) at.RemoveAt(i); else i++;
        return new(c.Beside(s, -Out(false)), c.Beside(s, Out(true)), at.Select(o => c.Beside(s, o)).ToList());
    }

    private static List<Part> CutUp(Chain c, List<Chain> all, List<Cut> cuts, ref int index, List<string> remarks)
    {
        if (c.Sections.All(s => s.Road.Structure == Structure.Ground)) return [new(c, Structure.Ground, 0)];
        var runs = new List<(double From, double To, Structure Kind, double Rise)>();
        foreach (var s in c.Sections) runs.Add((s.Start, s.End, s.Road.Structure, s.Road.Structure == Structure.Ground ? 0 : s.Road.Rise ?? 6.5));
        Merge();
        // at a junction with roads on the ground, the first metres stay on the ground as well
        for (int i = 0; i < runs.Count; i++)
        {
            var (from, to, kind, rise) = runs[i];
            if (kind == Structure.Ground) continue;
            double a = i == 0 ? Keep(c.From, true) : 0, b = i == runs.Count - 1 ? Keep(c.To, false) : 0;
            if (to - from - a - b < 12)
            {
                remarks.Add($"Road \"{c.SectionAt((from + to) / 2).Road.Id}\" is too short to be a {kind.ToString().ToLowerInvariant()}; it stays on the ground.");
                runs[i] = (from, to, Structure.Ground, 0);
                continue;
            }
            runs[i] = (from + a, to - b, kind, rise);
            if (b > 0) runs.Insert(i + 1, (to - b, to, Structure.Ground, 0));
            if (a > 0) runs.Insert(i++, (from, from + a, Structure.Ground, 0));
        }
        Merge();
        if (runs.Count == 1) return [new(c, runs[0].Kind, runs[0].Rise)];
        var parts = new List<Part>();
        var before = c.From;
        for (int i = 0; i < runs.Count; i++)
        {
            var after = i == runs.Count - 1 ? c.To : Stop(c, runs[i].To);
            parts.Add(new(c.Slice(index++, runs[i].From, runs[i].To, before, after), runs[i].Kind, runs[i].Rise));
            if (i + 1 < runs.Count) cuts.Add(LineAt(c, runs[i].To));
            before = after;
        }
        return parts;

        void Merge()
        {
            for (int i = 0; i + 1 < runs.Count;)
                if (runs[i].Kind != runs[i + 1].Kind) i++;
                else { runs[i] = (runs[i].From, runs[i + 1].To, runs[i].Kind, Math.Max(runs[i].Rise, runs[i + 1].Rise)); runs.RemoveAt(i + 1); }
        }

        double Keep(Node n, bool atStart)
        {
            if (n.Kind == NodeKind.Roundabout) { var q = n.Roundabout ?? new(); return q.OuterRadius + q.FlareRadius + 6; }
            double widest = 0;
            bool onGround = false;
            foreach (var o in all)
                foreach (bool start in new[] { true, false })
                {
                    if ((start ? o.From : o.To) != n || (o == c && start == atStart)) continue;
                    var s = start ? o.Sections[0] : o.Sections[^1];
                    onGround |= s.Road.Structure == Structure.Ground;
                    widest = Math.Max(widest, s.Type.Half);
                }
            return onGround ? widest * 1.5 + n.CornerRadius * 1.6 + 6 : 0;
        }
    }

    /// <summary>Groups of parts that hang together at junctions of their own.</summary>
    private static List<List<Part>> Connected(List<Part> parts)
    {
        var groups = new List<List<Part>>();
        foreach (var p in parts)
        {
            var mine = groups.Where(g => g.Any(q => Ends(q).Intersect(Ends(p)).Any())).ToList();
            groups.RemoveAll(mine.Contains);
            groups.Add(mine.SelectMany(g => g).Append(p).ToList());
        }
        return groups;
        static IEnumerable<Node> Ends(Part p) => new[] { p.Chain.From, p.Chain.To }.Where(n => !IsCut(n));
    }

    /// <summary>
    /// How high a bridge or tunnel is: the straight line between the ground at its ends, plus the rise, which grows
    /// smoothly from nothing at the ends to all of it at the middle. With more than two ends every one pulls as strongly
    /// as it is near, so that a junction on a bridge has one height for all its roads.
    /// </summary>
    private sealed class Profile
    {
        private readonly List<double> _ends = [];
        private readonly Dictionary<Chain, (double[] Start, double[] End)> _far = [];
        private readonly Grid<(Chain Chain, int Segment)> _grid = new(16);
        private readonly List<Chain> _chains;
        private readonly double _rise, _middle;
        private readonly Func<double, double, double> _ground;

        public Profile(List<Part> parts, int sign, Func<double, double, double> ground)
        {
            _ground = ground;
            _chains = parts.Select(p => p.Chain).ToList();
            _rise = parts.Max(p => p.Rise) * sign;
            var ends = new List<Node>();
            foreach (var c in _chains)
                foreach (var (n, cut, s) in new[] { (c.From, c.CutStart, 0.0), (c.To, c.CutEnd, c.Length) })
                    if (cut) { ends.Add(n); var p = c.PointAt(s); _ends.Add(ground(p.X, p.Z)); }
            // distance along the roads from every end to every node
            foreach (var c in _chains) _far[c] = (new double[ends.Count], new double[ends.Count]);
            for (int e = 0; e < ends.Count; e++)
            {
                var at = new Dictionary<Node, double>();
                foreach (var c in _chains) at[c.From] = at[c.To] = double.PositiveInfinity;
                at[ends[e]] = 0;
                for (int round = 0; round <= _chains.Count; round++)
                    foreach (var c in _chains)
                    {
                        at[c.To] = Math.Min(at[c.To], at[c.From] + c.Length);
                        at[c.From] = Math.Min(at[c.From], at[c.To] + c.Length);
                    }
                foreach (var c in _chains) { _far[c].Start[e] = at[c.From]; _far[c].End[e] = at[c.To]; }
            }
            foreach (var c in _chains)
                for (int i = 0; i + 1 < c.Points.Count; i++)
                {
                    double room = c.Half(c.At[i]) + 12;
                    P2 a = c.Points[i], b = c.Points[i + 1], m = new(room, room);
                    _grid.Add(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)) - m, new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)) + m, (c, i));
                }
            _middle = _ends.Count == 0 ? 1 : Math.Max(1, _chains.Max(c => Enumerable.Range(0, 41).Max(i => Enumerable.Range(0, _ends.Count).Min(e => Far(c, c.Length * i / 40, e)))));
        }

        private double Far(Chain c, double s, int e) => Math.Min(_far[c].Start[e] + s, _far[c].End[e] + c.Length - s);

        private double Along(Chain c, double s)
        {
            if (_ends.Count == 0) { var p = c.PointAt(s); return _ground(p.X, p.Z) + _rise; }
            double sum = 0, weight = 0, near = double.PositiveInfinity;
            for (int e = 0; e < _ends.Count; e++)
            {
                double d = Math.Max(1e-6, Far(c, s, e));
                if (double.IsInfinity(d)) continue;
                sum += _ends[e] / d; weight += 1 / d;
                near = Math.Min(near, d);
            }
            double t = Math.Clamp(near / _middle, 0, 1);
            return sum / weight + _rise * t * t * (3 - 2 * t);
        }

        public double At(double x, double z)
        {
            var p = new P2(x, z);
            Chain? chain = null;
            double least = double.MaxValue, s = 0;
            void Try(Chain c, int i)
            {
                double d = p.ToSegment(c.Points[i], c.Points[i + 1], out double t);
                if (d >= least) return;
                least = d; chain = c; s = c.At[i] + t * (c.At[i + 1] - c.At[i]);
            }
            foreach (var (c, i) in _grid.In(p, p)) Try(c, i);
            if (chain == null) foreach (var c in _chains) for (int i = 0; i + 1 < c.Points.Count; i++) Try(c, i);
            double h = Along(chain!, s);
            // a deck is level across, the ground is not: near its ends the deck leans into the ground's slope
            for (int e = 0; e < _ends.Count; e++)
                if (1 - Far(chain!, s, e) / 15 is > 0 and var lean) { var c = chain!.PointAt(s); h += (_ground(x, z) - _ground(c.X, c.Z)) * lean; }
            return h;
        }

        /// <summary>Cuts a tunnel's road into open and covered stretches.</summary>
        public List<(double From, double To, bool Deep)> Deep(Chain c)
        {
            int n = Math.Max(2, (int)Math.Ceiling(c.Length));
            bool Is(int i) { double s = c.Length * i / n; var p = c.PointAt(s); return _ground(p.X, p.Z) - Along(c, s) > Covered; }
            var runs = Enumerable.Range(0, n).Select(i => (From: c.Length * i / n, To: c.Length * (i + 1) / n, Deep: Is(i) && Is(i + 1))).ToList();
            Merge();
            // a lid of a few metres, or a hole of a few metres, is not worth a cut
            while (runs.Count > 1 && runs.FindIndex(r => r.To - r.From < 8) is >= 0 and var small)
            {
                runs[small] = runs[small] with { Deep = !runs[small].Deep };
                Merge();
            }
            return runs;

            void Merge()
            {
                for (int i = 0; i + 1 < runs.Count;)
                    if (runs[i].Deep != runs[i + 1].Deep) i++;
                    else { runs[i] = (runs[i].From, runs[i + 1].To, runs[i].Deep); runs.RemoveAt(i + 1); }
            }
        }
    }

    /// <summary>
    /// Makes the points on both sides of each cut the same ones. They are planned from the same line and differ by a
    /// few millimetres at most: those become one point, and a point only one side has is put into the other side's edge.
    /// </summary>
    public static void Weld(List<Cut> cuts, List<Plan> plans)
    {
        foreach (var cut in cuts)
        // a later match can change the edge an earlier one was made on, so the seam is gone over until nothing is left
        for (int sweep = 0; sweep < 4; sweep++)
        {
            bool rest = false;
            var sides = plans.Select(p => new Seam(p, cut)).Where(s => s.Points.Count > 0).ToList();
            for (int i = 0; i < sides.Count; i++)
                for (int j = i + 1; j < sides.Count; j++)
                {
                    var (a, b) = (sides[i], sides[j]);
                    // nearest pairs first, every point once
                    var taken = new HashSet<int>();
                    foreach (var (p, q, _) in a.Points.SelectMany(p => b.Points.Select(q => (p, q, Far: P2.Distance(a.At(p), b.At(q))))).Where(x => x.Far < Near).OrderBy(x => x.Far).ThenBy(x => x.p).ThenBy(x => x.q).ToList())
                    {
                        if (taken.Contains(p) || taken.Contains(~q)) continue;
                        if (!Agree(a, p, b, q, a.At(p), b.At(q))) continue;
                        taken.Add(p); taken.Add(~q);
                    }
                    foreach (int p in a.Points.Where(p => !taken.Contains(p) && b.Beside(a.At(p))).ToList())
                    {
                        rest = true;
                        if (!b.Insert(a, p) && !a.Merge(p) && !b.Insert(a, p, Any) && !b.Fill(a, p)) a.Merge(p, Any);
                    }
                    foreach (int q in b.Points.Where(q => !taken.Contains(~q) && !a.Has(b, q) && a.Beside(b.At(q))).ToList())
                    {
                        rest = true;
                        if (!a.Insert(b, q) && !b.Merge(q) && !a.Insert(b, q, Any) && !a.Fill(b, q)) b.Merge(q, Any);
                    }
                }
            if (!rest) break;
        }
        foreach (var p in plans) Tidy(p);
        // points that two sheets share must not move any more
        var shared = cuts.Count == 0 ? [] : plans.SelectMany(p => p.Vertices.Where(v => cuts.Any(c => v.ToP2().ToSegment(c.A, c.B, out _) < 0.06)).Distinct()).GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var p in plans) PlanRepair.Run(p, shared.Contains);
    }

    /// <summary>Drops vertices that no triangle uses any more.</summary>
    private static void Tidy(Plan plan)
    {
        var (v, height, lift, tri) = ((List<Mm>)plan.Vertices, (List<double>)plan.Height, (List<double>)plan.Lift, (List<(int A, int B, int C)>)plan.Triangles);
        var used = new bool[v.Count];
        foreach (var (a, b, c) in tri) used[a] = used[b] = used[c] = true;
        if (used.All(u => u)) return;
        var number = new int[v.Count];
        int n = 0;
        for (int i = 0; i < used.Length; i++)
        {
            if (!used[i]) continue;
            (v[n], height[n], lift[n]) = (v[i], height[i], lift[i]);
            number[i] = n++;
        }
        v.RemoveRange(n, v.Count - n); height.RemoveRange(n, height.Count - n); lift.RemoveRange(n, lift.Count - n);
        for (int t = 0; t < tri.Count; t++) tri[t] = (number[tri[t].A], number[tri[t].B], number[tri[t].C]);
    }

    /// <summary>How far a point may lie from the seam, or from its partner on the other side, metres.</summary>
    private const double Near = 0.035;
    /// <summary>As a last resort a triangle may become this thin; <see cref="PlanRepair"/> sees to it afterwards.</summary>
    private const double Any = 0.0002;

    /// <summary>Puts a point of each side in one common place: one of the two, or between them, wherever no triangle of either side suffers.</summary>
    private static bool Agree(Seam a, int p, Seam b, int q, P2 first, P2 second)
    {
        // rather no thin triangle beside the seam; but a thin one is better than two points that do not meet
        foreach (double thin in new[] { 0.011, 0.0035 })
        foreach (var at in new[] { first, second, (first + second) * 0.5 })
        {
            var m = Mm.From(at);
            if (!a.CanMove(p, m, thin) || !b.CanMove(q, m, thin)) continue;
            a.Move(p, m, a.Height(p), a.Lift(p));
            b.Move(q, m, a.Height(p), a.Lift(p));
            return true;
        }
        return false;
    }

    /// <summary>The outer edges of a plan that lie on a cut.</summary>
    private sealed class Seam
    {
        private readonly Plan _plan;
        private readonly List<Mm> _v;
        private readonly List<double> _height, _lift;
        private readonly List<(int A, int B, int C)> _tri;
        private readonly List<Ground> _owner;
        private readonly List<int> _across;
        /// <summary>Edges as triangle and corner opposite.</summary>
        private readonly List<(int T, int I)> _edges = [];
        public List<int> Points { get; } = [];

        public Seam(Plan plan, Cut cut)
        {
            _plan = plan;
            (_v, _height, _lift) = ((List<Mm>)plan.Vertices, (List<double>)plan.Height, (List<double>)plan.Lift);
            (_tri, _owner, _across) = ((List<(int, int, int)>)plan.Triangles, (List<Ground>)plan.Owner, (List<int>)plan.Across);
            var on = new bool[_v.Count];
            for (int i = 0; i < on.Length; i++) on[i] = At(i).ToSegment(cut.A, cut.B, out _) < Near;
            for (int t = 0; t < _tri.Count; t++)
                for (int i = 0; i < 3; i++)
                {
                    if (_across[3 * t + i] >= 0) continue;
                    var (u, v) = Edge(t, i);
                    if (!on[u] || !on[v]) continue;
                    _edges.Add((t, i));
                    if (!Points.Contains(u)) Points.Add(u);
                    if (!Points.Contains(v)) Points.Add(v);
                }
        }

        public P2 At(int v) => _v[v].ToP2();
        /// <summary>Whether a spot lies on one of this side's edges, between its ends.</summary>
        public bool Beside(P2 p) => _edges.Any(e => Edge(e.T, e.I) is var (u, v) && p.ToSegment(At(u), At(v), out double t) < Near && t is > 0 and < 1);
        public bool Has(Seam other, int q) => Points.Any(p => _v[p] == other._v[q]);

        private (int, int) Edge(int t, int i)
        {
            var (a, b, c) = _tri[t];
            return i == 0 ? (b, c) : i == 1 ? (c, a) : (a, b);
        }

        public double Height(int v) => _height[v];
        public double Lift(int v) => _lift[v];

        /// <summary>Turned the right way and not thinner than 11 mm, or 4 mm where there is no better choice.</summary>
        private static bool Fine(Mm a, Mm b, Mm c, double thin = 0.011)
        {
            P2 p = a.ToP2(), q = b.ToP2(), r = c.ToP2();
            return P2.Cross(q - p, r - p) > thin * Math.Max(P2.Distance(p, q), Math.Max(P2.Distance(q, r), P2.Distance(r, p)));
        }

        public bool CanMove(int v, Mm to, double thin = 0.011)
        {
            if (_v[v] == to) return true;
            foreach (var (a, b, c) in _tri)
                if ((a == v || b == v || c == v) && !Fine(a == v ? to : _v[a], b == v ? to : _v[b], c == v ? to : _v[c], thin)) return false;
            return !_v.Contains(to);
        }

        public void Move(int v, Mm to, double height, double lift)
        {
            _v[v] = to;
            _height[v] = height;
            if (_lift[v] > 0 && lift > 0) _lift[v] = lift;
        }

        /// <summary>
        /// Takes out a point that the other side can do nothing with, because it is a few centimetres from a better one:
        /// the edge between the two shrinks to nothing, and the triangle on it goes.
        /// </summary>
        public bool Merge(int gone, double thin = 0.004)
        {
            foreach (var (t, i) in _edges.OrderBy(e => Edge(e.T, e.I) is var (u, v) ? P2.Distance(At(u), At(v)) : 0).ToList())
            {
                var (u, v) = Edge(t, i);
                if (u != gone && v != gone) continue;
                int stay = u == gone ? v : u;
                if (P2.Distance(At(u), At(v)) > 0.1) return false;
                bool fine = true;
                for (int q = 0; q < _tri.Count && fine; q++)
                {
                    var (a, b, c) = _tri[q];
                    if (q == t || (a != gone && b != gone && c != gone)) continue;
                    fine = Fine(_v[a == gone ? stay : a], _v[b == gone ? stay : b], _v[c == gone ? stay : c], thin);
                }
                if (!fine) continue;
                // its two other neighbours now border each other
                int x = _across[3 * t + (i + 1) % 3], y = _across[3 * t + (i + 2) % 3];
                Relink(x, t, y); Relink(y, t, x);
                for (int q = 0; q < _tri.Count; q++)
                {
                    var (a, b, c) = _tri[q];
                    if (a == gone || b == gone || c == gone) _tri[q] = (a == gone ? stay : a, b == gone ? stay : b, c == gone ? stay : c);
                }
                // the last triangle takes the free place
                int last = _tri.Count - 1;
                if (last != t)
                {
                    (_tri[t], _owner[t]) = (_tri[last], _owner[last]);
                    for (int c = 0; c < 3; c++) { _across[3 * t + c] = _across[3 * last + c]; Relink(_across[3 * t + c], last, t); }
                }
                _tri.RemoveAt(last); _owner.RemoveAt(last); _across.RemoveRange(3 * last, 3);
                Points.Remove(gone);
                _edges.Clear();
                _edges.AddRange(AllEdges());
                return true;
            }
            return false;
        }

        /// <summary>When the other side's point lies a little outside this side's edge: one more triangle fills the notch.</summary>
        public bool Fill(Seam other, int theirs)
        {
            P2 p = other.At(theirs);
            foreach (var (t, i) in _edges)
            {
                var (u, v) = Edge(t, i);
                if (p.ToSegment(At(u), At(v), out double at) > Near || at is <= 0 or >= 1 || !Fine(_v[v], _v[u], other._v[theirs], Any)) continue;
                int m = _v.Count, n = _tri.Count;
                _v.Add(other._v[theirs]);
                _height.Add(other._height[theirs]);
                _lift.Add(_lift[u] + (_lift[v] - _lift[u]) * at);
                _tri.Add((v, u, m));
                _owner.Add(_owner[t]);
                _across.AddRange([-1, -1, t]);
                _across[3 * t + i] = n;
                Points.Add(m);
                _edges.Clear();
                _edges.AddRange(AllEdges());
                return true;
            }
            return false;
        }

        private void Relink(int t, int from, int to)
        {
            if (t < 0) return;
            for (int c = 0; c < 3; c++) if (_across[3 * t + c] == from) { _across[3 * t + c] = to; return; }
        }

        /// <summary>Puts the other side's point into the edge it lies on. False when it lies on one and that cannot be done.</summary>
        public bool Insert(Seam other, int theirs, double thin = 0.011)
        {
            P2 p = other.At(theirs);
            bool free = true;
            for (int k = 0; k < _edges.Count; k++)
            {
                var (t, i) = _edges[k];
                var (u, v) = Edge(t, i);
                if (p.ToSegment(At(u), At(v), out double at) > Near || at is <= 0 or >= 1) continue;
                int far = i == 0 ? _tri[t].A : i == 1 ? _tri[t].B : _tri[t].C;
                P2 on = P2.Lerp(At(u), At(v), at);
                Mm? place = null;
                foreach (var c in new[] { p, on, (p + on) * 0.5 })
                    if (Mm.From(c) is var to && Fine(_v[far], _v[u], to, thin) && Fine(_v[far], to, _v[v], thin) && !_v.Contains(to) && other.CanMove(theirs, to, thin)) { place = to; break; }
                if (place is not { } spot) { free = false; continue; }
                other.Move(theirs, spot, other._height[theirs], 0);
                int m = _v.Count, w = i == 0 ? _tri[t].A : i == 1 ? _tri[t].B : _tri[t].C, n = _tri.Count;
                _v.Add(spot);
                _height.Add(other._height[theirs]);
                _lift.Add(_lift[u] + (_lift[v] - _lift[u]) * at);
                Points.Add(m);
                // (w, u, v) becomes (w, u, m) and (w, m, v)
                int wu = _across[3 * t + (i + 2) % 3], vw = _across[3 * t + (i + 1) % 3];
                _tri[t] = (w, u, m);
                _tri.Add((w, m, v));
                _owner.Add(_owner[t]);
                (_across[3 * t], _across[3 * t + 1], _across[3 * t + 2]) = (-1, n, wu);
                _across.AddRange([-1, vw, t]);
                if (vw >= 0) for (int c = 0; c < 3; c++) if (_across[3 * vw + c] == t && Edge(vw, c) is var (x, y) && ((x == w && y == v) || (x == v && y == w))) _across[3 * vw + c] = n;
                _edges.Clear();
                _edges.AddRange(AllEdges());
                return true;
            }
            return free;
        }

        private IEnumerable<(int, int)> AllEdges()
        {
            var mine = Points.ToHashSet();
            for (int t = 0; t < _tri.Count; t++)
                for (int i = 0; i < 3; i++)
                    if (_across[3 * t + i] < 0 && Edge(t, i) is var (u, v) && mine.Contains(u) && mine.Contains(v)) yield return (t, i);
        }
    }
}
