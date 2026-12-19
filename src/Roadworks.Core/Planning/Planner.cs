using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>From recipe to plan: draws the claims (who wants which ground) and has <see cref="Divider"/> settle them.</summary>
internal sealed class Planner
{
    public List<Chain> Chains { get; }
    public Rim Rim { get; }
    public Plan Plan { get; }
    private readonly Func<double, double, double> _ground;
    private readonly BuildOptions _options;

    /// <summary>Which surface runs on through a junction of unlike roads: the first of these.</summary>
    private static readonly Surface[] Rank = [Surface.Asphalt, Surface.Concrete, Surface.Cobble, Surface.Paving, Surface.Gravel, Surface.Dirt, Surface.Grass];

    public Planner(Recipe recipe, Func<double, double, double> ground, BuildOptions options)
    {
        _ground = ground;
        _options = options;
        Chains = ChainBuilder.Build(recipe);
        var road = Carriageway.Build(recipe, Chains);
        Rim = new Rim(road, Chains);

        var kerbLines = Rim.KerbLines.ToList();
        var claims = new List<Claim>();
        // on the carriageway
        var islands = recipe.Nodes.Where(n => n.Kind == NodeKind.Roundabout && Chains.Any(c => c.From == n || c.To == n)).ToList();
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
        int roadClaim = claims.Count;
        claims.Add(new(new(Kind.Carriageway, Surface.Asphalt), road, Undecided: true));
        // beside it, from the inside out
        var strips = new[] { (Rim.Layer.Shoulder, Kind.Shoulder), (Rim.Layer.Kerb, Kind.Kerb), (Rim.Layer.Verge, Kind.Verge), (Rim.Layer.Pavement, Kind.Pavement) }
            .SelectMany(l => Rim.Strips(l.Item1).OrderBy(q => q.Key).Select(q => (Kind: l.Item2, Surface: q.Key, Pieces: q.Value))).ToList();
        // strips do not depend on each other, so they are united side by side; the order of the result is fixed
        var rim = Shapes.Each(strips, q =>
        {
            var shape = Shapes.Union(q.Pieces);
            // a slit of pavement between two verges is too narrow to be anything; slits further out are closed below
            if (q.Kind == Kind.Verge) shape = Shapes.Union(shape, Shapes.Pockets(shape, 0.25));
            return new Claim(new(q.Kind, q.Kind == Kind.Kerb ? Surface.Concrete : q.Surface), shape);
        });
        claims.AddRange(rim);
        var all = Shapes.Union(rim.Select(c => c.Shape).Append(road).ToArray());
        var rest = Shapes.Pockets(all, 0.3);
        rest.Rings.AddRange(all.Rings.Where(r => P2.Area(r) is < 0 and > -2).Select(r => Enumerable.Reverse(r).ToList()));
        claims.Add(new(default, Shapes.Grow(Shapes.Union(rest), 0.005), Undecided: true));
        claims = claims.Where((c, i) => i == roadClaim || !c.Shape.IsEmpty).ToList();
        roadClaim = claims.FindIndex(c => c.Shape == road);

        var d = Divider.Divide(claims, roadClaim, options.Deviation, !options.Kerbs, BendsAt, Decide);
        Plan = Finish(d, kerbLines);

        void AddKerbLines(Region r, double height)
        {
            foreach (var ring in r.Rings)
                for (int i = 0; i < ring.Count; i++) kerbLines.Add((ring[i], ring[(i + 1) % ring.Count], height, height));
        }
    }

