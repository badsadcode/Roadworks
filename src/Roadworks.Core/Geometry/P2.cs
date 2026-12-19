namespace Roadworks.Geometry;

/// <summary>
/// A point or direction on the ground, in metres: +X east, +Z south (seen from above, X to the right and Z down).
/// A road's right-hand side is <see cref="Right"/> of its direction.
/// </summary>
public readonly record struct P2(double X, double Z)
{
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Z + b.Z);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Z - b.Z);
    public static P2 operator *(P2 a, double k) => new(a.X * k, a.Z * k);
    public static P2 operator -(P2 a) => new(-a.X, -a.Z);

    public double Length => Math.Sqrt(X * X + Z * Z);

    /// <summary>The same direction with length 1 (zero stays zero).</summary>
    public P2 Unit()
    {
        var l = Length;
        return l < 1e-12 ? default : new P2(X / l, Z / l);
    }

    /// <summary>Written out by hand: a record would print <see cref="Right"/>, which prints its own, and so on for ever.</summary>
    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Z:0.###})");

    /// <summary>A quarter turn to the right, seen from above.</summary>
    public P2 Right => new(-Z, X);

    public static double Dot(P2 a, P2 b) => a.X * b.X + a.Z * b.Z;

    /// <summary>Positive when <paramref name="b"/> points to the right of <paramref name="a"/>, seen from above.</summary>
    public static double Cross(P2 a, P2 b) => a.X * b.Z - a.Z * b.X;

    public static P2 Lerp(P2 a, P2 b, double t) => new(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t);

    public static double Distance(P2 a, P2 b) => (b - a).Length;

    /// <summary>Distance from this point to the segment, and where along it (0..1) the nearest point is.</summary>
    public double ToSegment(P2 a, P2 b, out double t)
    {
        var d = b - a;
        var l2 = Dot(d, d);
        t = l2 < 1e-18 ? 0 : Math.Clamp(Dot(this - a, d) / l2, 0, 1);
        return Distance(this, a + d * t);
    }

    /// <summary>Twice nothing, just the signed area: positive for rings that go clockwise seen from above.</summary>
    public static double Area(IReadOnlyList<P2> ring)
    {
        double s = 0;
        if (ring.Count == 0) return 0;
        var o = ring[0];
        for (int i = 1; i + 1 < ring.Count; i++) s += Cross(ring[i] - o, ring[i + 1] - o);
        return s / 2;
    }
}
