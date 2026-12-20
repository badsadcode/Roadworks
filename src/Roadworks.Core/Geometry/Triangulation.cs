namespace Roadworks.Geometry;

/// <summary>
/// A constrained Delaunay triangulation in whole millimetres. It covers a huge outer triangle completely, once: every
/// spot is in exactly one triangle, and neighbouring triangles use the same two corners. That is the property the whole
/// plan rests on (docs/CONCEPT.md).
/// </summary>
internal sealed class Triangulation
{
    // triangle t has corners V[3t..3t+2], turning right; N[3t+i] is the triangle across the edge opposite corner i
    private int[] _v = new int[3 * 256], _n = new int[3 * 256];
    private bool[] _c = new bool[3 * 256];
    private readonly List<Mm> _p = [];
    private readonly List<int> _at = [];      // some triangle touching each vertex
    private int _count, _last;
    private readonly Stack<(int T, int I)> _check = new();
    private readonly Queue<(int, int)> _crossed = new();
    private readonly List<(int, int)> _made = [];

    public int TriangleCount => _count;
    public List<Mm> Points => _p;
    public int Corner(int t, int i) => _v[3 * t + i];
    public int Neighbour(int t, int i) => _n[3 * t + i];
    public bool IsFixed(int t, int i) => _c[3 * t + i];
    /// <summary>The first three vertices belong to the huge outer triangle.</summary>
    public bool IsOuter(int t) => Corner(t, 0) < 3 || Corner(t, 1) < 3 || Corner(t, 2) < 3;

    private static readonly Reused.Pool<Triangulation> Free = new(() => new(), 8);
    private Triangulation() { }

    /// <summary>A triangulation of nothing yet, with room for everything in this box. Give it back when it is no longer needed (D23).</summary>
    public static Triangulation Borrow(Mm min, Mm max)
    {
        var t = Free.Borrow();
        t.Start(min, max);
        return t;
    }

    public static void Forget() => Free.Forget();
    public static void Return(Triangulation t) => Free.Return(t);

    public Triangulation(Mm min, Mm max) => Start(min, max);

    private void Start(Mm min, Mm max)
    {
        _p.Clear(); _at.Clear(); _check.Clear();
        _last = 0;
        long size = Math.Max(Math.Max(max.X - min.X, max.Z - min.Z), 1000);
        if (Math.Max(Math.Max(Math.Abs(min.X), Math.Abs(max.X)), Math.Max(Math.Abs(min.Z), Math.Abs(max.Z))) > Exact.Limit)
            throw new ArgumentException("A network must stay within 100 km of its origin; build the map in pieces.");
        long cx = (min.X + max.X) / 2, cz = (min.Z + max.Z) / 2, r = size * 3;
        _p.Add(new Mm(cx - r, cz - r)); _p.Add(new Mm(cx + r, cz - r)); _p.Add(new Mm(cx, cz + r));
        _at.AddRange([0, 0, 0]);
        _v[0] = 0; _v[1] = 1; _v[2] = 2;
        _n[0] = _n[1] = _n[2] = -1;
        _c[0] = _c[1] = _c[2] = false;
        _count = 1;
    }

    private int NewTriangle()
    {
        if (3 * _count + 3 > _v.Length)
        {
            Array.Resize(ref _v, _v.Length * 2); Array.Resize(ref _n, _n.Length * 2); Array.Resize(ref _c, _c.Length * 2);
        }
        return _count++;
    }

    private void Set(int t, int a, int b, int c, int na, int nb, int nc, bool ca, bool cb, bool cc)
    {
        int k = 3 * t;
        _v[k] = a; _v[k + 1] = b; _v[k + 2] = c;
        _n[k] = na; _n[k + 1] = nb; _n[k + 2] = nc;
        _c[k] = ca; _c[k + 1] = cb; _c[k + 2] = cc;
        _at[a] = _at[b] = _at[c] = t;
    }

    private void Relink(int t, int from, int to)
    {
        if (t < 0) return;
        for (int i = 0; i < 3; i++) if (_n[3 * t + i] == from) { _n[3 * t + i] = to; return; }
    }

    private int IndexOfNeighbour(int t, int other)
    {
        // two triangles can share only one edge, except around vertices of degree 2, which a triangulation has not
        for (int i = 0; i < 3; i++) if (_n[3 * t + i] == other) return i;
        throw new InvalidOperationException("Triangulation links broken.");
    }

