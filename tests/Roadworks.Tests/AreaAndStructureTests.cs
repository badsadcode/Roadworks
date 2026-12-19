using Roadworks.Cli;
using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class AreaAndStructureTests
{
    private static Recipe Street(string type = "urban_street") => Samples.Straight(type);
    private static double Half(string type) => RoadTypes.All.First(t => t.Id == type).Half;
    private static Recipe Sample(string name) => Samples.All().First(s => s.Name == name).Recipe;

    /// <summary>Height of the surface at a spot, from the plan.</summary>
    private static double HeightAt(Plan plan, P2 p)
    {
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            P2 q = plan.Vertices[a].ToP2(), u = plan.Vertices[b].ToP2() - q, v = plan.Vertices[c].ToP2() - q, w = p - q;
            double d = P2.Cross(u, v), s = P2.Cross(w, v) / d, r = P2.Cross(u, w) / d;
            if (s < -1e-9 || r < -1e-9 || s + r > 1 + 1e-9) continue;
            double At(int i) => plan.Height[i] + (plan.Owner[t].Raised ? plan.Lift[i] : 0);
            return At(a) + s * (At(b) - At(a)) + r * (At(c) - At(a));
        }
        return double.NaN;
    }

    [Fact]
    public void A_square_drawn_a_metre_off_still_joins_the_pavement()
    {
        var recipe = Street();
        double edge = Half("urban_street") + 0.18 + 2.4;
        recipe.Areas.Add(new() { Id = "q", Outline = { new(20, edge + 1), new(80, edge + 1), new(80, 60), new(20, 60) } });
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(ResultCheck.Check(r));
        for (double z = edge - 0.5; z < 59; z += 0.23) Assert.Contains(r.Plan.At(new P2(50, z)).Kind, new[] { Kind.Pavement, Kind.Square });
        // and stays apart when it is told to
        recipe.Areas[0].Join = 0;
        Assert.Equal(Kind.Outside, Roadbuilder.Build(recipe).Plan.At(new P2(50, edge + 0.7)).Kind);
    }

    [Fact]
    public void A_road_runs_through_a_square_unless_the_square_covers_it()
    {
        var recipe = Street("residential_street");
        recipe.Areas.Add(new() { Id = "q", Outline = { new(20, -30), new(80, -30), new(80, 30), new(20, 30) } });
        Assert.Equal(Kind.Carriageway, Roadbuilder.Build(recipe).Plan.At(new P2(50, 0.5)).Kind);
        recipe.Areas[0].OverRoads = true;
        var r = Roadbuilder.Build(recipe);
        Assert.Equal(Kind.Square, r.Plan.At(new P2(50, 0.5)).Kind);
        Assert.Empty(ResultCheck.Check(r));
    }

    [Fact]
    public void A_road_opens_into_a_car_park_without_a_step()
    {
        var r = Roadbuilder.Build(Sample("car_park"));
        // along the road in, and out to both sides of its end, nothing is raised
        foreach (var p in new[] { new P2(1.2, 12), new P2(1.5, 16), new P2(2, 22), new P2(2.2, 27), new P2(-3, 23), new P2(7, 23) }) Assert.True(r.Plan.At(p).Driven, $"{p}: {r.Plan.At(p).Name}");
        // the street's own pavement is still there
        Assert.Equal(Kind.Pavement, r.Plan.At(new P2(-30, Half("urban_street") + 1.5)).Kind);
        Assert.Contains(r.Markings, m => m.Kind == MarkingKind.Bay);
    }

    [Fact]
    public void A_crossing_lowers_both_kerbs_opens_the_median_and_is_not_painted_twice()
    {
        var recipe = Street("boulevard");
        recipe.Crossings.Add(new() { At = new(50, 1) });
        recipe.Crossings.Add(new() { At = new(51.5, -2) }); // the same one, mapped again
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(ResultCheck.Check(r));
        double kerb = Half("boulevard") + 0.1;
        foreach (int side in new[] { -1, 1 })
        {
            Assert.InRange(HeightAt(r.Plan, new P2(50, side * kerb)), 0.015, 0.03);
            Assert.InRange(HeightAt(r.Plan, new P2(30, side * kerb)), 0.15, 0.17);
        }
        Assert.Equal(Kind.Carriageway, r.Plan.At(new P2(50, 0)).Kind);
        Assert.Equal(Kind.Median, r.Plan.At(new P2(30, 0)).Kind);
        var bars = r.Markings.Where(m => m.Kind == MarkingKind.Crossing).ToList();
        Assert.InRange(bars.Count, 15, 22);
        Assert.Equal(bars.Count, bars.Select(b => Math.Round(b.Path[0].Z, 2)).Distinct().Count());
    }

    [Fact]
    public void A_kerb_drop_lowers_one_side_only()
    {
        var recipe = Street("residential_street");
        double kerb = Half("residential_street") + 0.07;
        recipe.KerbDrops.Add(new() { At = new(50, 5), Height = 0.03 });
        var r = Roadbuilder.Build(recipe);
        Assert.InRange(HeightAt(r.Plan, new P2(50, kerb)), 0.025, 0.035);
        Assert.InRange(HeightAt(r.Plan, new P2(50, -kerb)), 0.135, 0.145);
    }

    [Fact]
    public void A_bridge_clears_the_road_below_and_meets_the_ground_at_both_ends()
    {
        var recipe = Sample("bridge");
        var r = Roadbuilder.Build(recipe, null, (x, z) => x * 0.03);
        Assert.Empty(ResultCheck.Check(r));
        var bridge = r.Layers.Single(l => l.Name == "bridge_1");
        double deck = HeightAt(bridge.Plan, new P2(0, 3)), road = HeightAt(r.Plan, new P2(0, 3));
        Assert.InRange(deck - road, 5.5, 7);
        // the road below runs on under it
        Assert.Equal(Kind.Median, r.Plan.At(new P2(0.1, 8)).Kind);
        // at the ends: the same height on both sides of the seam
        foreach (var (x, z) in new[] { (-60.0, 0.0), (60.0, 6.0) })
            Assert.InRange(Math.Abs(HeightAt(bridge.Plan, new P2(x + (x < 0 ? 0.15 : -0.15), z)) - HeightAt(r.Plan, new P2(x - (x < 0 ? 0.15 : -0.15), z))), 0, 0.03);
        // no pier stands on the boulevard
        var concrete = bridge.Meshes.Where(m => m.Material == "bridge_concrete").SelectMany(m => m.Positions).Where(p => Math.Abs(p.X) < 45 && p.Y < deck - 3).ToList();
        Assert.NotEmpty(concrete);
        Assert.DoesNotContain(concrete, p => r.Plan.At(new P2(p.X, p.Z)).Driven);
    }

    [Fact]
    public void A_tunnel_is_open_at_the_ends_and_covered_where_it_is_deep()
    {
        var r = Roadbuilder.Build(Sample("underpass"));
        Assert.Empty(ResultCheck.Check(r));
        Assert.Equal(2, r.Layers.Count(l => l.Name.StartsWith("cutting")));
        var tunnel = r.Layers.Single(l => l.Name.StartsWith("tunnel"));
        double road = HeightAt(tunnel.Plan, new P2(0, 3));
        Assert.InRange(road, -8.1, -7.5);
        // a ceiling five metres up, still below the street
        var up = tunnel.Meshes.Where(m => m.Material == "tunnel_concrete").SelectMany(m => m.Positions).Where(p => Math.Abs(p.X) < 12).Max(p => p.Y);
        Assert.InRange(up, -3.2, -2.5);
        Assert.Equal(2, r.Openings.Count);
    }

    [Fact]
    public void A_bridge_too_short_to_be_one_stays_on_the_ground_and_says_so()
    {
        var recipe = Samples.Star("t", 25, (0, "urban_street"), (120, "urban_street"), (240, "urban_street"));
        recipe.Roads[0].Structure = Structure.Bridge;
        var r = Roadbuilder.Build(recipe);
        Assert.Single(r.Layers);
        Assert.Contains(r.Remarks, m => m.Contains("too short"));
    }

    [Fact]
    public void A_point_can_be_printed() => Assert.Equal("(1.5, -2)", new P2(1.5, -2).ToString()); // it once printed itself for ever
}
