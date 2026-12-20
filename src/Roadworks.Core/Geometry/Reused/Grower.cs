namespace Roadworks.Geometry.Reused;

/// <summary>
/// Grows or shrinks a shape: draws a line beside every ring, lets those lines cut each other, and counts at every bit of
/// them how deep inside the result it lies. The steps and their order are those of NetTopologySuite's BufferOp with round
/// corners, so the results are the same to the last bit (README.md here). False means: let the library itself do it.
/// </summary>
internal sealed class Grower(Shelf shelf, Noder noder)
{
    private readonly Noder _noder = noder;

    /// <param name="shape">What to grow.</param>
    /// <param name="by">How far; below zero it shrinks.</param>
    /// <param name="quarter">Into how many steps a quarter circle is divided.</param>
    /// <param name="simplify">How much the rings may be simplified first, as a share of the distance.</param>
    /// <param name="result">The result, on the same shelf.</param>
    public bool Run(in Shape shape, double by, int quarter, double simplify, out Shape result)
    {
        result = default;
        _noder.Start();
        _distance = Math.Abs(by);
        _tolerance = _distance * simplify;
        _step = Math.PI / 2 / quarter;
        _closer = quarter >= 8 ? 80 : 1;
        for (int i = shape.FirstPiece; i < shape.FirstPiece + shape.Pieces; i++) if (!Draw(shelf.Pieces[i], by)) return false;
        if (_noder.Lines.Count == 0) return true;
        _noder.Cross();
        Edges();
        if (!Net() || !Parts() || !Build()) return false;
        int first = shelf.Pieces.Count;
        var box = Box.Nothing;
        foreach (int outer in _outers.Span)
        {
            int ring = shelf.Rings.Add(_loops[outer].Ring);
            box = box.With(_loops[outer].Ring.Box);
            for (int i = _loops[outer].FirstHole; i >= 0; i = _loops[i].NextHole) shelf.Rings.Add(_loops[i].Ring);
            shelf.Pieces.Add(new(ring, shelf.Rings.Count - ring));
        }
        result = new(first, shelf.Pieces.Count - first, box);
        return true;
    }

    // ---- the line beside a ring

    private double _distance, _tolerance, _step;
    private int _closer;
    private readonly Pile<P2> _ring = new(), _plain = new();
    private readonly Pile<bool> _gone = new();

    private ReadOnlySpan<P2> Clean(in Ring ring)
    {
        _ring.Clear();
        foreach (ref readonly var p in shelf.Of(ring)) if (_ring.Count == 0 || !Robust.Same(_ring[_ring.Count - 1], p)) _ring.Add(p);
        return _ring.Span;
    }

    private bool Draw(in Piece piece, double by)
    {
        for (int k = 0; k < piece.Rings; k++)
        {
            var ring = Clean(shelf.Rings[piece.FirstRing + k]);
            if (k == 0) { if (by < 0 && Vanishes(ring, by)) return true; }
            else if (by > 0 && Vanishes(ring, -by)) continue;
            // the line runs on the ring's left when it grows, and holes are the other way round
            bool left = by > 0 == (k == 0), outsideLeft = k == 0;
            if (Robust.Area(ring) < 0) (left, outsideLeft) = (!left, !outsideLeft);
            if (ring.Length <= 2 || !Draw(ring, left, outsideLeft)) return false;
        }
        return true;
    }

    /// <summary>Whether nothing of a ring is left after shrinking it this far.</summary>
    private static bool Vanishes(ReadOnlySpan<P2> ring, double by)
    {
        if (ring.Length < 4) return by < 0;
        if (ring.Length == 4)
        {
            P2 a = ring[0], b = ring[1], c = ring[2];
            double bc = Robust.Distance(b, c), ac = Robust.Distance(a, c), ab = Robust.Distance(a, b), all = bc + ac + ab;
            var middle = new P2((bc * a.X + ac * b.X + ab * c.X) / all, (bc * a.Z + ac * b.Z + ab * c.Z) / all);
            return Robust.ToSegment(middle, a, b) < Math.Abs(by);
        }
        var box = Box.Of(ring);
        return by < 0 && 2 * Math.Abs(by) > Math.Min(box.Depth, box.Width);
    }

