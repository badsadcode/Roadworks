namespace Roadworks.Geometry.Reused;

/// <summary>
/// Cuts lines where they cross or touch, so that afterwards they only meet at their ends. Put lines into
/// <see cref="Points"/> and <see cref="Lines"/>, call <see cref="Cross"/> or <see cref="Snap"/>, and find the pieces in
/// <see cref="CutPoints"/> and <see cref="Pieces"/>, in the order of the lines.
/// </summary>
internal sealed class Noder
{
    /// <summary>A run of points. <paramref name="Tag"/> is the caller's; pieces get the one of their line.</summary>
    public readonly record struct Line(int Start, int Count, int Tag);

    public Pile<P2> Points { get; private set; } = new();
    public Pile<Line> Lines { get; private set; } = new();
    public Pile<P2> CutPoints { get; } = new();
    public Pile<Line> Pieces { get; } = new();

    public void Start() { Points.Clear(); Lines.Clear(); }

    /// <summary>Cuts at the exact crossings. With rounded numbers the pieces can still cross by a hair: <see cref="Clean"/> tells.</summary>
    public void Cross()
    {
        _job = Job.Cross;
        Search(Points, Lines, 0);
        Split();
    }

    /// <summary>Whether the pieces really meet at their ends only.</summary>
    public bool Clean()
    {
        _job = Job.Check;
        _found = false;
        Search(CutPoints, Pieces, 0);
        return !_found;
    }

    /// <summary>Cuts too, but points closer together than the tolerance (about a millionth of a millimetre) become one.</summary>
    public void Snap(double tolerance)
    {
        _tolerance = tolerance;
        _spots.Clear();
        _cells.Start(Points.Count);
        // a few points from all over first
        foreach (var line in Lines.Span)
        {
            double r = 0;
            for (int i = 0; i < line.Count / 100; i++)
            {
                r += (Math.Sqrt(5) - 1) / 2;
                if (r >= 1) r -= Math.Floor(r);
                Spot(Points[line.Start + (int)(line.Count * r)]);
            }
        }
        _snapped.Clear(); _snappedLines.Clear();
        foreach (var line in Lines.Span)
        {
            int start = _snapped.Count;
            for (int i = 0; i < line.Count; i++)
            {
                P2 p = Spot(Points[line.Start + i]);
                if (_snapped.Count == start || !Robust.Same(_snapped[_snapped.Count - 1], p)) _snapped.Add(p);
            }
            _snappedLines.Add(new(start, _snapped.Count - start, line.Tag));
        }
        (Points, _snapped) = (_snapped, Points);
        (Lines, _snappedLines) = (_snappedLines, Lines);
        _job = Job.Snap;
        Search(Points, Lines, 2 * tolerance);
        Split();
    }

    private Pile<P2> _snapped = new();
    private Pile<Line> _snappedLines = new();
    private double _tolerance;
    private readonly Pile<P2> _spots = new();
    private readonly SpotTable _cells = new();

    /// <summary>The known point nearest to this one within the tolerance, or else this one, known from now on.</summary>
    private P2 Spot(in P2 p)
    {
        const double size = 1000; // cells of a millimetre
        double x0 = Math.Floor((p.X - _tolerance) * size), x1 = Math.Floor((p.X + _tolerance) * size);
        double z0 = Math.Floor((p.Z - _tolerance) * size), z1 = Math.Floor((p.Z + _tolerance) * size);
        int best = -1;
        double least = 0;
        for (double x = x0; x <= x1; x++)
            for (double z = z0; z <= z1; z++)
                for (int i = _cells.First(SpotTable.Hash(x, z)); i >= 0; i = _cells.Next(i))
                {
                    double d = Robust.Distance(p, _spots[i]);
                    if (d > _tolerance || (best >= 0 && (d > least || (d == least && Robust.Compare(_spots[i], _spots[best]) >= 0)))) continue;
                    best = i; least = d;
                }
        if (best >= 0) return _spots[best];
        _cells.Add(SpotTable.Hash(Math.Floor(p.X * size), Math.Floor(p.Z * size)));
        _spots.Add(p);
        return p;
    }

