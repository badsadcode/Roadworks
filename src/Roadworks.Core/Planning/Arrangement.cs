using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>
/// All outlines drawn on one sheet of millimetre paper. Where lines cross there is a vertex; vertices closer together
/// than <see cref="Reach"/> become one; a vertex that close to a line becomes part of the line. What comes out is a
/// clean drawing: no crossings, nothing smaller than <see cref="Reach"/> (D3).
/// Every line remembers whose outline it is (its tag), and when lines fall on top of each other the tags add up, so
/// ownership of the ground can be read from the drawing without measuring anything.
/// </summary>
internal sealed class Arrangement
{
    /// <summary>2 cm, in millimetres: no detail of the plan is smaller.</summary>
    public const long Reach = 20;

    public List<Mm> Points { get; } = [];
    /// <summary>Lines from vertex U to vertex V (U &lt; V). Tag: the sum of 8^layer, plus when the layer lies to the right of U→V.</summary>
    public List<(int U, int V, Tag Tag)> Lines { get; private set; } = [];

    private readonly PointGrid _grid;
    private readonly Dictionary<Mm, int> _index = [];

    public Arrangement() => _grid = new PointGrid(Points, 1000);

    private int Vertex(Mm p)
    {
        if (_index.TryGetValue(p, out int i)) return i;
        _index[p] = i = Points.Count;
        Points.Add(p);
        return i;
    }

    /// <summary>Puts down points that must stay where they are. Only before the first outline.</summary>
    public void Nail(IEnumerable<P2> points) { foreach (var p in points) Vertex(Mm.From(p)); }

    /// <summary>Adds the outline of a layer's region.</summary>
    public void Add(Region region, int layer)
    {
        var tag = Tag.Of(layer);
        foreach (var ring in region.Rings)
        {
            int last = Vertex(Mm.From(ring[^1]));
            foreach (var p in ring)
            {
                int v = Vertex(Mm.From(p));
                if (v != last) Lines.Add(last < v ? (last, v, tag) : (v, last, -tag));
                last = v;
            }
        }
    }

    private void Merge(List<(int U, int V, Tag Tag)> lines)
    {
        var sum = new Dictionary<(int, int), int>(lines.Count);
        var result = new List<(int U, int V, Tag Tag)>(lines.Count);
        foreach (var (a, b, t) in lines)
        {
            if (a == b) continue;
            var (u, v, tag) = a < b ? (a, b, t) : (b, a, -t);
            if (sum.TryGetValue((u, v), out int i)) result[i] = (u, v, result[i].Tag + tag);
            else { sum[(u, v)] = result.Count; result.Add((u, v, tag)); }
        }
        result.RemoveAll(l => l.Tag == default); // an outline going there and back encloses nothing
        Lines = result;
    }

    /// <summary>Makes the drawing clean. Throws when it does not settle.</summary>
    public void Settle()
    {
        // vertices that have a neighbour within reach move onto it; kept ones never move again
        int placed = 0;
        var stands = new List<int>();
        void Place()
        {
            for (; placed < Points.Count; placed++)
            {
                int near = _grid.Nearest(Points[placed], Reach);
                if (near < 0) { _grid.Add(placed); near = placed; }
                stands.Add(near);
            }
        }
        Place();
        Merge(Lines.Select(l => (stands[l.U], stands[l.V], l.Tag)).ToList());

        var found = new List<int>();
        HashSet<(int, int)>? fresh = null; // after the first pass only lines that are new can cross something
        for (int pass = 0; ; pass++)
        {
            if (pass == 60) throw new InvalidOperationException("The plan's outlines do not settle.");
            var cuts = new Dictionary<int, List<int>>();
            void Cut(int line, int vertex)
            {
                if (!cuts.TryGetValue(line, out var l)) cuts[line] = l = [];
                if (!l.Contains(vertex)) l.Add(vertex);
            }
            // vertices on lines
            for (int i = 0; i < Lines.Count; i++)
            {
                var (u, v, _) = Lines[i];
                _grid.Along(Points[u], Points[v], Reach, found);
                found.RemoveAll(w => !Within(w, u, v));
                if (found.Count > 1 && !AllShorter(found, u, v)) found.RemoveRange(1, found.Count - 1);
                foreach (int w in found) Cut(i, w);
            }
            // crossings; those on a line cut above wait for the next pass, when that line has moved
            var moved = cuts.Keys.ToHashSet();
            foreach (var (i, j) in Pairs(fresh))
            {
                if (moved.Contains(i) || moved.Contains(j)) continue;
                var a = Lines[i]; var b = Lines[j];
                if (a.U == b.U || a.U == b.V || a.V == b.U || a.V == b.V) continue;
                Mm p = Points[a.U], q = Points[a.V], r = Points[b.U], s = Points[b.V];
                if (Exact.Orient(p, q, r) * Exact.Orient(p, q, s) >= 0 || Exact.Orient(r, s, p) * Exact.Orient(r, s, q) >= 0) continue;
                Mm x = Crossing(p, q, r, s);
                int w = _grid.Nearest(x, Reach);
                if (w < 0)
                {
                    w = Vertex(x);
                    Place();
                }
                else if (!(Ends(w, a) || Within(w, a.U, a.V)) || !(Ends(w, b) || Within(w, b.U, b.V)))
                {
                    // the vertex nearby is no use to both lines: the crossing gets its own after all
                    w = Vertex(x);
                    if (w == stands.Count) { stands.Add(w); _grid.Add(w); placed++; }
                }
                if (!Ends(w, a)) Cut(i, w);
                if (!Ends(w, b)) Cut(j, w);
            }
            if (cuts.Count == 0) return;
            var next = new List<(int, int, Tag)>(Lines.Count + cuts.Count * 2);
            for (int i = 0; i < Lines.Count; i++)
            {
                var (u, v, tag) = Lines[i];
                if (!cuts.TryGetValue(i, out var at)) { next.Add((u, v, tag)); continue; }
                Mm p = Points[u], q = Points[v];
                int from = u;
                foreach (int w in at.OrderBy(w => (Points[w].X - p.X) * (q.X - p.X) + (Points[w].Z - p.Z) * (q.Z - p.Z)).ThenBy(w => w))
                {
                    next.Add((from, w, tag));
                    from = w;
                }
                next.Add((from, v, tag));
            }
            // checked are only the lines that stay as they are: a piece of one line can be the same as another that was just cut
            var old = Lines.Where((_, i) => !cuts.ContainsKey(i)).Select(l => (l.U, l.V)).ToHashSet();
            Merge(next);
            fresh = Lines.Select(l => (l.U, l.V)).Where(l => !old.Contains(l)).ToHashSet();
        }
    }

