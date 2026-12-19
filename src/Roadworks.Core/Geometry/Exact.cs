namespace Roadworks.Geometry;

/// <summary>A plan vertex: whole millimetres. Two points are the same point or they are not; nothing is "nearly" equal (D3).</summary>
public readonly record struct Mm(long X, long Z)
{
    public const double PerMetre = 1000;
    public static Mm From(P2 p) => new((long)Math.Round(p.X * PerMetre), (long)Math.Round(p.Z * PerMetre));
    public P2 ToP2() => new(X / PerMetre, Z / PerMetre);
}

/// <summary>The two questions a triangulation asks, answered exactly (whole numbers, no rounding).</summary>
internal static class Exact
{
    /// <summary>Furthest a vertex may be from the origin of one build: 100 km, so that <see cref="InCircle"/> fits in 128 bits.</summary>
    public const long Limit = 100_000_000;

    /// <summary>Sign of the turn a, b, c: positive when c is to the right of a→b (seen from above).</summary>
    public static int Orient(Mm a, Mm b, Mm c)
    {
        // differences stay below 2^31, products below 2^62
        long v = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        return Math.Sign(v);
    }

    /// <summary>Whether d lies strictly inside the circle through a, b, c (which must turn right).</summary>
    public static bool InCircle(Mm a, Mm b, Mm c, Mm d)
    {
        long ax = a.X - d.X, az = a.Z - d.Z, bx = b.X - d.X, bz = b.Z - d.Z, cx = c.X - d.X, cz = c.Z - d.Z;
        long al = ax * ax + az * az, bl = bx * bx + bz * bz, cl = cx * cx + cz * cz;
        long bc = bx * cz - bz * cx, ca = cx * az - cz * ax, ab = ax * bz - az * bx;
        // quick answer when doubles are clearly enough
        double det = (double)al * bc + (double)bl * ca + (double)cl * ab;
        double size = (double)al * Math.Abs((double)bc) + (double)bl * Math.Abs((double)ca) + (double)cl * Math.Abs((double)ab);
        if (Math.Abs(det) > size * 1e-14) return det > 0;
        return (Int128)al * bc + (Int128)bl * ca + (Int128)cl * ab > 0;
    }
}