    // ---- what happens where two segments come together

    private enum Job { Cross, Snap, Check }
    private Job _job;
    private bool _found;

    /// <summary>A place where a line is cut: after corner Segment, or on it when not Inside the segment.</summary>
    private struct Node { public int Segment, Next; public P2 At; public bool Inside; }
    private readonly Pile<Node> _nodes = new(), _own = new();
    private readonly Pile<int> _firstNode = new();

    private void Cut(int line, int segment, in P2 at)
    {
        ref readonly var l = ref _lines[line];
        if (segment + 1 < l.Count && Robust.Same(at, _points[l.Start + segment + 1])) segment++;
        ref int first = ref _firstNode[line];
        first = _nodes.Add(new() { Segment = segment, At = at, Inside = !Robust.Same(at, _points[l.Start + segment]), Next = first });
    }

    private void Test(int line0, int i0, int line1, int i1)
    {
        if (line0 == line1 && i0 == i1) return;
        ref readonly var l0 = ref _lines[line0]; ref readonly var l1 = ref _lines[line1];
        P2 a = _points[l0.Start + i0], b = _points[l0.Start + i0 + 1], c = _points[l1.Start + i1], d = _points[l1.Start + i1 + 1];
        bool beside = line0 == line1 && Math.Abs(i0 - i1) == 1;
        switch (_job)
        {
            case Job.Cross:
            {
                int n = Robust.Meet(a, b, c, d, out P2 m, out P2 o);
                if (n == 0 || (n == 1 && beside)) return;
                Cut(line0, i0, m); if (n == 2) Cut(line0, i0, o);
                Cut(line1, i1, m); if (n == 2) Cut(line1, i1, o);
                return;
            }
            case Job.Snap:
                if (!beside && Robust.Meet(a, b, c, d, out P2 at, out _) == 1)
                {
                    at = Spot(at);
                    Cut(line0, i0, at); Cut(line1, i1, at);
                }
                Near(line0, i0, a, line1, i1, c, d); Near(line0, i0, b, line1, i1, c, d);
                Near(line1, i1, c, line0, i0, a, b); Near(line1, i1, d, line0, i0, a, b);
                return;
            default:
                if (_found) return;
                int k = Robust.Meet(a, b, c, d, out P2 p, out P2 q);
                if (k > 0 && (Within(p, a, b, c, d) || (k == 2 && Within(q, a, b, c, d)))) { _found = true; return; }
                if (beside) return;
                bool a0 = i0 == 0, b0 = i0 + 2 == l0.Count, c0 = i1 == 0, d0 = i1 + 2 == l1.Count;
                _found = (!(a0 && c0) && Robust.Same(a, c)) || (!(a0 && d0) && Robust.Same(a, d)) || (!(b0 && c0) && Robust.Same(b, c)) || (!(b0 && d0) && Robust.Same(b, d));
                return;
        }
    }

    private static bool Within(in P2 p, in P2 a, in P2 b, in P2 c, in P2 d) =>
        (!Robust.Same(p, a) && !Robust.Same(p, b)) || (!Robust.Same(p, c) && !Robust.Same(p, d));

    /// <summary>An end of one segment that lies on the other one, as far as anyone can tell.</summary>
    private void Near(int line, int i, in P2 p, int other, int j, in P2 a, in P2 b)
    {
        if (Robust.Distance(p, a) < _tolerance || Robust.Distance(p, b) < _tolerance || !(Robust.ToSegment(p, a, b) < _tolerance)) return;
        Cut(other, j, p); Cut(line, i, p);
    }

    // ---- the pieces

    /// <summary>Puts the places of one line in the order in which it passes them.</summary>
    private sealed class Order : IComparer<Node>
    {
        public Pile<P2> Points = null!;
        public int Start;

