using System.Runtime.InteropServices;
using Roadworks.Geometry;
using Roadworks.Geometry.Reused;

namespace Roadworks.Planning;

/// <summary>
/// All outlines drawn on one sheet of millimetre paper. Where lines cross there is a vertex; vertices closer together
/// than <see cref="Reach"/> become one; a vertex that close to a line becomes part of the line. What comes out is a
/// clean drawing: no crossings, nothing smaller than <see cref="Reach"/> (D3).
/// Every line remembers whose outline it is (its tag), and when lines fall on top of each other the tags add up, so
/// ownership of the ground can be read from the drawing without measuring anything.
/// Sheets are wiped and used again (D23): take one with <see cref="Borrow"/> and give it back with <see cref="Return"/>.
/// </summary>
internal sealed class Arrangement
{
    /// <summary>2 cm, in millimetres: no detail of the plan is smaller.</summary>
    public const long Reach = 20;

    public List<Mm> Points { get; } = [];
    /// <summary>Lines from vertex U to vertex V (U &lt; V). Tag: the sum of 8^layer, plus when the layer lies to the right of U→V.</summary>
    public List<(int U, int V, Tag Tag)> Lines { get; private set; } = [];

    private static readonly Pool<Arrangement> Wiped = new(() => new(), 8);
    private readonly PointGrid _grid;
    private readonly Dictionary<Mm, int> _index = [];

    private Arrangement() => _grid = new PointGrid(Points, 1000);

    public static Arrangement Borrow() => Wiped.Borrow();

    public static void Forget() => Wiped.Forget();

    public static void Return(Arrangement sheet)
    {
        sheet.Points.Clear(); sheet.Lines.Clear(); sheet._grid.Clear(); sheet._index.Clear();
        Wiped.Return(sheet);
    }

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

    private List<(int U, int V, Tag Tag)> _next = [];
    private readonly Dictionary<long, int> _sum = [];

    /// <summary>Takes the lines in <see cref="_next"/>, those that are the same as one.</summary>
    private void Merge()
    {
        _sum.Clear();
        Lines.Clear();
        foreach (var (a, b, t) in _next)
        {
            if (a == b) continue;
            var (u, v, tag) = a < b ? (a, b, t) : (b, a, -t);
            ref int at = ref CollectionsMarshal.GetValueRefOrAddDefault(_sum, CellKey.Of(u, v), out bool known);
            if (known) Lines[at] = (u, v, Lines[at].Tag + tag);
            else { at = Lines.Count; Lines.Add((u, v, tag)); }
        }
        Lines.RemoveAll(l => l.Tag == default); // an outline going there and back encloses nothing
        _next.Clear();
    }

    // ---- where lines are to be cut: for every line a chain of vertices

    private readonly Pile<int> _firstCut = new();
    private readonly Pile<(int Vertex, int Next)> _cuts = new();
    private readonly Pile<bool> _moved = new(), _fresh = new();
    private readonly HashSet<long> _old = [];
    private readonly List<int> _found = [], _stands = [];
    private int _placed;

    private void Cut(int line, int vertex)
    {
        for (int i = _firstCut[line]; i >= 0; i = _cuts[i].Next) if (_cuts[i].Vertex == vertex) return;
        _firstCut[line] = _cuts.Add((vertex, _firstCut[line]));
    }

    /// <summary>Vertices that have a neighbour within reach move onto it; kept ones never move again.</summary>
    private void Place()
    {
        for (; _placed < Points.Count; _placed++)
        {
            int near = _grid.Nearest(Points[_placed], Reach);
            if (near < 0) { _grid.Add(_placed); near = _placed; }
            _stands.Add(near);
        }
    }

    /// <summary>Makes the drawing clean. Throws when it does not settle.</summary>
    public void Settle()
    {
        _placed = 0;
        _stands.Clear(); _next.Clear();
        Place();
        foreach (var (u, v, tag) in Lines) _next.Add((_stands[u], _stands[v], tag));
        Merge();
        _fresh.Fill(Lines.Count, true); // after the first pass only lines that are new can cross something

        for (int pass = 0; ; pass++)
        {
            if (pass == 60) throw new InvalidOperationException("The plan's outlines do not settle.");
            _cuts.Clear();
            _firstCut.Fill(Lines.Count, -1);
            // vertices on lines
            for (int i = 0; i < Lines.Count; i++)
            {
                var (u, v, _) = Lines[i];
                _grid.Along(Points[u], Points[v], Reach, _found);
                int kept = 0;
                for (int k = 0; k < _found.Count; k++) if (Within(_found[k], u, v)) _found[kept++] = _found[k];
                _found.RemoveRange(kept, _found.Count - kept);
                if (kept > 1)
                {
                    int first = _found[0];
                    Order(_found, u, v);
                    if (!AllShorter(_found, u, v)) { _found.Clear(); _found.Add(first); }
                }
                foreach (int w in _found) Cut(i, w);
            }
            // crossings; those on a line cut above wait for the next pass, when that line has moved
            _moved.Fill(Lines.Count, false);
            for (int i = 0; i < Lines.Count; i++) _moved[i] = _firstCut[i] >= 0;
            Crossings();
            if (_cuts.Count == 0) return;
            _old.Clear();
            for (int i = 0; i < Lines.Count; i++)
            {
                var (u, v, tag) = Lines[i];
                if (_firstCut[i] < 0)
                {
                    // checked are only the lines that stay as they are: a piece of one line can be the same as another that was just cut
                    _old.Add(CellKey.Of(u, v));
                    _next.Add((u, v, tag));
                    continue;
                }
                _found.Clear();
                for (int k = _firstCut[i]; k >= 0; k = _cuts[k].Next) _found.Add(_cuts[k].Vertex);
                Order(_found, u, v);
                int from = u;
                foreach (int w in _found)
                {
                    _next.Add((from, w, tag));
                    from = w;
                }
                _next.Add((from, v, tag));
            }
            Merge();
            _fresh.Fill(Lines.Count, false);
            for (int i = 0; i < Lines.Count; i++) _fresh[i] = !_old.Contains(CellKey.Of(Lines[i].U, Lines[i].V));
        }
    }

