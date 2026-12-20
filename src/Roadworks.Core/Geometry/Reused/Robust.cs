namespace Roadworks.Geometry.Reused;

/// <summary>
/// The questions about points and lines on which everything in this folder rests, answered with the same arithmetic as
/// NetTopologySuite's, to the last bit (see README.md here).
/// </summary>
internal static class Robust
{
    public static bool Same(in P2 a, in P2 b) => a.X == b.X && a.Z == b.Z;

    /// <summary>Order of points: by X, then by Z.</summary>
    public static int Compare(in P2 a, in P2 b) => a.X < b.X ? -1 : a.X > b.X ? 1 : a.Z < b.Z ? -1 : a.Z > b.Z ? 1 : 0;

    public static double Distance(in P2 a, in P2 b)
    {
        double x = a.X - b.X, z = a.Z - b.Z;
        return Math.Sqrt(x * x + z * z);
    }

    /// <summary>The quarter a direction points into: 0 (+,+), 1 (-,+), 2 (-,-), 3 (+,-).</summary>
    public static int Quarter(double x, double z) => x >= 0 ? z >= 0 ? 0 : 3 : z >= 0 ? 1 : 2;

    /// <summary>Which side of the line a→b the point lies on: 1, -1, or 0 on the line.</summary>
    public static int Side(in P2 a, in P2 b, in P2 p)
    {
        double l = (a.X - p.X) * (b.Z - p.Z), r = (a.Z - p.Z) * (b.X - p.X), det = l - r, sum;
        if (l > 0)
        {
            if (r <= 0) return Sign(det);
            sum = l + r;
        }
        else if (l < 0)
        {
            if (r >= 0) return Sign(det);
            sum = -l - r;
        }
        else return Sign(det);
        double sure = 1e-15 * sum;
        if (det >= sure || -det >= sure) return Sign(det);
        Long dx1 = (Long)b.X - (Long)a.X, dz1 = (Long)b.Z - (Long)a.Z, dx2 = (Long)p.X - (Long)b.X, dz2 = (Long)p.Z - (Long)b.Z;
        return (dx1 * dz2 - dz1 * dx2).Sign();
    }

    private static int Sign(double v) => v > 0 ? 1 : v < 0 ? -1 : 0;

    public static double ToSegment(in P2 p, in P2 a, in P2 b)
    {
        if (Same(a, b)) return Distance(p, a);
        double l = (b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z);
        double t = ((p.X - a.X) * (b.X - a.X) + (p.Z - a.Z) * (b.Z - a.Z)) / l;
        if (t <= 0) return Distance(p, a);
        if (t >= 1) return Distance(p, b);
        return Math.Abs(((a.Z - p.Z) * (b.X - a.X) - (a.X - p.X) * (b.Z - a.Z)) / l) * Math.Sqrt(l);
    }

    private static bool InBox(in P2 a, in P2 b, in P2 p) =>
        p.X >= (a.X < b.X ? a.X : b.X) && p.X <= (a.X > b.X ? a.X : b.X) && p.Z >= (a.Z < b.Z ? a.Z : b.Z) && p.Z <= (a.Z > b.Z ? a.Z : b.Z);

    /// <summary>Whether the boxes of the segments a–b and c–d, made this much larger, have anything in common.</summary>
    public static bool BoxesMeet(in P2 a, in P2 b, in P2 c, in P2 d, double more = 0)
    {
        double p0 = a.X, p1 = b.X, q0 = c.X, q1 = d.X;
        if (p0 > p1) (p0, p1) = (p1, p0);
        if (q0 > q1) (q0, q1) = (q1, q0);
        if (p0 > q1 + more || p1 < q0 - more) return false;
        (p0, p1, q0, q1) = (a.Z, b.Z, c.Z, d.Z);
        if (p0 > p1) (p0, p1) = (p1, p0);
        if (q0 > q1) (q0, q1) = (q1, q0);
        return !(p0 > q1 + more || p1 < q0 - more);
    }

    /// <summary>Where a–b and c–d meet: in no point, in one (<paramref name="m"/>), or along a stretch from one to the other.</summary>
    public static int Meet(in P2 a, in P2 b, in P2 c, in P2 d, out P2 m, out P2 n)
    {
        m = n = default;
        if (!BoxesMeet(a, b, c, d)) return 0;
        int ac = Side(a, b, c), ad = Side(a, b, d);
        if ((ac > 0 && ad > 0) || (ac < 0 && ad < 0)) return 0;
        int ca = Side(c, d, a), cb = Side(c, d, b);
        if ((ca > 0 && cb > 0) || (ca < 0 && cb < 0)) return 0;
        if (ac == 0 && ad == 0 && ca == 0 && cb == 0) return Along(a, b, c, d, out m, out n);
        if (ac == 0 || ad == 0 || ca == 0 || cb == 0)
            m = Same(a, c) || Same(a, d) ? a : Same(b, c) || Same(b, d) ? b : ac == 0 ? c : ad == 0 ? d : ca == 0 ? a : b;
        else m = Crossing(a, b, c, d);
        return 1;
    }

