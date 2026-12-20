using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>A game's own heights, from a file: the ground, and the decks of bridges where it knows them.</summary>
public sealed class HeightFile
{
    private readonly int _w, _h;
    private readonly double _x0, _z0;
    private readonly float[] _ground, _deck;

    /// <summary>Little-endian: int32 width and height, float64 x and z of the first sample, then width times height float32 for the ground, one a metre, row by row in z; then the same for decks, NaN where none is known.</summary>
    public HeightFile(string path)
    {
        using var f = new BinaryReader(File.OpenRead(path));
        (_w, _h, _x0, _z0) = (f.ReadInt32(), f.ReadInt32(), f.ReadDouble(), f.ReadDouble());
        float[] Read() { var b = f.ReadBytes(_w * _h * 4); var v = new float[_w * _h]; Buffer.BlockCopy(b, 0, v, 0, b.Length); return v; }
        _ground = Read(); _deck = Read();
    }

    private double At(float[] v, double x, double z)
    {
        double u = Math.Clamp(x - _x0, 0, _w - 1.001), w = Math.Clamp(z - _z0, 0, _h - 1.001);
        int i = (int)u, j = (int)w, k = j * _w + i;
        u -= i; w -= j;
        return (v[k] * (1 - u) + v[k + 1] * u) * (1 - w) + (v[k + _w] * (1 - u) + v[k + _w + 1] * u) * w;
    }

    public double Ground(double x, double z) => At(_ground, x, z);
    public double? Deck(double x, double z) => At(_deck, x, z) is var d && double.IsNaN(d) ? null : d;
}

/// <summary>Measures how smoothly every road and track goes onto its bridges, from the finished surface alone.</summary>
public static class SeamCheck
{
    /// <summary>One line across one seam: the middle of a road (0) or its left or right edge (-1, 1).</summary>
    /// <param name="Where">The seam, on the road's middle.</param>
    /// <param name="Steepest">The steepest metre within 30 m on both sides, rise over run.</param>
    /// <param name="At">Where that is: metres from the seam, onto the bridge.</param>
    /// <param name="Excess">How much steeper a metre is, at worst, than the ground is on the very same metre. Over a hole, where the ground is more than a metre off the deck, all of its slope counts.</param>
    /// <param name="Step">Difference between the two surfaces at the seam itself.</param>
    /// <param name="Known">Whether the height of the deck is known there.</param>
    public sealed record Line(string Road, P2 Where, int Side, double Steepest, double At, double Excess, double Step, bool Known);

    public static List<Line> Measure(Recipe recipe, Func<double, double, double> ground, Func<double, double, double?>? deck, BuildOptions? options = null)
    {
        var lines = new List<Line>();
        var result = Roadbuilder.Build(recipe, options, ground, deck);
        var (layers, _) = Structures.Split(recipe, ChainBuilder.Build(recipe), Tracks.Read(recipe), ground, deck, false, []);
        var surface = result.Layers.Select(l => new Surface(l.Plan)).ToList();
        for (int l = 1; l < layers.Count; l++)
        {
            if (layers[l].Kind != LayerKind.Bridge) continue;
            foreach (var c in layers[l].Chains.Concat(layers[l].Tracks.Chains))
                foreach (bool start in new[] { true, false })
                {
                    var node = start ? c.From : c.To;
                    if (layers[0].Chains.Concat(layers[0].Tracks.Chains).FirstOrDefault(g => g.From == node || g.To == node) is not { } g || node.Id != "cut") continue;
                    bool before = g.To == node;
                    foreach (int side in new[] { 0, -1, 1 })
                    {
                        // t < 0: on the ground; t > 0: on the bridge
                        (P2 P, double H)? Spot(double t)
                        {
                            var (chain, s, forward) = t > 0 ? (c, start ? t : c.Length - t, start) : (g, before ? g.Length + t : -t, before);
                            if (s < 0 || s > chain.Length) return null;
                            var p = chain.Beside(s, side * (forward ? 1 : -1) * (chain.Half(s) - 0.15));
                            return surface[t > 0 ? l : 0].At(p) is { } h ? (p, h) : null;
                        }
                        double worst = 0, at = 0, excess = 0;
                        for (double t = -30; t < 30; t += 0.25)
                        {
                            if (Spot(t == 0 ? -0.01 : t) is not { } a || Spot(t + 1) is not { } b) continue;
                            double slope = Math.Abs(b.H - a.H) / Math.Max(0.5, P2.Distance(a.P, b.P));
                            if (slope > worst) { worst = slope; at = t + 0.5; }
                            bool hole = t > 0 || new[] { a, b }.Any(q => Math.Abs(q.H - ground(q.P.X, q.P.Z)) > 1);
                            excess = Math.Max(excess, slope - (hole ? 0 : Math.Abs(ground(b.P.X, b.P.Z) - ground(a.P.X, a.P.Z)) / Math.Max(0.5, P2.Distance(a.P, b.P))));
                        }
                        double step = Spot(-0.02) is { } p && Spot(0.02) is { } q ? Math.Abs(p.H - q.H) : 0;
                        lines.Add(new(c.Sections[start ? 0 : ^1].Road.Id, node.At, side, worst, at, excess, step, deck?.Invoke(node.At.X, node.At.Z) != null));
                    }
                }
        }
        return lines;
    }

