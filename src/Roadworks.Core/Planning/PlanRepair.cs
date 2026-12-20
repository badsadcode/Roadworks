using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>
/// Makes thin triangles of a finished plan thicker, without touching anything that matters: diagonals are swapped only
/// between two triangles of one owner, and a point that moves a few millimetres takes all its triangles along, and a
/// new point goes inside one owner's ground, on the surface that is there. None of that can open a gap. Needed after seams are matched, which puts points where the triangulation did not expect them (D15).
/// </summary>
internal sealed class PlanRepair
{
    private const double Thin = 0.0045;
    /// <summary>Just enough to pass for no sliver, whoever measures it.</summary>
    private const double Sure = ResultCheck.Sliver + 0.0001;
    private readonly List<Mm> _v;
    private readonly List<(int A, int B, int C)> _tri;
    private readonly List<int> _across;
    private readonly List<double> _height, _lift;
    private readonly List<Ground> _owner;

    private PlanRepair(Plan plan)
    {
        (_v, _tri, _across, _owner) = ((List<Mm>)plan.Vertices, (List<(int, int, int)>)plan.Triangles, (List<int>)plan.Across, (List<Ground>)plan.Owner);
        (_height, _lift) = ((List<double>)plan.Height, (List<double>)plan.Lift);
    }

    /// <param name="plan">Changed in place.</param>
    /// <param name="stays">Says which points must not move: those on seams belong to two sheets.</param>
    public static void Run(Plan plan, Func<Mm, bool> stays)
    {
        var r = new PlanRepair(plan);
        // each step can open the way for the others
        for (int round = 0; round < 4 && Enumerable.Range(0, r._tri.Count).Any(t => r.Height(t) < Thin); round++)
        {
            r.Swap();
            r.Nudge(stays);
            r.Widen();
        }
        // what is still a sliver then has no better answer than moving one of its other corners, whichever way helps
        for (int round = 0; round < 8 && Enumerable.Range(0, r._tri.Count).Any(t => r.Height(t) < Sure); round++)
        {
            r.Shift(stays);
            r.Swap();
        }
    }

    private void Shift(Func<Mm, bool> stays)
    {
        foreach (int t in Enumerable.Range(0, _tri.Count).Where(t => Height(t) < Sure).ToList())
        {
            double best = Height(t) * 1.01 + 1e-6;
            int move = -1;
            Mm place = default;
            for (int i = 0; i < 3; i++)
            {
                int v = Corner(t, i);
                if (stays(_v[v])) continue;
                var round = _tri.Where(x => x.A == v || x.B == v || x.C == v).ToList();
                foreach (int far in new[] { 4, 8, 14 })
                    for (int way = 0; way < 12; way++)
                    {
                        var to = new Mm(_v[v].X + (long)Math.Round(far * Math.Cos(way * Math.PI / 6)), _v[v].Z + (long)Math.Round(far * Math.Sin(way * Math.PI / 6)));
                        double h = round.Min(x => Height(x.A, x.B, x.C, v, to));
                        if (h > best && !_v.Contains(to)) { best = h; move = v; place = to; }
                    }
            }
            if (move >= 0) _v[move] = place;
        }
    }

    private int Corner(int t, int i) => (i % 3) switch { 0 => _tri[t].A, 1 => _tri[t].B, _ => _tri[t].C };

    private double Height(int a, int b, int c, int moved = -1, Mm to = default)
    {
        P2 p = (a == moved ? to : _v[a]).ToP2(), q = (b == moved ? to : _v[b]).ToP2(), r = (c == moved ? to : _v[c]).ToP2();
        return P2.Cross(q - p, r - p) / Math.Max(P2.Distance(p, q), Math.Max(P2.Distance(q, r), P2.Distance(r, p)));
    }

    private double Height(int t) => Height(_tri[t].A, _tri[t].B, _tri[t].C);

    private void Swap()
    {
        for (int round = 0; round < 6; round++)
        {
            bool any = false;
            for (int t = 0; t < _tri.Count; t++)
            {
                double now = Height(t);
                if (now >= Thin) continue;
                double best = 1.01 * now + 1e-6;
                int swap = -1, other = -1;
                for (int i = 0; i < 3; i++)
                {
                    int u = _across[3 * t + i];
                    if (u < 0 || _owner[u] != _owner[t]) continue;
                    int j = Enumerable.Range(0, 3).First(k => _across[3 * u + k] == t), a = Corner(t, i), b = Corner(t, i + 1), c = Corner(t, i + 2), d = Corner(u, j);
                    if (Exact.Orient(_v[d], _v[a], _v[b]) <= 0 || Exact.Orient(_v[a], _v[d], _v[c]) <= 0) continue;
                    double h = Math.Min(Height(d, a, b), Height(a, d, c));
                    if (h > best) { best = h; swap = i; other = j; }
                }
                if (swap < 0) continue;
                Flip(t, swap, _across[3 * t + swap], other);
                any = true;
            }
            if (!any) return;
        }
    }

    private void Flip(int t, int i, int u, int j)
    {
        int a = Corner(t, i), b = Corner(t, i + 1), c = Corner(t, i + 2), d = Corner(u, j);
        int nb = _across[3 * t + (i + 1) % 3], nc = _across[3 * t + (i + 2) % 3], mc = _across[3 * u + (j + 1) % 3], mb = _across[3 * u + (j + 2) % 3];
        _tri[t] = (d, a, b);
        _tri[u] = (a, d, c);
        (_across[3 * t], _across[3 * t + 1], _across[3 * t + 2]) = (nc, mc, u);
        (_across[3 * u], _across[3 * u + 1], _across[3 * u + 2]) = (mb, nb, t);
        Relink(mc, u, t);
        Relink(nb, t, u);
    }

