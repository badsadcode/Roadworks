using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

internal enum LayerKind { Ground, Bridge, Trench, Tunnel }

/// <summary>What lies on one sheet: the ground with everything on it, or one bridge, cutting or tunnel (D15).</summary>
internal sealed class Layer
{
    public required string Name { get; init; }
    public required LayerKind Kind { get; init; }
    public required List<Chain> Chains { get; init; }
    public required Func<double, double, double> Height { get; set; }
    public bool Flat { get; set; }
    public Tracks Tracks { get; init; } = new([]);
    /// <summary>Roads and tracks that run side by side on one deck.</summary>
    public List<(Chain A, Chain B)> Pairs { get; init; } = [];
    public List<Area> Areas { get; init; } = [];
    public List<Crossing> Crossings { get; init; } = [];
    public List<KerbDrop> KerbDrops { get; init; } = [];
    public List<Chain> Driveways { get; init; } = [];
    /// <summary>The points of every seam in the network; each layer uses those it comes by.</summary>
    public List<P2> SeamPoints { get; set; } = [];
    public List<Node> Nodes => Chains.SelectMany(c => new[] { c.From, c.To }).Distinct().ToList();
}

/// <summary>A crossing in its place on a chain.</summary>
internal sealed record PlacedCrossing(Chain Chain, double From, double To, bool Stripes);

/// <summary>Plans one layer: draws the claims (who wants which ground) and has <see cref="Divider"/> settle them.</summary>
internal sealed class Planner
{
    public List<Chain> Chains { get; }
    public Rim Rim { get; }
    public Plan Plan { get; }
    public List<PlacedCrossing> Crossings { get; } = [];
    public List<string> Remarks { get; } = [];
    public List<(Area Area, Region Shape)> Areas { get; } = [];
    private readonly Layer _layer;
    private readonly BuildOptions _options;
    private readonly List<KerbLine> _kerbLines;
    private readonly double _height;
    private readonly Grid<(Chain Chain, int Segment)> _near = new(16);

    /// <summary>Which surface runs on through a junction of unlike roads: the first of these.</summary>
    private static readonly Surface[] Rank = [Surface.Asphalt, Surface.Concrete, Surface.Cobble, Surface.Paving, Surface.Gravel, Surface.Dirt, Surface.Grass];