    /// <summary>Medians: between the junctions, with round noses (D8).</summary>
    private void Medians(List<Claim> claims, Action<Region, double> kerbLines)
    {
        var kerb = new List<P2[]>();
        var inner = new SortedDictionary<Surface, List<P2[]>>();
        foreach (var c in Chains)
        {
            if (c.Sections.All(s => s.Type.Median == 0)) continue;
            foreach (var (from, to) in Rim.Free(c))
            {
                // stretches of neighbouring sections that all have one
                for (int i = 0; i < c.Sections.Count; i++)
                {
                    if (c.Sections[i].Type.Median == 0) continue;
                    int j = i;
                    while (j + 1 < c.Sections.Count && c.Sections[j + 1].Type.Median > 0) j++;
                    double a = Math.Max(from, c.Sections[i].Start), b = Math.Min(to, c.Sections[j].End);
                    bool cutA = a < 0.05 && c.From.Kind == NodeKind.OpenEnd, cutB = b > c.Length - 0.05 && c.To.Kind == NodeKind.OpenEnd;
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
            var c = Chains.OrderBy(c => Enumerable.Range(0, c.Points.Count - 1).Min(i => at.ToSegment(c.Points[i], c.Points[i + 1], out _))).ThenBy(c => c.Index).First();
            return new(Kind.Carriageway, c.Sections[0].Type.Surface);
        }
        foreach (var g in near) if (g.Kind is Kind.Pavement or Kind.Verge or Kind.Shoulder) return g;
        foreach (var g in near) if (g.Kind != Kind.Outside) return g;
        return new(Kind.Carriageway, Surface.Asphalt);
    }

    // ---- heights

    /// <summary>Where between two spots the ground strays furthest from a straight line, if that is more than allowed.</summary>
    private double BendsAt(P2 a, P2 b)
    {
        if (_options.FlatGround) return -1;
        double l = P2.Distance(a, b), worst = _options.HeightDeviation, at = -1;
        double ha = _ground(a.X, a.Z), hb = _ground(b.X, b.Z);
        int n = Math.Clamp((int)Math.Ceiling(l / 2), 2, 200);
        for (int i = 1; i < n; i++)
        {
            double t = (double)i / n;
            var p = P2.Lerp(a, b, t);
            double off = Math.Abs(_ground(p.X, p.Z) - (ha + (hb - ha) * t));
            if (off > worst) { worst = off; at = t; }
        }
        return at < 0 ? -1 : Math.Clamp(at, 0.15, 0.85);
    }

    private Plan Finish(Divider.Result d, List<(P2 A, P2 B, double HA, double HB)> kerbLines)
    {
        var grid = new Grid<(P2 A, P2 B, double HA, double HB)>(8);
        foreach (var k in kerbLines) grid.Add(new P2(Math.Min(k.A.X, k.B.X), Math.Min(k.A.Z, k.B.Z)), new P2(Math.Max(k.A.X, k.B.X), Math.Max(k.A.Z, k.B.Z)), k);
        var raised = new bool[d.Vertices.Count];
        for (int t = 0; t < d.Triangles.Count; t++)
            if (d.Owner[t].Raised) { var (a, b, c) = d.Triangles[t]; raised[a] = raised[b] = raised[c] = true; }
        var height = new double[d.Vertices.Count];
        var lift = new double[d.Vertices.Count];
        for (int v = 0; v < d.Vertices.Count; v++)
        {
            P2 p = d.Vertices[v].ToP2();
            height[v] = _ground(p.X, p.Z);
            if (!raised[v] || kerbLines.Count == 0) continue;
            // the height of the nearest kerb
            double best = double.MaxValue;
            for (double r = 1; r < 130 && best > r; r *= 4)
                foreach (var k in grid.In(p - new P2(r, r), p + new P2(r, r)))
                {
                    double dist = p.ToSegment(k.A, k.B, out double t);
                    if (dist >= best - 1e-6) continue;
                    best = dist;
                    lift[v] = k.HA + (k.HB - k.HA) * t;
                }
        }
        return new Plan { Vertices = d.Vertices, Triangles = d.Triangles.Select(t => (t.Item1, t.Item2, t.Item3)).ToList(), Owner = d.Owner, Across = d.Across, Height = height, Lift = lift };
    }
}