    private void Relink(int t, int from, int to)
    {
        if (t < 0) return;
        for (int k = 0; k < 3; k++) if (_across[3 * t + k] == from) { _across[3 * t + k] = to; return; }
    }

    /// <summary>
    /// A far corner that looks almost edge-on at a short piece of curve makes a splinter no swap can cure. A point in the
    /// middle of the neighbouring triangle can: the short piece then belongs to that point.
    /// </summary>
    private void Widen()
    {
        foreach (int t in Enumerable.Range(0, _tri.Count).Where(t => Height(t) < Thin).ToList())
        {
            double best = Height(t) * 1.01 + 1e-6;
            int take = -1;
            Mm place = default;
            for (int i = 0; i < 3; i++)
            {
                int u = _across[3 * t + i];
                if (u < 0 || _owner[u] != _owner[t]) continue;
                int j = Enumerable.Range(0, 3).First(k => _across[3 * u + k] == t);
                int a = Corner(t, i), b = Corner(t, i + 1), c = Corner(t, i + 2), d = Corner(u, j);
                foreach (double near in new[] { 1 / 3.0, 0.15, 0.05 })
                {
                    // from the middle of the shared edge towards the neighbour's far corner
                    var m = Mm.From(P2.Lerp((_v[b].ToP2() + _v[c].ToP2()) * 0.5, _v[d].ToP2(), near));
                    if (_v.Contains(m)) continue;
                    double h = new[] { Tall(a, b, m), Tall2(a, m, c), Tall(b, d, m), Tall(d, c, m) }.Min();
                    if (h > best) { best = h; take = i; place = m; }
                }
            }
            if (take >= 0) Put(t, take, place);
        }
        double Tall(int a, int b, Mm m) => Of(_v[a].ToP2(), _v[b].ToP2(), m.ToP2());
        double Tall2(int a, Mm m, int c) => Of(_v[a].ToP2(), m.ToP2(), _v[c].ToP2());
        static double Of(P2 p, P2 q, P2 r) => P2.Cross(q - p, r - p) / Math.Max(P2.Distance(p, q), Math.Max(P2.Distance(q, r), P2.Distance(r, p)));
    }

    /// <summary>t = (a, b, c) and u = (d, c, b) across b-c become four triangles round a new point.</summary>
    private void Put(int t, int i, Mm m)
    {
        int u = _across[3 * t + i], j = Enumerable.Range(0, 3).First(k => _across[3 * u + k] == t);
        int a = Corner(t, i), b = Corner(t, i + 1), c = Corner(t, i + 2), d = Corner(u, j);
        int nb = _across[3 * t + (i + 1) % 3], nc = _across[3 * t + (i + 2) % 3], mc = _across[3 * u + (j + 1) % 3], mb = _across[3 * u + (j + 2) % 3];
        // on the neighbour's own surface
        P2 o = _v[d].ToP2(), e = _v[c].ToP2() - o, f = _v[b].ToP2() - o, w = m.ToP2() - o;
        double area = P2.Cross(e, f), s = P2.Cross(w, f) / area, r = P2.Cross(e, w) / area;
        int v = _v.Count, t2 = _tri.Count, u2 = t2 + 1;
        _v.Add(m);
        _height.Add(_height[d] + s * (_height[c] - _height[d]) + r * (_height[b] - _height[d]));
        _lift.Add(Math.Max(0, _lift[d] + s * (_lift[c] - _lift[d]) + r * (_lift[b] - _lift[d])));
        _tri[t] = (a, b, v); _tri.Add((a, v, c)); _tri[u] = (d, c, v); _tri.Add((d, v, b));
        _owner.Add(_owner[t]); _owner.Add(_owner[u]);
        _across.AddRange(new int[6]);
        void Set(int x, int p, int q, int z) => (_across[3 * x], _across[3 * x + 1], _across[3 * x + 2]) = (p, q, z);
        Set(t, u2, t2, nc);   // (a, b, v): across b-v, v-a, a-b
        Set(t2, u, nb, t);    // (a, v, c): across v-c, c-a, a-v
        Set(u, t2, u2, mb);   // (d, c, v): across c-v, v-d, d-c
        Set(u2, t, mc, u);    // (d, v, b): across v-b, b-d, d-v
        Relink(nb, t, t2);
        Relink(mc, u, u2);
    }

    private void Nudge(Func<Mm, bool> stays)
    {
        foreach (int t in Enumerable.Range(0, _tri.Count).Where(t => Height(t) < Thin).ToList())
        {
            // the corner opposite the longest side
            int i = Enumerable.Range(0, 3).MaxBy(k => P2.Distance(_v[Corner(t, k + 1)].ToP2(), _v[Corner(t, k + 2)].ToP2()));
            int flat = Corner(t, i), p = Corner(t, i + 1), q = Corner(t, i + 2);
            var round = _tri.Where(x => x.A == flat || x.B == flat || x.C == flat).ToList();
            double worst = round.Min(x => Height(x.A, x.B, x.C));
            if (worst >= Thin || stays(_v[flat])) continue;
            P2 away = (_v[q].ToP2() - _v[p].ToP2()).Unit().Right;
            var best = new[] { 3, 5, 7, 9 }.Select(mm => Mm.From(_v[flat].ToP2() + away * (mm / 1000.0)))
                .Select(to => (To: to, Worst: round.Min(x => Height(x.A, x.B, x.C, flat, to)))).MaxBy(x => x.Worst);
            if (best.Worst > worst) _v[flat] = best.To;
        }
    }
}