    private P2 _s0, _s1, _s2, _a0, _a1, _b0, _b1; // the last three corners; the line beside the segment before (a) and after (b) the corner
    private bool _left;
    private int _start;

    private bool Draw(ReadOnlySpan<P2> ring, bool left, bool outsideLeft)
    {
        var line = Simplified(ring, left);
        int n = line.Length - 1;
        if (n < 1) return false;
        _start = _noder.Points.Count;
        _left = left;
        (_s1, _s2) = (line[n - 1], line[0]);
        Beside(_s1, _s2, out _b0, out _b1);
        for (int i = 1; i <= n; i++) Corner(line[i], i != 1);
        var to = _noder.Points;
        if (to.Count > _start && !Robust.Same(to[_start], to[to.Count - 1])) to.Add(to[_start]);
        int count = to.Count - _start;
        if (TurnedOver(ring, to.Span[_start..])) { to.Cut(_start); return true; }
        if (count >= 2) _noder.Lines.Add(new(_start, count, outsideLeft ? 0 : 1)); else to.Cut(_start);
        return true;
    }

    /// <summary>Leaves out corners that go inwards so little that the line beside them would not show it.</summary>
    private ReadOnlySpan<P2> Simplified(ReadOnlySpan<P2> ring, bool left)
    {
        int hollow = left ? 1 : -1;
        bool closed = ring.Length >= 4 && Robust.Same(ring[0], ring[^1]);
        _gone.Fill(ring.Length, false);
        bool again = true;
        while (again)
        {
            again = false;
            int a = closed ? 0 : 1, b = Next(a, ring.Length), c = Next(b, ring.Length);
            while (c < ring.Length)
            {
                if (Robust.Side(ring[a], ring[b], ring[c]) == hollow && Robust.ToSegment(ring[b], ring[a], ring[c]) < _tolerance && Shallow(ring, a, b, c))
                {
                    _gone[b] = true;
                    again = true;
                    a = c;
                }
                else a = b;
                b = Next(a, ring.Length);
                c = Next(b, ring.Length);
            }
        }
        _plain.Clear();
        for (int i = 0; i < ring.Length; i++) if (!_gone[i]) _plain.Add(ring[i]);
        return _plain.Span;
    }

    private int Next(int i, int length)
    {
        i++;
        while (i < length - 1 && _gone[i]) i++;
        return i;
    }

    /// <summary>Looks at some of the corners left out already.</summary>
    private bool Shallow(ReadOnlySpan<P2> ring, int a, int b, int c)
    {
        int step = Math.Max(1, (c - a) / 10);
        for (int i = a; i < c; i += step) if (!(Robust.ToSegment(ring[i], ring[a], ring[b]) < _tolerance)) return false;
        return true;
    }

    private void Beside(in P2 a, in P2 b, out P2 c, out P2 d)
    {
        double side = _left ? 1 : -1, x = b.X - a.X, z = b.Z - a.Z, l = Math.Sqrt(x * x + z * z);
        double ux = side * _distance * x / l, uz = side * _distance * z / l;
        c = new(a.X - uz, a.Z + ux);
        d = new(b.X - uz, b.Z + ux);
    }

    private void Add(in P2 p)
    {
        var to = _noder.Points;
        if (to.Count > _start && Robust.Distance(p, to[to.Count - 1]) < _distance * 1e-6) return;
        to.Add(p);
    }

