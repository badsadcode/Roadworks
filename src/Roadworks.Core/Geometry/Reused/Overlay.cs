namespace Roadworks.Geometry.Reused;

internal enum Sum { Both, Either, FirstOnly }

/// <summary>
/// Lays one shape over another: draws both outlines as a net, notes on both sides of every line what is there, and walks
/// round what is wanted. The steps and their order are those of NetTopologySuite's OverlayNG, so the results are the same
/// to the last bit (README.md here). False means: this did not work out, let the library itself do it.
/// </summary>
internal sealed class Overlay(Shelf shelf, Noder noder)
{
    private readonly Noder _noder = noder;

    public bool Run(in Shape a, in Shape b, Sum sum, out Shape result)
    {
        result = default;
        if (sum == Sum.Both && (a.IsEmpty || b.IsEmpty || !a.Box.Meets(b.Box))) return true;
        if (a.IsEmpty && (b.IsEmpty || sum == Sum.FirstOnly)) return true;
        // with exact crossings first; where rounding makes that impossible, with points that stick together, if need be in
        // each shape on its own before, and at last from a little further away
        if (Try(a, b, sum, 0, out result)) return true;
        double tolerance = Math.Max(Far(a), Far(b)) / 1e12;
        for (int i = 0; i < 5; i++, tolerance *= 10)
        {
            if (Try(a, b, sum, tolerance, out result)) return true;
            if (Try(a, default, Sum.Either, tolerance, out var p) && Try(b, default, Sum.Either, tolerance, out var q) && Try(p, q, sum, tolerance, out result)) return true;
        }
        return false;
    }

    private static double Far(in Shape s) => s.IsEmpty ? 0 : Math.Max(Math.Max(Math.Abs(s.Box.X1), Math.Abs(s.Box.Z1)), Math.Max(Math.Abs(s.Box.X0), Math.Abs(s.Box.Z0)));

    private bool Try(in Shape a, in Shape b, Sum sum, double tolerance, out Shape result)
    {
        int points = shelf.Points.Count, rings = shelf.Rings.Count, pieces = shelf.Pieces.Count;
        if (Once(a, b, sum, tolerance, out result)) return true;
        shelf.Points.Cut(points); shelf.Rings.Cut(rings); shelf.Pieces.Cut(pieces);
        return false;
    }

    private bool Once(in Shape a, in Shape b, Sum sum, double tolerance, out Shape result)
    {
        result = default;
        _finder0.Clear(); _finder1.Clear();
        _asked0 = _asked1 = false;
        Draw(a, b, sum);
        if (tolerance == 0)
        {
            _noder.Cross();
            if (!_noder.Clean()) return false;
        }
        else _noder.Snap(tolerance);
        if (!Edges() || !Net() || !Label(a, b)) return false;
        Choose(sum);
        int first = shelf.Pieces.Count;
        if (!Walk()) return false;
        var box = Box.Nothing;
        for (int i = first; i < shelf.Pieces.Count; i++) box = box.With(shelf.Rings[shelf.Pieces[i].FirstRing].Box);
        result = new(first, shelf.Pieces.Count - first, box);
        return result.IsEmpty || b.IsEmpty || Plausible(a, b, sum, result);
    }

    /// <summary>A coarse look at the areas, to catch what went badly wrong.</summary>
    private bool Plausible(in Shape a, in Shape b, Sum sum, in Shape result)
    {
        const double loose = 0.1;
        double r = shelf.Area(result), p = shelf.Area(a), q = shelf.Area(b);
        static bool Less(double v, double w) => v <= w * (1 + loose);
        return sum switch
        {
            Sum.Both => Less(r, p) && Less(r, q),
            Sum.FirstOnly => Less(r, p) && r > p - q - loose * p,
            _ => Less(p, r) && Less(q, r) && r >= (p - q) * (1 - loose),
        };
    }

    // ---- the lines

    /// <summary>What a line's tag says: whose outline it is, whether a hole's, and which side is inside.</summary>
    private static int Tag(int shape, bool hole, bool insideRight) => shape | (hole ? 2 : 0) | (insideRight ? 4 : 0);

    private Box _clip;
    private bool _clips;
    private readonly Pile<P2> _ring = new(), _ring2 = new();

