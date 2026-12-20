using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>
/// The lines between different owners, as a net: vertices where three or more lines meet stay, the ones in between go
/// when the line can do without them. Both neighbours of a line see every change, because there is only one line.
/// </summary>
internal sealed class Outlines(IReadOnlyList<Mm> source)
{
    private sealed class Edge
    {
        public int U, V, Right, Left;
        /// <summary>Vertices taken out between U and V, in order: the line must stay close to them.</summary>
        public List<int> Gone = [];
        public bool Dead;
    }

    private readonly List<Mm> _points = [.. source];
    private readonly Dictionary<int, List<Edge>> _at = [];
    private readonly List<Edge> _edges = [];
    private PointGrid _grid = null!;

    public IReadOnlyList<Mm> Points => _points;

    public IEnumerable<(int U, int V, int Right, int Left)> Lines() => _edges.Where(e => !e.Dead).Select(e => (e.U, e.V, e.Right, e.Left));

    public void Add(int u, int v, int right, int left)
    {
        var e = new Edge { U = u, V = v, Right = right, Left = left };
        _edges.Add(e);
        Hang(u, e); Hang(v, e);
    }

    private void Hang(int v, Edge e) { if (_at.TryGetValue(v, out var l)) l.Add(e); else _at[v] = [e]; }

    /// <summary>Walks through v when it is in the middle of a line: a → v → c. False where lines meet.</summary>
    private bool Middle(int v, out int a, out int c, out List<int> gone, out int right, out int left)
    {
        a = c = right = left = -1; gone = [];
        var l = _at[v];
        if (l.Count != 2) return false;
        Edge p = l[0], q = l[1];
        a = p.U == v ? p.V : p.U;
        c = q.U == v ? q.V : q.U;
        if (a == c) return false;
        bool pf = p.V == v, qf = q.U == v;
        right = pf ? p.Right : p.Left; left = pf ? p.Left : p.Right;
        if (right != (qf ? q.Right : q.Left) || left != (qf ? q.Left : q.Right)) return false;
        gone = new List<int>(p.Gone.Count + q.Gone.Count + 1);
        if (pf) gone.AddRange(p.Gone); else gone.AddRange(Enumerable.Reverse(p.Gone));
        gone.Add(v);
        if (qf) gone.AddRange(q.Gone); else gone.AddRange(Enumerable.Reverse(q.Gone));
        return true;
    }

    /// <summary>Takes out vertices, least important first, as long as no line strays further than <paramref name="deviation"/>.</summary>
    public void Simplify(double deviation, HashSet<Mm> stay)
    {
        _grid = new PointGrid(_points, 1000);
        var all = _at.Keys.Order().ToList();
        foreach (int v in all) _grid.Add(v);
        var queue = new PriorityQueue<int, (double, int)>();
        var latest = new Dictionary<int, double>();
        void Judge(int v)
        {
            latest.Remove(v);
            if (stay.Contains(_points[v]) || !Middle(v, out int a, out int c, out var gone, out _, out _)) return;
            P2 p = _points[a].ToP2(), q = _points[c].ToP2();
            double off = 0;
            foreach (int g in gone) off = Math.Max(off, _points[g].ToP2().ToSegment(p, q, out _));
            if (off > deviation) return;
            latest[v] = off;
            queue.Enqueue(v, (off, v));
        }
        foreach (int v in all) Judge(v);
        while (queue.TryDequeue(out int v, out var key))
        {
            if (!latest.TryGetValue(v, out double off) || off != key.Item1) continue;
            latest.Remove(v);
            if (!Middle(v, out int a, out int c, out var gone, out int right, out int left)) continue;
            if (_at[a].Any(e => e.U == c || e.V == c) || !Clear(a, v, c)) continue;
            foreach (var e in _at[v])
            {
                e.Dead = true;
                _at[e.U == v ? e.V : e.U].Remove(e);
            }
            _at.Remove(v);
            _grid.Remove(v);
            var made = new Edge { U = a, V = c, Right = right, Left = left, Gone = gone };
            _edges.Add(made);
            Hang(a, made); Hang(c, made);
            Judge(a); Judge(c);
        }
    }

    /// <summary>Whether the line may go straight from a to c: nothing in the triangle it sweeps, nothing left hair-close to it.</summary>
    private bool Clear(int a, int v, int c)
    {
        Mm p = _points[a], m = _points[v], q = _points[c];
        int turn = Exact.Orient(p, m, q);
        P2 pa = p.ToP2(), pq = q.ToP2();
        foreach (int w in Near(p, m, q))
        {
            if (w == a || w == v || w == c) continue;
            Mm x = _points[w];
            if (turn != 0 && Exact.Orient(p, m, x) * turn >= 0 && Exact.Orient(m, q, x) * turn >= 0 && Exact.Orient(q, p, x) * turn >= 0) return false;
            double d = x.ToP2().ToSegment(pa, pq, out double t);
            if (t > 0 && t < 1 && d < Arrangement.Reach / Mm.PerMetre) return false;
        }
        // the other lines leaving a and c must not lie along the new one
        return !Beside(a, c, v) && !Beside(c, a, v);
    }

    /// <summary>A long thin sweep (the usual case) is searched along its line, not through its whole box.</summary>
    private IEnumerable<int> Near(Mm p, Mm m, Mm q)
    {
        const long room = Arrangement.Reach;
        double dx = q.X - p.X, dz = q.Z - p.Z, l = Math.Sqrt(dx * dx + dz * dz);
        // the swept triangle can also reach past the ends of the line from p to q, where a search along it would not look
        double ahead = (m.X - p.X) * dx + (m.Z - p.Z) * dz;
        if (l < 4000 || ahead < 0 || ahead > l * l)
            return _grid.In(new Mm(Math.Min(p.X, Math.Min(m.X, q.X)) - room, Math.Min(p.Z, Math.Min(m.Z, q.Z)) - room),
                new Mm(Math.Max(p.X, Math.Max(m.X, q.X)) + room, Math.Max(p.Z, Math.Max(m.Z, q.Z)) + room));
        double off = Math.Abs((m.X - p.X) * dz - (m.Z - p.Z) * dx) / l;
        var found = new List<int>();
        _grid.Along(p, q, (long)off + 2 * room, found);
        return found;
    }

