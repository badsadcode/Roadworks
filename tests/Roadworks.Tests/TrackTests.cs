using System.Numerics;
using Roadworks.Cli;
using Roadworks.Editing;
using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class TrackTests
{
    private static Track Line(string id, params P2[] points) => new() { Id = id, Points = [.. points] };

    /// <summary>Two roads and two tracks between them, all on a bridge from x = 60 to about 260, with no point in common: most Poniatowskiego in small.</summary>
    private static Recipe Poniatowski(double trackStart = 60)
    {
        var r = new Recipe { Name = "deck" };
        r.Types.Add(new() { Id = "half", LaneWidth = 3.25, Right = new() { Lanes = 1, Kerb = 0.15, Pavement = 3 }, Left = new() { Lanes = 1, Kerb = 0.15 } });
        foreach (var (name, z, way) in new[] { ("south", 0.0, 1), ("north", -13.6, -1) })
        {
            var x = new[] { 0.0, 60, 260, 320 };
            for (int i = 0; i < 4; i++) r.Nodes.Add(new() { Id = name + i, At = new(x[i], z), Kind = i is 0 or 3 ? NodeKind.OpenEnd : NodeKind.Auto });
            for (int i = 0; i < 3; i++) r.Roads.Add(new() { Id = name + "_" + i, From = name + (way > 0 ? i : i + 1), To = name + (way > 0 ? i + 1 : i), Type = "half", Structure = i == 1 ? Structure.Bridge : Structure.Ground });
        }
        foreach (var (name, z) in new[] { ("a", -5.3), ("b", -8.3) })
        {
            r.Tracks.Add(Line(name + "0", new(0, z), new(trackStart, z)));
            r.Tracks.Add(Line(name + "1", new(trackStart, z), new(263, z)));
            r.Tracks[^1].Structure = Structure.Bridge;
            r.Tracks.Add(Line(name + "2", new(263, z), new(320, z)));
        }
        return r;
    }

    private static double HeightAt(RoadworksResult r, string layer, double x, double z)
    {
        var plan = r.Layers.Single(l => l.Name == layer).Plan;
        var p = new P2(x, z);
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            P2 q = plan.Vertices[a].ToP2(), u = plan.Vertices[b].ToP2() - q, v = plan.Vertices[c].ToP2() - q, w = p - q;
            double d = P2.Cross(u, v), s = P2.Cross(w, v) / d, k = P2.Cross(u, w) / d;
            if (s >= -1e-9 && k >= -1e-9 && s + k <= 1 + 1e-9) return plan.Height[a] + s * (plan.Height[b] - plan.Height[a]) + k * (plan.Height[c] - plan.Height[a]);
        }
        return double.NaN;
    }

    [Fact]
    public void Rails_lie_in_the_asphalt_and_on_a_bed_elsewhere()
    {
        var recipe = Samples.Straight("boulevard"); // along x, with a grass median
        recipe.Tracks.Add(Line("t", new(50, -40), new(50, 40)));
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(ResultCheck.Check(r));
        double half = RoadTypes.All.First(t => t.Id == "boulevard").Half;
        Assert.Equal(Kind.Carriageway, r.Plan.At(new(50, half / 2)).Kind);
        foreach (double z in new[] { 0, 1, half + 0.1, half + 1.5, half + 10 }) Assert.Equal("track_gravel", r.Plan.At(new(50.2, z)).Name); // median, kerb, pavement, open ground
        // painted lines run on as if there were no track
        recipe.Tracks.Clear();
        Assert.Equal(Roadbuilder.Build(recipe).Markings.Count, r.Markings.Count);
        // the rails' inner edges are the gauge apart
        var x = r.Meshes.Single(m => m.Material == "rail").Positions.Select(p => p.X).ToList();
        Assert.Equal(1.435 / 2, x.Where(v => v > 50).Min() - 50, 0.01);
        Assert.Equal(1.435 / 2, 50 - x.Where(v => v < 50).Max(), 0.01);
    }

    [Fact]
    public void Rails_run_smoothly_and_the_kerb_is_back_a_metre_away()
    {
        var recipe = Samples.Straight("residential_street");
        recipe.Tracks.Add(Line("t", new(50, -40), new(50, 40)));
        var r = Roadbuilder.Build(recipe);
        Assert.All(r.Meshes.Single(m => m.Material == "rail").Positions, p => Assert.InRange(p.Y, 0, 0.01));
        double kerb = RoadTypes.All.First(t => t.Id == "residential_street").Half;
        var top = r.Meshes.Where(m => m.Material == "kerb").SelectMany(m => m.Positions).Where(p => Math.Abs(p.Z - kerb) < 0.01).ToList();
        Assert.All(top.Where(p => Math.Abs(p.X - 50) < 1.51), p => Assert.Equal(0, p.Y, 3));
        Assert.Contains(top, p => Math.Abs(p.X - 52.5) < 0.05 && Math.Abs(p.Y - 0.14) < 0.001);
    }

    [Fact]
    public void Tracks_three_metres_apart_leave_no_slit_and_know_their_own_middle()
    {
        var recipe = new Recipe { Tracks = { Line("a", new(0, 0), new(60, 20), new(120, 20)), Line("b", new(-1, 2.85), new(59.4, 23), new(120, 23)) } };
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(ResultCheck.Check(r));
        for (double z = 18.6; z < 24.4; z += 0.05) Assert.Equal(Kind.Track, r.Plan.At(new(90, z)).Kind);
        var bed = r.Meshes.Single(m => m.Material == "track_gravel");
        // (the skirt round the edge is made of walls, which are seen from the side)
        var top = Enumerable.Range(0, bed.Uv.Count).Where(i => bed.Normals[i].Y > 0.5f).Select(i => bed.Uv[i]).ToList();
        Assert.All(top, uv => Assert.InRange(uv.X, -1.8f, 1.8f));
        // every triangle is seen from one track: distances in the texture are distances on the ground
        for (int i = 0; i < bed.Indices.Count; i += 3)
        {
            int a = bed.Indices[i], b = bed.Indices[i + 1];
            if (bed.Normals[a].Y < 0.5f) continue;
            float there = Vector3.Distance(bed.Positions[a], bed.Positions[b]), seen = Vector2.Distance(bed.Uv[a], bed.Uv[b]);
            Assert.InRange(seen, there - 0.6f, there + 0.6f);
        }
        Assert.InRange(top.Max(uv => uv.Y), 120, 126);
    }

    [Fact]
    public void On_a_square_the_bed_is_paved_and_the_square_comes_down_to_it()
    {
        var recipe = Samples.Straight("residential_street");
        recipe.Areas.Add(new() { Id = "q", Outline = { new(20, 5), new(80, 5), new(80, 60), new(20, 60) } });
        recipe.Tracks.Add(Line("t", new(50, -40), new(50, 100)));
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(ResultCheck.Check(r));
        Assert.Equal("track_paving", r.Plan.At(new(50.3, 40)).Name);
        Assert.Equal("track_gravel", r.Plan.At(new(50.3, 80)).Name);
        Assert.Equal(Kind.Square, r.Plan.At(new(53, 40)).Kind);
        // asked for grass, it is grass everywhere
        recipe.Tracks[0].Bed = TrackBed.Grass;
        Assert.Equal("track_grass", Roadbuilder.Build(recipe).Plan.At(new(50.3, 40)).Name);
    }

    [Theory, InlineData(60), InlineData(66)]
    public void Roads_and_tracks_side_by_side_share_one_deck(double trackStart)
    {
        var r = Roadbuilder.Build(Poniatowski(trackStart));
        Assert.Empty(ResultCheck.Check(r));
        var bridge = Assert.Single(r.Layers, l => l.Kind == LayerKind.Bridge).Plan;
        // from one pavement's edge to the other there is no hole and no wall
        for (double z = -19.9; z < 6.3; z += 0.1) Assert.DoesNotContain(bridge.At(new(160, z)).Kind, new[] { Kind.Outside, Kind.Parapet });
        Assert.Equal(Kind.Parapet, bridge.At(new(160, 6.55)).Kind);
        Assert.Equal(Kind.Parapet, bridge.At(new(160, -20.15)).Kind);
        // it begins on one line, wherever the map began each bridge
        var ends = bridge.Vertices.Select(v => v.ToP2()).GroupBy(p => Math.Round(p.Z)).Select(g => g.Min(p => p.X)).ToList();
        Assert.All(ends, x => Assert.True(x >= 59.98));
        Assert.Equal(60, bridge.Vertices.Where(v => v.Z is > -9500 and < -4000).Min(v => v.X) / 1000.0, 0.03);
        Assert.Empty(ResultCheck.Check(Roadbuilder.Build(Poniatowski(trackStart), BuildOptions.Distant)));
    }

    [Fact]
    public void Bridges_on_different_levels_stay_apart()
    {
        var recipe = Poniatowski();
        foreach (var t in recipe.Tracks.Where(t => t.Structure == Structure.Bridge)) t.Layer = 2;
        Assert.Equal(3, Roadbuilder.Build(recipe).Layers.Count(l => l.Kind == LayerKind.Bridge)); // the tracks between them were what held the two roads together
    }

    [Fact]
    public void A_deck_the_game_knows_is_followed_and_blends_into_the_ground()
    {
        // an embankment on both sides that comes up to 6 m, a river between them, a deck with a slight arch, 20 cm off at the ends
        static double Ground(double x, double z) => x < 60 ? 6 * Math.Clamp(x / 50, 0, 1) : x > 260 ? 6 * Math.Clamp((320 - x) / 50, 0, 1) : 6 - 10 * Math.Clamp(Math.Min(x - 60, 260 - x) / 10, 0, 1);
        static double Deck(double x) => 6.2 + 1.5 * Math.Sin(Math.PI * (x - 60) / 200);
        var r = Roadbuilder.Build(Poniatowski(), null, Ground, (x, z) => Deck(x));
        Assert.Empty(ResultCheck.Check(r));
        foreach (double z in new[] { 0, -5.3, -13.6 })
        {
            Assert.Equal(Deck(160), HeightAt(r, "bridge_1", 160, z), 0.05);
            Assert.Equal(HeightAt(r, "ground", 59.9, z), HeightAt(r, "bridge_1", 60.1, z), 0.04);
            // no step and no hump: never steeper than the deck itself and the four centimetres a metre of the blend
            for (double x = 60.5; x < 100; x++) Assert.InRange(HeightAt(r, "bridge_1", x + 1, z) - HeightAt(r, "bridge_1", x, z), -0.045, 0.07);
        }
        // the piers stand on the river's bed
        var concrete = r.Meshes.Where(m => m.Material == "bridge_concrete").SelectMany(m => m.Positions).ToList();
        Assert.InRange(concrete.Min(p => p.Y), -4.6, -4.4);
        // known on one half only: the rest goes on from there; known nowhere: as if nothing had been given
        Assert.Empty(ResultCheck.Check(Roadbuilder.Build(Poniatowski(), null, Ground, (x, z) => x < 150 ? Deck(x) : null)));
        Assert.Equal(ResultCheck.Fingerprint(Roadbuilder.Build(Poniatowski(), null, Ground)), ResultCheck.Fingerprint(Roadbuilder.Build(Poniatowski(), null, Ground, (_, _) => null)));
    }

    [Fact]
    public void Where_the_ground_drops_away_at_a_bridge_the_known_deck_decides()
    {
        // as at most Poniatowskiego: the map begins the tracks' bridge 4 m after the roads', the ground falls 7 m to the road
        // below within a metre, along a line that is not square to the bridge, and the deck is known 10 m back onto the land
        var recipe = Poniatowski(64);
        recipe.Nodes.Add(new() { Id = "u", At = new(68, -60), Kind = NodeKind.OpenEnd });
        recipe.Nodes.Add(new() { Id = "v", At = new(68, 60), Kind = NodeKind.OpenEnd });
        recipe.Roads.Add(new() { Id = "under", From = "u", To = "v", Type = "footpath" });
        static double Ground(double x, double z) => 90 + 0.01 * x - 7 * Math.Clamp(Math.Min(x - 59.5 - z * 0.1, 262 - x), 0, 1);
        static double? Deck(double x, double z) => x is > 50 and < 273 ? 90 + 0.01 * x + 0.1 : null;
        var lines = SeamCheck.Measure(recipe, Ground, Deck);
        Assert.Equal(8 * 3, lines.Count); // four roads and tracks, both ends, middle and edges
        Assert.All(lines, l => { Assert.InRange(l.Excess, 0, 0.06); Assert.InRange(l.Step, 0, 0.01); });
        var r = Roadbuilder.Build(recipe, null, Ground, Deck);
        Assert.Empty(ResultCheck.Check(r));
        // the road underneath, 8 m from the seam, stays down there
        foreach (double z in new[] { -55, -20, -7, 0, 7, 30 }) Assert.Equal(Ground(68, z), HeightAt(r, "ground", 68, z), 0.03);
        // far from the bridge nothing has moved
        Assert.Equal(Ground(30, 0), HeightAt(r, "ground", 30, 0), 0.03);
    }

    /// <summary>
    /// A game builds in squares with the whole roads that come within 60 m. One square has the bridge, the next has not: what the
    /// bridge does to the road on the ground must be over before the border (as at Rondo Mogilskie in Krakow, where it was not).
    /// </summary>
    [Theory, InlineData(3), InlineData(-3), InlineData(8)]
    public void A_ramp_to_a_bridge_ends_before_the_next_piece(double gap)
    {
        // along z = 100: the bridge ends 62 m before the border at x = 0, its deck is known 10 m farther
        double[] x = [-400, -260, -162, -62, -20, 120, 300];
        var recipe = new Recipe();
        for (int i = 0; i < x.Length; i++) recipe.Nodes.Add(new() { Id = $"n{i}", At = new(x[i], 100), Kind = i == 0 || i == x.Length - 1 ? NodeKind.OpenEnd : NodeKind.Auto });
        for (int i = 0; i + 1 < x.Length; i++) recipe.Roads.Add(new() { Id = $"r{i}", From = $"n{i}", To = $"n{i + 1}", Type = "urban_street", Structure = i == 2 ? Structure.Bridge : Structure.Ground });
        static double Ground(double x, double z) => 100 + 0.01 * x;
        double? Deck(double x, double z) => x is > -172 and < -52 ? Ground(x, z) + gap : null;

        var pieces = Pieces.Of(recipe, across: 2);
        Assert.Equal(2, pieces.Count);
        Assert.Equal([true, false], pieces.Select(p => p.Roads.Any(r => r.Structure == Structure.Bridge)));
        var built = pieces.Prepend(recipe).Select(p => Roadbuilder.Build(p, null, Ground, Deck)).ToList();
        Assert.All(built, b => Assert.Empty(ResultCheck.Check(b)));
        foreach (double z in new[] { 97.0, 100, 103 })
        {
            foreach (double at in new[] { -8.0, 0, 8 })
                foreach (var b in built) Assert.Equal(Ground(at, z), HeightAt(b, "ground", at, z), 0.05);
            // and the bridge's end is where the deck is
            Assert.Equal(Ground(-60, z) + gap, HeightAt(built[0], "ground", -60, z), 0.1);
        }
    }

    [Fact]
    public void Where_a_deck_is_known_only_farther_on_it_has_its_height_after_40_metres()
    {
        var recipe = new Recipe();
        double[] x = [0, 60, 260, 320];
        for (int i = 0; i < 4; i++) recipe.Nodes.Add(new() { Id = $"n{i}", At = new(x[i], 0), Kind = i is 0 or 3 ? NodeKind.OpenEnd : NodeKind.Auto });
        for (int i = 0; i < 3; i++) recipe.Roads.Add(new() { Id = $"r{i}", From = $"n{i}", To = $"n{i + 1}", Type = "urban_street", Structure = i == 1 ? Structure.Bridge : Structure.Ground });
        var r = Roadbuilder.Build(recipe, null, (_, _) => 100, (x, _) => x is > 66 and < 254 ? 103 : null);
        Assert.Empty(ResultCheck.Check(r));
        Assert.Equal(100, HeightAt(r, "bridge_1", 60.5, 0), 0.1);
        foreach (double at in new[] { 101, 130, 219 }) Assert.Equal(103, HeightAt(r, "bridge_1", at, 0), 0.05);
    }

    [Fact]
    public void Piers_keep_off_tracks_below()
    {
        var recipe = Samples.Straight("residential_street"); // 100 m along x
        foreach (var road in recipe.Roads) { road.Structure = Structure.Bridge; road.Rise = 8; }
        double[] Feet(Recipe q) => Roadbuilder.Build(q).Meshes.Where(m => m.Material == "bridge_concrete").SelectMany(m => m.Positions).Where(p => p.Y < 0).Select(p => (double)p.X).Distinct().Order().ToArray();
        double pier = Feet(recipe).MinBy(x => Math.Abs(x - 50));
        recipe.Tracks.Add(Line("t", new(pier, -40), new(pier, 40)));
        Assert.DoesNotContain(Feet(recipe), x => Math.Abs(x - pier) < 1.5);
    }

    [Fact]
    public void Tracks_survive_files_and_the_editor()
    {
        var recipe = Poniatowski();
        recipe.Tracks[1].Bed = TrackBed.Grass; recipe.Tracks[1].Layer = 2; recipe.Tracks[1].Rise = 4;
        string text = RecipeFile.Write(recipe);
        Assert.Contains("\"tracks\"", text);
        Assert.Equal(text, RecipeFile.Write(RecipeFile.Parse(text)));
        var d = new Document(RecipeFile.Parse(text));
        d.Selection.Add(new(ItemKind.Road, "south_0"));
        d.DeleteSelection();
        Assert.Equal(6, d.Recipe.Tracks.Count);
        d.Undo();
        Assert.Equal(text, RecipeFile.Write(d.Recipe));
    }

    [Fact]
    public void A_track_that_cannot_be_built_is_refused_in_plain_words()
    {
        static string Said(Action<Track> spoil)
        {
            var t = Line("t", new(0, 0), new(10, 0));
            spoil(t);
            return Assert.Throws<RecipeException>(() => Roadbuilder.Build(new Recipe { Tracks = { t } })).Message;
        }
        Assert.Contains("two points", Said(t => t.Points.RemoveAt(0)));
        Assert.Contains("gauge", Said(t => t.Width = 1.5));
        Assert.Contains("tunnel", Said(t => t.Structure = Structure.Tunnel));
    }

    [Fact]
    public void Random_networks_with_tracks_are_clean()
    {
        int count = int.TryParse(Environment.GetEnvironmentVariable("ROADWORKS_SEEDS"), out int n) ? n / 2 : 1000;
        var failures = Torture.Run(RandomNetworks.WithTracks, count, 8, Path.Combine(RandomTests.Root(), "out", "torture"));
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} failed. First: seed {failures.FirstOrDefault()?.Seed}: {failures.FirstOrDefault()?.What}");
    }

    [Theory, InlineData("rondo_dmowskiego"), InlineData("rondo_waszyngtona"), InlineData("plac_konstytucji"), InlineData("most_poniatowskiego_trams")]
    public void Real_places_with_trams_are_clean(string name)
    {
        var recipe = RecipeFile.Load(Path.Combine(RandomTests.Root(), "samples", "places", name + ".recipe.json"));
        Assert.NotEmpty(recipe.Tracks);
        foreach (var o in new[] { new BuildOptions(), BuildOptions.Distant }) Assert.Empty(ResultCheck.Check(Roadbuilder.Build(recipe, o)));
    }
}