    private void Draw(in Shape a, in Shape b, Sum sum)
    {
        _noder.Start();
        _clips = sum != Sum.Either;
        if (_clips)
        {
            // what is far from the result does not matter; but segments stay whole, so that nothing near it changes
            var target = Roomy(a.Box);
            if (sum == Sum.Both)
            {
                var other = Roomy(b.Box);
                target = new(Math.Max(target.X0, other.X0), Math.Max(target.Z0, other.Z0), Math.Min(target.X1, other.X1), Math.Min(target.Z1, other.Z1));
            }
            _clip = Roomy(Reach(b, target, Reach(a, target, target)));
        }
        Draw(a, 0); Draw(b, 1);
    }

    private static Box Roomy(in Box q)
    {
        double by = Math.Min(q.Depth, q.Width);
        if (by <= 0) by = Math.Max(q.Depth, q.Width);
        return q.Grown(0.1 * by);
    }

    /// <summary>The box made large enough for every segment that comes into the target.</summary>
    private Box Reach(in Shape s, in Box target, Box box)
    {
        for (int i = s.FirstPiece; i < s.FirstPiece + s.Pieces; i++)
            for (int k = 0; k < shelf.Pieces[i].Rings; k++)
            {
                var ring = shelf.Rings[shelf.Pieces[i].FirstRing + k];
                if (!target.Meets(ring.Box)) continue;
                if (target.Holds(ring.Box)) { box = box.With(ring.Box); continue; }
                var p = shelf.Of(ring);
                for (int n = 1; n < p.Length; n++)
                    if (Box.Of(p[n - 1], p[n]) is var segment && target.Meets(segment)) box = box.With(segment);
            }
        return box;
    }

    private void Draw(in Shape s, int shape)
    {
        if (s.IsEmpty || (_clips && !_clip.Meets(s.Box))) return;
        for (int i = s.FirstPiece; i < s.FirstPiece + s.Pieces; i++)
        {
            var piece = shelf.Pieces[i];
            if (_clips && !_clip.Meets(shelf.Rings[piece.FirstRing].Box)) continue;
            for (int k = 0; k < piece.Rings; k++)
            {
                var ring = shelf.Rings[piece.FirstRing + k];
                if (_clips && !_clip.Meets(ring.Box)) continue;
                var p = shelf.Of(ring);
                var to = _noder.Points;
                int start = to.Count;
                if (!_clips || _clip.Holds(ring.Box))
                {
                    foreach (ref readonly var q in p) if (to.Count == start || !Robust.Same(to[to.Count - 1], q)) to.Add(q);
                }
                else foreach (ref readonly var q in Clipped(p)) to.Add(q);
                if (to.Count - start < 2) { to.Cut(start); continue; }
                _noder.Lines.Add(new(start, to.Count - start, Tag(shape, k > 0, Robust.TurnsLeft(p) == k > 0)));
            }
        }
    }

    /// <summary>The ring cut off at the four sides of the box; what lies outside is drawn along the box instead.</summary>
    private ReadOnlySpan<P2> Clipped(ReadOnlySpan<P2> ring)
    {
        _ring.Clear();
        foreach (ref readonly var p in ring) _ring.Add(p);
        var (from, to) = (_ring, _ring2);
        for (int side = 0; side < 4 && from.Count > 0; side++)
        {
            to.Clear();
            P2 last = from[from.Count - 1];
            for (int i = 0; i < from.Count; i++)
            {
                P2 p = from[i];
                bool now = IsIn(p, side);
                if (now != IsIn(last, side)) AddNew(to, AtSide(last, p, side));
                if (now) AddNew(to, p);
                last = p;
            }
            if (side == 3 && to.Count > 0 && !Robust.Same(to[0], to[to.Count - 1])) to.Add(to[0]);
            (from, to) = (to, from);
        }
        return from.Span;
    }

    private static void AddNew(Pile<P2> to, in P2 p) { if (to.Count == 0 || !Robust.Same(to[to.Count - 1], p)) to.Add(p); }

    private bool IsIn(in P2 p, int side) => side switch { 0 => p.Z > _clip.Z0, 1 => p.X < _clip.X1, 2 => p.Z < _clip.Z1, _ => p.X > _clip.X0 };