    /// <summary>
    /// Whether a line from a to c would lie along another line leaving a: hair-close at the far end, or making a needle
    /// (an angle under two degrees) sharper than it was with v. A needle is no gap, but close to its tip the two lines
    /// are nearer to each other than anything in a plan should be.
    /// </summary>
    private bool Beside(int a, int c, int v)
    {
        P2 o = _points[a].ToP2(), d = _points[c].ToP2() - o, before = _points[v].ToP2() - o;
        double l = d.Length;
        foreach (var e in _at[a])
        {
            int w = e.U == a ? e.V : e.U;
            if (w == v) continue;
            P2 f = _points[w].ToP2() - o;
            if (P2.Dot(d, f) <= 0) continue;
            // how far the end of the shorter one is from the longer one
            if (Math.Abs(P2.Cross(d, f)) / Math.Max(l, f.Length) < Arrangement.Reach / Mm.PerMetre) return true;
            double angle = Math.Abs(P2.Cross(d, f)) / (l * f.Length);
            if (angle < 0.035 && (P2.Dot(before, f) <= 0 || angle < 0.99 * Math.Abs(P2.Cross(before, f)) / (before.Length * f.Length))) return true;
        }
        return false;
    }

    /// <summary>Adds vertices where the ground bends under a line. Parallel lines get theirs at about the same place.</summary>
    public void Split(Func<P2, P2, double> bendsAt)
    {
        foreach (var e in _edges.Where(e => !e.Dead).ToList()) Cut(e, 0);
        void Cut(Edge e, int depth)
        {
            P2 a = _points[e.U].ToP2(), b = _points[e.V].ToP2();
            if (depth > 16 || P2.Distance(a, b) < 1) return;
            double at = bendsAt(a, b);
            if (at <= 0) return;
            int m = _points.Count;
            _points.Add(Mm.From(P2.Lerp(a, b, at)));
            e.Dead = true;
            var p = new Edge { U = e.U, V = m, Right = e.Right, Left = e.Left };
            var q = new Edge { U = m, V = e.V, Right = e.Right, Left = e.Left };
            _edges.Add(p); _edges.Add(q);
            Cut(p, depth + 1); Cut(q, depth + 1);
        }
    }

    /// <summary>Adds vertices where a short line crosses the outlines.</summary>
    public void Pin(IReadOnlyList<(P2 A, P2 B)> pins)
    {
        if (pins.Count == 0) return;
        var grid = new Grid<(P2 A, P2 B)>(8);
        foreach (var p in pins) grid.Add(new P2(Math.Min(p.A.X, p.B.X), Math.Min(p.A.Z, p.B.Z)), new P2(Math.Max(p.A.X, p.B.X), Math.Max(p.A.Z, p.B.Z)), p);
        foreach (var e in _edges.Where(e => !e.Dead).ToList())
        {
            P2 a = _points[e.U].ToP2(), b = _points[e.V].ToP2(), d = b - a;
            double l = d.Length;
            var at = new List<double>();
            foreach (var (p, q) in grid.In(new P2(Math.Min(a.X, b.X), Math.Min(a.Z, b.Z)), new P2(Math.Max(a.X, b.X), Math.Max(a.Z, b.Z))))
            {
                double c = P2.Cross(d, q - p);
                if (Math.Abs(c) < 0.05 * l * P2.Distance(p, q)) continue; // nearly alongside
                double t = P2.Cross(p - a, q - p) / c, u = P2.Cross(p - a, d) / c;
                if (u is >= 0 and <= 1 && t * l > 0.08 && (1 - t) * l > 0.08) at.Add(t);
            }
            if (at.Count == 0) continue;
            at.Sort();
            e.Dead = true;
            int from = e.U;
            double last = -1;
            foreach (double t in at)
            {
                if ((t - last) * l < 0.08) continue;
                last = t;
                int m = _points.Count;
                _points.Add(Mm.From(P2.Lerp(a, b, t)));
                _edges.Add(new Edge { U = from, V = m, Right = e.Right, Left = e.Left });
                from = m;
            }
            _edges.Add(new Edge { U = from, V = e.V, Right = e.Right, Left = e.Left });
        }
    }

    /// <summary>Adds a vertex to each of these lines where it passes the given spot. Says whether it could do anything.</summary>
    public bool Widen(List<(Mm At, int U, int V)> wanted)
    {
        bool any = false;
        foreach (var (at, u, v) in wanted)
        {
            var e = _edges.Find(e => !e.Dead && ((e.U == u && e.V == v) || (e.U == v && e.V == u)));
            if (e == null) continue;
            P2 a = _points[e.U].ToP2(), b = _points[e.V].ToP2();
            at.ToP2().ToSegment(a, b, out double t);
            double l = P2.Distance(a, b);
            if (t * l < 0.05 || (1 - t) * l < 0.05) continue;
            int m = _points.Count;
            _points.Add(Mm.From(P2.Lerp(a, b, t)));
            e.Dead = true;
            _edges.Add(new Edge { U = e.U, V = m, Right = e.Right, Left = e.Left });
            _edges.Add(new Edge { U = m, V = e.V, Right = e.Right, Left = e.Left });
            any = true;
        }
        return any;
    }
}