        public int Compare(Node a, Node b)
        {
            if (a.Segment != b.Segment) return a.Segment < b.Segment ? -1 : 1;
            if (Robust.Same(a.At, b.At)) return 0;
            if (!a.Inside) return -1;
            if (!b.Inside) return 1;
            P2 p = Points[Start + a.Segment], q = Points[Start + a.Segment + 1];
            double dx = q.X - p.X, dz = q.Z - p.Z;
            int x = a.At.X < b.At.X ? -1 : a.At.X > b.At.X ? 1 : 0, z = a.At.Z < b.At.Z ? -1 : a.At.Z > b.At.Z ? 1 : 0;
            if (dx < 0) x = -x;
            if (dz < 0) z = -z;
            return Math.Abs(dx) >= Math.Abs(dz) ? x != 0 ? x : z : z != 0 ? z : x;
        }
    }
    private readonly Order _order = new();

    private void Sort()
    {
        if (_own.Count < 12)
        {
            for (int i = 1; i < _own.Count; i++)
            {
                var n = _own[i];
                int j = i;
                for (; j > 0 && _order.Compare(_own[j - 1], n) > 0; j--) _own[j] = _own[j - 1];
                _own[j] = n;
            }
        }
        else _own.Span.Sort(_order);
        int kept = 1;
        for (int i = 1; i < _own.Count; i++) if (_order.Compare(_own[kept - 1], _own[i]) != 0) _own[kept++] = _own[i];
        _own.Cut(kept);
    }

    private void Split()
    {
        CutPoints.Clear(); Pieces.Clear();
        _order.Points = Points;
        for (int n = 0; n < Lines.Count; n++)
        {
            var line = Lines[n];
            _order.Start = line.Start;
            _own.Clear();
            _own.Add(new() { At = Points[line.Start] });
            for (int i = _firstNode[n]; i >= 0; i = _nodes[i].Next) _own.Add(_nodes[i]);
            _own.Add(new() { Segment = line.Count - 1, At = Points[line.Start + line.Count - 1] });
            Sort();
            // a line that goes somewhere and straight back is cut where it turns
            int sorted = _own.Count;
            for (int i = 0; i + 1 < sorted; i++)
            {
                var (a, b) = (_own[i], _own[i + 1]);
                if (Robust.Same(a.At, b.At) && b.Segment - a.Segment - (b.Inside ? 0 : 1) == 1) _own.Add(new() { Segment = a.Segment + 1, At = Points[line.Start + a.Segment + 1] });
            }
            for (int i = 0; i + 2 < line.Count; i++)
                if (Robust.Same(Points[line.Start + i], Points[line.Start + i + 2])) _own.Add(new() { Segment = i + 1, At = Points[line.Start + i + 1] });
            if (_own.Count > sorted) Sort();

            for (int i = 0; i + 1 < _own.Count; i++)
            {
                var (a, b) = (_own[i], _own[i + 1]);
                int start = CutPoints.Count;
                CutPoints.Add(a.At);
                for (int k = a.Segment + 1; k <= b.Segment; k++) CutPoints.Add(Points[line.Start + k]);
                if (b.Inside) CutPoints.Add(b.At);
                Pieces.Add(new(start, CutPoints.Count - start, line.Tag));
            }
        }
    }

    // ---- which segments are worth testing

    /// <summary>Part of a line that goes into one quarter all the way: its box is the box of its two ends.</summary>
    private struct Run { public int Line, From, To; public Box Box; }

    private const int PerNode = 16;
    private Pile<P2> _points = null!;
    private Pile<Line> _lines = null!;
    private readonly Pile<Run> _runs = new();
    private readonly Pile<int> _items = new(), _curve = new(), _layers = new();
    private readonly Pile<Box> _boxes = new(), _itemBoxes = new();