    private P2 AtSide(in P2 a, in P2 b, int side)
    {
        if (side is 0 or 2)
        {
            double z = side == 0 ? _clip.Z0 : _clip.Z1, slope = (b.X - a.X) / (b.Z - a.Z);
            return new(a.X + (z - a.Z) * slope, z);
        }
        double x = side == 1 ? _clip.X1 : _clip.X0, rise = (b.Z - a.Z) / (b.X - a.X);
        return new(x, a.Z + (x - a.X) * rise);
    }

    // ---- lines that fall together become one

    private struct Edge
    {
        public int Start, Count;
        /// <summary>For each shape: whether this is its outline, whether a hole's, and how often more the right side is inside than the left.</summary>
        public bool Is0, Is1, Hole0, Hole1;
        public int Turn0, Turn1;
    }
    private readonly Pile<Edge> _edges = new();
    private readonly SpotTable _table = new();
    private bool _has0, _has1;

    private bool Edges()
    {
        _edges.Clear();
        _table.Start(_noder.Pieces.Count);
        _has0 = _has1 = false;
        var points = _noder.CutPoints;
        foreach (ref readonly var piece in _noder.Pieces.Span)
        {
            int s = piece.Start, n = piece.Count;
            if (n < 2 || Robust.Same(points[s], points[s + 1]) || (n > 2 && Robust.Same(points[s + n - 1], points[s + n - 2]))) continue;
            int turn = (piece.Tag & 4) != 0 ? 1 : -1;
            bool hole = (piece.Tag & 2) != 0;
            var e = new Edge { Start = s, Count = n };
            if ((piece.Tag & 1) == 0) (e.Is0, e.Hole0, e.Turn0, _has0) = (true, hole, turn, true);
            else (e.Is1, e.Hole1, e.Turn1, _has1) = (true, hole, turn, true);

            // known by its first two points, starting at the end that comes first
            if (!Ends(e, out P2 p, out P2 q)) return false;
            int hash = SpotTable.Hash(p.X + 3 * q.X, p.Z + 3 * q.Z), k = _table.First(hash);
            while (k >= 0 && !(Ends(_edges[k], out P2 a, out P2 b) && Robust.Same(a, p) && Robust.Same(b, q))) k = _table.Next(k);
            if (k < 0) { _table.Add(hash); _edges.Add(e); continue; }
            ref var known = ref _edges[k];
            if (known.Count != n) return false;
            known.Hole0 = !((known.Is0 && !known.Hole0) || (e.Is0 && !e.Hole0));
            known.Hole1 = !((known.Is1 && !known.Hole1) || (e.Is1 && !e.Hole1));
            known.Is0 |= e.Is0; known.Is1 |= e.Is1;
            int sign = Robust.Same(points[known.Start], points[s]) && Robust.Same(points[known.Start + 1], points[s + 1]) ? 1 : -1;
            known.Turn0 += sign * e.Turn0; known.Turn1 += sign * e.Turn1;
        }
        return true;
    }

    private bool Ends(in Edge e, out P2 first, out P2 second)
    {
        var points = _noder.CutPoints;
        (first, second) = (points[e.Start], points[e.Start + 1]);
        P2 last = points[e.Start + e.Count - 1], other = points[e.Start + e.Count - 2];
        int way = Robust.Compare(first, last);
        if (way == 0) way = Robust.Compare(second, other);
        if (way > 0) (first, second) = (last, other);
        return way != 0;
    }

    // ---- the net: every edge twice, once from each end (h and h ^ 1); those that leave one point form a circle

    private struct Half
    {
        public P2 From, Towards;
        /// <summary>Where this edge ends: the next one to leave from there.</summary>
        public int Next;
        public bool Wanted;
        /// <summary>The way round the result: the widest way, and the one that turns off where the result touches itself. -1: none.</summary>
        public int Widest, After;
        /// <summary>The rings it belongs to, going these two ways.</summary>
        public int WidestRing, Ring;
    }
    private readonly Pile<Half> _halves = new();
    private readonly Pile<int> _spots = new(); // one half-edge of every point, in the order in which points came up

    private int Around(int h) => _halves[h ^ 1].Next;

    private bool Net()
    {
        _halves.Clear(); _spots.Clear();
        _table.Start(_edges.Count * 2);
        var points = _noder.CutPoints;
        foreach (ref readonly var e in _edges.Span)
        {
            int h = _halves.Count, last = e.Start + e.Count - 1;
            _halves.Add(new() { From = points[e.Start], Towards = points[e.Start + 1], Next = h + 1, Widest = -1, After = -1, WidestRing = -1, Ring = -1 });
            _halves.Add(new() { From = points[last], Towards = points[last - 1], Next = h, Widest = -1, After = -1, WidestRing = -1, Ring = -1 });
            if (!Hang(h) || !Hang(h + 1)) return false;
        }
        return true;
    }

