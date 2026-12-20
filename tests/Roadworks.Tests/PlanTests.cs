using System.Numerics;
using Roadworks.Cli;
using Roadworks.Export;
using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class PlanTests
{
    private static P2 Way(double degrees, double distance) => new(Math.Cos(degrees * Math.PI / 180) * distance, Math.Sin(degrees * Math.PI / 180) * distance);
    private static int Surface(RoadworksResult r) => r.Meshes.Where(m => !m.Material.StartsWith("marking")).Sum(m => m.Triangles);

    public static TheoryData<string> Names() => new(Samples.All().Select(s => s.Name));

    [Theory, MemberData(nameof(Names))]
    public void Samples_are_clean_and_nothing_is_covered_twice(string name)
    {
        var s = Samples.All().First(s => s.Name == name);
        foreach (var o in new[] { new BuildOptions(), BuildOptions.Distant })
        {
            var r = Roadbuilder.Build(s.Recipe, o);
            Assert.Empty(ResultCheck.Check(r));
            var f = s.View ?? TopView.Frame(r);
            Assert.Equal(0, TopView.Draw(r, f.Item1, f.Item2, f.Item3, f.Item4, 0.1, smooth: 1).CoveredTwice);
        }
    }

    [Theory]
    [InlineData("residential_street", 50), InlineData("urban_street", 60), InlineData("boulevard", 99), InlineData("rural_road", 30)]
    public void A_straight_street_takes_tens_of_triangles(string type, int most)
    {
        Assert.InRange(Surface(Roadbuilder.Build(Samples.Straight(type))), 10, most);
        // and no more when it is longer
        Assert.Equal(Surface(Roadbuilder.Build(Samples.Straight(type))), Surface(Roadbuilder.Build(Samples.Straight(type, 1000))));
    }

    [Fact]
    public void Coarser_means_fewer_triangles()
    {
        var recipe = Samples.All().First(s => s.Name == "small_town").Recipe;
        int near = Surface(Roadbuilder.Build(recipe)), middle = Surface(Roadbuilder.Build(recipe, new BuildOptions { Deviation = 0.08 })), far = Surface(Roadbuilder.Build(recipe, BuildOptions.Distant));
        Assert.True(near > middle && middle > far * 1.3, $"{near}, {middle}, {far}");
    }

    [Fact]
    public void Kerbs_are_never_simplified_beyond_their_own_width()
    {
        var recipe = Samples.All().First(s => s.Name == "small_town").Recipe;
        var r = Roadbuilder.Build(recipe, new BuildOptions { Deviation = 0.5 });
        Assert.Empty(ResultCheck.Check(r));
        Assert.Equal(Surface(Roadbuilder.Build(recipe, new BuildOptions { Deviation = 0.1 })), Surface(r));
    }

    [Fact]
    public void Every_corner_of_five_roads_is_rounded()
    {
        // a polygon library once lost one of these five corners without a word (docs/DECISIONS.md D4)
        var types = new[] { "urban_street", "urban_street", "boulevard", "urban_street", "urban_street" };
        var r = Roadbuilder.Build(Samples.Star("five", 60, types.Select((t, i) => (i * 72.0, t)).ToArray()));
        for (int i = 0; i < 5; i++)
        {
            // where the two kerbs would meet if nothing were rounded, and a metre further into the corner
            double a = RoadTypes.All.First(t => t.Id == types[i]).Half, b = RoadTypes.All.First(t => t.Id == types[(i + 1) % 5]).Half, angle = 72 * Math.PI / 180;
            double along = (b + a * Math.Cos(angle)) / Math.Sin(angle);
            P2 d = Way(i * 72, 1), corner = d * along + d.Right * a;
            Assert.Equal(Kind.Carriageway, r.Plan.At(corner + Way(i * 72 + 36, 0.9)).Kind);
        }
    }

    [Fact]
    public void Left_and_right_can_differ_and_follow_the_direction_of_drawing()
    {
        var recipe = Samples.Straight("one_sided_street");
        double beside = RoadTypes.All.First(t => t.Id == "one_sided_street").Half + 1;
        // drawn eastwards: the right-hand side is south, +Z
        var r = Roadbuilder.Build(recipe);
        Assert.Equal(Kind.Pavement, r.Plan.At(new P2(50, beside)).Kind);
        Assert.Equal(Kind.Outside, r.Plan.At(new P2(50, -beside)).Kind);
        (recipe.Roads[0].From, recipe.Roads[0].To) = (recipe.Roads[0].To, recipe.Roads[0].From);
        r = Roadbuilder.Build(recipe);
        Assert.Equal(Kind.Pavement, r.Plan.At(new P2(50, -beside)).Kind);
    }

    [Fact]
    public void The_pavement_and_the_bike_lane_run_on_opposite_a_side_street_and_the_median_stops()
    {
        var r = Roadbuilder.Build(Samples.Star("t", 60, (0, "boulevard"), (180, "boulevard"), (90, "urban_street")));
        double half = RoadTypes.All.First(t => t.Id == "boulevard").Half;
        for (double x = -50; x <= 50; x += 2.5)
        {
            Assert.Equal(Kind.Pavement, r.Plan.At(new P2(x, -half - 1.5)).Kind);
            Assert.Equal(Kind.BikeLane, r.Plan.At(new P2(x, -half + 0.5)).Kind);
        }
        Assert.Equal(Kind.Carriageway, r.Plan.At(new P2(0, 0)).Kind);
        Assert.Equal(Kind.Median, r.Plan.At(new P2(30, 0)).Kind);
        Assert.Equal(Kind.Carriageway, r.Plan.At(new P2(0, half + 1)).Kind);
    }

    [Fact]
    public void The_pavement_goes_all_round_a_roundabout()
    {
        var recipe = Samples.Star("ring", 70, (0, "urban_street"), (120, "urban_street"), (240, "urban_street"));
        recipe.Nodes[0].Kind = NodeKind.Roundabout;
        recipe.Nodes[0].Roundabout = new() { IslandRadius = 10, RingWidth = 7 };
        var r = Roadbuilder.Build(recipe);
        Assert.Equal(Kind.Island, r.Plan.At(new P2(0, 0)).Kind);
        Assert.Equal(Kind.Carriageway, r.Plan.At(Way(17, 13.5)).Kind);
        foreach (int a in new[] { 60, 180, 300 }) Assert.Equal(Kind.Pavement, r.Plan.At(Way(a, 18.5)).Kind);
        // walking round outside, from one road to the next, there is pavement somewhere at every step
        for (int a = 40; a <= 80; a++)
            Assert.Contains(Enumerable.Range(0, 60).Select(i => r.Plan.At(Way(a, 17 + i * 0.25)).Kind), k => k == Kind.Pavement);
    }

    [Fact]
    public void The_surface_follows_the_ground()
    {
        var recipe = Samples.All().First(s => s.Name == "small_town").Recipe;
        double Ground(double x, double z) => 4 * Math.Sin(x / 23) + 3 * Math.Cos(z / 31) + x * 0.03;
        var r = Roadbuilder.Build(recipe, null, Ground);
        Assert.Empty(ResultCheck.Check(r));
        double worst = 0;
        for (int t = 0; t < r.Plan.Triangles.Count; t++)
        {
            var (a, b, c) = r.Plan.Triangles[t];
            P2 m = (r.Plan.Vertices[a].ToP2() + r.Plan.Vertices[b].ToP2() + r.Plan.Vertices[c].ToP2()) * (1 / 3.0);
            worst = Math.Max(worst, Math.Abs((r.Plan.Height[a] + r.Plan.Height[b] + r.Plan.Height[c]) / 3 - Ground(m.X, m.Z)));
        }
        Assert.True(worst < 0.1, $"{worst:0.000} m");
        // kerbs stay real steps on a slope
        Assert.Contains(r.Plan.Lift, l => l > 0.1);
    }

    [Fact]
    public void Painted_lines_lie_on_the_carriageway_just_above_it()
    {
        var recipe = Samples.All().First(s => s.Name == "small_town").Recipe;
        recipe.Ground = new() { WaveHeight = 3, WaveLength = 90 };
        var r = Roadbuilder.Build(recipe);
        var paint = r.Meshes.Single(m => m.Material.StartsWith("marking"));
        foreach (var p in paint.Positions.Where((_, i) => i % 29 == 0))
        {
            var at = new P2(p.X, p.Z);
            Assert.True(r.Plan.At(at).Driven || Near(at), $"paint at {p} is on {r.Plan.At(at).Name}");
            Assert.InRange(p.Y - recipe.Ground.At(p.X, p.Z), -0.08, 0.1);
        }
        bool Near(P2 p) => new[] { new P2(.01, 0), new P2(-.01, 0), new P2(0, .01), new P2(0, -.01) }.Any(d => r.Plan.At(p + d).Driven);
    }

    [Fact]
    public void A_big_triangulation_covers_every_spot_once()
    {
        var dice = new Random(5);
        var t = new Triangulation(new Mm(0, 0), new Mm(50_000, 50_000));
        for (int i = 0; i < 4000; i++) t.Add(new Mm(dice.Next(0, 300) * 100, dice.Next(0, 300) * 100)); // a grid: many on one line and on one circle
        double sum = 0;
        for (int i = 0; i < t.TriangleCount; i++)
        {
            Mm a = t.Points[t.Corner(i, 0)], b = t.Points[t.Corner(i, 1)], c = t.Points[t.Corner(i, 2)];
            Assert.True(Exact.Orient(a, b, c) > 0);
            sum += P2.Area([a.ToP2(), b.ToP2(), c.ToP2()]);
        }
        Assert.Equal(P2.Area([t.Points[0].ToP2(), t.Points[1].ToP2(), t.Points[2].ToP2()]), sum, 3);
    }
}