    private void Search(Pile<P2> points, Pile<Line> lines, double tolerance)
    {
        (_points, _lines) = (points, lines);
        _nodes.Clear();
        _firstNode.Fill(lines.Count, -1);
        _runs.Clear();
        for (int n = 0; n < lines.Count; n++)
        {
            var line = lines[n];
            var p = points.Span.Slice(line.Start, line.Count);
            int from = 0;
            do
            {
                int to = RunEnd(p, from);
                _runs.Add(new() { Line = n, From = from, To = to, Box = Box.Of(p[from], p[to]).Grown(tolerance) });
                from = to;
            } while (from < line.Count - 1);
        }
        Plant();
        _itemBoxes.Clear();
        foreach (int i in _items.Span) _itemBoxes.Add(_runs[i].Box);
        for (int r = 0; r < _runs.Count; r++)
        {
            if (_layers.Count == 0) Items(0, r, tolerance);
            else
            {
                int top = _layers.Count - 2;
                for (int i = 0; i < _layers[top + 1] - _layers[top]; i++) Branch(top, i, r, tolerance);
            }
            if (_found && _job == Job.Check) return;
        }
    }

    private static int RunEnd(Span<P2> p, int from)
    {
        int i = from;
        while (i < p.Length - 1 && Robust.Same(p[i], p[i + 1])) i++;
        if (i >= p.Length - 1) return p.Length - 1;
        int quarter = Robust.Quarter(p[i + 1].X - p[i].X, p[i + 1].Z - p[i].Z), j = from + 1;
        // compared, not subtracted: so that a difference too small to write down still counts
        quarter = p[i + 1].X >= p[i].X ? p[i + 1].Z >= p[i].Z ? 0 : 3 : p[i + 1].Z >= p[i].Z ? 1 : 2;
        for (; j < p.Length; j++)
        {
            P2 a = p[j - 1], b = p[j];
            if (Robust.Same(a, b)) continue;
            if ((b.X >= a.X ? b.Z >= a.Z ? 0 : 3 : b.Z >= a.Z ? 1 : 2) != quarter) break;
        }
        return j - 1;
    }

    /// <summary>Sorts the runs along a curve that fills the plane and puts boxes around every sixteen, and around those, until few are left.</summary>
    private void Plant()
    {
        int n = _runs.Count;
        _items.Clear(); _layers.Clear(); _boxes.Clear();
        for (int i = 0; i < n; i++) _items.Add(i);
        if (n <= PerNode) return;
        var all = Box.Nothing;
        for (int i = 0; i < n; i++) all = all.With(_runs[i].Box);
        double wide = (all.X1 - all.X0) / 4095, deep = (all.Z1 - all.Z0) / 4095;
        _curve.Clear();
        for (int i = 0; i < n; i++)
        {
            var b = _runs[i].Box;
            _curve.Add(Hilbert((int)(((b.X1 - b.X0) / 2 + b.X0 - all.X0) / wide), (int)(((b.Z1 - b.Z0) / 2 + b.Z0 - all.Z0) / deep)));
        }
        Arrange(0, n - 1);
        int count = n, start = 0;
        do { _layers.Add(start); count = (count + PerNode - 1) / PerNode; start += count; } while (count > 1);
        for (int layer = 0; layer + 1 < _layers.Count; layer++)
            for (int i = _layers[layer]; i < _layers[layer + 1]; i++)
            {
                var box = Box.Nothing;
                int first = (i - _layers[layer]) * PerNode;
                if (layer == 0) for (int k = first; k < Math.Min(first + PerNode, n); k++) box = box.With(_runs[_items[k]].Box);
                else for (int k = first; k < first + PerNode && _layers[layer - 1] + k < _layers[layer]; k++) box = box.With(_boxes[_layers[layer - 1] + k]);
                _boxes.Add(box);
            }
    }

    /// <summary>Sorts only as far as it matters: which sixteen are together.</summary>
    private void Arrange(int low, int high)
    {
        while (low / PerNode < high / PerNode)
        {
            int middle = _curve[(low + high) >> 1], i = low - 1, j = high + 1;
            while (true)
            {
                do i++; while (_curve[i] < middle);
                do j--; while (_curve[j] > middle);
                if (i >= j) break;
                (_items[i], _items[j]) = (_items[j], _items[i]);
                (_curve[i], _curve[j]) = (_curve[j], _curve[i]);
            }
            Arrange(low, j);
            low = j + 1;
        }
    }

