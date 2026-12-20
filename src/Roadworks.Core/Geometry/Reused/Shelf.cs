namespace Roadworks.Geometry.Reused;

/// <summary>An upright box; <see cref="Nothing"/> holds no point.</summary>
internal readonly record struct Box(double X0, double Z0, double X1, double Z1)
{
    public static readonly Box Nothing = new(0, 0, -1, -1);
    public bool IsNothing => X1 < X0;
    public double Width => X1 - X0;
    public double Depth => Z1 - Z0;

    // compared by hand here and below: Math.Min also thinks about numbers that are none, and this is asked millions of times
    public static Box Of(in P2 a, in P2 b)
    {
        double x0 = a.X, x1 = b.X, z0 = a.Z, z1 = b.Z;
        if (x0 > x1) (x0, x1) = (x1, x0);
        if (z0 > z1) (z0, z1) = (z1, z0);
        return new(x0, z0, x1, z1);
    }
    public static Box Of(ReadOnlySpan<P2> points)
    {
        if (points.Length == 0) return Nothing;
        double x0 = points[0].X, x1 = x0, z0 = points[0].Z, z1 = z0;
        foreach (ref readonly var p in points)
        {
            if (p.X < x0) x0 = p.X;
            if (p.X > x1) x1 = p.X;
            if (p.Z < z0) z0 = p.Z;
            if (p.Z > z1) z1 = p.Z;
        }
        return new(x0, z0, x1, z1);
    }

    public Box Grown(double by) => new(X0 - by, Z0 - by, X1 + by, Z1 + by);
    public Box With(in Box b) => b.IsNothing ? this : IsNothing ? b : new(Math.Min(X0, b.X0), Math.Min(Z0, b.Z0), Math.Max(X1, b.X1), Math.Max(Z1, b.Z1));
    public bool Meets(in Box b) => !(b.X0 > X1) && !(b.X1 < X0) && !(b.Z0 > Z1) && !(b.Z1 < Z0);
    public bool Holds(in Box b) => b.X0 >= X0 && b.X1 <= X1 && b.Z0 >= Z0 && b.Z1 <= Z1;
    public bool Holds(in P2 p) => p.X >= X0 && p.X <= X1 && p.Z >= Z0 && p.Z <= Z1;
}

/// <summary>A closed ring: its first point comes again at the end.</summary>
internal readonly record struct Ring(int Start, int Count, Box Box);

/// <summary>An outer ring and, right after it, its holes.</summary>
internal readonly record struct Piece(int FirstRing, int Rings);

/// <summary>Some pieces, one after the other on the shelf.</summary>
internal readonly record struct Shape(int FirstPiece, int Pieces, Box Box)
{
    public bool IsEmpty => Pieces == 0;
}

/// <summary>Where shapes are kept while they are worked on. Nothing is taken off one by one; the whole shelf is cleared for the next job.</summary>
internal sealed class Shelf
{
    public Pile<P2> Points { get; } = new();
    public Pile<Ring> Rings { get; } = new();
    public Pile<Piece> Pieces { get; } = new();

    public void Clear() { Points.Clear(); Rings.Clear(); Pieces.Clear(); }

    public ReadOnlySpan<P2> Of(in Ring ring) => Points.Span.Slice(ring.Start, ring.Count);

    /// <summary>Adds a ring given without its closing point.</summary>
    private Ring Close(IReadOnlyList<P2> ring)
    {
        int start = Points.Count;
        for (int i = 0; i < ring.Count; i++) Points.Add(ring[i]);
        Points.Add(ring[0]);
        return new(start, ring.Count + 1, Box.Of(Points.Span[start..]));
    }

    /// <summary>Adds a piece that is one ring.</summary>
    public void Add(IReadOnlyList<P2> ring) => Pieces.Add(new(Rings.Add(Close(ring)), 1));

    private readonly Pile<(double Area, int Ring)> _outer = new();
    private readonly Pile<int> _home = new();

    /// <summary>Adds a region: its outer rings from the smallest to the largest, every hole with the smallest that holds it.</summary>
    public Shape Add(Region region)
    {
        _outer.Clear(); _home.Clear();
        int first = Pieces.Count;
        for (int i = 0; i < region.Rings.Count; i++)
            if (P2.Area(region.Rings[i]) is var area && area > 0) _outer.Add((area, i));
        _outer.Span.Sort();
        // the outer rings on their own first, to see where the holes belong
        int rings = Rings.Count;
        foreach (var (_, i) in _outer.Span) Rings.Add(Close(region.Rings[i]));
        foreach (var hole in region.Rings)
        {
            int home = -1;
            if (P2.Area(hole) < 0)
            {
                var p = new P2((hole[0].X + hole[1].X) / 2, (hole[0].Z + hole[1].Z) / 2);
                for (int k = 0; k < _outer.Count && home < 0; k++)
                    if (Rings[rings + k].Box.Holds(p) && Finder.Spot(p, Of(Rings[rings + k])) != Place.Outside) home = k;
            }
            _home.Add(home);
        }
        var box = Box.Nothing;
        for (int k = 0; k < _outer.Count; k++)
        {
            int start = Rings.Add(Rings[rings + k]);
            for (int i = 0; i < _home.Count; i++) if (_home[i] == k) Rings.Add(Close(region.Rings[i]));
            Pieces.Add(new(start, Rings.Count - start));
            box = box.With(Rings[start].Box);
        }
        return new(first, Pieces.Count - first, box);
    }