    /// <summary>Puts an edge into its place in the circle around the point it leaves.</summary>
    private bool Hang(int h)
    {
        P2 from = _halves[h].From;
        int hash = SpotTable.Hash(from.X, from.Z), k = _table.First(hash);
        while (k >= 0 && !Robust.Same(_halves[_spots[k]].From, from)) k = _table.Next(k);
        if (k < 0) { _table.Add(hash); _spots.Add(h); return true; }
        int start = _spots[k], at = start;
        if (Around(start) != start)
            while (true)
            {
                int next = Around(at);
                if (Compare(next, at) > 0 ? Compare(h, at) >= 0 && Compare(h, next) <= 0 : Compare(h, next) <= 0 || Compare(h, at) >= 0) break;
                at = next;
                if (at == start) return false;
            }
        int after = Around(at);
        _halves[at ^ 1].Next = h;
        _halves[h ^ 1].Next = after;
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

    // ---- what is on both sides of every edge

    private enum Role : sbyte { None, Outline, Folded }
    /// <summary>What one shape is to an edge: to its left, to its right, and on the edge itself.</summary>
    private struct View { public Role Role; public bool Hole; public Place Left, Right, On; }
    private readonly Pile<View> _views = new(); // two for every edge, one for each shape
    private readonly Pile<int> _stack = new();
    private readonly Finder _finder0 = new(), _finder1 = new();
    private bool _asked0, _asked1;

    private ref View Seen(int half, int shape) => ref _views[(half >> 1) * 2 + shape];
    private Place Left(int half, int shape) => (half & 1) == 0 ? Seen(half, shape).Left : Seen(half, shape).Right;
    private Place Right(int half, int shape) => (half & 1) == 0 ? Seen(half, shape).Right : Seen(half, shape).Left;

    private static View ViewOf(bool part, bool hole, int turn)
    {
        var v = new View { Hole = hole, Left = Place.Unknown, Right = Place.Unknown, On = Place.Unknown };
        if (!part) return v;
        if (turn == 0) { v.Role = Role.Folded; return v; }
        (v.Role, v.On) = (Role.Outline, Place.Inside);
        (v.Left, v.Right) = turn > 0 ? (Place.Outside, Place.Inside) : (Place.Inside, Place.Outside);
        return v;
    }

    private bool Label(in Shape a, in Shape b)
    {
        _views.Clear();
        foreach (ref readonly var e in _edges.Span) { _views.Add(ViewOf(e.Is0, e.Hole0, e.Turn0)); _views.Add(ViewOf(e.Is1, e.Hole1, e.Turn1)); }
        foreach (int spot in _spots.Span) if (!Spread(spot, 0) || !Spread(spot, 1)) return false;
        Follow(0); Follow(1);
        foreach (ref var v in _views.Span)
            if (v.On == Place.Unknown && v.Role == Role.Folded) v.On = v.Hole ? Place.Inside : Place.Outside;
        Follow(0); Follow(1);
        // what never meets the other shape is in it or not as a whole
        for (int h = 0; h < _halves.Count; h += 2)
            for (int shape = 0; shape < 2; shape++)
            {
                ref var v = ref Seen(h, shape);
                if (v.On != Place.Unknown) continue;
                v.On = v.Left = v.Right = Locate(shape == 0 ? a : b, shape, _halves[h].From) == Place.Outside || Locate(shape == 0 ? a : b, shape, _halves[h + 1].From) == Place.Outside ? Place.Outside : Place.Inside;
            }
        return true;
    }

    private Place Locate(in Shape s, int shape, in P2 p)
    {
        if (s.IsEmpty || !(shape == 0 ? _has0 : _has1)) return Place.Outside;
        var finder = shape == 0 ? _finder0 : _finder1;
        ref bool asked = ref shape == 0 ? ref _asked0 : ref _asked1;
        if (!asked)
        {
            asked = true;
            for (int i = s.FirstPiece; i < s.FirstPiece + s.Pieces; i++)
                for (int k = 0; k < shelf.Pieces[i].Rings; k++) finder.Add(shelf.Of(shelf.Rings[shelf.Pieces[i].FirstRing + k]));
        }
        return finder.Spot(p);
    }

    /// <summary>Goes round a point and tells every edge where in a shape it lies. False when the edges contradict each other.</summary>
    private bool Spread(int spot, int shape)
    {
        if (Around(spot) == spot) return true;
        int start = spot;
        while (Seen(start, shape).Role != Role.Outline)
        {
            start = Around(start);
            if (start == spot) return true;
        }
        var here = Left(start, shape);
        for (int h = Around(start); h != start; h = Around(h))
        {
            ref var v = ref Seen(h, shape);
            if (v.Role != Role.Outline) { v.On = here; continue; }
            if (Right(h, shape) != here) return false;
            here = Left(h, shape);
        }
        return true;
    }

    /// <summary>What is known of folded edges holds for those joined to them too.</summary>
    private void Follow(int shape)
    {
        _stack.Clear();
        for (int h = 0; h < _halves.Count; h++) if (Seen(h, shape) is { Role: Role.Folded, On: not Place.Unknown }) _stack.Add(h);
        while (_stack.Count > 0)
        {
            int from = _stack[_stack.Count - 1];
            _stack.Cut(_stack.Count - 1);
            var here = Seen(from, shape).On;
            int h = Around(from);
            do
            {
                ref var v = ref Seen(h, shape);
                if (v.On == Place.Unknown) { v.On = here; _stack.Add(h ^ 1); }
                h = Around(h);
            } while (h != from);
        }
    }

    /// <summary>Marks the edges that have the result to their right, and only there.</summary>
    private void Choose(Sum sum)
    {
        static bool In(Place p) => p is Place.Inside or Place.Edge;
        for (int h = 0; h < _halves.Count; h++)
        {
            var (a, b) = (Seen(h, 0), Seen(h, 1));
            if (a.Role != Role.Outline && b.Role != Role.Outline) continue;
            bool p = In(a.Role == Role.Outline ? Right(h, 0) : a.On), q = In(b.Role == Role.Outline ? Right(h, 1) : b.On);
            _halves[h].Wanted = sum switch { Sum.Both => p && q, Sum.Either => p || q, _ => p && !q };
        }
        for (int h = 0; h < _halves.Count; h += 2)
            if (_halves[h].Wanted && _halves[h + 1].Wanted) _halves[h].Wanted = _halves[h + 1].Wanted = false;
    }

    // ---- round the result

    private struct Loop { public Ring Ring; public bool Hole; public int FirstHole, LastHole, NextHole; }
    private readonly Pile<Loop> _loops = new();
    private readonly Pile<int> _outers = new(), _free = new(), _starts = new();
    private readonly List<Finder> _insides = [];
    private int _insidesUsed;
    private readonly Pile<int> _inside = new(); // for every outer ring which of them it uses, -1 for none yet

    private bool Walk()
    {
        _loops.Clear(); _outers.Clear(); _free.Clear(); _starts.Clear();
        for (int h = 0; h < _halves.Count; h++) if (_halves[h].Wanted && !Link(h)) return false;
        for (int h = 0; h < _halves.Count; h++)
        {
            if (!_halves[h].Wanted || _halves[h].WidestRing >= 0) continue;
            int ring = _starts.Add(h), at = h;
            do
            {
                if (_halves[at].WidestRing == ring || _halves[at].Widest < 0) return false;
                _halves[at].WidestRing = ring;
                at = _halves[at].Widest;
            } while (at != h);
        }
        for (int r = 0; r < _starts.Count; r++)
        {
            int start = _starts[r], h = start, first = _loops.Count, outer = -1;
            do { if (!Part(h, r)) return false; h = _halves[h].Widest; } while (h != start);
            do { if (_halves[h].Ring < 0 && !Collect(h)) return false; h = _halves[h].Widest; } while (h != start);
            for (int i = first; i < _loops.Count; i++)
                if (!_loops[i].Hole) { if (outer >= 0) return false; outer = i; }
            if (outer >= 0) _outers.Add(outer);
            for (int i = first; i < _loops.Count; i++)
                if (outer < 0) _free.Add(i); else if (i != outer) Put(i, outer);
        }
        if (!Holes()) return false;
        foreach (int outer in _outers.Span)
        {
            int first = shelf.Rings.Add(_loops[outer].Ring);
            for (int i = _loops[outer].FirstHole; i >= 0; i = _loops[i].NextHole) shelf.Rings.Add(_loops[i].Ring);
            shelf.Pieces.Add(new(first, shelf.Rings.Count - first));
        }
        return true;
    }

    /// <summary>At the point an edge of the result leaves: joins every edge that arrives to the next one that leaves.</summary>
    private bool Link(int h)
    {
        int end = Around(h), at = end, arrived = -1;
        bool looking = true;
        do
        {
            if (arrived >= 0 && _halves[arrived].Widest >= 0) return true;
            if (looking) { if (_halves[at ^ 1].Wanted) { arrived = at ^ 1; looking = false; } }
            else if (_halves[at].Wanted) { _halves[arrived].Widest = at; looking = true; }
            at = Around(at);
        } while (at != end);
        return looking;
    }

    /// <summary>Where a ring comes by the same point more than once: joins the edges so that it falls apart into rings that do not.</summary>
    private bool Part(int h, int ring)
    {
        int leaving = h, at = Around(h);
        do
        {
            bool arrives = _halves[at ^ 1].WidestRing == ring;
            if (arrives && _halves[at ^ 1].After >= 0) return true;
            if (leaving < 0) { if (_halves[at].WidestRing == ring) leaving = at; }
            else if (arrives) { _halves[at ^ 1].After = leaving; leaving = -1; }
            at = Around(at);
        } while (at != h);
        return leaving < 0;
    }

    private bool Collect(int start)
    {
        int ring = _loops.Count, first = shelf.Points.Count, h = start;
        var (points, to) = (_noder.CutPoints, shelf.Points);
        do
        {
            if (_halves[h].Ring == ring || _halves[h].After < 0) return false;
            var e = _edges[h >> 1];
            bool ahead = (h & 1) == 0;
            for (int i = to.Count > first ? 0 : 1; i < e.Count; i++) // the very first point comes at the end
            {
                P2 p = points[ahead ? e.Start + i : e.Start + e.Count - 1 - i];
                if (to.Count == first || !Robust.Same(to[to.Count - 1], p)) to.Add(p);
            }
            _halves[h].Ring = ring;
            h = _halves[h].After;
        } while (h != start);
        if (!Robust.Same(to[to.Count - 1], to[first])) to.Add(to[first]);
        int count = to.Count - first;
        if (count < 3) return false;
        var all = to.Span.Slice(first, count);
        _loops.Add(new() { Ring = new(first, count, Box.Of(all)), Hole = Robust.TurnsLeft(all), FirstHole = -1, LastHole = -1, NextHole = -1 });
        return true;
    }

    private void Put(int hole, int outer)
    {
        ref var o = ref _loops[outer];
        if (o.LastHole < 0) o.FirstHole = hole; else _loops[o.LastHole].NextHole = hole;
        o.LastHole = hole;
    }

    /// <summary>Gives every hole that does not touch its outer ring to the smallest ring around it.</summary>
    private bool Holes()
    {
        _inside.Fill(_outers.Count, -1);
        _insidesUsed = 0;
        foreach (int hole in _free.Span)
        {
            var ring = _loops[hole].Ring;
            int home = -1;
            for (int i = 0; i < _outers.Count; i++)
            {
                var outer = _loops[_outers[i]].Ring;
                if (outer.Box == ring.Box || !outer.Box.Holds(ring.Box) || !Holds(i, outer, ring)) continue;
                if (home < 0 || _loops[_outers[home]].Ring.Box.Holds(outer.Box)) home = i;
            }
            if (home < 0) return false;
            Put(hole, _outers[home]);
        }
        return true;
    }

    private bool Holds(int i, in Ring outer, in Ring ring)
    {
        if (_inside[i] < 0)
        {
            if (_insidesUsed == _insides.Count) _insides.Add(new());
            _inside[i] = _insidesUsed++;
            _insides[_inside[i]].Clear();
            _insides[_inside[i]].Add(shelf.Of(outer));
        }
        var finder = _insides[_inside[i]];
        foreach (ref readonly var p in shelf.Of(ring))
        {
            var place = finder.Spot(p);
            if (place != Place.Edge) return place == Place.Inside;
        }
        return false;
    }
}