    private void Branch(int layer, int node, int run, double tolerance)
    {
        if (!_boxes[_layers[layer] + node].Meets(_runs[run].Box)) return;
        if (layer == 0) { Items(node * PerNode, run, tolerance); return; }
        for (int i = node * PerNode; i < node * PerNode + PerNode && _layers[layer - 1] + i < _layers[layer]; i++) Branch(layer - 1, i, run, tolerance);
    }

    private void Items(int from, int run, double tolerance)
    {
        ref readonly var a = ref _runs[run];
        int to = Math.Min(from + PerNode, _runs.Count);
        for (int i = from; i < to; i++)
        {
            if (_items[i] <= run || !_itemBoxes[i].Meets(a.Box)) continue;
            ref readonly var b = ref _runs[_items[i]];
            Halve(a.Line, a.From, a.To, b.Line, b.From, b.To, tolerance);
        }
    }

    private void Halve(int l0, int a0, int b0, int l1, int a1, int b1, double tolerance)
    {
        if (b0 - a0 == 1 && b1 - a1 == 1) { Test(l0, a0, l1, a1); return; }
        int s0 = _lines[l0].Start, s1 = _lines[l1].Start;
        if (!Robust.BoxesMeet(_points[s0 + a0], _points[s0 + b0], _points[s1 + a1], _points[s1 + b1], tolerance)) return;
        int m0 = (a0 + b0) / 2, m1 = (a1 + b1) / 2;
        if (a0 < m0)
        {
            if (a1 < m1) Halve(l0, a0, m0, l1, a1, m1, tolerance);
            if (m1 < b1) Halve(l0, a0, m0, l1, m1, b1, tolerance);
        }
        if (m0 < b0)
        {
            if (a1 < m1) Halve(l0, m0, b0, l1, a1, m1, tolerance);
            if (m1 < b1) Halve(l0, m0, b0, l1, m1, b1, tolerance);
        }
    }

    /// <summary>How far along Hilbert's curve of 4096 by 4096 cells a cell lies.</summary>
    private static int Hilbert(int x, int y)
    {
        x <<= 4; y <<= 4;
        long a = x ^ y, b = 0xFFFF ^ a, c = 0xFFFF ^ (x | y), d = x & (y ^ 0xFFFF);
        long e = a | (b >> 1), f = (a >> 1) ^ a, g = (c >> 1) ^ (b & (d >> 1)) ^ c, h = (a & (c >> 1)) ^ (d >> 1) ^ d;
        (a, b, c, d) = (e, f, g, h);
        e = (a & (a >> 2)) ^ (b & (b >> 2));
        f = (a & (b >> 2)) ^ (b & ((a ^ b) >> 2));
        g ^= (a & (c >> 2)) ^ (b & (d >> 2));
        h ^= (b & (c >> 2)) ^ ((a ^ b) & (d >> 2));
        (a, b, c, d) = (e, f, g, h);
        e = (a & (a >> 4)) ^ (b & (b >> 4));
        f = (a & (b >> 4)) ^ (b & ((a ^ b) >> 4));
        g ^= (a & (c >> 4)) ^ (b & (d >> 4));
        h ^= (b & (c >> 4)) ^ ((a ^ b) & (d >> 4));
        (a, b, c, d) = (e, f, g, h);
        g ^= (a & (c >> 8)) ^ (b & (d >> 8));
        h ^= (b & (c >> 8)) ^ ((a ^ b) & (d >> 8));
        a = g ^ (g >> 1);
        b = h ^ (h >> 1);
        long i = x ^ y, j = b | (0xFFFF ^ (i | a));
        return (int)(((Spread(j) << 1) | Spread(i)) >> 8);
    }

    private static long Spread(long v)
    {
        v = (v | (v << 8)) & 0xFF00FF;
        v = (v | (v << 4)) & 0xF0F0F0F;
        v = (v | (v << 2)) & 0x33333333;
        return (v | (v << 1)) & 0x55555555;
    }
}
