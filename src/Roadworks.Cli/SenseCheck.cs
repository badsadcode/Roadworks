using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>A clean plan can still be the wrong plan. This asks whether the ground is what the recipe says, at spots where that is beyond doubt.</summary>
public static class SenseCheck
{
    public static List<string> Check(Recipe recipe, RoadworksResult result)
    {
        var bad = new List<string>();
        // one road alone between two nodes, long enough: what lies across its middle must be its own cross-section
        foreach (var road in recipe.Roads)
        {
            if (road.Via.Count > 0 || road.Structure != Structure.Ground || road.Driveway) continue;
            P2 a = recipe.Nodes.First(n => n.Id == road.From).At, b = recipe.Nodes.First(n => n.Id == road.To).At, mid = (a + b) * 0.5;
            var type = recipe.Types.Concat(RoadTypes.All).First(t => t.Id == road.Type);
            double reach = 14 + type.Half;
            // nothing else near the middle
            if (P2.Distance(a, b) < 2 * reach + 2 * Widest(recipe) + 40) continue;
            if (recipe.Nodes.Any(n => P2.Distance(n.At, mid) < reach + 60)) continue;
            if (recipe.Roads.Any(o => o != road && Near(recipe, o, mid, reach + 40))) continue;
            if (recipe.Areas.Any(q => q.Outline.Any(p => P2.Distance(p, mid) < reach + 100) || Math.Abs(P2.Area(q.Outline)) > 1e4)) continue;
            if (recipe.Crossings.Any(q => P2.Distance(q.At, mid) < reach + 60)) continue;
            if (recipe.Tracks.Any(t => t.Points.Zip(t.Points.Skip(1)).Any(q => mid.ToSegment(q.First, q.Second, out _) < reach + 40))) continue;
            P2 right = (b - a).Unit().Right;
            foreach (bool r in new[] { true, false })
            {
                var side = type.Side(r);
                double at = type.Half;
                void Expect(double width, Kind kind, Surface? surface = null)
                {
                    if (width <= 0) return;
                    var g = result.Plan.At(mid + right * ((r ? 1 : -1) * (at + width / 2)));
                    if (g.Kind != kind || (surface != null && g.Surface != surface)) bad.Add($"Road {road.Id}, {(r ? "right" : "left")}: {g.Name} where {kind} should be.");
                    at += width;
                }
                at -= side.BikeLane; Expect(side.BikeLane, Kind.BikeLane);
                at -= side.BikeLane + type.LaneWidth * 0.5; Expect(side.Lanes > 0 ? type.LaneWidth * 0.5 : 0, Kind.Carriageway, type.Surface);
                at = type.Half;
                Expect(side.Shoulder, Kind.Shoulder, side.ShoulderSurface); Expect(side.Kerb, Kind.Kerb); Expect(side.Verge, Kind.Verge); Expect(side.Pavement, Kind.Pavement, side.PavementSurface);
                Expect(1, Kind.Outside);
            }
            if (type.Median > 0.5 && result.Plan.At(mid + right * type.Divide).Kind is not (Kind.Median or Kind.Kerb)) bad.Add($"Road {road.Id}: no median.");
        }
        // under the middle of a straight track there is a bed or something to drive on, on whatever sheet it is
        foreach (var t in recipe.Tracks)
            for (int i = 0; i + 1 < t.Points.Count; i++)
            {
                if (P2.Distance(t.Points[i], t.Points[i + 1]) < 4) continue;
                var mid = (t.Points[i] + t.Points[i + 1]) * 0.5;
                if (!result.Layers.Any(l => l.Plan.At(mid) is { Kind: Kind.Track } or { Driven: true })) bad.Add($"Track {t.Id}: no bed at {mid}.");
            }
        if (recipe.Tracks.Count > 0 && result.Meshes.All(m => m.Material != "rail")) bad.Add("Tracks without rails.");
        return bad;
    }

    private static double Widest(Recipe r) => r.Roads.Max(q => r.Types.Concat(RoadTypes.All).First(t => t.Id == q.Type).Half);

    private static bool Near(Recipe r, Road o, P2 p, double reach)
    {
        var pts = o.Via.Prepend(r.Nodes.First(n => n.Id == o.From).At).Append(r.Nodes.First(n => n.Id == o.To).At).ToList();
        for (int i = 0; i + 1 < pts.Count; i++) if (p.ToSegment(pts[i], pts[i + 1], out _) < reach) return true;
        return false;
    }
}