    /// <summary>Looks at two lines whose boxes meet, and cuts both where they cross.</summary>
    private void Meet(int i, int j)
    {
        if (_moved[i] || _moved[j]) return;
        var a = Lines[i]; var b = Lines[j];
        if (a.U == b.U || a.U == b.V || a.V == b.U || a.V == b.V) return;
        Mm p = Points[a.U], q = Points[a.V], r = Points[b.U], s = Points[b.V];
        if (Exact.Orient(p, q, r) * Exact.Orient(p, q, s) >= 0 || Exact.Orient(r, s, p) * Exact.Orient(r, s, q) >= 0) return;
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
            if (w == _stands.Count) { _stands.Add(w); _grid.Add(w); _placed++; }
        }
        if (!Ends(w, a)) Cut(i, w);
        if (!Ends(w, b)) Cut(j, w);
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

    /// <summary>Puts vertices beside a line in the order in which it passes them.</summary>
    private void Order(List<int> cuts, int u, int v)
    {
        Mm p = Points[u], q = Points[v];
        for (int i = 1; i < cuts.Count; i++)
        {
            int w = cuts[i], j = i;
            long along = Along(w);
            for (; j > 0 && Along(cuts[j - 1]) is var before && (before > along || (before == along && cuts[j - 1] > w)); j--) cuts[j] = cuts[j - 1];
            cuts[j] = w;
        }
        long Along(int w) => (Points[w].X - p.X) * (q.X - p.X) + (Points[w].Z - p.Z) * (q.Z - p.Z);
    }

    /// <summary>The same for several cuts at once, in order: between two vertices on the two sides of a short line, a piece could be longer again.</summary>
    private bool AllShorter(List<int> cuts, int u, int v)
    {
        long l = Square(u, v);
        int from = u;
        foreach (int w in cuts)
        {
            if (Square(from, w) >= l) return false;
            from = w;
        }
        return Square(from, v) < l;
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

    private readonly Pile<(long X0, long X1, long Z0, long Z1)> _box = new();
    private readonly Dictionary<long, (int First, int Last)> _cells = [];
    private readonly Pile<(int Line, int Next)> _inCell = new();

    /// <summary>Meets all lines whose boxes do, if one of the two is fresh, always in the same order. Two can meet twice, which does no harm.</summary>
    private void Crossings()
    {
        int n = Lines.Count;
        _box.Clear(); _cells.Clear(); _inCell.Clear();
        for (int i = 0; i < n; i++)
        {
            Mm p = Points[Lines[i].U], q = Points[Lines[i].V];
            _box.Add((Math.Min(p.X, q.X), Math.Max(p.X, q.X), Math.Min(p.Z, q.Z), Math.Max(p.Z, q.Z)));
        }
        const long cell = 8000;
        for (int i = 0; i < n; i++)
        {
            var b = _box[i];
            foreach (var (x, z) in PointGrid.Cells(Points[Lines[i].U], Points[Lines[i].V], 2, cell))
            {
                int me = _inCell.Add((i, -1));
                ref var ends = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, CellKey.Of(x, z), out bool known);
                if (!known) { ends = (me, me); continue; }
                int last = ends.Last;
                for (int k = ends.First; ; k = _inCell[k].Next)
                {
                    int j = _inCell[k].Line;
                    if (_fresh[i] || _fresh[j])
                    {
                        ref readonly var c = ref _box[j];
                        if (!(b.X1 < c.X0 || c.X1 < b.X0 || b.Z1 < c.Z0 || c.Z1 < b.Z0)) Meet(j, i);
                    }
                    if (k == last) break;
                }
                _inCell[last].Next = me;
                ends.Last = me;
            }
        }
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