    private static bool Ends(int w, (int U, int V, Tag Tag) line) => w == line.U || w == line.V;

    /// <summary>
    /// Whether going from u to v by way of w leaves two shorter lines. Only then is a line cut: every cut makes lines
    /// shorter, so cutting comes to an end.
    /// </summary>
    private bool Within(int w, int u, int v)
    {
        if (w == u || w == v) return false;
        long l = Square(u, v);
        return Square(u, w) < l && Square(w, v) < l;
    }

    /// <summary>The same for several cuts at once: between two vertices on the two sides of a short line, a piece could be longer again.</summary>
    private bool AllShorter(List<int> cuts, int u, int v)
    {
        Mm p = Points[u], q = Points[v];
        long l = Square(u, v);
        int from = u;
        foreach (int w in cuts.OrderBy(w => (Points[w].X - p.X) * (q.X - p.X) + (Points[w].Z - p.Z) * (q.Z - p.Z)).ThenBy(w => w).Append(v))
        {
            if (Square(from, w) >= l) return false;
            from = w;
        }
        return true;
    }

    private long Square(int a, int b)
    {
        long dx = Points[a].X - Points[b].X, dz = Points[a].Z - Points[b].Z;
        return dx * dx + dz * dz;
    }

    private static Mm Crossing(Mm p, Mm q, Mm r, Mm s)
    {
        double ax = q.X - p.X, az = q.Z - p.Z, bx = s.X - r.X, bz = s.Z - r.Z;
        double t = ((r.X - p.X) * bz - (r.Z - p.Z) * bx) / (ax * bz - az * bx);
        return new Mm(p.X + (long)Math.Round(ax * t), p.Z + (long)Math.Round(az * t));
    }

    /// <summary>Pairs of lines whose boxes meet, always in the same order. A pair may come twice, which does no harm.</summary>
    private List<(int, int)> Pairs(HashSet<(int, int)>? only)
    {
        int n = Lines.Count;
        var take = new bool[n];
        for (int i = 0; i < n; i++) take[i] = only == null || only.Contains((Lines[i].U, Lines[i].V));
        var box = new (long X0, long X1, long Z0, long Z1)[n];
        for (int i = 0; i < n; i++)
        {
            Mm p = Points[Lines[i].U], q = Points[Lines[i].V];
            box[i] = (Math.Min(p.X, q.X), Math.Max(p.X, q.X), Math.Min(p.Z, q.Z), Math.Max(p.Z, q.Z));
        }
        const long cell = 8000;
        var cells = new Dictionary<(long, long), List<int>>();
        var pairs = new List<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            var b = box[i];
            foreach (var key in PointGrid.Cells(Points[Lines[i].U], Points[Lines[i].V], 2, cell))
            {
                if (!cells.TryGetValue(key, out var list)) { cells[key] = [i]; continue; }
                foreach (int j in list)
                {
                    if (!take[i] && !take[j]) continue;
                    var c = box[j];
                    if (b.X1 < c.X0 || c.X1 < b.X0 || b.Z1 < c.Z0 || c.Z1 < b.Z0) continue;
                    pairs.Add((j, i));
                }
                list.Add(i);
            }
        }
        return pairs;
    }
}

