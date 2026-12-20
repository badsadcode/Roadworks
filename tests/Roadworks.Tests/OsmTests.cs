using Roadworks.Geometry;
using Roadworks.Osm;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class OsmTests
{
    [Fact]
    public void The_projection_agrees_with_PROJ()
    {
        // numbers from pyproj, for Baltic Drive's projection
        foreach (var (lat, lon, east, north) in new[] { (52.22215, 21.0163, 69562.936, -640568.138), (53.1324, 23.159, 211300.531, -534684.472) })
        {
            var p = Projection.Baltic.ToMetres(lat, lon);
            Assert.Equal(east, p.X, 0.01);
            Assert.Equal(-north, p.Z, 0.01);
        }
        // and the one around a place is true to scale there: a thousandth of a degree of latitude is 111.3 m at 52 degrees
        var q = Projection.Around(52, 21);
        Assert.Equal(111.3, P2.Distance(q.ToMetres(52, 21), q.ToMetres(52.001, 21)), 0.1);
    }

    private static string Data(string ways, params (int Id, double North, double East, string Tags)[] nodes) =>
        "{\"elements\":[" + string.Join(",", nodes.Select(n => FormattableString.Invariant($"{{\"type\":\"node\",\"id\":{n.Id},\"lat\":{52 + n.North / 111300},\"lon\":{21 + n.East / 68700},\"tags\":{{{n.Tags}}}}}"))) + "," + ways + "]}";

    [Fact]
    public void Streets_are_cut_at_junctions_driveways_are_not_junctions_and_clipped_roads_stay_open()
    {
        var r = OsmImport.Read(Data(
            """
            {"type":"way","id":1,"nodes":[1,2,3,99],"tags":{"highway":"secondary","lanes":"4"}},
            {"type":"way","id":2,"nodes":[2,4],"tags":{"highway":"residential","surface":"sett"}},
            {"type":"way","id":3,"nodes":[3,5],"tags":{"highway":"service","service":"driveway"}},
            {"type":"way","id":4,"nodes":[4,6],"tags":{"highway":"footway"}}
            """,
            (1, 0, -80, ""), (2, 0, 0, ""), (3, 0, 80, ""), (4, 70, 0, ""), (5, -30, 80, ""), (6, 90, 0, ""), (7, 1, 60, "")), "t", null, (52, 21));
        Assert.Equal(4, r.Roads.Count); // the street in two parts, the side street, the driveway; no footway
        Assert.Equal(NodeKind.OpenEnd, r.Nodes.Single(n => n.Id == "n3").Kind); // the street goes on beyond our piece
        Assert.True(r.Roads.Single(q => q.Id.StartsWith("w3")).Driveway);
        Assert.Equal(Surface.Cobble, r.Types.Single(t => t.Id.StartsWith("residential")).Surface);
        Assert.Equal((2, 2), (r.Types.Single(t => t.Id.StartsWith("secondary")).Right.Lanes, r.Types.Single(t => t.Id.StartsWith("secondary")).Left!.Lanes));
        Assert.True(r.Nodes.Single(n => n.Id == "n4").At.Z < -60, "north is up: a smaller z");
        Assert.Equal("ODbL-1.0", r.License);
        Assert.Empty(ResultCheck.Check(Roadbuilder.Build(r)));
    }

    [Fact]
    public void A_ring_becomes_a_roundabout_with_its_roads_leading_in()
    {
        var ring = Enumerable.Range(0, 12).Select(i => (Id: 10 + i, North: Math.Sin(i * Math.PI / 6) * 14, East: Math.Cos(i * Math.PI / 6) * 14, Tags: "")).ToArray();
        var r = OsmImport.Read(Data(
            """
            {"type":"way","id":1,"nodes":[10,11,12,13,14,15,16,17,18,19,20,21,10],"tags":{"highway":"tertiary","junction":"roundabout"}},
            {"type":"way","id":2,"nodes":[1,10],"tags":{"highway":"tertiary"}},
            {"type":"way","id":3,"nodes":[16,2],"tags":{"highway":"tertiary"}}
            """,
            [(1, 0, 90, ""), (2, 0, -90, ""), .. ring]), "t", null, (52, 21));
        var n = Assert.Single(r.Nodes, n => n.Kind == NodeKind.Roundabout);
        Assert.Equal(14, n.Roundabout!.IslandRadius + n.Roundabout.RingWidth / 2, 0.2);
        Assert.Equal(2, r.Roads.Count);
        Assert.Equal(Kind.Island, Roadbuilder.Build(r).Plan.At(n.At).Kind);
    }

    [Theory, InlineData("start_crossroads"), InlineData("sadyba_streets"), InlineData("most_poniatowskiego")]
    public void Real_pieces_of_Warsaw_are_clean(string name)
    {
        var recipe = RecipeFile.Load(Path.Combine(RandomTests.Root(), "samples", "places", name + ".recipe.json"));
        foreach (var o in new[] { new BuildOptions(), BuildOptions.Distant }) Assert.Empty(ResultCheck.Check(Roadbuilder.Build(recipe, o)));
    }

    [Fact]
    public void Tram_lines_become_tracks_but_not_below_ground()
    {
        var r = OsmImport.Read(Data(
            """
            {"type":"way","id":1,"nodes":[1,2,3,99],"tags":{"railway":"tram","gauge":"1000"}},
            {"type":"way","id":2,"nodes":[3,4],"tags":{"railway":"tram","bridge":"yes","layer":"2","surface":"grass"}},
            {"type":"way","id":3,"nodes":[4,5],"tags":{"railway":"tram","tunnel":"yes","layer":"-1"}},
            {"type":"way","id":4,"nodes":[4,5],"tags":{"railway":"rail"}}
            """,
            (1, 0, -80, ""), (2, 0, 0, ""), (3, 0, 80, ""), (4, 0, 160, ""), (5, 0, 240, "")), "t", null, (52, 21));
        Assert.Equal(2, r.Tracks.Count);
        Assert.Equal((1.0, 3, Structure.Ground, (TrackBed?)null), (r.Tracks[0].Gauge, r.Tracks[0].Points.Count, r.Tracks[0].Structure, r.Tracks[0].Bed));
        Assert.Equal((1.435, Structure.Bridge, (int?)2, (TrackBed?)TrackBed.Grass), (r.Tracks[1].Gauge, r.Tracks[1].Structure, r.Tracks[1].Layer, r.Tracks[1].Bed));
        Assert.Empty(ResultCheck.Check(Roadbuilder.Build(r)));
    }

    [Fact]
    public void A_roundabout_cut_off_by_the_edge_of_the_map_is_no_roundabout()
    {
        var ring = Enumerable.Range(0, 8).Select(i => (Id: 10 + i, North: Math.Sin(i * Math.PI / 6) * 14, East: Math.Cos(i * Math.PI / 6) * 14, Tags: "")).ToArray();
        var r = OsmImport.Read(Data("""{"type":"way","id":1,"nodes":[10,11,12,13,14,15,16,17,18,19,20,21,10],"tags":{"highway":"tertiary","junction":"roundabout"}}""", ring), "t", null, (52, 21));
        Assert.DoesNotContain(r.Nodes, n => n.Kind == NodeKind.Roundabout);
    }

    [Fact]
    public void Something_else_is_refused_in_plain_words() => Assert.Contains("Overpass", Assert.Throws<RecipeException>(() => OsmImport.Read("{\"hello\":1}", "t")).Message);
}