    private void Corner(in P2 next, bool start)
    {
        (_s0, _s1, _s2) = (_s1, _s2, next);
        Beside(_s0, _s1, out _a0, out _a1);
        Beside(_s1, _s2, out _b0, out _b1);
        if (Robust.Same(_s1, _s2)) return;
        int side = Robust.Side(_s0, _s1, _s2);
        if (side == 0)
        {
            // straight on needs nothing; straight back goes round
            if (Robust.Meet(_s0, _s1, _s1, _s2, out _, out _) >= 2) Round(_a1, _b0, -1);
        }
        else if (side == -1 == _left)
        {
            if (Robust.Distance(_a1, _b0) < _distance * 0.05)
            {
                Add(Robust.Distance(_s0, _s1) > Robust.Distance(_s1, _s2) ? _a1 : _b0);
                return;
            }
            if (start) Add(_a1);
            Round(_a1, _b0, side);
            Add(_b0);
        }
        else
        {
            if (Robust.Meet(_a0, _a1, _b0, _b1, out P2 m, out _) > 0) { Add(m); return; }
            Add(_a1);
            if (Robust.Distance(_a1, _b0) < _distance * 0.001) return;
            // too short a segment: by way of the corner itself, nearly
            Add(new((_closer * _a1.X + _s1.X) / (_closer + 1), (_closer * _a1.Z + _s1.Z) / (_closer + 1)));
            Add(new((_closer * _b0.X + _s1.X) / (_closer + 1), (_closer * _b0.Z + _s1.Z) / (_closer + 1)));
            Add(_b0);
        }
    }

    private void Round(in P2 from, in P2 to, int side)
    {
        double a = Math.Atan2(from.Z - _s1.Z, from.X - _s1.X), b = Math.Atan2(to.Z - _s1.Z, to.X - _s1.X);
        if (side == -1) { if (a <= b) a += Math.PI * 2; }
        else if (a >= b) a -= Math.PI * 2;
        Add(from);
        double turn = Math.Abs(a - b);
        int n = (int)(turn / _step + 0.5);
        if (n >= 1)
        {
            double step = turn / n;
            for (int i = 0; i < n; i++)
            {
                double angle = a + side * i * step, x = Math.Cos(angle), z = Math.Sin(angle);
                if (Math.Abs(x) < 5e-16) x = 0;
                if (Math.Abs(z) < 5e-16) z = 0;
                Add(new(_s1.X + _distance * x, _s1.Z + _distance * z));
            }
        }
        Add(to);
    }

    /// <summary>A small ring shrunk too far comes out on its other side: all of the line is too close to the ring.</summary>
    private bool TurnedOver(ReadOnlySpan<P2> ring, ReadOnlySpan<P2> line)
    {
        if (ring.Length is <= 3 or >= 9 || line.Length > 4 * ring.Length) return false;
        double near = 0.99 * _distance;
        for (int i = 0; i < line.Length - 1; i++)
            if (ToRing(line[i], ring) > near || ToRing(new((line[i].X + line[i + 1].X) / 2, (line[i].Z + line[i + 1].Z) / 2), ring) > near) return false;
        return true;
    }

    private static double ToRing(in P2 p, ReadOnlySpan<P2> ring)
    {
        double least = Robust.Distance(p, ring[0]);
        for (int i = 0; i < ring.Length - 1; i++) if (Robust.ToSegment(p, ring[i], ring[i + 1]) is var d && d < least) least = d;
        return least;
    }

    // ---- lines that fall together become one

    /// <summary>Deeper: how much deeper inside the result its left side lies than its right.</summary>
    private struct Edge { public int Start, Count, Deeper; }
    private readonly Pile<Edge> _edges = new();
    private readonly SpotTable _table = new();