    /// <summary>A shape as a region of its own, its outer rings turning right and its holes left.</summary>
    public Region Take(in Shape shape)
    {
        var region = new Region();
        for (int i = shape.FirstPiece; i < shape.FirstPiece + shape.Pieces; i++)
            for (int k = 0; k < Pieces[i].Rings; k++)
            {
                var ring = Of(Rings[Pieces[i].FirstRing + k])[..^1];
                if (ring.Length < 3) continue;
                var list = new List<P2>(ring.Length);
                list.AddRange(ring);
                if (P2.Area(list) > 0 != (k == 0)) list.Reverse();
                region.Rings.Add(list);
            }
        return region;
    }

    public double Area(in Shape shape)
    {
        double sum = 0;
        for (int i = shape.FirstPiece; i < shape.FirstPiece + shape.Pieces; i++)
            for (int k = 0; k < Pieces[i].Rings; k++)
            {
                double a = Math.Abs(Robust.Area(Of(Rings[Pieces[i].FirstRing + k])));
                sum += k == 0 ? a : -a;
            }
        return sum;
    }
}

internal enum Place : sbyte { Unknown = -1, Inside = 0, Edge = 1, Outside = 2 }

/// <summary>Says whether spots are inside rings. Worth setting up when many spots are asked about the same rings.</summary>
internal sealed class Finder
{
    private readonly Pile<(P2 A, P2 B)> _sides = new();
    private readonly Pile<int> _bins = new(), _in = new();
    private double _from, _scale;
    private int _count;

    public void Clear() { _sides.Clear(); _bins.Clear(); }

    public void Add(ReadOnlySpan<P2> ring)
    {
        for (int i = 1; i < ring.Length; i++) _sides.Add((ring[i - 1], ring[i]));
    }

    /// <summary>Sorts the sides into strips, so that a question looks only at those level with the spot.</summary>
    private void Sort()
    {
        _count = Math.Clamp(_sides.Count / 8, 1, 2048);
        double low = double.MaxValue, high = double.MinValue;
        foreach (ref readonly var s in _sides.Span) { low = Math.Min(low, Math.Min(s.A.Z, s.B.Z)); high = Math.Max(high, Math.Max(s.A.Z, s.B.Z)); }
        _from = low;
        _scale = high > low ? _count / (high - low) : 0;
        // counted first, then put in their places
        _bins.Fill(_count + 1, 0);
        foreach (ref readonly var s in _sides.Span)
            for (int b = Bin(Math.Min(s.A.Z, s.B.Z)), to = Bin(Math.Max(s.A.Z, s.B.Z)); b <= to; b++) _bins[b]++;
        for (int b = 1; b < _count; b++) _bins[b] += _bins[b - 1];
        _bins[_count] = _bins[_count - 1];
        _in.Fill(_bins[_count], 0);
        for (int i = _sides.Count - 1; i >= 0; i--)
        {
            ref readonly var s = ref _sides[i];
            for (int b = Bin(Math.Min(s.A.Z, s.B.Z)), to = Bin(Math.Max(s.A.Z, s.B.Z)); b <= to; b++) _in[--_bins[b]] = i;
        }
    }

    private int Bin(double z) => Math.Clamp((int)((z - _from) * _scale), 0, _count - 1);

    public Place Spot(in P2 p)
    {
        if (_bins.Count == 0) Sort();
        int crossed = 0, bin = Bin(p.Z);
        for (int i = _bins[bin]; i < _bins[bin + 1]; i++)
        {
            ref readonly var s = ref _sides[_in[i]];
            if (Crosses(p, s.A, s.B, ref crossed)) return Place.Edge;
        }
        return crossed % 2 == 1 ? Place.Inside : Place.Outside;
    }

    public static Place Spot(in P2 p, ReadOnlySpan<P2> ring)
    {
        int crossed = 0;
        for (int i = 1; i < ring.Length; i++) if (Crosses(p, ring[i], ring[i - 1], ref crossed)) return Place.Edge;
        return crossed % 2 == 1 ? Place.Inside : Place.Outside;
    }

    /// <summary>Counts the sides that a line from p to the right crosses; true when p is on this one.</summary>
    private static bool Crosses(in P2 p, in P2 a, in P2 b, ref int crossed)
    {
        if (a.X < p.X && b.X < p.X) return false;
        if (p.X == b.X && p.Z == b.Z) return true;
        if (a.Z == p.Z && b.Z == p.Z) return p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X);
        if (!((a.Z > p.Z && b.Z <= p.Z) || (b.Z > p.Z && a.Z <= p.Z))) return false;
        int side = Robust.Side(a, b, p);
        if (side == 0) return true;
        if (b.Z < a.Z) side = -side;
        if (side == 1) crossed++;
        return false;
    }
}