    /// <summary>The triangle holding p; <paramref name="edge"/> is the edge p lies on, or -1.</summary>
    private int Locate(Mm p, out int edge)
    {
        int t = _last < _count ? _last : 0, steps = 0;
        while (true)
        {
            edge = -1;
            int next = -1;
            int start = steps % 3; // varies the first edge tried, so the walk cannot go round in circles
            for (int k = 0; k < 3; k++)
            {
                int i = (k + start) % 3;
                int o = Exact.Orient(_p[_v[3 * t + (i + 1) % 3]], _p[_v[3 * t + (i + 2) % 3]], p);
                if (o < 0) { next = _n[3 * t + i]; break; }
                if (o == 0) edge = i;
            }
            if (next < 0) { _last = t; return t; }
            t = next;
            if (++steps > 10 * _count + 100) throw new InvalidOperationException("Triangulation walk does not end.");
        }
    }

    /// <summary>The triangle a spot lies in (or on the edge of).</summary>
    public int Find(Mm p) => Locate(p, out _);

    /// <summary>Adds a vertex (its number comes back). A vertex on a fixed edge splits that edge.</summary>
    public int Add(Mm p)
    {
        int t = Locate(p, out int e);
        for (int i = 0; i < 3; i++) if (_p[_v[3 * t + i]] == p) return _v[3 * t + i];
        int v = _p.Count;
        _p.Add(p); _at.Add(t);
        if (e < 0)
        {
            int a = _v[3 * t], b = _v[3 * t + 1], c = _v[3 * t + 2];
            int na = _n[3 * t], nb = _n[3 * t + 1], nc = _n[3 * t + 2];
            bool ca = _c[3 * t], cb = _c[3 * t + 1], cc = _c[3 * t + 2];
            int t1 = NewTriangle(), t2 = NewTriangle();
            Set(t, v, b, c, na, t1, t2, ca, false, false);
            Set(t1, a, v, c, t, nb, t2, false, cb, false);
            Set(t2, a, b, v, t, t1, nc, false, false, cc);
            Relink(nb, t, t1); Relink(nc, t, t2);
            _check.Push((t, 0)); _check.Push((t1, 1)); _check.Push((t2, 2));
        }
        else
        {
            // t = (a, b, c) with p on b-c; u = (d, c, b) across it
            int a = _v[3 * t + e], b = _v[3 * t + (e + 1) % 3], c = _v[3 * t + (e + 2) % 3];
            int u = _n[3 * t + e];
            int nb = _n[3 * t + (e + 1) % 3], nc = _n[3 * t + (e + 2) % 3];
            bool fix = _c[3 * t + e], cb = _c[3 * t + (e + 1) % 3], cc = _c[3 * t + (e + 2) % 3];
            if (u < 0) throw new InvalidOperationException("Vertex outside the triangulation.");
            int f = IndexOfNeighbour(u, t);
            int d = _v[3 * u + f];
            int uc = _n[3 * u + (f + 1) % 3], ub = _n[3 * u + (f + 2) % 3]; // opposite c, opposite b
            bool fc = _c[3 * u + (f + 1) % 3], fb = _c[3 * u + (f + 2) % 3];
            int t1 = NewTriangle(), u1 = NewTriangle();
            Set(t, a, b, v, u1, t1, nc, fix, false, cc);    // edge b-v borders u1
            Set(t1, a, v, c, u, nb, t, fix, cb, false);     // edge v-c borders u
            Set(u, d, c, v, t1, u1, ub, fix, false, fb);
            Set(u1, d, v, b, t, uc, u, fix, fc, false);
            Relink(nb, t, t1); Relink(uc, u, u1);
            _check.Push((t, 2)); _check.Push((t1, 1)); _check.Push((u, 2)); _check.Push((u1, 1));
        }
        Legalise();
        return v;
    }

    private void Legalise()
    {
        while (_check.Count > 0)
        {
            var (t, i) = _check.Pop();
            if (_c[3 * t + i]) continue;
            int u = _n[3 * t + i];
            if (u < 0) continue;
            int j = IndexOfNeighbour(u, t);
            if (!Exact.InCircle(_p[_v[3 * t]], _p[_v[3 * t + 1]], _p[_v[3 * t + 2]], _p[_v[3 * u + j]])) continue;
            Flip(t, i, u, j);
            _check.Push((t, 0)); _check.Push((t, 1)); _check.Push((u, 0)); _check.Push((u, 1));
        }
    }