/// <summary>
/// Which claims a line bounds: one digit in base 8 for each, from -4 to 3. Adding and taking away works on all digits at
/// once. Two long numbers, because one has room for 41 claims only.
/// </summary>
internal readonly record struct Tag(Int128 Low, Int128 High)
{
    private const int Half = 41;
    public const int Claims = 2 * Half;
    public static Tag Of(int claim) => claim < Half ? new(Int128.One << (3 * claim), 0) : new(0, Int128.One << (3 * (claim - Half)));
    public static Tag operator +(Tag a, Tag b) => new(a.Low + b.Low, a.High + b.High);
    public static Tag operator -(Tag a, Tag b) => new(a.Low - b.Low, a.High - b.High);
    public static Tag operator -(Tag a) => new(-a.Low, -a.High);

    /// <summary>Which claims count more than nothing here.</summary>
    public void Read(Span<bool> has)
    {
        Int128 rest = Low;
        for (int i = 0; i < has.Length; i++)
        {
            if (i == Half) rest = High;
            int d = (int)(rest & 7);
            if (d > 3) d -= 8;
            rest = (rest - d) >> 3;
            has[i] = d > 0;
        }
    }
}

/// <summary>Finds vertices near a spot or along a line.</summary>
internal sealed class PointGrid(IReadOnlyList<Mm> points, long cell)
{
    private readonly Dictionary<(long, long), List<int>> _cells = [];

    private static long Floor(long v, long c) => v >= 0 ? v / c : -((-v + c - 1) / c);

    public void Add(int i)
    {
        var key = (Floor(points[i].X, cell), Floor(points[i].Z, cell));
        if (_cells.TryGetValue(key, out var l)) l.Add(i); else _cells[key] = [i];
    }

    public void Remove(int i) => _cells[(Floor(points[i].X, cell), Floor(points[i].Z, cell))].Remove(i);

    /// <summary>The nearest vertex closer than <paramref name="reach"/>, or -1.</summary>
    public int Nearest(Mm p, long reach)
    {
        int best = -1;
        long bestD = reach * reach;
        for (long x = Floor(p.X - reach, cell); x <= Floor(p.X + reach, cell); x++)
            for (long z = Floor(p.Z - reach, cell); z <= Floor(p.Z + reach, cell); z++)
                if (_cells.TryGetValue((x, z), out var l))
                    foreach (int i in l)
                    {
                        long dx = points[i].X - p.X, dz = points[i].Z - p.Z, d = dx * dx + dz * dz;
                        if (d < bestD || (d == bestD && best >= 0 && i < best)) { best = i; bestD = d; }
                    }
        return best;
    }

    /// <summary>Vertices beside the line from a to b, closer than <paramref name="reach"/>.</summary>
    public void Along(Mm a, Mm b, long reach, List<int> found)
    {
        found.Clear();
        double dx = b.X - a.X, dz = b.Z - a.Z, l2 = dx * dx + dz * dz;
        if (l2 == 0) return;
        foreach (var key in Cells(a, b, reach, cell))
            if (_cells.TryGetValue(key, out var l))
                foreach (int i in l)
                {
                    double px = points[i].X - a.X, pz = points[i].Z - a.Z, t = px * dx + pz * dz;
                    if (t <= 0 || t >= l2) continue;
                    double c = px * dz - pz * dx;
                    if (c * c < (double)reach * reach * l2) found.Add(i);
                }
    }

    /// <summary>Vertices in the cells a box touches.</summary>
    public IEnumerable<int> In(Mm min, Mm max)
    {
        for (long x = Floor(min.X, cell); x <= Floor(max.X, cell); x++)
            for (long z = Floor(min.Z, cell); z <= Floor(max.Z, cell); z++)
                if (_cells.TryGetValue((x, z), out var l))
                    foreach (int i in l) yield return i;
    }

    /// <summary>The cells a line passes through, with some room on both sides.</summary>
    public static IEnumerable<(long, long)> Cells(Mm a, Mm b, long room, long cell)
    {
        if (a.X > b.X) (a, b) = (b, a);
        double slope = b.X == a.X ? 0 : (double)(b.Z - a.Z) / (b.X - a.X);
        long x0 = Floor(a.X - room, cell), x1 = Floor(b.X + room, cell);
        for (long x = x0; x <= x1; x++)
        {
            double from = Math.Max(a.X, x * cell - room), to = Math.Min(b.X, (x + 1) * cell + room);
            double z0, z1;
            if (b.X == a.X) { z0 = Math.Min(a.Z, b.Z); z1 = Math.Max(a.Z, b.Z); }
            else
            {
                // the first and last column may lie beside the line's end: take the end itself
                from = Math.Min(from, b.X); to = Math.Max(to, a.X);
                double p = a.Z + (from - a.X) * slope, q = a.Z + (to - a.X) * slope;
                z0 = Math.Min(p, q); z1 = Math.Max(p, q);
            }
            for (long z = Floor((long)Math.Floor(z0) - room, cell); z <= Floor((long)Math.Ceiling(z1) + room, cell); z++) yield return (x, z);
        }
    }
}
