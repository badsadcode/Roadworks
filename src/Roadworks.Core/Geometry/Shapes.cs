using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Buffer;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using Roadworks.Geometry.Reused;

namespace Roadworks.Geometry;

/// <summary>A flat shape as rings: outer rings turn right (positive area), holes turn left.</summary>
internal sealed class Region
{
    public List<List<P2>> Rings { get; init; } = [];
    public bool IsEmpty => Rings.Count == 0;
}

internal static class Shapes
{
    /// <summary>How far a curve made here may stray from the true curve, metres.</summary>
    public const double CurveTolerance = 0.004;

    /// <summary>Does the same to every item, several at a time, and gives the results in the items' order.</summary>
    public static R[] Each<T, R>(IReadOnlyList<T> items, Func<T, R> make)
    {
        var results = new R[items.Count];
        Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, i => results[i] = make(items[i]));
        return results;
    }

    /// <summary>Does several things that do not need each other at the same time.</summary>
    public static void Together(params Action[] things) => Each(things, t => { t(); return 0; });

    // ---- pieces

    /// <summary>A simple piece with at least three corners, turned the right way round; null when it has no area.</summary>
    public static P2[]? Piece(params P2[] p)
    {
        double a = P2.Area(p);
        if (Math.Abs(a) < 1e-7) return null;
        if (a < 0) Array.Reverse(p);
        return p;
    }

    /// <summary>A four-cornered strip piece; when its sides cross (inside of a tight bend) it becomes two triangles.</summary>
    public static void AddQuad(List<P2[]> to, P2 a, P2 b, P2 c, P2 d)
    {
        double abc = P2.Cross(b - a, c - b), bcd = P2.Cross(c - b, d - c), cda = P2.Cross(d - c, a - d), dab = P2.Cross(a - d, b - a);
        bool pos = abc > 0 && bcd > 0 && cda > 0 && dab > 0, neg = abc < 0 && bcd < 0 && cda < 0 && dab < 0;
        if (pos || neg) { Add(to, Piece(a, b, c, d)); return; }
        Add(to, Piece(a, b, c)); Add(to, Piece(a, c, d));
        Add(to, Piece(a, b, d)); Add(to, Piece(b, c, d));
    }

    /// <summary>
    /// Joins the crosswise cuts of a strip into pieces as long as they can be: uniting a few long pieces is many times
    /// quicker than uniting hundreds of short ones. A piece ends where the strip folds over itself or has turned a lot.
    /// </summary>
    public sealed class Ribbon(List<P2[]> to)
    {
        private readonly List<P2> _left = [], _right = [];
        private double _turned, _most, _least;
        private P2 _way;

        /// <summary>Goes on to the next cut; both ends of the last one must be given again when it was not shared.</summary>
        public void Add(P2 left0, P2 right0, P2 left1, P2 right1)
        {
            P2 l = left1 - left0, r = right1 - right0, way = (l + r).Unit();
            P2 across0 = right0 - left0, across1 = right1 - left1;
            double a = P2.Cross(l, across0), b = P2.Cross(l, across1), c = P2.Cross(r, across0), d = P2.Cross(r, across1);
            bool folded = !(a > 0 && b > 0 && c > 0 && d > 0) && !(a < 0 && b < 0 && c < 0 && d < 0);
            if (folded) { Flush(); AddQuad(to, left0, left1, right1, right0); return; }
            if (_left.Count > 0)
            {
                bool shared = P2.Distance(_left[^1], left0) < 1e-9 && P2.Distance(_right[^1], right0) < 1e-9;
                double turned = _turned + Math.Atan2(P2.Cross(_way, way), P2.Dot(_way, way));
                if (!shared || Math.Max(_most, turned) - Math.Min(_least, turned) > 2) Flush();
                else { _turned = turned; _most = Math.Max(_most, turned); _least = Math.Min(_least, turned); }
            }
            if (_left.Count == 0) { _left.Add(left0); _right.Add(right0); _turned = _most = _least = 0; }
            _left.Add(left1); _right.Add(right1);
            _way = way;
        }

        public void Flush()
        {
            if (_left.Count > 1) Shapes.Add(to, Piece([.. _left, .. Enumerable.Reverse(_right)]));
            _left.Clear(); _right.Clear();
        }
    }

    public static void Add(List<P2[]> to, P2[]? piece) { if (piece != null) to.Add(piece); }

    /// <summary>A slice of a disc around <paramref name="c"/>, from direction a turning by <paramref name="angle"/> (positive: right).</summary>
    public static void AddFan(List<P2[]> to, P2 c, P2 a, double angle, double radius)
    {
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(angle) / Step(radius)));
        // in parts below half a turn, so that every part is convex
        int per = Math.Max(1, (int)(Math.PI * 0.6 / (Math.Abs(angle) / n)));
        for (int i = 0; i < n; i += per)
        {
            int m = Math.Min(per, n - i);
            var p = new P2[m + 2];
            p[0] = c;
            for (int k = 0; k <= m; k++) p[k + 1] = c + Turn(a, angle * (i + k) / n) * radius;
            Add(to, Piece(p));
        }
    }

    /// <summary>A whole disc, inside the true circle.</summary>
    public static P2[] Disc(P2 c, double radius)
    {
        int n = Math.Max(12, (int)Math.Ceiling(2 * Math.PI / Step(radius)));
        var p = new P2[n];
        for (int i = 0; i < n; i++) p[i] = c + Turn(new P2(1, 0), 2 * Math.PI * i / n) * radius;
        return p;
    }

    public static P2 Turn(P2 d, double angle)
    {
        double s = Math.Sin(angle), c = Math.Cos(angle);
        return new P2(d.X * c - d.Z * s, d.X * s + d.Z * c);
    }

    /// <summary>The angle between curve points that keeps within <see cref="CurveTolerance"/>.</summary>
    public static double Step(double radius) => radius <= CurveTolerance * 2 ? Math.PI / 4 : Math.Min(Math.PI / 4, 2 * Math.Acos(1 - CurveTolerance / radius));

    // ---- sums (our own with reused memory first; where that gives up, NetTopologySuite's, which nothing else in Roadworks knows)

    public static Region Union(IEnumerable<P2[]> pieces)
    {
        var all = pieces as IReadOnlyList<P2[]> ?? pieces.ToList();
        if (all.Count < 300) return UnionOf(all);
        // a whole town: neighbourhoods first, several at a time, then those together
        var tiles = new SortedDictionary<(int, int), List<P2[]>>();
        foreach (var p in all)
        {
            var key = ((int)Math.Floor(p[0].X / 150), (int)Math.Floor(p[0].Z / 150));
            if (tiles.TryGetValue(key, out var l)) l.Add(p); else tiles[key] = [p];
        }
        return Union(Each(tiles.Values.ToList(), UnionOf));
    }

    private static Region UnionOf(IReadOnlyList<P2[]> pieces) => Workshop.Union(pieces) ?? UnionByLibrary(pieces);
    internal static Region UnionByLibrary(IReadOnlyList<P2[]> pieces) => Union(pieces.Select(p => (NetTopologySuite.Geometries.Geometry)ToPolygon(p)).ToArray());

    public static Region Union(params Region[] regions) => Workshop.Union(regions) ?? Union(regions.Where(r => !r.IsEmpty).Select(To).ToArray());

    private static Region Union(NetTopologySuite.Geometries.Geometry[] shapes)
    {
        if (shapes.Length == 0) return new Region();
        return From(Patiently(round => round == null
            ? OverlayNGRobust.Union((IEnumerable<NetTopologySuite.Geometries.Geometry>)shapes)
            : UnaryUnionNG.Union((IEnumerable<NetTopologySuite.Geometries.Geometry>)shapes, round)));
    }

    public static Region Without(Region a, Region b)
    {
        if (a.IsEmpty || b.IsEmpty) return a;
        return Workshop.Combine(a, b, Sum.FirstOnly) ?? WithoutByLibrary(a, b);
    }

    internal static Region WithoutByLibrary(Region a, Region b)
    {
        var (p, q) = (To(a), To(b));
        try
        {
            return From(Patiently(round => round == null
                ? OverlayNGRobust.Overlay(p, q, SpatialFunction.Difference)
                : OverlayNG.Overlay(p, q, SpatialFunction.Difference, round)));
        }
        catch (TopologyException)
        {
            // one of the two is untidy itself, with a hole that touches its own edge: made anew, it is not
            return From(Patiently(round => OverlayNG.Overlay(p.Buffer(0), q.Buffer(0), SpatialFunction.Difference, round ?? new PrecisionModel(1e6))));
        }
    }

    /// <summary>
    /// The library works with exact numbers first, and once in many thousands of networks that leads it into a corner.
    /// On rounded ones (0.01 mm, then 0.1 mm) it uses another method that does not have that corner, or the corner is gone.
    /// </summary>
    private static NetTopologySuite.Geometries.Geometry Patiently(Func<PrecisionModel?, NetTopologySuite.Geometries.Geometry> work)
    {
        foreach (var round in new[] { null, new PrecisionModel(1e5) })
            try { return work(round); } catch (TopologyException) { }
        return work(new PrecisionModel(1e4));
    }

    /// <summary>The shape grown (or, below zero, shrunk) by a distance, outward corners round.</summary>
    public static Region Grow(Region a, double by)
    {
        if (a.IsEmpty) return a;
        int quarter = Math.Max(2, (int)Math.Ceiling(Math.PI / 2 / Step(Math.Abs(by))));
        // by default the library first simplifies the shape by a hundredth of the distance, which is far too much for a corner
        double simplify = Math.Min(0.01, 0.002 / Math.Abs(by));
        return Workshop.Grow(a, by, quarter, simplify) ?? GrowByLibrary(a, by, quarter, simplify);
    }

    internal static Region GrowByLibrary(Region a, double by, int quarter, double simplify)
    {
        var shape = To(a);
        return From(Patiently(round => BufferOp.Buffer(round == null ? shape : NetTopologySuite.Precision.GeometryPrecisionReducer.Reduce(shape, round), by,
            new BufferParameters(quarter) { SimplifyFactor = simplify })));
    }

    /// <summary>
    /// What has to be added to the shape so that a disc of this radius can roll along its edge and touch everything:
    /// rounds every inward corner and fills every slit narrower than the disc. Pieces overlap the shape by a few
    /// millimetres, so that adding them leaves no hair-thin cut.
    /// </summary>
    public static Region Pockets(Region a, double radius)
    {
        var filled = Grow(Grow(a, radius), -radius);
        var extra = Grow(Without(filled, a), -0.004); // drops the rounding dust along every edge
        return Grow(extra, 0.008);
    }

    /// <summary>
    /// <see cref="Pockets(Region, double)"/> for a whole network given in pieces: tile by tile, several at a time. A tile
    /// sees every piece that reaches into it, so nothing is missed at the seams; what two tiles both find is simply
    /// found twice. Holes smaller than <paramref name="hole"/> square metres are filled too.
    /// </summary>
    public static List<P2[]> Pockets(IReadOnlyList<P2[]> pieces, double radius, double hole)
    {
        const double tile = 120;
        double margin = radius * 4 + 1;
        var tiles = new SortedDictionary<(int, int), List<int>>();
        static int Of(double v) => (int)Math.Floor(v / tile);
        for (int i = 0; i < pieces.Count; i++)
        {
            double x0 = double.MaxValue, z0 = x0, x1 = -x0, z1 = -x0;
            foreach (var p in pieces[i]) { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z); }
            for (int x = Of(x0 - margin); x <= Of(x1 + margin); x++)
                for (int z = Of(z0 - margin); z <= Of(z1 + margin); z++)
                    if (tiles.TryGetValue((x, z), out var l)) l.Add(i); else tiles[(x, z)] = [i];
        }
        var work = tiles.ToList();
        return Each(work, t =>
        {
            if (t.Value.Count < 2) return [];
            var (tx, tz) = t.Key;
            var here = Union(t.Value.Select(i => pieces[i]));
            var found = Pockets(here, radius).Rings.Where(r => P2.Area(r) > 0).Select(r => r.ToArray()).ToList();
            foreach (var r in here.Rings) if (P2.Area(r) < 0 && P2.Area(r) > -hole) { var f = r.ToArray(); Array.Reverse(f); found.Add(f); }
            return found.Where(r => r.Any(p => p.X >= (tx - 0.01) * tile && p.X <= (tx + 1.01) * tile && p.Z >= (tz - 0.01) * tile && p.Z <= (tz + 1.01) * tile)).ToList();
        }).SelectMany(l => l).ToList();
    }

    /// <summary>What two shapes share.</summary>
    public static Region Common(Region a, Region b)
    {
        if (a.IsEmpty || b.IsEmpty) return new Region();
        return Workshop.Combine(a, b, Sum.Both) ?? CommonByLibrary(a, b);
    }

    internal static Region CommonByLibrary(Region a, Region b)
    {
        var (p, q) = (To(a), To(b));
        return From(Patiently(round => round == null
            ? OverlayNGRobust.Overlay(p, q, SpatialFunction.Intersection)
            : OverlayNG.Overlay(p, q, SpatialFunction.Intersection, round)));
    }

    /// <summary>A drawn outline as a shape: either direction, and if it crosses itself the parts that make sense.</summary>
    public static Region Outline(IReadOnlyList<P2> ring)
    {
        var p = ring.ToList();
        if (P2.Distance(p[0], p[^1]) < 1e-6) p.RemoveAt(p.Count - 1);
        return From(To(new Region { Rings = { P2.Area(p) < 0 ? Enumerable.Reverse(p).ToList() : p } }).Buffer(0));
    }

    public static bool Holds(Region r, P2 p)
    {
        bool inside = false;
        foreach (var ring in r.Rings)
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].Z > p.Z != ring[j].Z > p.Z && p.X < (ring[j].X - ring[i].X) * (p.Z - ring[i].Z) / (ring[j].Z - ring[i].Z) + ring[i].X) inside = !inside;
        return inside;
    }

    // ---- the library's own form

    private static readonly GeometryFactory F = new();
    private static LinearRing ToRing(IReadOnlyList<P2> r)
    {
        var c = new Coordinate[r.Count + 1];
        for (int i = 0; i < r.Count; i++) c[i] = new Coordinate(r[i].X, r[i].Z);
        c[^1] = c[0].Copy();
        return F.CreateLinearRing(c);
    }
    private static Polygon ToPolygon(IReadOnlyList<P2> r) => F.CreatePolygon(ToRing(r));
    private static NetTopologySuite.Geometries.Geometry To(Region r)
    {
        var outers = r.Rings.Where(q => P2.Area(q) > 0).Select(q => (Ring: ToRing(q), Poly: ToPolygon(q), Holes: new List<LinearRing>(), Area: P2.Area(q))).OrderBy(o => o.Area).ToList();
        foreach (var h in r.Rings.Where(q => P2.Area(q) < 0))
        {
            var p = F.CreatePoint(new Coordinate((h[0].X + h[1].X) / 2, (h[0].Z + h[1].Z) / 2));
            var at = outers.Where(o => o.Poly.EnvelopeInternal.Contains(p.Coordinate) && o.Poly.Covers(p)).Select(o => o.Holes).FirstOrDefault();
            at?.Add(ToRing(h));
        }
        return F.CreateMultiPolygon(outers.Select(o => F.CreatePolygon(o.Ring, o.Holes.ToArray())).ToArray());
    }
    private static Region From(NetTopologySuite.Geometries.Geometry? g)
    {
        var r = new Region();
        void Ring(LineString l, bool outer)
        {
            var c = l.Coordinates;
            var p = new List<P2>(c.Length);
            for (int i = 0; i + 1 < c.Length; i++) p.Add(new P2(c[i].X, c[i].Y));
            if (p.Count < 3) return;
            if (P2.Area(p) > 0 != outer) p.Reverse();
            r.Rings.Add(p);
        }
        for (int i = 0; i < (g?.NumGeometries ?? 0); i++)
            if (g!.GetGeometryN(i) is Polygon q && !q.IsEmpty)
            {
                Ring(q.ExteriorRing, true);
                foreach (var h in q.InteriorRings) Ring(h, false);
            }
        return r;
    }
}