    private static int Along(in P2 a, in P2 b, in P2 c, in P2 d, out P2 m, out P2 n)
    {
        bool cIn = InBox(a, b, c), dIn = InBox(a, b, d), aIn = InBox(c, d, a), bIn = InBox(c, d, b);
        m = n = default;
        if (cIn && dIn) { m = c; n = d; return 2; }
        if (aIn && bIn) { m = a; n = b; return 2; }
        if (cIn && aIn) { m = c; n = a; return !Same(c, a) || dIn || bIn ? 2 : 1; }
        if (cIn && bIn) { m = c; n = b; return !Same(c, b) || dIn || aIn ? 2 : 1; }
        if (dIn && aIn) { m = d; n = a; return !Same(d, a) || cIn || bIn ? 2 : 1; }
        if (dIn && bIn) { m = d; n = b; return !Same(d, b) || cIn || aIn ? 2 : 1; }
        return 0;
    }

    private static P2 Crossing(in P2 a, in P2 b, in P2 c, in P2 d)
    {
        Long px = (Long)a.Z - (Long)b.Z, pz = (Long)b.X - (Long)a.X, pw = (Long)a.X * (Long)b.Z - (Long)b.X * (Long)a.Z;
        Long qx = (Long)c.Z - (Long)d.Z, qz = (Long)d.X - (Long)c.X, qw = (Long)c.X * (Long)d.Z - (Long)d.X * (Long)c.Z;
        Long x = pz * qw - qz * pw, z = qx * pw - px * qw, w = px * qz - qx * pz;
        var m = new P2((x / w).ToDouble(), (z / w).ToDouble());
        if (double.IsFinite(m.X) && double.IsFinite(m.Z) && InBox(a, b, m) && InBox(c, d, m)) return m;
        // nearly alongside: the end nearest to the other line
        P2 best = a;
        double least = ToSegment(a, c, d), other = ToSegment(b, c, d);
        if (other < least) { least = other; best = b; }
        other = ToSegment(c, a, b);
        if (other < least) { least = other; best = c; }
        other = ToSegment(d, a, b);
        if (other < least) best = d;
        return best;
    }

    /// <summary>The area of a closed ring (its first point comes again at the end), positive when it turns one way and negative the other.</summary>
    public static double Area(ReadOnlySpan<P2> ring)
    {
        if (ring.Length < 3) return 0;
        double sum = 0, x0 = ring[0].X;
        for (int i = 1; i < ring.Length - 1; i++) sum += (ring[i].X - x0) * (ring[i - 1].Z - ring[i + 1].Z);
        return sum / 2;
    }

    /// <summary>Whether a closed ring turns the way holes do, judged at its highest point.</summary>
    public static bool TurnsLeft(ReadOnlySpan<P2> ring)
    {
        int n = ring.Length - 1;
        if (n < 3) return false;
        P2 top = ring[0], before = default;
        double last = top.Z;
        int at = 0;
        for (int i = 1; i <= n; i++)
        {
            double z = ring[i].Z;
            if (z > last && z >= top.Z) { top = ring[i]; at = i; before = ring[i - 1]; }
            last = z;
        }
        if (at == 0) return false;
        int down = at;
        do down = (down + 1) % n; while (down != at && ring[down].Z == top.Z);
        P2 after = ring[down], flat = ring[down > 0 ? down - 1 : n - 1];
        if (!Same(top, flat)) return flat.X - top.X < 0;
        if (Same(before, top) || Same(after, top) || Same(before, after)) return false;
        return Side(before, top, after) == 1;
    }

    /// <summary>A number of twice the usual length, as the sum of two.</summary>
    private readonly struct Long(double high, double low)
    {
        private const double Split = 134217729;
        private readonly double _high = high, _low = low;

        public static explicit operator Long(double v) => new(v, 0);
        public double ToDouble() => _high + _low;
        public int Sign() => _high > 0 ? 1 : _high < 0 ? -1 : _low > 0 ? 1 : _low < 0 ? -1 : 0;

        public static Long operator -(Long a, Long b) => a + new Long(-b._high, -b._low);

        public static Long operator +(Long a, Long b)
        {
            double s = a._high + b._high, t = a._low + b._low, e = s - a._high, f = t - a._low, g = s - e, h = t - f;
            g = b._high - e + (a._high - g);
            h = b._low - f + (a._low - h);
            e = g + t;
            double i = s + e, j = e + (s - i);
            e = h + j;
            double k = i + e;
            return new(k, e + (i - k));
        }

        public static Long operator *(Long a, Long b)
        {
            double c = Split * a._high, h = c - a._high, d = Split * b._high;
            h = c - h;
            double l = a._high - h, i = d - b._high;
            c = a._high * b._high;
            i = d - i;
            double m = b._high - i;
            d = h * i - c + h * m + l * i + l * m + (a._high * b._low + a._low * b._high);
            double z = c + d;
            h = c - z;
            return new(z, d + h);
        }

        public static Long operator /(Long a, Long b)
        {
            double q = a._high / b._high, c = Split * q, h = c - q, u = Split * b._high;
            h = c - h;
            double l = q - h, i = u - b._high, w = q * b._high;
            i = u - i;
            double m = b._high - i;
            u = h * i - w + h * m + l * i + l * m;
            c = (a._high - w - u + a._low - q * b._low) / b._high;
            u = q + c;
            return new(u, q - u + c);
        }
    }
}
