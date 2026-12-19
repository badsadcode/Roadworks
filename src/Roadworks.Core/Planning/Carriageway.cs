using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>
/// The shape of everything vehicles drive on: all roads together, with the corners of junctions rounded and the
/// mouths of roundabouts opened (D6). One shape for the whole network, so a junction is not a thing of its own that has to fit.
/// </summary>
internal static class Carriageway
{
    /// <summary>Slits between carriageways narrower than twice this are closed: no kerb and pavement fit in them.</summary>
    private const double SmallestPocket = 0.75;
    private const double SmallestHole = 6;

    private sealed record Arm(Chain Chain, bool AtStart, double Angle)
    {
        /// <summary>The arm seen from the node: distance from the node, metres to the right going away from it.</summary>
        public P2 Spot(double s, double right) => AtStart ? Chain.Beside(s, right) : Chain.Beside(Chain.Length - s, -right);
        public double Half(double s) => Chain.Half(AtStart ? s : Chain.Length - s);
        public double Length => Chain.Length;
        public Region Shape(double length)
        {
            length = Math.Min(length, Length);
            var pieces = new List<P2[]>();
            if (AtStart) Chain.Strip(pieces, 0, length, s => -Chain.Half(s), Chain.Half);
            else Chain.Strip(pieces, Length - length, Length, s => -Chain.Half(s), Chain.Half);
            return Shapes.Union(pieces);
        }
    }

    /// <summary>The shape, and the overlapping pieces it was made of.</summary>
    public static (Region Shape, List<P2[]> Pieces) Build(IReadOnlyList<Node> nodes, List<Chain> chains)
    {
        var pieces = new List<P2[]>();
        foreach (var c in chains) c.Strip(pieces, 0, c.Length, s => -c.Half(s), c.Half);
        // junctions do not know of each other: each makes its corners, then everything becomes one shape
        var corners = Shapes.Each(nodes, node => Corners(node, chains));
        foreach (var c in corners) pieces.AddRange(c.Pieces);
        foreach (var ring in corners.SelectMany(c => c.Parts).SelectMany(r => r.Rings)) if (P2.Area(ring) > 0) pieces.Add(ring.ToArray());
        pieces.AddRange(Shapes.Pockets(pieces, SmallestPocket, SmallestHole));
        var road = Shapes.Union(pieces);
        road.Rings.RemoveAll(r => Math.Abs(P2.Area(r)) < SmallestHole);
        return (road, pieces);
    }

    private static (List<P2[]> Pieces, List<Region> Parts) Corners(Node node, List<Chain> chains)
    {
        var pieces = new List<P2[]>();
        var parts = new List<Region>();
        var arms = new List<Arm>();
        foreach (var c in chains)
            foreach (bool start in new[] { true, false })
            {
                if ((start ? c.From : c.To) != node) continue;
                // the direction a little way out: what counts is where the road goes, not its first half metre
                double look = Math.Min(8, c.Length / 2);
                P2 d = c.PointAt(start ? look : c.Length - look) - c.PointAt(start ? 0 : c.Length);
                arms.Add(new Arm(c, start, Math.Atan2(d.Z, d.X)));
            }
        arms = arms.OrderBy(a => a.Angle).ThenBy(a => a.Chain.Index).ThenBy(a => a.AtStart).ToList();
        if (node.Kind == NodeKind.Roundabout && arms.Count > 0)
        {
            var q = node.Roundabout ?? new Roundabout();
            var ring = Shapes.Disc(node.At, q.OuterRadius);
            pieces.Add(ring);
            foreach (var a in arms)
                parts.Add(Shapes.Pockets(Shapes.Union(a.Shape(q.OuterRadius + q.FlareRadius + 10), new Region { Rings = { ring.ToList() } }), q.FlareRadius));
        }
        if (arms.Count >= 2)
            for (int i = 0; i < arms.Count; i++) Corner(node, arms[i], arms[(i + 1) % arms.Count], pieces, parts);
        return (pieces, parts);
    }

    /// <summary>The ground between an arm's right side and the left side of the next arm to the right.</summary>
    private static void Corner(Node node, Arm a, Arm b, List<P2[]> pieces, List<Region> parts)
    {
        double angle = b.Angle - a.Angle;
        while (angle <= 1e-9) angle += 2 * Math.PI;
        if (a == b) return;
        double ha = a.Half(0), hb = b.Half(0);
        if (angle < Math.PI * 0.97)
        {
            if (angle < 0.03) return; // on top of each other
            // a right angle gets the node's radius; a sharp one less, or the junction would swallow the wedge between
            // the roads; a flat one more, or the corner would be a kink
            double r0 = node.CornerRadius, half = Math.Tan(angle / 2);
            double r = Math.Min(Math.Clamp(r0, 0.5 * r0 * half, 1.6 * r0 * half), 80);
            r = Math.Max(r, 0.8);
            double reach = (Math.Max(ha, hb) + Math.Min(ha, hb) * Math.Abs(Math.Cos(angle))) / Math.Sin(angle) + r / half;
            double length = Math.Min(reach + 6, 300);
            var arms = Shapes.Union(a.Shape(length), b.Shape(length));
            var fill = Shapes.Pockets(arms, r);
            // only the pocket in this corner: inside a bend further along there may be others
            double From(P2 p)
            {
                double q = Math.Atan2(p.Z - node.At.Z, p.X - node.At.X) - a.Angle;
                return q - 2 * Math.PI * Math.Round((q - angle / 2) / (2 * Math.PI));
            }
            var best = fill.Rings.Where(q => P2.Area(q) > 0)
                .Select(q => (Ring: q, Near: q.Min(p => P2.Distance(p, node.At)), Way: From(q.Aggregate((x, y) => x + y) * (1.0 / q.Count))))
                .Where(q => q.Way > -0.1 && q.Way < angle + 0.1 && q.Near < reach)
                .OrderBy(q => q.Near).FirstOrDefault();
            if (best.Ring != null) parts.Add(new Region { Rings = { best.Ring } });
            if (angle < Math.PI * 0.83 || Math.Abs(ha - hb) < 0.05) return;
        }
        // nearly straight on, or the outside of a turn: bridge the gap between the two edges, with a ramp if one road is wider
        double ramp = Math.Abs(ha - hb) * 4;
        P2 p = a.Spot(ha < hb ? Math.Min(ramp, a.Length * 0.4) : 0, ha), q2 = b.Spot(hb < ha ? Math.Min(ramp, b.Length * 0.4) : 0, -hb);
        if (angle < Math.PI * 1.2)
        {
            Shapes.Add(pieces, Shapes.Piece(node.At, p, q2));
            return;
        }
        P2 p0 = a.Spot(0, ha), q0 = b.Spot(0, -hb);
        Shapes.Add(pieces, Shapes.Piece(node.At, p0, q0));
        double round = Math.Min(ha, hb);
        if (angle < Math.PI * 1.9) pieces.Add(Shapes.Disc(node.At, round));
    }
}