    private void Edges()
    {
        _edges.Clear();
        _table.Start(_noder.Pieces.Count);
        var points = _noder.CutPoints;
        foreach (ref readonly var piece in _noder.Pieces.Span)
        {
            int s = piece.Start, n = piece.Count, deeper = piece.Tag == 0 ? -1 : 1;
            P2 a = points[s], b = points[s + n - 1];
            if (n == 2 && Robust.Same(a, b)) continue;
            int hash = SpotTable.Hash(a.X + b.X, a.Z + b.Z) + n, k = _table.First(hash);
            bool same = false;
            for (; k >= 0; k = _table.Next(k))
            {
                if (_edges[k].Count != n) continue;
                same = true;
                bool reversed = true;
                for (int i = 0; i < n && (same || reversed); i++)
                {
                    P2 p = points[_edges[k].Start + i];
                    same &= Robust.Same(p, points[s + i]);
                    reversed &= Robust.Same(p, points[s + n - 1 - i]);
                }
                if (same || reversed) break;
            }
            if (k < 0) { _table.Add(hash); _edges.Add(new() { Start = s, Count = n, Deeper = deeper }); }
            else _edges[k].Deeper += same ? deeper : -deeper;
        }
    }

    // ---- the net: every edge twice, once from each end (h and h ^ 1)

    private struct Half
    {
        public P2 From, Towards;
        public int Spot;
        public bool Visited, Wanted;
        /// <summary>How deep inside the result its two sides lie.</summary>
        public int Left, Right;
        /// <summary>The way round the result: the widest way, and the one that turns off where the result touches itself. -1: none.</summary>
        public int Widest, After;
        /// <summary>The rings it belongs to, going these two ways.</summary>
        public int WidestRing, Ring;
    }
    private const int Unknown = -999;
    /// <summary>A point with the edges that leave it: a stretch of <see cref="_star"/>, in the order in which they go round.</summary>
    private struct Spot { public P2 At; public int First, Count; public bool Visited; public int Round; }
    private readonly Pile<Half> _halves = new();
    private readonly Pile<Spot> _spots = new();
    private readonly Pile<int> _star = new(), _place = new();

    private bool Net()
    {
        _halves.Clear(); _spots.Clear();
        _table.Start(_edges.Count * 2);
        var points = _noder.CutPoints;
        foreach (ref readonly var e in _edges.Span)
            for (int way = 0; way < 2; way++)
            {
                P2 from = points[way == 0 ? e.Start : e.Start + e.Count - 1], to = points[way == 0 ? e.Start + 1 : e.Start + e.Count - 2];
                if (Robust.Same(from, to)) return false;
                int hash = SpotTable.Hash(from.X, from.Z), k = _table.First(hash);
                while (k >= 0 && !Robust.Same(_spots[k].At, from)) k = _table.Next(k);
                if (k < 0) { _table.Add(hash); k = _spots.Add(new() { At = from, First = _spots.Count }); }
                _spots[k].Count++;
                _halves.Add(new() { From = from, Towards = to, Spot = k, Left = Unknown, Right = Unknown, Widest = -1, After = -1, WidestRing = -1, Ring = -1 });
            }
        // points from left to right; First is each one's old number until here
        _spots.Span.Sort(static (a, b) => Robust.Compare(a.At, b.At));
        _place.Fill(_spots.Count, 0);
        _star.Fill(_halves.Count, 0);
        int at = 0;
        for (int s = 0; s < _spots.Count; s++)
        {
            ref var spot = ref _spots[s];
            _place[spot.First] = s;
            spot.First = at;
            at += spot.Count;
            spot.Count = 0;
        }
        for (int h = 0; h < _halves.Count; h++)
        {
            int s = _halves[h].Spot = _place[_halves[h].Spot];
            ref var spot = ref _spots[s];
            int i = spot.First + spot.Count++;
            for (; i > spot.First; i--)
            {
                int order = Compare(h, _star[i - 1]);
                if (order == 0) return false; // two edges on top of each other
                if (order > 0) break;
                _star[i] = _star[i - 1];
            }
            _star[i] = h;
        }
        return true;
    }