    /// <summary>The heights of a plan's surface, without kerbs.</summary>
    private sealed class Surface
    {
        private readonly Plan _plan;
        private readonly Grid<int> _grid = new(8);

        public Surface(Plan plan)
        {
            _plan = plan;
            for (int t = 0; t < plan.Triangles.Count; t++)
            {
                var p = Corners(t);
                _grid.Add(new P2(p.Min(q => q.X), p.Min(q => q.Z)), new P2(p.Max(q => q.X), p.Max(q => q.Z)), t);
            }
        }

        private P2[] Corners(int t) { var (a, b, c) = _plan.Triangles[t]; return [_plan.Vertices[a].ToP2(), _plan.Vertices[b].ToP2(), _plan.Vertices[c].ToP2()]; }

        public double? At(P2 p)
        {
            foreach (int t in _grid.In(p, p))
            {
                var q = Corners(t);
                P2 u = q[1] - q[0], v = q[2] - q[0], w = p - q[0];
                double d = P2.Cross(u, v), s = P2.Cross(w, v) / d, k = P2.Cross(u, w) / d;
                if (s < -1e-6 || k < -1e-6 || s + k > 1 + 1e-6) continue;
                var (a, b, c) = _plan.Triangles[t];
                return _plan.Height[a] + s * (_plan.Height[b] - _plan.Height[a]) + k * (_plan.Height[c] - _plan.Height[a]);
            }
            return null;
        }
    }

    /// <summary>Roads and tracks on the ground whose middle is asked to be more than 2 cm off the ground: how far off, and how near to a seam of their own.</summary>
    public static List<(string Road, double Most, double ToSeam)> Moved(Recipe recipe, Func<double, double, double> ground, Func<double, double, double?>? deck)
    {
        var (layers, _) = Structures.Split(recipe, ChainBuilder.Build(recipe), Tracks.Read(recipe), ground, deck, false, []);
        var seams = layers.Skip(1).Where(l => l.Kind == LayerKind.Bridge).SelectMany(l => l.Nodes.Concat(l.Tracks.Chains.SelectMany(c => new[] { c.From, c.To }))).Where(n => n.Id == "cut").ToHashSet();
        var found = new List<(string, double, double)>();
        foreach (var c in layers[0].Chains.Concat(layers[0].Tracks.Chains))
        {
            double most = 0, near = double.PositiveInfinity;
            for (double s = 0.5; s < c.Length; s++)
            {
                var p = c.PointAt(s);
                if (Math.Abs(layers[0].Height(p.X, p.Z) - ground(p.X, p.Z)) is not (> 0.02 and var off)) continue;
                most = Math.Max(most, off);
                near = Math.Min(near, Math.Min(seams.Contains(c.From) ? s : 999, seams.Contains(c.To) ? c.Length - s : 999));
            }
            if (most > 0) found.Add((c.Sections[0].Road.Id, most, near));
        }
        return found;
    }

    public static void Print(Recipe recipe, HeightFile heights, double limit)
    {
        var lines = Measure(recipe, heights.Ground, heights.Deck);
        var bad = lines.Where(l => l.Excess > limit || l.Step > 0.02).OrderByDescending(l => l.Excess).ToList();
        foreach (var l in bad)
            Console.WriteLine($"{l.Road,-18} at {l.Where,-20} {(l.Side == 0 ? "middle" : l.Side < 0 ? "left" : "right"),-6} {l.Steepest * 100,6:0} % at {l.At,5:0.0} m ({l.Excess * 100:0} % more than the road had), step {l.Step * 100:0.0} cm{(l.Known ? "" : ", deck not known")}");
        Console.WriteLine($"{lines.Count} lines across {lines.Count / 3} seams; {bad.Count} steeper than the road had by more than {limit * 100:0} %, or with a step; steepest {lines.Select(l => l.Steepest).Append(0).Max() * 100:0} %, largest step {lines.Select(l => l.Step).Append(0).Max() * 100:0.0} cm");
        foreach (var (road, most, near) in Moved(recipe, heights.Ground, heights.Deck)) if (near > 900) Console.WriteLine($"moved without a seam of its own (it should meet a road that has one): {road}, by {most:0.00} m");
        foreach (var o in new[] { new BuildOptions(), BuildOptions.Distant })
            foreach (string w in ResultCheck.Check(Roadbuilder.Build(recipe, o, heights.Ground, heights.Deck))) Console.WriteLine("wrong: " + w);
    }
}
