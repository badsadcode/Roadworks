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

    private sealed record Part(Chain Chain, Structure Kind, double Rise, bool Track);

    /// <summary>A stretch of a chain that is all ground, all bridge or all tunnel.</summary>
    private sealed record Run(double From, double To, Structure Kind, double Rise);

    private static bool IsCut(Node n) => n.Id == "cut" && n.Kind == NodeKind.OpenEnd;
    private static Node Stop(Chain c, double s) => new() { Id = "cut", At = c.PointAt(s), Kind = NodeKind.OpenEnd };

    /// <param name="deck">The height of a bridge's surface near a spot, where the caller knows it; null, or null there: worked out here.</param>
    public static (List<Layer> Layers, List<Cut> Cuts) Split(Recipe recipe, List<Chain> roads, List<Chain> tracks, Func<double, double, double> ground, Func<double, double, double?>? deck, bool flat, List<string> remarks)
    {
        deck = Calm(deck);
        var cuts = new List<Cut>();
        int index = roads.Count + tracks.Count;
        var chains = roads.Select(c => (Chain: c, Track: false, Runs: RunsOf(c, roads, false, ground, deck, remarks))).Concat(tracks.Select(c => (Chain: c, Track: true, Runs: RunsOf(c, tracks, true, ground, deck, remarks)))).ToList();
        Align(chains);
        var parts = new List<Part>();
        foreach (var (c, track, runs) in chains) parts.AddRange(CutUp(c, track, runs, cuts, ref index));
        static List<Chain> Of(IEnumerable<Part> parts, bool track) => parts.Where(p => p.Track == track).Select(p => p.Chain).ToList();
        var onGround = parts.Where(p => p.Kind == Structure.Ground).ToList();
        var layers = new List<Layer>
        {
            new()
            {
                Name = "ground", Kind = LayerKind.Ground, Height = ground, Flat = flat, Chains = Of(onGround, false), Tracks = new(Of(onGround, true)),
                Areas = recipe.Areas, Crossings = recipe.Crossings, KerbDrops = recipe.KerbDrops, Driveways = ChainBuilder.Build(recipe, true),
            },
        };
        int n = 0;
        var bridges = parts.Where(p => p.Kind == Structure.Bridge).ToList();
        var pairs = SideBySide(bridges);
        var seams = new List<Approach.Seam>();
        foreach (var group in Connected(bridges, pairs))
        {
            var mine = pairs.Where(p => group.Contains(p.A)).Select(p => (p.A.Chain, p.B.Chain)).ToList();
            var profile = new Profile(group, 1, ground, deck, mine.Count > 0);
            foreach (var c in group.Select(p => p.Chain))
                foreach (var (node, s) in new[] { (c.From, 0.0), (c.To, c.Length) })
                    if (IsCut(node) && profile.Holds(c, s) && onGround.Find(p => p.Chain.From == node || p.Chain.To == node) is { } g)
                        seams.Add(new(g.Chain, g.Chain.From == node, profile.At));
            layers.Add(new()
            {
                Name = $"bridge_{++n}", Kind = LayerKind.Bridge, Chains = Of(group, false), Tracks = new(Of(group, true)), Pairs = mine,
                Height = profile.At,
            });
        }
        // where the caller knows a deck, the roads on the ground come to it
        if (seams.Count > 0) (layers[0].Height, layers[0].Flat) = (new Approach(seams, onGround.Select(p => p.Chain).ToList(), ground, deck!).At, false);
        n = 0;
        foreach (var group in Connected(parts.Where(p => p.Kind == Structure.Tunnel).ToList(), []))
        {
            n++;
            var height = new Profile(group, -1, ground, null, false);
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
            foreach (var g in Connected(open, [])) layers.Add(new() { Name = $"cutting_{n}_{++k}", Kind = LayerKind.Trench, Chains = g.Select(p => p.Chain).ToList(), Height = height.At });
            k = 0;
            foreach (var g in Connected(closed, [])) layers.Add(new() { Name = $"tunnel_{n}_{++k}", Kind = LayerKind.Tunnel, Chains = g.Select(p => p.Chain).ToList(), Height = height.At });
        }
        foreach (var l in layers) l.SeamPoints = cuts.SelectMany(c => c.Points).ToList();
        return (layers, cuts);
    }

    /// <summary>
    /// A game's decks come from a grid and from several bridges that meet, with small jumps: the mean over 3 m around takes
    /// those out. Heights that differ by more than a metre belong to another deck and do not count.
    /// </summary>
    private static Func<double, double, double?>? Calm(Func<double, double, double?>? deck)
    {
        if (deck == null) return null;
        var around = new[] { 1.5, 3 }.SelectMany(r => Enumerable.Range(0, 8).Select(i => Shapes.Turn(new(r, 0), i * Math.PI / 4))).ToArray();
        return (x, z) =>
        {
            if (deck(x, z) is not { } own || !double.IsFinite(own)) return null;
            double sum = own;
            int n = 1;
            foreach (var o in around) if (deck(x + o.X, z + o.Z) is { } h && Math.Abs(h - own) < 1) { sum += h; n++; }
            return sum / n;
        };
    }

    // ---- bridges that run side by side (D20)

    /// <summary>Edges closer than this belong on one deck, metres.</summary>
    internal const double SameDeck = 2.2;
    /// <summary>Two bridges that begin within this distance of each other, along the road, begin on one line.</summary>
    private const double SameStart = 15;

    private static int LevelAt(Chain c, double s) => c.SectionAt(s).Road.Layer ?? 1;

    /// <summary>How far out everything beside the chain goes, from its middle.</summary>
    private static double Reach(Chain c, double s, bool right) => c.Half(s) + c.Edge(s, right).Outermost;

    /// <summary>The nearest place on another chain, and the gap between what lies beside the two; null when they do not run alongside there.</summary>
    internal static (double At, double Gap)? Beside(Chain a, double s, Chain b)
    {
        P2 p = a.PointAt(s), d = a.DirectionAt(s);
        double least = double.MaxValue, at = 0;
        int segment = 0;
        for (int i = 0; i + 1 < b.Points.Count; i++)
        {
            double far = p.ToSegment(b.Points[i], b.Points[i + 1], out double t);
            if (far >= least) continue;
            least = far; segment = i; at = b.At[i] + t * (b.At[i + 1] - b.At[i]);
        }
        P2 e = (b.Points[segment + 1] - b.Points[segment]).Unit(), to = b.PointAt(at) - p;
        if (Math.Abs(P2.Dot(d, e)) < 0.95 || (least > 0.5 && Math.Abs(P2.Dot(to, d)) > 0.3 * least)) return null;
        double gap = least - Reach(a, s, P2.Cross(d, to) > 0) - Reach(b, at, P2.Cross(e, -to) > 0);
        return (at, gap);
    }

    private static (P2 Min, P2 Max) Box(Chain c) => (new(c.Points.Min(p => p.X), c.Points.Min(p => p.Z)), new(c.Points.Max(p => p.X), c.Points.Max(p => p.Z)));
    private static bool CloseBy((P2 Min, P2 Max) a, (P2 Min, P2 Max) b, double room) => a.Min.X < b.Max.X + room && b.Min.X < a.Max.X + room && a.Min.Z < b.Max.Z + room && b.Min.Z < a.Max.Z + room;

    private static List<(Part A, Part B)> SideBySide(List<Part> bridges)
    {
        var pairs = new List<(Part, Part)>();
        var boxes = bridges.Select(p => Box(p.Chain)).ToList();
        for (int i = 0; i < bridges.Count; i++)
            for (int j = 0; j < bridges.Count; j++)
            {
                var (a, b) = (bridges[i].Chain, bridges[j].Chain);
                // every pair once, from the shorter one
                if (i == j || a.Length > b.Length || (a.Length == b.Length && i > j) || !CloseBy(boxes[i], boxes[j], 60)) continue;
                int n = Math.Max(2, (int)Math.Ceiling(a.Length / 2));
                double along = Enumerable.Range(0, n).Count(k => (k + 0.5) / n * a.Length is var s && Beside(a, s, b) is { } q && q.Gap < SameDeck && LevelAt(a, s) == LevelAt(b, q.At)) * a.Length / n;
                if (along >= Math.Min(12, a.Length / 2)) pairs.Add((bridges[i], bridges[j]));
            }
        return pairs;
    }

    /// <summary>
    /// Bridges side by side that begin at about the same place are cut along one line, so that their common deck has one
    /// straight end: the line of the widest road, which the others then follow.
    /// </summary>
    private static void Align(List<(Chain Chain, bool Track, List<Run> Runs)> chains)
    {
        var ends = new List<(int Chain, int Run, bool Up)>(); // Up: the bridge follows after it
        for (int c = 0; c < chains.Count; c++)
            for (int i = 0; i + 1 < chains[c].Runs.Count; i++)
                switch (chains[c].Runs[i].Kind, chains[c].Runs[i + 1].Kind)
                {
                    case (Structure.Ground, Structure.Bridge): ends.Add((c, i, true)); break;
                    case (Structure.Bridge, Structure.Ground): ends.Add((c, i, false)); break;
                }
        double AtOf((int Chain, int Run, bool Up) e) => chains[e.Chain].Runs[e.Run].To;
        // the widest first; a track never leads a road
        ends = ends.OrderBy(e => chains[e.Chain].Track).ThenByDescending(e => Math.Round(chains[e.Chain].Chain.Half(AtOf(e)), 3)).ThenBy(e => e.Chain).ThenBy(e => e.Run).ToList();
        var done = new HashSet<(int, int)>();
        foreach (var first in ends)
        {
            if (!done.Add((first.Chain, first.Run))) continue;
            var lead = chains[first.Chain].Chain;
            P2 at = lead.PointAt(AtOf(first)), across = lead.Across(AtOf(first)).Unit(), way = new(across.Z, -across.X);
            // neighbours of neighbours as well
            var group = new List<(int Chain, int Run, bool Up)> { first };
            for (int g = 0; g < group.Count; g++)
                foreach (var e in ends)
                {
                    var (c, _, runs) = chains[e.Chain];
                    var other = chains[group[g].Chain].Chain;
                    double mine = AtOf(e), its = AtOf(group[g]);
                    if (done.Contains((e.Chain, e.Run)) || c == other || P2.Distance(c.PointAt(mine), other.PointAt(its)) > 40) continue;
                    if (LevelAt(c, mine + (e.Up ? 0.01 : -0.01)) != LevelAt(other, its + (group[g].Up ? 0.01 : -0.01))) continue;
                    // both must go up the same way
                    if (P2.Dot(c.DirectionAt(mine) * (e.Up ? 1 : -1), other.DirectionAt(its) * (group[g].Up ? 1 : -1)) < 0.95) continue;
                    if ((Beside(c, mine, other) ?? Beside(other, its, c)) is not { Gap: < SameDeck }) continue;
                    if (OnLine(c, mine) is not { } s || s < runs[e.Run].From + 6 || s > runs[e.Run + 1].To - 6) continue;
                    done.Add((e.Chain, e.Run));
                    group.Add(e);
                    (runs[e.Run], runs[e.Run + 1]) = (runs[e.Run] with { To = s }, runs[e.Run + 1] with { From = s });
                    // cut at a slant, so that the cut lies on the line; not when a bend is so near that the slant would reach past it
                    double dot = P2.Dot(across, c.DirectionAt(s).Right), reach = Math.Max(Reach(c, s, true), Reach(c, s, false)) + 0.5;
                    double bend = c.At.Where(q => Math.Abs(q - s) > 1e-6).Min(q => Math.Abs(q - s));
                    if (Math.Abs(dot) > 0.9 && reach * Math.Sqrt(Math.Max(0, 1 / (dot * dot) - 1)) < 0.7 * bend) c.Slant(s, across * (1 / dot));
                }

            // where a chain crosses the line, near a place
            double? OnLine(Chain c, double near)
            {
                double? best = null;
                for (int k = 0; k + 1 < c.Points.Count; k++)
                {
                    double p = P2.Dot(c.Points[k] - at, way), q = P2.Dot(c.Points[k + 1] - at, way);
                    if (p > 0 == q > 0) continue;
                    double s = c.At[k] + p / (p - q) * (c.At[k + 1] - c.At[k]);
                    // a place hardly off a point of the line is that point: a stretch of a millimetre is no use to anybody
                    if (s - c.At[k] < 0.02) s = c.At[k]; else if (c.At[k + 1] - s < 0.02) s = c.At[k + 1];
                    if (Math.Abs(s - near) < SameStart && (best == null || Math.Abs(s - near) < Math.Abs(best.Value - near))) best = s;
                }
                return best;
            }
        }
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

    /// <summary>What becomes of a chain: which stretches stay on the ground, which are bridges and tunnels.</summary>
    private static List<Run> RunsOf(Chain c, List<Chain> all, bool track, Func<double, double, double> ground, Func<double, double, double?>? deck, List<string> remarks)
    {
        if (c.Sections.All(s => s.Road.Structure == Structure.Ground)) return [new(0, c.Length, Structure.Ground, 0)];
        var runs = c.Sections.Select(s => new Run(s.Start, s.End, s.Road.Structure, s.Road.Structure == Structure.Ground ? 0 : s.Road.Rise ?? 6.5)).ToList();
        Merge();
        // at a junction with roads on the ground, the first metres stay on the ground as well
        for (int i = 0; i < runs.Count; i++)
        {
            var (from, to, kind, rise) = runs[i];
            if (kind == Structure.Ground) continue;
            double a = i == 0 ? Solid(Keep(c.From, true), k => from + k) : 0, b = i == runs.Count - 1 ? Solid(Keep(c.To, false), k => to - k) : 0;
            if (to - from - a - b < 12)
            {
                remarks.Add($"{(track ? "Track" : "Road")} \"{c.SectionAt((from + to) / 2).Road.Id}\" is too short to be a {kind.ToString().ToLowerInvariant()}; it stays on the ground.");
                runs[i] = new(from, to, Structure.Ground, 0);
                continue;
            }
            runs[i] = new(from + a, to - b, kind, rise);
            if (b > 0) runs.Insert(i + 1, new(to - b, to, Structure.Ground, 0));
            if (a > 0) runs.Insert(i++, new(from, from + a, Structure.Ground, 0));
        }
        Merge();
        return runs;

        void Merge()
        {
            for (int i = 0; i + 1 < runs.Count;)
                if (runs[i].Kind != runs[i + 1].Kind) i++;
                else { runs[i] = new(runs[i].From, runs[i + 1].To, runs[i].Kind, Math.Max(runs[i].Rise, runs[i + 1].Rise)); runs.RemoveAt(i + 1); }
        }

        // where the deck is known and the ground is already far below it, the bridge begins nearer to the junction: what runs below may run there too
        double Solid(double keep, Func<double, double> at)
        {
            if (deck == null || keep == 0) return keep;
            double k = keep;
            while (k > keep / 2 && c.PointAt(Math.Clamp(at(k), 0, c.Length)) is var p && deck(p.X, p.Z) is { } h && h - ground(p.X, p.Z) > 1) k -= 0.5;
            return Math.Max(k, keep / 2);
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

    private static List<Part> CutUp(Chain c, bool track, List<Run> runs, List<Cut> cuts, ref int index)
    {
        if (runs.Count == 1) return [new(c, runs[0].Kind, runs[0].Rise, track)];
        var parts = new List<Part>();
        var before = c.From;
        for (int i = 0; i < runs.Count; i++)
        {
            var after = i == runs.Count - 1 ? c.To : Stop(c, runs[i].To);
            parts.Add(new(c.Slice(index++, runs[i].From, runs[i].To, before, after), runs[i].Kind, runs[i].Rise, track));
            if (i + 1 < runs.Count) cuts.Add(LineAt(c, runs[i].To));
            before = after;
        }
        return parts;
    }

    /// <summary>Groups of parts that hang together at junctions of their own, or lie side by side.</summary>
    private static List<List<Part>> Connected(List<Part> parts, List<(Part A, Part B)> pairs)
    {
        var groups = new List<List<Part>>();
        foreach (var p in parts)
        {
            var mine = groups.Where(g => g.Any(q => Ends(q).Intersect(Ends(p)).Any() || pairs.Contains((p, q)) || pairs.Contains((q, p)))).ToList();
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
    /// Where the caller knows how high the deck is, that counts instead. The only thing added is what brings the deck to
    /// the ground's height at its ends, where the two may differ a little (D21).
    /// </summary>
    private sealed class Profile
    {
        private readonly List<double> _ends = [];
        private readonly Dictionary<Chain, (double[] Start, double[] End)> _far = [];
        private readonly Grid<(Chain Chain, int Segment)> _grid = new(16);
        private readonly List<Chain> _chains;
        private readonly double _rise, _middle;
        private readonly Func<double, double, double> _ground;
        private readonly bool _shared;
        /// <summary>The deck's own height along each chain, at even distances, for chains where it is known.</summary>
        private readonly Dictionary<Chain, double[]> _known = [];
        /// <summary>For each end: how much higher the ground is than the known deck, over which length that fades, and whether the bridge meets the ground there.</summary>
        private readonly List<(double Off, double Over, bool Meets)> _fade = [];

        /// <summary>For each end, whether the deck's height is known just there.</summary>
        private readonly List<bool> _held = [];
        private readonly Dictionary<(Chain, bool), bool> _holds = [];

        /// <summary>Whether the height at this end of a chain is the caller's own, so that the ground has to come to it and not the other way round.</summary>
        public bool Holds(Chain c, double s) => _holds.GetValueOrDefault((c, s == 0));

        /// <param name="shared">Several roads side by side on one deck: between them the height runs over from one to the other.</param>
        public Profile(List<Part> parts, int sign, Func<double, double, double> ground, Func<double, double, double?>? deck, bool shared)
        {
            _ground = ground;
            _shared = shared;
            _chains = parts.Select(p => p.Chain).ToList();
            _rise = parts.Max(p => p.Rise) * sign;
            if (deck != null) foreach (var c in _chains) if (Ask(c, deck) is { } h) _known[c] = h;
            var ends = new List<Node>();
            foreach (var c in _chains)
                foreach (var (n, cut, s) in new[] { (c.From, c.CutStart, 0.0), (c.To, c.CutEnd, c.Length) })
                {
                    if (!cut) continue;
                    ends.Add(n);
                    var p = c.PointAt(s);
                    _ends.Add(ground(p.X, p.Z));
                    // where only the map ends, a bridge whose height is known stays up; where it meets a road on the ground, that road comes to it
                    _fade.Add((_known.ContainsKey(c) && IsCut(n) ? _ends[^1] - Known(c, s) : 0, 1, IsCut(n) || !_known.ContainsKey(c)));
                    _held.Add(IsCut(n) && Enumerable.Range(0, 4).Any(i => c.PointAt(Math.Abs(s - Math.Min(i, c.Length))) is var q && deck?.Invoke(q.X, q.Z) is { } y && double.IsFinite(y)));
                }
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
            // where the deck's height is known it stays. A road it is not known for goes by a neighbour on the same deck
            int number = 0;
            foreach (var c in _chains)
                foreach (var (cut, s) in new[] { (c.CutStart, 0.0), (c.CutEnd, c.Length) })
                {
                    if (!cut) continue;
                    var p = c.PointAt(s);
                    int e = number++;
                    bool holds = _held[e] || (_shared && !_known.ContainsKey(c) && IsCut(ends[e]) && _grid.In(p, p).ToList().Exists(f => _known.ContainsKey(f.Chain)));
                    _holds[(c, s == 0)] = holds;
                    if (holds) _fade[e] = (0, 1, false);
                }
            // the difference fades slowly enough to be no hump: four centimetres a metre at most, where there is room, but it ends somewhere
            for (int e = 0; e < _fade.Count; e++)
            {
                double room = double.PositiveInfinity;
                for (int o = 0; o < ends.Count; o++)
                    foreach (var c in _chains)
                        if (o != e && (c.From == ends[o] || c.To == ends[o])) room = Math.Min(room, c.From == ends[o] ? _far[c].Start[e] : _far[c].End[e]);
                _fade[e] = _fade[e] with { Over = Math.Max(1, Math.Min(Math.Clamp(Math.Abs(_fade[e].Off) * 1.5 / 0.04, 10, Approach.LongestRamp), room / 2)) };
            }
            _middle = _ends.Count == 0 ? 1 : Math.Max(1, _chains.Max(c => Enumerable.Range(0, 41).Max(i => Enumerable.Range(0, _ends.Count).Min(e => Far(c, c.Length * i / 40, e)))));
        }

        /// <summary>Asks for the deck's height every metre. Gaps are bridged in a straight line; null when nothing at all is known.</summary>
        private static double[]? Ask(Chain c, Func<double, double, double?> deck)
        {
            int n = Math.Max(1, (int)Math.Ceiling(c.Length)), last = -1;
            var h = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                var p = c.PointAt(c.Length * i / n);
                if (deck(p.X, p.Z) is not { } y || !double.IsFinite(y)) continue;
                h[i] = y;
                for (int k = last + 1; k < i; k++) h[k] = last < 0 ? y : h[last] + (y - h[last]) * (k - last) / (i - last);
                last = i;
            }
            if (last < 0) return null;
            for (int k = last + 1; k <= n; k++) h[k] = h[last];
            return h;
        }

        private double Known(Chain c, double s)
        {
            var h = _known[c];
            double at = Math.Clamp(s / c.Length, 0, 1) * (h.Length - 1);
            int i = Math.Min((int)at, h.Length - 2);
            return h[i] + (h[i + 1] - h[i]) * (at - i);
        }

        private double Far(Chain c, double s, int e) => Math.Min(_far[c].Start[e] + s, _far[c].End[e] + c.Length - s);

        private bool Floats(Chain c) => _far[c].Start.All(double.IsInfinity);

        private double Along(Chain c, double s)
        {
            if (_known.ContainsKey(c))
            {
                double h = Known(c, s);
                for (int e = 0; e < _ends.Count; e++)
                    if (_fade[e].Off != 0 && 1 - Far(c, s, e) / _fade[e].Over is > 0 and var u) h += _fade[e].Off * u * u * (3 - 2 * u);
                return h;
            }
            if (Floats(c)) { var p = c.PointAt(s); return _ground(p.X, p.Z) + _rise; }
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
            var found = new List<(Chain Chain, double Far, double S)>();
            void Try(Chain c, int i)
            {
                double d = p.ToSegment(c.Points[i], c.Points[i + 1], out double t), s = c.At[i] + t * (c.At[i + 1] - c.At[i]);
                int k = found.FindIndex(f => f.Chain == c);
                if (k < 0) found.Add((c, d, s)); else if (d < found[k].Far) found[k] = (c, d, s);
            }
            foreach (var (c, i) in _grid.In(p, p)) Try(c, i);
            if (found.Count == 0) foreach (var c in _chains) for (int i = 0; i + 1 < c.Points.Count; i++) Try(c, i);
            // a road whose height the game does not know follows a neighbour whose height it does
            if (_known.Count > 0 && found.Any(f => _known.ContainsKey(f.Chain))) found.RemoveAll(f => !_known.ContainsKey(f.Chain));
            // and one that comes down to the ground nowhere follows a neighbour that does
            else if (_shared && found.Any(f => !Floats(f.Chain))) found.RemoveAll(f => Floats(f.Chain));
            if (!_shared || found.Count == 1) { var (c, _, s) = found.MinBy(f => f.Far); return Of(c, s); }
            double sum = 0, weight = 0;
            foreach (var (c, d, s) in found) { double w = 1 / (d * d + 0.25); sum += w * Of(c, s); weight += w; }
            return sum / weight;

            double Of(Chain chain, double s)
            {
                double h = Along(chain, s);
                // a deck is level across, the ground is not: near its ends the deck leans into the ground's slope
                for (int e = 0; e < _ends.Count; e++)
                    if (_fade[e].Meets && 1 - Far(chain, s, e) / 15 is > 0 and var lean) { var c = chain.PointAt(s); h += (_ground(x, z) - _ground(c.X, c.Z)) * lean; }
                return h;
            }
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
        // matching can merge a bed's point into a raised one beside it: the bed stays low
        foreach (var p in plans) Lower(p);
    }

    /// <summary>Everything comes down to a track's bed: no step beside the rails.</summary>
    private static void Lower(Plan plan)
    {
        var lift = (List<double>)plan.Lift;
        for (int t = 0; t < plan.Triangles.Count; t++)
            if (plan.Owner[t].Kind == Kind.Track) { var (a, b, c) = plan.Triangles[t]; lift[a] = lift[b] = lift[c] = 0; }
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