    /// <summary>Swaps the diagonal between t and u. Afterwards the new diagonal is opposite corner 2 of both.</summary>
    private void Flip(int t, int i, int u, int j)
    {
        int a = _v[3 * t + i], b = _v[3 * t + (i + 1) % 3], c = _v[3 * t + (i + 2) % 3], d = _v[3 * u + j];
        int nb = _n[3 * t + (i + 1) % 3], nc = _n[3 * t + (i + 2) % 3];
        bool cb = _c[3 * t + (i + 1) % 3], cc = _c[3 * t + (i + 2) % 3];
        // u = (d, c, b)
        int mc = _n[3 * u + (j + 1) % 3], mb = _n[3 * u + (j + 2) % 3];
        bool fc = _c[3 * u + (j + 1) % 3], fb = _c[3 * u + (j + 2) % 3];
        // new: t = (d, a, b) and u = (a, d, c), sharing a-d
        Set(t, d, a, b, nc, mc, u, cc, fc, false);
        Set(u, a, d, c, mb, nb, t, fb, cb, false);
        Relink(mc, u, t); Relink(nb, t, u);
    }

    /// <summary>Finds the triangle with the directed edge a→b (corner i is opposite it).</summary>
    private bool FindEdge(int a, int b, out int t, out int i)
    {
        int start = _at[a];
        t = start;
        do
        {
            int k = CornerOf(t, a);
            if (_v[3 * t + (k + 1) % 3] == b) { i = (k + 2) % 3; return true; }
            t = _n[3 * t + (k + 1) % 3]; // next triangle round a
        } while (t >= 0 && t != start);
        if (t < 0)
        {
            t = start;
            while (true)
            {
                int k = CornerOf(t, a);
                t = _n[3 * t + (k + 2) % 3];
                if (t < 0 || t == start) break;
                k = CornerOf(t, a);
                if (_v[3 * t + (k + 1) % 3] == b) { i = (k + 2) % 3; return true; }
            }
        }
        i = -1; t = -1;
        return false;
    }

    private int CornerOf(int t, int v)
    {
        for (int i = 0; i < 3; i++) if (_v[3 * t + i] == v) return i;
        throw new InvalidOperationException("Triangulation links broken.");
    }