    /// <summary>Which of two edges that leave one point comes first, going round.</summary>
    private int Compare(int h, int k)
    {
        ref readonly var a = ref _halves[h]; ref readonly var b = ref _halves[k];
        double ax = a.Towards.X - a.From.X, az = a.Towards.Z - a.From.Z, bx = b.Towards.X - b.From.X, bz = b.Towards.Z - b.From.Z;
        if (ax == bx && az == bz) return 0;
        int p = Robust.Quarter(ax, az), q = Robust.Quarter(bx, bz);
        return p != q ? p > q ? 1 : -1 : Robust.Side(b.From, b.Towards, a.Towards);
    }

    private ReadOnlySpan<int> Star(int spot) => _star.Span.Slice(_spots[spot].First, _spots[spot].Count);
    private ReadOnlySpan<P2> PointsOf(int half) => _noder.CutPoints.Span.Slice(_edges[half >> 1].Start, _edges[half >> 1].Count);

    // ---- parts of the net that hang together, from right to left

    private struct Part { public int FirstEdge, Edges, FirstSpot, Spots, Outermost; public P2 Right; }
    private readonly Pile<Part> _parts = new();
    private readonly Pile<int> _partEdges = new(), _partSpots = new(), _order = new(), _todo = new();

    private bool Parts()
    {
        _parts.Clear(); _partEdges.Clear(); _partSpots.Clear(); _order.Clear();
        for (int s = 0; s < _spots.Count; s++)
        {
            if (_spots[s].Visited) continue;
            var part = new Part { FirstEdge = _partEdges.Count, FirstSpot = _partSpots.Count };
            _todo.Clear();
            _todo.Add(s);
            while (_todo.Count > 0)
            {
                int spot = _todo[_todo.Count - 1];
                _todo.Cut(_todo.Count - 1);
                _spots[spot].Visited = true;
                _partSpots.Add(spot); // the same one can come twice, as in the library
                foreach (int h in Star(spot))
                {
                    _partEdges.Add(h);
                    if (_halves[h ^ 1].Spot is var other && !_spots[other].Visited) _todo.Add(other);
                }
            }
            part.Edges = _partEdges.Count - part.FirstEdge;
            part.Spots = _partSpots.Count - part.FirstSpot;
            if (!Outermost(ref part)) return false;
            _order.Add(_parts.Add(part));
        }
        _order.Span.Sort(_fromLeft);
        _order.Span.Reverse();
        return true;
    }
    private readonly FromLeft _fromLeft = new();
    private sealed class FromLeft : IComparer<int>
    {
        public Pile<Part> Parts = null!;
        public int Compare(int a, int b) => Parts[a].Right.X < Parts[b].Right.X ? -1 : Parts[a].Right.X > Parts[b].Right.X ? 1 : 0;
    }

    /// <summary>Finds the edge furthest to the right; its outer side is outside the part.</summary>
    private bool Outermost(ref Part part)
    {
        _fromLeft.Parts = _parts;
        int edge = -1, at = -1;
        P2 right = default;
        for (int i = part.FirstEdge; i < part.FirstEdge + part.Edges; i++)
            if (_partEdges[i] is var h && (h & 1) == 0) Rightmost(h, ref edge, ref at, ref right);
        if (edge < 0) return false;
        if (at == 0)
        {
            var star = Star(_halves[edge].Spot);
            edge = star[0];
            if (star.Length > 1)
            {
                int last = star[^1];
                double z0 = _halves[edge].Towards.Z - right.Z, z1 = _halves[last].Towards.Z - right.Z;
                if (z0 >= 0 != z1 >= 0) { if (z0 == 0) { if (z1 == 0) return false; edge = last; } }
                else if (z0 < 0) edge = last;
            }
            if ((edge & 1) == 1) { edge ^= 1; at = _edges[edge >> 1].Count - 1; }
        }
        else
        {
            var p = PointsOf(edge);
            P2 before = p[at - 1], after = p[at + 1];
            int side = Robust.Side(right, after, before);
            if ((before.Z < right.Z && after.Z < right.Z && side == 1) || (before.Z > right.Z && after.Z > right.Z && side == -1)) at--;
        }
        int outer = OuterSide(edge, at);
        if (outer < 0) outer = OuterSide(edge, at - 1);
        if (outer < 0) { int e = -1, i = -1; Rightmost(edge, ref e, ref i, ref right); }
        part.Outermost = outer == 1 ? edge ^ 1 : edge;
        part.Right = right;
        return true;
    }

