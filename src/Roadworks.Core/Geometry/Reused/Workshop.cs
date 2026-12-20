namespace Roadworks.Geometry.Reused;

/// <summary>
/// The sums of shapes, with memory that is used again: borrow a workshop, do one sum, give it back. Every sum can say
/// "no" (null): then NetTopologySuite has to do it, and <see cref="Shapes"/> sees to that.
/// </summary>
internal sealed class Workshop
{
    /// <summary>A few large ones for large sums, and many that stay small: otherwise every one would grow large in time.</summary>
    private static readonly Pool<Workshop> Large = new(() => new(true), 12), Small = new(() => new(false), 32);
    private const int Much = 2000; // points
    private readonly bool _large;

    private readonly Shelf _shelf = new();
    private readonly Overlay _overlay;
    private readonly Grower _grower;

    private Workshop(bool large)
    {
        var noder = new Noder();
        (_large, _overlay, _grower) = (large, new(_shelf, noder), new(_shelf, noder));
    }

    public static void Forget() { Large.Forget(); Small.Forget(); }

    private static Workshop Borrow(int points)
    {
        var w = (points > Much ? Large : Small).Borrow();
        w._shelf.Clear();
        return w;
    }

    private static int Points(Region r)
    {
        int n = 0;
        foreach (var ring in r.Rings) n += ring.Count;
        return n;
    }

    private Region? Done(bool good, in Shape result)
    {
        var region = good ? _shelf.Take(result) : null;
        (_large ? Large : Small).Return(this);
        return region;
    }

    public static Region? Union(IReadOnlyList<P2[]> pieces)
    {
        int points = 0;
        for (int i = 0; i < pieces.Count; i++) points += pieces[i].Length;
        var w = Borrow(points);
        foreach (var p in pieces) w._shelf.Add(p);
        return w.Done(w.Unite(out var result), result);
    }

    public static Region? Union(ReadOnlySpan<Region> regions)
    {
        int points = 0;
        foreach (var r in regions) points += Points(r);
        var w = Borrow(points);
        foreach (var r in regions) w._shelf.Add(r);
        return w.Done(w.Unite(out var result), result);
    }

    public static Region? Combine(Region a, Region b, Sum sum)
    {
        var w = Borrow(Points(a) + Points(b));
        Shape p = w._shelf.Add(a), q = w._shelf.Add(b);
        return w.Done(w._overlay.Run(p, q, sum, out var result), result);
    }

    public static Region? Grow(Region a, double by, int quarter, double simplify)
    {
        var w = Borrow(Points(a));
        var p = w._shelf.Add(a);
        return w.Done(w._grower.Run(p, by, quarter, simplify, out var result), result);
    }

    // ---- many at once: neighbours first, in the order of a tree that groups them by four (the library's STRtree)

    /// <summary>Either one piece, or a group of others: a stretch of <see cref="_members"/>.</summary>
    private struct Group { public Box Box; public int Piece, First, Count; }
    private readonly Pile<Group> _groups = new();
    private readonly Pile<int> _members = new(), _level = new(), _above = new();
    private readonly Pile<Shape> _stack = new();
    private readonly ByPlace _byX = new(), _byZ = new() { Deep = true };

    private sealed class ByPlace : IComparer<int>
    {
        public Pile<Group> Groups = null!;
        public bool Deep;
        private double Middle(int i) => Deep ? (Groups[i].Box.Z0 + Groups[i].Box.Z1) / 2 : (Groups[i].Box.X0 + Groups[i].Box.X1) / 2;
        public int Compare(int a, int b) => Middle(a).CompareTo(Middle(b));
    }

    private bool Unite(out Shape result)
    {
        result = default;
        int n = _shelf.Pieces.Count;
        if (n == 0) return true;
        _groups.Clear(); _members.Clear(); _level.Clear(); _stack.Clear();
        _byX.Groups = _byZ.Groups = _groups;
        for (int i = 0; i < n; i++) _level.Add(_groups.Add(new() { Box = _shelf.Rings[_shelf.Pieces[i].FirstRing].Box, Piece = i }));
        const int four = 4;
        do
        {
            _above.Clear();
            var level = _level.Span;
            level.Sort(_byX);
            int groups = (int)Math.Ceiling(level.Length / (double)four), slices = (int)Math.Ceiling(Math.Sqrt(groups)), size = (int)Math.Ceiling(level.Length / (double)slices);
            for (int from = 0; from < level.Length; from += size)
            {
                var slice = level.Slice(from, Math.Min(size, level.Length - from));
                Steady(slice);
                for (int i = 0; i < slice.Length; i += four)
                {
                    var g = new Group { Box = Box.Nothing, Piece = -1, First = _members.Count, Count = Math.Min(four, slice.Length - i) };
                    for (int k = i; k < i + g.Count; k++) { _members.Add(slice[k]); g.Box = g.Box.With(_groups[slice[k]].Box); }
                    _above.Add(_groups.Add(g));
                }
            }
            _level.Clear();
            foreach (int g in _above.Span) _level.Add(g);
        } while (_level.Count > 1);
        return Unite(_level[0], out result);
    }

    private readonly Pile<int> _half = new();

    /// <summary>Sorts by Z; what lies level stays in its order.</summary>
    private void Steady(Span<int> a)
    {
        if (a.Length <= 8)
        {
            for (int i = 1; i < a.Length; i++)
            {
                int v = a[i], j = i;
                for (; j > 0 && _byZ.Compare(a[j - 1], v) > 0; j--) a[j] = a[j - 1];
                a[j] = v;
            }
            return;
        }
        int middle = a.Length / 2;
        Steady(a[..middle]); Steady(a[middle..]);
        _half.Clear();
        for (int i = 0; i < middle; i++) _half.Add(a[i]);
        for (int i = 0, j = middle, to = 0; i < middle; to++) a[to] = j < a.Length && _byZ.Compare(a[j], _half[i]) < 0 ? a[j++] : _half[i++];
    }

    private bool Unite(int group, out Shape result)
    {
        var g = _groups[group];
        if (g.Piece >= 0) { result = new(g.Piece, 1, g.Box); return true; }
        result = default;
        int first = _stack.Count;
        for (int i = 0; i < g.Count; i++)
        {
            if (!Unite(_members[g.First + i], out var one)) return false;
            _stack.Add(one);
        }
        bool good = Unite(first, _stack.Count, out result);
        _stack.Cut(first);
        return good;
    }

    private bool Unite(int from, int to, out Shape result)
    {
        result = _stack[from];
        if (to - from == 1) return true;
        int middle = (to - from) / 2;
        return Unite(from, from + middle, out var a) && Unite(from + middle, to, out var b) && _overlay.Run(a, b, Sum.Either, out result);
    }
}