    /// <summary>
    /// Makes a–b an edge that stays. The caller promises no vertex lies on it and no other fixed edge crosses it
    /// (that is what <see cref="Planning.Arrangement"/> is for); breaking the promise throws.
    /// </summary>
    public void Fix(int a, int b)
    {
        if (FindEdge(a, b, out int t, out int i) || FindEdge(b, a, out t, out i)) { MarkFixed(t, i); return; }
        Mm pa = _p[a], pb = _p[b];

        // the edges a–b crosses, found by walking from a
        var crossed = _crossed;
        crossed.Clear();
        t = _at[a];
        int start = t;
        while (true)
        {
            int k = CornerOf(t, a);
            int r = _v[3 * t + (k + 1) % 3], l = _v[3 * t + (k + 2) % 3];
            if (Exact.Orient(pa, pb, _p[r]) <= 0 && Exact.Orient(pa, pb, _p[l]) >= 0 && Exact.Orient(_p[r], _p[l], pb) <= 0) { i = k; break; }
            t = _n[3 * t + (k + 1) % 3];
            if (t < 0 || t == start) throw new InvalidOperationException("Cannot start a fixed edge.");
        }
        while (true)
        {
            int r = _v[3 * t + (i + 1) % 3], l = _v[3 * t + (i + 2) % 3];
            if (_c[3 * t + i]) throw new InvalidOperationException($"Two fixed edges cross: {pa.ToP2()} to {pb.ToP2()} and {_p[r].ToP2()} to {_p[l].ToP2()}.");
            if (Exact.Orient(pa, pb, _p[r]) == 0 || Exact.Orient(pa, pb, _p[l]) == 0) throw new InvalidOperationException("A vertex lies on a fixed edge.");
            crossed.Enqueue((r, l));
            int u = _n[3 * t + i];
            int j = IndexOfNeighbour(u, t);
            int d = _v[3 * u + j];
            if (d == b) break;
            int o = Exact.Orient(pa, pb, _p[d]);
            if (o == 0) throw new InvalidOperationException("A vertex lies on a fixed edge.");
            // u = (d, l, r): leave through d-l when d is on r's side, through r-d otherwise
            t = u;
            i = o < 0 ? CornerOf(u, r) : CornerOf(u, l);
        }

        var made = _made;
        made.Clear();
        int guard = 0, limit = 1000 + crossed.Count * crossed.Count * 20;
        while (crossed.Count > 0)
        {
            if (++guard > limit) throw new InvalidOperationException("A fixed edge cannot be put in.");
            var (r, l) = crossed.Dequeue();
            if (!FindEdge(r, l, out t, out i)) throw new InvalidOperationException("Triangulation links broken.");
            int u = _n[3 * t + i], j = IndexOfNeighbour(u, t);
            int p = _v[3 * t + i], q = _v[3 * u + j];
            // only a strictly convex four-cornered shape can swap its diagonal
            if (Exact.Orient(_p[p], _p[r], _p[q]) <= 0 || Exact.Orient(_p[q], _p[l], _p[p]) <= 0) { crossed.Enqueue((r, l)); continue; }
            Flip(t, i, u, j);
            if ((p == a && q == b) || (p == b && q == a)) continue;
            if (p == a || p == b || q == a || q == b) { made.Add((p, q)); continue; }
            int op = Exact.Orient(pa, pb, _p[p]), oq = Exact.Orient(pa, pb, _p[q]);
            if (op * oq < 0) crossed.Enqueue((p, q)); else made.Add((p, q));
        }
        if (!FindEdge(a, b, out t, out i)) throw new InvalidOperationException("A fixed edge is missing.");
        MarkFixed(t, i);
        foreach (var (p, q) in made)
            if (FindEdge(p, q, out t, out i)) _check.Push((t, i));
        Legalise();
    }

    private void MarkFixed(int t, int i)
    {
        _c[3 * t + i] = true;
        int u = _n[3 * t + i];
        if (u >= 0) _c[3 * u + IndexOfNeighbour(u, t)] = true;
    }

    /// <summary>
    /// Swaps diagonals of triangles thinner than this where that makes the thinnest of the two less thin. (Round
    /// triangles are what the triangulation goes for by itself, but beside a very flat curve that leaves splinters.)
    /// </summary>
    public void Thicken(double thin)
    {
        double Height(int a, int b, int c)
        {
            P2 p = _p[a].ToP2(), q = _p[b].ToP2(), r = _p[c].ToP2();
            return P2.Cross(q - p, r - p) / Math.Max(P2.Distance(p, q), Math.Max(P2.Distance(q, r), P2.Distance(r, p)));
        }
        for (int round = 0; round < 4; round++)
        {
            bool any = false;
            for (int t = 0; t < _count; t++)
            {
                if (IsOuter(t) || Height(_v[3 * t], _v[3 * t + 1], _v[3 * t + 2]) >= thin) continue;
                double best = 1.01 * Height(_v[3 * t], _v[3 * t + 1], _v[3 * t + 2]);
                int swap = -1;
                for (int i = 0; i < 3; i++)
                {
                    int u = _n[3 * t + i];
                    if (_c[3 * t + i] || u < 0 || IsOuter(u)) continue;
                    int j = IndexOfNeighbour(u, t), a = _v[3 * t + i], b = _v[3 * t + (i + 1) % 3], c = _v[3 * t + (i + 2) % 3], d = _v[3 * u + j];
                    if (Exact.Orient(_p[d], _p[a], _p[b]) <= 0 || Exact.Orient(_p[a], _p[d], _p[c]) <= 0) continue;
                    double h = Math.Min(Height(d, a, b), Height(a, d, c));
                    if (h > best && h > 1.01 * Math.Min(best / 1.01, Height(d, c, b))) { best = h; swap = i; }
                }
                if (swap < 0) continue;
                int v = _n[3 * t + swap];
                Flip(t, swap, v, IndexOfNeighbour(v, t));
                any = true;
            }
            if (!any) return;
        }
    }
}