    public Planner(Layer layer, IReadOnlyDictionary<string, Track> tracks, BuildOptions options)
    {
        _layer = layer;
        _options = options;
        Chains = layer.Chains;
        _height = layer.Areas.Count > 0 ? layer.Areas[0].Height : 0.15;
        var (road, roadPieces) = Carriageway.Build(layer.Nodes, Chains);
        Rim = new Rim(road, Chains, layer.Kind == LayerKind.Bridge);
        foreach (var c in Chains)
            for (int i = 0; i + 1 < c.Points.Count; i++)
            {
                P2 a = c.Points[i], b = c.Points[i + 1];
                _near.Add(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)), new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z)), (c, i));
            }
        var pins = new List<(P2, P2)>();
        _kerbLines = Rim.KerbLines(Drops(), pins);

        var claims = new List<Claim>();
        static Region Sum(IEnumerable<Region> r) => Shapes.Union(r.ToArray());
        // paving that covers the roads on it
        foreach (var a in layer.Areas) Areas.Add((a, Shapes.Outline(a.Outline)));
        foreach (var g in Areas.Where(a => a.Area.OverRoads).GroupBy(a => GroundOf(a.Area)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Surface)) claims.Add(new(g.Key, Sum(g.Select(a => a.Shape))));
        // on the carriageway
        var islands = layer.Nodes.Where(n => n.Kind == NodeKind.Roundabout).ToList();
        const double islandKerb = 0.2, islandHeight = 0.15;
        Region Islands(double less) => Shapes.Union(islands.Select(n => Shapes.Disc(n.At, (n.Roundabout ?? new()).IslandRadius - less)));
        if (islands.Count > 0)
        {
            claims.Add(new(new(Kind.Island, Surface.Grass), Islands(islandKerb), true));
            claims.Add(new(new(Kind.Kerb, Surface.Concrete), Islands(0), true));
            AddKerbLines(claims[^1].Shape, islandHeight);
        }
        Medians(claims, AddKerbLines);
        claims.Add(new(new(Kind.BikeLane, Surface.Asphalt), Shapes.Union(Rim.BikeLanes()), true));
        foreach (var (surface, pieces) in Paint().OrderBy(q => q.Key)) claims.Add(new(new(Kind.Carriageway, surface), Shapes.Union(pieces), true));
        var whole = new Claim(new(Kind.Carriageway, Surface.Asphalt), road, Undecided: true);
        claims.Add(whole);

        // the strips beside it, from the inside out; each is united on its own, several at a time, in a fixed order
        var strips = new[] { (Rim.Layer.Shoulder, Kind.Shoulder), (Rim.Layer.Kerb, Kind.Kerb), (Rim.Layer.Verge, Kind.Verge), (Rim.Layer.Pavement, Kind.Pavement), (Rim.Layer.Parapet, Kind.Parapet) }
            .SelectMany(l => Rim.Strips(l.Item1).OrderBy(q => q.Key).Select(q => (Kind: l.Item2, Surface: q.Key, Pieces: q.Value))).ToList();
        // strips, driveways and parking know nothing of each other: all three at the same time
        List<Claim> rim = [], drives = [], beside = [], behind = [];
        List<P2[]> parked = [];
        var ways = new SortedDictionary<Surface, List<P2[]>>();
        Shapes.Together(() => rim = Strips(), () => drives = Driveways(), Parking);
        var everything = roadPieces.Concat(strips.SelectMany(q => q.Pieces)).Concat(ways.SelectMany(w => w.Value)).Concat(parked).ToList();

        List<Claim> Strips() => Shapes.Each(strips, q =>
        {
            // a slit of pavement between two verges is too narrow to be anything; slits further out are closed below
            if (q.Kind == Kind.Verge) q.Pieces.AddRange(Shapes.Pockets(q.Pieces, 0.25, 0));
            return new Claim(new(q.Kind, q.Kind is Kind.Kerb or Kind.Parapet ? Surface.Concrete : q.Surface), Shapes.Union(q.Pieces));
        }).ToList();

        // driveways: under the streets and their pavements, over everything else
        List<Claim> Driveways()
        {
            foreach (var c in layer.Driveways)
                foreach (var q in c.Sections)
                {
                    if (!ways.TryGetValue(q.Type.Surface, out var l)) ways[q.Type.Surface] = l = [];
                    c.Strip(l, q.Start, q.End, c.Half, t => -c.Half(t));
                }
            return ways.Select(w =>
            {
                w.Value.AddRange(Shapes.Pockets([.. w.Value], 1.5, 1));
                return new Claim(new(Kind.Carriageway, w.Key), Shapes.Union(w.Value));
            }).ToList();
        }

        // parking beside a street: no kerb in front of it, kerb and pavement behind it
        void Parking()
        {
            var roadsNear = Boxes(Areas.Any(a => a.Area.OpenToRoad) ? roadPieces : []);
            foreach (var g in Areas.Where(a => a.Area is { Kind: AreaKind.CarPark, OpenToRoad: true }).GroupBy(a => GroundOf(a.Area)).OrderBy(g => g.Key.Surface))
            {
                var shape = Shapes.Union(Shapes.Each(g.ToList(), a => Grown(a.Area, a.Shape, roadsNear)));
                beside.Add(new(g.Key, shape));
                double kerb = g.Max(a => a.Area.Kerb);
                if (kerb == 0) continue;
                var rim1 = Shapes.Grow(shape, kerb);
                AddKerbLines(shape, _height);
                beside.Add(new(new(Kind.Kerb, Surface.Concrete), rim1));
                behind.Add(new(new(Kind.Pavement, Surface.Paving), Shapes.Grow(shape, kerb + 1.8)));
                parked.AddRange(behind[^1].Shape.Rings.Where(r => P2.Area(r) > 0).Select(r => r.ToArray()));
            }
        }
        Areas.RemoveAll(a => a.Area is { Kind: AreaKind.CarPark, OpenToRoad: true });

        // areas give way to the streets. A square takes the place of verges and pavements on it, which would be odd there
        var squares = new List<Claim>();
        var last = new List<Claim>();
        var allNear = Boxes(Areas.Count > 0 ? everything : []);
        var grown = Shapes.Each(Areas, a => Grown(a.Area, a.Shape, allNear));
        for (int i = 0; i < Areas.Count; i++) Areas[i] = (Areas[i].Area, grown[i]);
        foreach (var (area, shape) in Areas)
            if (area.Kind != AreaKind.CarPark) AddKerbLines(shape, area.Height);
        foreach (var g in Areas.Where(a => !a.Area.OverRoads).GroupBy(a => GroundOf(a.Area)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Surface))
        {
            var shape = Sum(g.Select(a => a.Shape));
            if (g.Key.Kind == Kind.Square) squares.Add(new(g.Key, shape));
            else if (g.Key.Kind == Kind.Green) last.Add(new(g.Key, shape));
            else
            {
                var edge = Sum(g.Where(a => a.Area.Kerb > 0).Select(a => Shapes.Without(a.Shape, Shapes.Grow(a.Shape, -a.Area.Kerb))));
                AddKerbLines(shape, _height);
                // where a road leads in, the car park takes the place of that road's own kerb and pavement
                var mouths = Sum(g.Select(Mouth));
                if (!mouths.IsEmpty)
                {
                    claims.Add(new(new(Kind.Kerb, Surface.Concrete), Shapes.Common(edge, mouths)));
                    claims.Add(new(g.Key, mouths));
                }
                last.Insert(0, new(new(Kind.Kerb, Surface.Concrete), edge));
                last.Insert(1, new(g.Key, shape));
            }
        }
        var paved = Boxed(Areas.Where(a => a.Area.Kind == AreaKind.Square).Select(a => a.Shape));
        var (beds, bedPieces) = layer.Tracks.Beds(id => tracks[id], p => paved.In(p, p).ToList().Exists(r => Shapes.Holds(r, p)), pins);
        everything.AddRange(bedPieces);
        claims.AddRange(beside);
        claims.AddRange(rim.Where(c => c.Ground.Kind is Kind.Shoulder or Kind.Kerb));
        claims.AddRange(squares);
        claims.AddRange(rim.Where(c => c.Ground.Kind is Kind.Verge or Kind.Pavement));
        if (layer.Pairs.Count > 0) claims.Add(new(new(Kind.Median, Surface.Concrete), Between(layer.Pairs), Undecided: true));
        claims.AddRange(rim.Where(c => c.Ground.Kind == Kind.Parapet));
        if (layer.Kind == LayerKind.Bridge && layer.Tracks.Chains.Count > 0)
        {
            var edge = new List<P2[]>();
            foreach (var c in layer.Tracks.Chains) c.Strip(edge, 0, c.Length, s => -c.Half(s) - Rim.ParapetWidth, s => c.Half(s) + Rim.ParapetWidth);
            claims.Add(new(new(Kind.Parapet, Surface.Concrete), Shapes.Union(edge)));
        }
        claims.AddRange(beds);
        claims.AddRange(drives);
        claims.AddRange(behind);
        claims.AddRange(last);
        everything.AddRange(Areas.SelectMany(a => a.Shape.Rings).Where(r => P2.Area(r) > 0).Select(r => r.ToArray()));
        claims.Add(new(default, Shapes.Union(Shapes.Pockets(everything, 0.3, 2)), Undecided: true));

        claims = claims.Where(c => c == whole || !c.Shape.IsEmpty).ToList();
        var d = Divider.Divide(claims, claims.IndexOf(whole), options.Deviation, !options.Kerbs, BendsAt, Decide, pins, layer.SeamPoints);
        Plan = Finish(d);

        void AddKerbLines(Region r, double height)
        {
            foreach (var ring in r.Rings)
                for (int i = 0; i < ring.Count; i++) _kerbLines.Add(new(ring[i], ring[(i + 1) % ring.Count], height, height, 0, 0));
        }
    }

    private static Ground GroundOf(Area a) => new(a.Kind switch { AreaKind.Square => Kind.Square, AreaKind.CarPark => Kind.CarPark, _ => Kind.Green }, a.Made);

    private static Grid<Region> Boxed(IEnumerable<Region> shapes)
    {
        var grid = new Grid<Region>(40);
        foreach (var r in shapes)
            if (r.Rings.SelectMany(q => q).ToList() is { Count: > 0 } p) grid.Add(new P2(p.Min(q => q.X), p.Min(q => q.Z)), new P2(p.Max(q => q.X), p.Max(q => q.Z)), r);
        return grid;
    }

    /// <summary>The deck between roads and tracks that run side by side: from the middle of one to the middle of the other, under everything else.</summary>
    private static Region Between(List<(Chain A, Chain B)> pairs)
    {
        var pieces = new List<P2[]>();
        foreach (var (a, b) in pairs)
        {
            int n = Math.Max(2, (int)Math.Ceiling(a.Length / 3));
            var at = Enumerable.Range(0, n + 1).Select(i => a.Length * i / n).Concat(a.At).Distinct().Order().ToList();
            (P2 A, P2 B)? last = null;
            var ribbon = new Shapes.Ribbon(pieces);
            foreach (double s in at)
            {
                (P2 A, P2 B)? now = null;
                if (Structures.Beside(a, s, b) is { Gap: < Structures.SameDeck } q)
                {
                    double t = q.At;
                    // both end on one line where they were cut along one
                    if (s == 0 || s == a.Length) { if (t < 4) t = 0; else if (t > b.Length - 4) t = b.Length; }
                    now = (a.PointAt(s), b.PointAt(t));
                }
                if (last is { } l && now is { } m) ribbon.Add(l.A, l.B, m.A, m.B);
                last = now;
            }
            ribbon.Flush();
        }
        return Shapes.Union(pieces);
    }

    private static Grid<P2[]> Boxes(List<P2[]> pieces)
    {
        var grid = new Grid<P2[]>(40);
        foreach (var q in pieces) grid.Add(new P2(q.Min(p => p.X), q.Min(p => p.Z)), new P2(q.Max(p => p.X), q.Max(p => p.Z)), q);
        return grid;
    }

    /// <summary>The area with the gaps closed that separate it from the streets beside it.</summary>
    private static Region Grown(Area area, Region shape, Grid<P2[]> streets)
    {
        if (area.Join <= 0 || shape.IsEmpty) return shape;
        var corners = shape.Rings.SelectMany(r => r).ToList();
        var near = streets.In(new P2(corners.Min(p => p.X) - 8, corners.Min(p => p.Z) - 8), new P2(corners.Max(p => p.X) + 8, corners.Max(p => p.Z) + 8)).ToList();
        if (near.Count == 0) return shape;
        var own = shape.Rings.Where(r => P2.Area(r) > 0).Select(r => r.ToArray()).ToList();
        // only gaps that touch the area: the streets' own corners are none of its business
        bool Touches(P2[] gap) => gap.Any(p => own.Any(r => Enumerable.Range(0, r.Length).Any(i => p.ToSegment(r[i], r[(i + 1) % r.Length], out _) < 0.02)));
        var mine = Shapes.Pockets([.. near, .. own], area.Join / 2, 0).Where(Touches).ToList();
        return mine.Count == 0 ? shape : Shapes.Union(shape, Shapes.Union(mine));
    }

    /// <summary>The part of a car park where roads that end in it come in, as wide as those roads with everything beside them.</summary>
    private Region Mouth((Area Area, Region Shape) a)
    {
        var parts = new List<Region>();
        foreach (var c in Chains)
        {
            if (!Shapes.Holds(a.Shape, c.From.At) && !Shapes.Holds(a.Shape, c.To.At)) continue;
            var pieces = new List<P2[]>();
            c.Strip(pieces, 0, c.Length, s => -c.Half(s), c.Half);
            double reach = c.Sections.Max(s => Math.Max(Edging.Of(s.Side(true)).Outermost, Edging.Of(s.Side(false)).Outermost)) + 0.6;
            var inside = Shapes.Common(Shapes.Union(pieces), a.Shape);
            if (!inside.IsEmpty) parts.Add(Shapes.Common(Shapes.Grow(inside, reach), a.Shape));
        }
        return Shapes.Union(parts.ToArray());
    }

    // ---- crossings and lowered kerbs

    private (Chain Chain, double At, double Off)? Nearest(P2 p, double reach)
    {
        (Chain, double, double)? best = null;
        double least = reach;
        for (double r = Math.Min(reach, 12); ; r = Math.Min(reach, r * 5))
        {
            foreach (var (c, i) in _near.In(p - new P2(r, r), p + new P2(r, r)))
            {
                double d = p.ToSegment(c.Points[i], c.Points[i + 1], out double t);
                if (d >= least - 1e-9) continue;
                least = d;
                best = (c, c.At[i] + t * (c.At[i + 1] - c.At[i]), P2.Cross(c.Points[i + 1] - c.Points[i], p - c.Points[i]));
            }
            if (least <= r || r >= reach) return best;
        }
    }

    private List<Drop> Drops()
    {
        var drops = new List<Drop>();
        foreach (var x in _layer.Crossings)
        {
            string where = FormattableString.Invariant($"({x.At.X:0.#}, {x.At.Z:0.#})");
            if (Nearest(x.At, 25) is not { } n) { Remarks.Add($"The crossing at {where} has no road nearby."); continue; }
            var (c, at, _) = n;
            // into the nearest stretch free of junctions that has room for it
            double half = x.Width / 2, need = half + 0.6;
            var free = Rim.Free(c).Where(f => f.To - f.From > 2 * need).Select(f => Math.Clamp(at, f.From + need, f.To - need)).OrderBy(s => Math.Abs(s - at)).ToList();
            if (free.Count == 0 || Math.Abs(free[0] - at) > 30) { Remarks.Add($"No room for the crossing at {where}."); continue; }
            double s = free[0];
            if (Crossings.Any(o => o.Chain == c && s + half + 1 > o.From && s - half - 1 < o.To)) continue; // mapped twice
            Crossings.Add(new(c, s - half, s + half, x.Stripes));
            foreach (bool right in new[] { false, true }) drops.Add(new(c, right, s - half, s + half, 0.02));
        }
        foreach (var k in _layer.KerbDrops)
        {
            if (Nearest(k.At, 40) is not { } n) { Remarks.Add(FormattableString.Invariant($"The kerb drop at ({k.At.X:0.#}, {k.At.Z:0.#}) has no road nearby.")); continue; }
            drops.Add(new(n.Chain, n.Off > 0, n.At - k.Width / 2, n.At + k.Width / 2, k.Height));
        }
        // a driveway lowers the kerb wherever it crosses one
        foreach (var c in _layer.Driveways)
        {
            (Chain Chain, double At, double Off)? last = null;
            for (double s = 0; s <= c.Length; s += 0.5)
            {
                var n = Nearest(c.PointAt(s), 40);
                bool On((Chain Chain, double At, double Off)? x, P2 p) => x is { } q && P2.Distance(q.Chain.PointAt(q.At), p) < q.Chain.Half(q.At);
                bool was = last != null, now = On(n, c.PointAt(s));
                if (was != now && s > 0)
                {
                    var (chain, at, _) = now ? n!.Value : last!.Value;
                    var outside = c.PointAt(now ? s - 0.5 : s);
                    int i = Math.Clamp(chain.At.FindLastIndex(q => q <= at), 0, chain.Points.Count - 2);
                    double half = c.Half(s) + 0.4;
                    drops.Add(new(chain, P2.Cross(chain.Points[i + 1] - chain.Points[i], outside - chain.Points[i]) > 0, at - half, at + half, 0.03));
                }
                last = now ? n : null;
            }
        }
        return drops;
    }

    /// <summary>Stretches without the crossings on them.</summary>
    public List<(double From, double To)> Without(Chain c, List<(double From, double To)> free, double room)
    {
        foreach (var x in Crossings.Where(x => x.Chain == c))
            free = free.SelectMany(f => f.To < x.From - room || f.From > x.To + room ? new[] { f } : [(f.From, x.From - room), (x.To + room, f.To)]).Where(f => f.To - f.From > 0.05).ToList();
        return free;
    }

    /// <summary>Medians: between the junctions, with round noses (D8).</summary>
    private void Medians(List<Claim> claims, Action<Region, double> kerbLines)
    {
        var kerb = new List<P2[]>();
        var inner = new SortedDictionary<Surface, List<P2[]>>();
        foreach (var c in Chains)
        {
            if (c.Sections.All(s => s.Type.Median == 0)) continue;
            foreach (var (from, to) in Without(c, Rim.Free(c), 0.5))
            {
                // stretches of neighbouring sections that all have one
                for (int i = 0; i < c.Sections.Count; i++)
                {
                    if (c.Sections[i].Type.Median == 0) continue;
                    int j = i;
                    while (j + 1 < c.Sections.Count && c.Sections[j + 1].Type.Median > 0) j++;
                    double a = Math.Max(from, c.Sections[i].Start), b = Math.Min(to, c.Sections[j].End);
                    bool cutA = a < 0.05 && c.CutStart, cutB = b > c.Length - 0.05 && c.CutEnd;
                    double half(double s) => c.Median(Math.Clamp(s, c.Sections[i].Start, c.Sections[j].End - 1e-4)) / 2;
                    a += cutA ? 0 : half(a) + (c.DeadStart && a < 0.05 ? 6 : 1.5);
                    b -= cutB ? 0 : half(b) + (c.DeadEnd && b > c.Length - 0.05 ? 6 : 1.5);
                    if (b - a > Math.Max(3, half(a) * 2))
                    {
                        var type = c.Sections[i].Type;
                        var shape = new List<P2[]>();
                        Strip(shape, a, b, 0);
                        kerb.AddRange(shape);
                        kerbLines(Shapes.Union(shape), type.MedianHeight);
                        if (half(a) - type.MedianKerb > 0.25)
                        {
                            if (!inner.TryGetValue(type.MedianSurface, out var l)) inner[type.MedianSurface] = l = [];
                            Strip(l, a, b, type.MedianKerb);
                        }
                    }
                    i = j;

                    void Strip(List<P2[]> into, double p, double q, double less)
                    {
                        // past a cut the strip runs on a little, so that the cut is clean
                        c.Strip(into, p, q, s => c.Divide(s) - half(s) + less, s => c.Divide(s) + half(s) - less);
                        if (!cutA) Shapes.AddFan(into, c.Beside(p, c.Divide(p)), c.DirectionAt(p).Right, Math.PI, half(p) - less);
                        if (!cutB) Shapes.AddFan(into, c.Beside(q, c.Divide(q)), -c.DirectionAt(q).Right, Math.PI, half(q) - less);
                    }
                }
            }
        }
        foreach (var (surface, pieces) in inner) claims.Add(new(new(Kind.Median, surface), Shapes.Union(pieces), true));
        claims.Add(new(new(Kind.Kerb, Surface.Concrete), Shapes.Union(kerb), true));
    }

    /// <summary>Each road's own surface, between its junctions. What stays unpainted is decided afterwards.</summary>
    private Dictionary<Surface, List<P2[]>> Paint()
    {
        var paint = new Dictionary<Surface, List<P2[]>>();
        foreach (var c in Chains)
            foreach (var (from, to) in Rim.Free(c))
                foreach (var s in c.Sections)
                {
                    double a = Math.Max(from, s.Start), b = Math.Min(to, s.End);
                    if (b - a < 0.3) continue;
                    if (!paint.TryGetValue(s.Type.Surface, out var l)) paint[s.Type.Surface] = l = [];
                    c.Strip(l, a, b, q => -c.Half(q) - 0.1, q => c.Half(q) + 0.1);
                }
        return paint;
    }

    private Ground Decide(Ground claim, List<Ground> near, P2 at)
    {
        if (claim.Kind == Kind.Carriageway)
        {
            foreach (var s in Rank) if (near.Contains(new(Kind.Carriageway, s))) return new(Kind.Carriageway, s);
            return new(Kind.Carriageway, Nearest(at, 5000) is { } n ? n.Chain.SectionAt(n.At).Type.Surface : Surface.Asphalt);
        }
        if (claim.Kind is Kind.Track or Kind.Median)
        {
            // the slit between two beds belongs to one of them, and so does the strip between a bed and a road on one deck
            foreach (var g in near) if (g.Kind == Kind.Track) return g;
            if (claim.Kind == Kind.Median) return near.Find(g => g.Kind is Kind.Pavement or Kind.Verge or Kind.Shoulder) is { Kind: not Kind.Outside } g ? g : claim;
        }
        foreach (var g in near) if (g.Kind is Kind.Pavement or Kind.Square or Kind.Verge or Kind.Green or Kind.Shoulder or Kind.CarPark) return g;
        foreach (var g in near) if (g.Kind != Kind.Outside) return g;
        return new(Kind.Carriageway, Surface.Asphalt);
    }

    // ---- heights

    /// <summary>Where between two spots the ground strays furthest from a straight line, if that is more than allowed.</summary>
    private double BendsAt(P2 a, P2 b)
    {
        if (_layer.Flat) return -1;
        double l = P2.Distance(a, b), worst = _options.HeightDeviation, at = -1;
        double ha = _layer.Height(a.X, a.Z), hb = _layer.Height(b.X, b.Z);
        int n = Math.Clamp((int)Math.Ceiling(l / 2), 2, 200);
        for (int i = 1; i < n; i++)
        {
            double t = (double)i / n;
            var p = P2.Lerp(a, b, t);
            double off = Math.Abs(_layer.Height(p.X, p.Z) - (ha + (hb - ha) * t));
            if (off > worst) { worst = off; at = t; }
        }
        return at < 0 ? -1 : Math.Clamp(at, 0.15, 0.85);
    }

    private Plan Finish(Divider.Result d)
    {
        var grid = new Grid<KerbLine>(8);
        foreach (var k in _kerbLines) grid.Add(new P2(Math.Min(k.A.X, k.B.X), Math.Min(k.A.Z, k.B.Z)), new P2(Math.Max(k.A.X, k.B.X), Math.Max(k.A.Z, k.B.Z)), k);
        var raised = new bool[d.Vertices.Count];
        for (int t = 0; t < d.Triangles.Count; t++)
            if (d.Owner[t].Raised) { var (a, b, c) = d.Triangles[t]; raised[a] = raised[b] = raised[c] = true; }
        var height = new double[d.Vertices.Count];
        var lift = new double[d.Vertices.Count];
        for (int v = 0; v < d.Vertices.Count; v++)
        {
            P2 p = d.Vertices[v].ToP2();
            height[v] = _layer.Height(p.X, p.Z);
            if (!raised[v]) continue;
            lift[v] = _height;
            // the height of the nearest kerb; where that is lowered, so are the first metres of pavement behind it
            double best = double.MaxValue, lower = 0;
            for (double r = 5; r < 100 && best > r; r *= 4)
                foreach (var k in grid.In(p - new P2(r, r), p + new P2(r, r)))
                {
                    double dist = p.ToSegment(k.A, k.B, out double t);
                    if (dist >= best - 1e-6) continue;
                    best = dist;
                    lift[v] = k.HA + (k.HB - k.HA) * t;
                    lower = (k.LowerA + (k.LowerB - k.LowerA) * t) * Math.Clamp(2 - dist / 2.5, 0, 1);
                }
            lift[v] = Math.Max(0, lift[v] - lower);
        }
        return new Plan { Vertices = d.Vertices, Triangles = d.Triangles.Select(t => (t.Item1, t.Item2, t.Item3)).ToList(), Owner = d.Owner, Across = d.Across, Height = height.ToList(), Lift = lift.ToList() };
    }
}