    private void Rightmost(int h, ref int edge, ref int at, ref P2 right)
    {
        var p = PointsOf(h);
        for (int i = 0; i < p.Length - 1; i++) if (edge < 0 || p[i].X > right.X) (edge, at, right) = (h, i, p[i]);
    }

    /// <summary>1: left, 2: right, -1: level.</summary>
    private int OuterSide(int h, int i)
    {
        var p = PointsOf(h);
        return i < 0 || i + 1 >= p.Length || p[i].Z == p[i + 1].Z ? -1 : p[i].Z < p[i + 1].Z ? 2 : 1;
    }

    // ---- how deep inside everything lies, and round the result

    private struct Loop { public Ring Ring; public bool Hole; public int FirstHole, LastHole, NextHole; }
    private readonly Pile<Loop> _loops = new();
    private readonly Pile<int> _outers = new(), _free = new(), _starts = new(), _whole = new();
    private int _rounds, _rings;

    private bool Build()
    {
        _loops.Clear(); _outers.Clear();
        _rounds = _rings = 0;
        for (int i = 0; i < _order.Count; i++)
        {
            var part = _parts[_order[i]];
            if (!Depths(part, DepthAt(part.Right, i))) return false;
            foreach (int h in _partEdges.Span.Slice(part.FirstEdge, part.Edges)) if (_halves[h].Right >= 1 && _halves[h].Left <= 0) _halves[h].Wanted = true;
            if (!Walk(part)) return false;
        }
        return true;
    }

    /// <summary>How deep a spot lies inside the parts before this one: what the nearest line to its right says.</summary>
    private int DepthAt(in P2 p, int parts)
    {
        bool any = false;
        P2 a = default, b = default;
        int depth = 0;
        for (int n = 0; n < parts; n++)
        {
            var part = _parts[_order[n]];
            foreach (int h in _partEdges.Span.Slice(part.FirstEdge, part.Edges))
            {
                if ((h & 1) == 1) continue;
                var line = PointsOf(h);
                for (int i = 0; i < line.Length - 1; i++)
                {
                    P2 c = line[i], d = line[i + 1];
                    bool down = c.Z > d.Z;
                    if (down) (c, d) = (d, c);
                    if (Math.Max(c.X, d.X) < p.X || c.Z == d.Z || p.Z < c.Z || p.Z > d.Z || Robust.Side(c, d, p) == -1) continue;
                    if (any && Nearer(c, d, a, b) >= 0) continue;
                    (any, a, b, depth) = (true, c, d, down ? _halves[h].Right : _halves[h].Left);
                }
            }
        }
        return depth;
    }

    /// <summary>The order from left to right of two lines that do not cross.</summary>
    private static int Nearer(in P2 a, in P2 b, in P2 c, in P2 d)
    {
        if (Math.Min(a.X, b.X) >= Math.Max(c.X, d.X) || Math.Max(a.X, b.X) <= Math.Min(c.X, d.X) || Math.Min(a.Z, b.Z) >= Math.Max(c.Z, d.Z) || Math.Max(a.Z, b.Z) <= Math.Min(c.Z, d.Z))
            return Robust.Compare(a, c) is var first && first != 0 ? first : Robust.Compare(b, d);
        static int Side(in P2 a, in P2 b, in P2 c, in P2 d)
        {
            int p = Robust.Side(a, b, c), q = Robust.Side(a, b, d);
            return p >= 0 && q >= 0 ? Math.Max(p, q) : p <= 0 && q <= 0 ? Math.Min(p, q) : 0;
        }
        int side = Side(a, b, c, d);
        return side != 0 ? side : -Side(c, d, a, b);
    }

    private static bool Set(ref int depth, int value)
    {
        if (depth != Unknown && depth != value) return false;
        depth = value;
        return true;
    }

    /// <summary>The depth to the right of an edge is known: so is the one to its left.</summary>
    private bool SetRight(int h, int depth)
    {
        int deeper = _edges[h >> 1].Deeper;
        return Set(ref _halves[h].Right, depth) && Set(ref _halves[h].Left, depth + ((h & 1) == 0 ? deeper : -deeper));
    }

    private bool Copy(int h) => Set(ref _halves[h ^ 1].Left, _halves[h].Right) && Set(ref _halves[h ^ 1].Right, _halves[h].Left);

    /// <summary>Goes through a part from its outermost edge and works out the depths on both sides of every edge.</summary>
    private bool Depths(in Part part, int outside)
    {
        int start = part.Outermost, round = ++_rounds;
        if (!SetRight(start, outside) || !Copy(start)) return false;
        _todo.Clear();
        _todo.Add(_halves[start].Spot);
        _spots[_halves[start].Spot].Round = round;
        _halves[start].Visited = true;
        for (int i = 0; i < _todo.Count; i++)
        {
            var star = Star(_todo[i]);
            int known = 0;
            while (known < star.Length && !_halves[star[known]].Visited && !_halves[star[known] ^ 1].Visited) known++;
            if (known == star.Length) return false;
            int here = _halves[star[known]].Left;
            for (int k = 1; k < star.Length; k++)
            {
                int h = star[(known + k) % star.Length];
                if (!SetRight(h, here)) return false;
                here = _halves[h].Left;
            }
            if (here != _halves[star[known]].Right) return false;
            foreach (int h in star) { _halves[h].Visited = true; if (!Copy(h)) return false; }
            foreach (int h in star)
            {
                if (_halves[h ^ 1].Visited) continue;
                ref var other = ref _spots[_halves[h ^ 1].Spot];
                if (other.Round == round) continue;
                other.Round = round;
                _todo.Add(_halves[h ^ 1].Spot);
            }
        }
        return true;
    }

    private bool Walk(in Part part)
    {
        _free.Clear(); _starts.Clear(); _whole.Clear();
        foreach (int spot in _partSpots.Span.Slice(part.FirstSpot, part.Spots)) if (!Link(spot)) return false;
        int firstRing = _rings;
        foreach (int h in _partEdges.Span.Slice(part.FirstEdge, part.Edges))
        {
            if (!_halves[h].Wanted || _halves[h].WidestRing >= 0) continue;
            int ring = _rings++, at = h;
            _starts.Add(h);
            do
            {
                if (_halves[at].WidestRing == ring || _halves[at].Widest < 0) return false;
                _halves[at].WidestRing = ring;
                at = _halves[at].Widest;
            } while (at != h);
        }
        for (int r = 0; r < _starts.Count; r++)
        {
            int start = _starts[r], h = start, ring = firstRing + r;
            bool touches = false;
            do
            {
                int leave = 0;
                foreach (int k in Star(_halves[h].Spot)) if (_halves[k].WidestRing == ring) leave++;
                touches |= leave > 1;
                h = _halves[h].Widest;
            } while (h != start);
            if (!touches) { if (!Collect(start, true)) return false; _whole.Add(_loops.Count - 1); continue; }
            do { if (!Turn(_halves[h].Spot, ring)) return false; h = _halves[h].Widest; } while (h != start);
            int first = _loops.Count, outer = -1;
            do { if (_halves[h].Ring < 0 && !Collect(h, false)) return false; h = _halves[h].Widest; } while (h != start);
            for (int i = first; i < _loops.Count; i++) if (!_loops[i].Hole) { if (outer >= 0) return false; outer = i; }
            if (outer >= 0) _outers.Add(outer);
            for (int i = first; i < _loops.Count; i++) if (outer < 0) _free.Add(i); else if (i != outer) Put(i, outer);
        }
        foreach (int i in _whole.Span) if (_loops[i].Hole) _free.Add(i); else _outers.Add(i);
        foreach (int hole in _free.Span)
        {
            var ring = _loops[hole].Ring;
            P2 p = shelf.Points[ring.Start];
            int home = -1;
            foreach (int i in _outers.Span)
            {
                var outer = _loops[i].Ring;
                if (outer.Box == ring.Box || !outer.Box.Holds(ring.Box) || Finder.Spot(p, shelf.Of(outer)) == Place.Outside) continue;
                if (home < 0 || _loops[home].Ring.Box.Holds(outer.Box)) home = i;
            }
            if (home < 0) return false;
            Put(hole, home);
        }
        return true;
    }

    private bool InResult(int h) => _halves[h].Wanted || _halves[h ^ 1].Wanted;

    /// <summary>Joins every edge of the result that arrives at a point to the next one that leaves.</summary>
    private bool Link(int spot)
    {
        int leaving = -1, arrived = -1;
        bool looking = true;
        foreach (int h in Star(spot))
        {
            if (!InResult(h)) continue;
            if (leaving < 0 && _halves[h].Wanted) leaving = h;
            if (looking) { if (_halves[h ^ 1].Wanted) { arrived = h ^ 1; looking = false; } }
            else if (_halves[h].Wanted) { _halves[arrived].Widest = h; looking = true; }
        }
        if (looking) return true;
        if (leaving < 0) return false;
        _halves[arrived].Widest = leaving;
        return true;
    }

    /// <summary>The same the other way round, for a ring that comes by a point more than once: it falls apart into rings that do not.</summary>
    private bool Turn(int spot, int ring)
    {
        int leaving = -1, arrived = -1;
        bool looking = true;
        var star = Star(spot);
        for (int i = star.Length - 1; i >= 0; i--)
        {
            int h = star[i];
            if (!InResult(h)) continue;
            if (leaving < 0 && _halves[h].WidestRing == ring) leaving = h;
            if (looking) { if (_halves[h ^ 1].WidestRing == ring) { arrived = h ^ 1; looking = false; } }
            else if (_halves[h].WidestRing == ring) { _halves[arrived].After = h; looking = true; }
        }
        if (looking) return true;
        if (leaving < 0) return false;
        _halves[arrived].After = leaving;
        return true;
    }

    private bool Collect(int start, bool widest)
    {
        int ring = _loops.Count, first = shelf.Points.Count, h = start;
        do
        {
            if (!widest)
            {
                if (_halves[h].Ring == ring || _halves[h].After < 0) return false;
                _halves[h].Ring = ring;
            }
            var p = PointsOf(h);
            for (int i = h == start ? 0 : 1; i < p.Length; i++) shelf.Points.Add(p[(h & 1) == 0 ? i : p.Length - 1 - i]);
            h = widest ? _halves[h].Widest : _halves[h].After;
        } while (h != start);
        int count = shelf.Points.Count - first;
        if (count < 3) return false;
        var all = shelf.Points.Span.Slice(first, count);
        _loops.Add(new() { Ring = new(first, count, Box.Of(all)), Hole = Robust.TurnsLeft(all), FirstHole = -1, LastHole = -1, NextHole = -1 });
        return true;
    }

    private void Put(int hole, int outer)
    {
        ref var o = ref _loops[outer];
        if (o.LastHole < 0) o.FirstHole = hole; else _loops[o.LastHole].NextHole = hole;
        o.LastHole = hole;
    }
}
