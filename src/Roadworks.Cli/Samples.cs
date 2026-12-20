using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>Small networks that show one thing each. The first five are the shapes of docs/reference/noorroads_from_above.png.</summary>
public static class Samples
{
    public sealed record Sample(string Name, string Title, Recipe Recipe, (double X, double Z, double W, double H)? View = null);

    private static Recipe New(string name) => new() { Name = name };
    private static Node N(Recipe r, string id, double x, double z, NodeKind kind = NodeKind.OpenEnd)
    {
        var n = new Node { Id = id, At = new(x, z), Kind = kind };
        r.Nodes.Add(n);
        return n;
    }
    private static Road R(Recipe r, string from, string to, string type, params (double X, double Z)[] via)
    {
        var road = new Road { Id = $"{from}_{to}", From = from, To = to, Type = type, Via = via.Select(p => new P2(p.X, p.Z)).ToList(), Curve = via.Length > 0 ? CurveKind.Smooth : CurveKind.Straight };
        r.Roads.Add(road);
        return road;
    }

    public static Recipe Star(string name, double length, params (double Degrees, string Type)[] arms)
    {
        var r = New(name);
        N(r, "c", 0, 0, NodeKind.Auto);
        foreach (var (deg, type) in arms)
        {
            double a = deg * Math.PI / 180;
            string id = "e" + deg.ToString(System.Globalization.CultureInfo.InvariantCulture);
            N(r, id, Math.Round(Math.Cos(a) * length, 3), Math.Round(Math.Sin(a) * length, 3));
            R(r, "c", id, type);
        }
        return r;
    }

    /// <summary>NoorRoads' demo network with the same points and road types.</summary>
    public static Recipe Demo()
    {
        var r = New("noorroads_demo");
        // NoorRoads' highway runs through as one road type here too; its corner radius is 6.5
        N(r, "centre", 0, 0, NodeKind.Auto).CornerRadius = 6.5;
        var ring = N(r, "roundabout", 0, 140, NodeKind.Roundabout);
        ring.Roundabout = new() { IslandRadius = 9.5, RingWidth = 7.5 };
        N(r, "south_t", 0, -135, NodeKind.Auto);
        N(r, "west", -150, 0, NodeKind.Auto);
        N(r, "east", 150, 0, NodeKind.Auto);
        N(r, "highway_west", -170, -135, NodeKind.Auto);
        N(r, "highway_east", 180, -135, NodeKind.Auto);
        N(r, "north", 15, 275);
        N(r, "north_east", 155, 165);
        N(r, "north_west", -145, 150);
        R(r, "centre", "roundabout", "boulevard", (12, 70));
        R(r, "centre", "south_t", "boulevard");
        R(r, "centre", "west", "urban_street", (-75, -15));
        R(r, "centre", "east", "urban_street", (75, 12));
        R(r, "highway_west", "south_t", "highway", (-85, -145));
        R(r, "south_t", "highway_east", "highway", (90, -125));
        R(r, "east", "highway_east", "rural_road", (175, -65));
        R(r, "roundabout", "north", "rural_road", (-18, 210));
        R(r, "roundabout", "north_east", "gravel_road", (80, 135), (120, 175));
        R(r, "roundabout", "north_west", "industrial_road", (-75, 160));
        R(r, "west", "highway_west", "industrial_road", (-175, -65));
        return r;
    }

    public static Recipe Straight(string type, double length = 100)
    {
        var r = New("straight_" + type);
        N(r, "a", 0, 0); N(r, "b", length, 0);
        R(r, "a", "b", type);
        return r;
    }

    /// <summary>A small piece of town with most things in it.</summary>
    private static Recipe Town()
    {
        var r = New("small_town");
        N(r, "w", -130, 5); N(r, "x1", -60, 0, NodeKind.Auto); N(r, "x2", 0, 0, NodeKind.Auto); N(r, "ring", 85, 10, NodeKind.Roundabout);
        N(r, "e", 170, 0);
        N(r, "n1", -70, -90); N(r, "n2", 12, -80, NodeKind.Auto); N(r, "n3", 95, -90);
        N(r, "s1", -55, 70, NodeKind.Auto); N(r, "s2", 8, 60, NodeKind.Auto); N(r, "s3", 80, 95);
        N(r, "dead", -110, 60, NodeKind.Auto); N(r, "far", 40, -50, NodeKind.Auto);
        R(r, "w", "x1", "boulevard"); R(r, "x1", "x2", "boulevard"); R(r, "x2", "ring", "boulevard", (40, 2));
        R(r, "ring", "e", "rural_road", (130, 12)); R(r, "x1", "n1", "urban_street"); R(r, "x2", "n2", "green_street");
        R(r, "ring", "n3", "urban_street"); R(r, "n2", "far", "residential_street"); R(r, "far", "n3", "residential_street");
        R(r, "x1", "s1", "residential_street"); R(r, "s1", "s2", "cobbled_street"); R(r, "x2", "s2", "one_sided_street");
        R(r, "s2", "s3", "gravel_road", (45, 72)); R(r, "ring", "s3", "dirt_road", (92, 55)); R(r, "s1", "dead", "residential_street");
        return r;
    }

    public static List<Sample> All()
    {
        var list = new List<Sample>
        {
            new("roundabout", "Roundabout", Demo(), (-60, 91.9, 120, 72.3)),
            new("crossroads", "Crossroads", Demo(), (-60, -34.4, 120, 72.3)),
            new("fork_25", "Fork at 25 degrees", Star("fork_25", 60, (0, "urban_street"), (180, "urban_street"), (25, "urban_street")), (-45, -45, 90, 90)),
            new("boulevard_t", "Boulevard with a side street", Star("boulevard_t", 60, (0, "boulevard"), (180, "boulevard"), (90, "urban_street")), (-45, -45, 90, 90)),
            new("five_roads", "Five roads", Star("five_roads", 60, (0, "urban_street"), (72, "urban_street"), (144, "boulevard"), (216, "urban_street"), (288, "urban_street")), (-45, -45, 90, 90)),
        };

        var t = New("width_change");
        N(t, "a", -60, 0); N(t, "b", 0, 0, NodeKind.Auto); N(t, "c", 60, 0);
        R(t, "a", "b", "boulevard"); R(t, "b", "c", "residential_street");
        list.Add(new("width_change", "Boulevard becomes a side street", t, (-45, -20, 90, 40)));

        t = New("pavement_ends");
        N(t, "a", -45, 0); N(t, "b", 0, 0, NodeKind.Auto); N(t, "c", 45, 8);
        R(t, "a", "b", "green_street"); R(t, "b", "c", "rural_road");
        list.Add(new("pavement_ends", "Street becomes a country road", t, (-40, -16, 80, 36)));

        t = New("dead_end");
        N(t, "a", -45, 0); N(t, "b", 20, 0, NodeKind.Auto);
        R(t, "a", "b", "boulevard");
        list.Add(new("dead_end", "Dead end", t, (-40, -16, 70, 32)));

        t = New("short_link");
        N(t, "a", 0, 0, NodeKind.Auto); N(t, "b", 17, 6, NodeKind.Auto);
        N(t, "w", -50, -4); N(t, "n", -6, -50); N(t, "s", 4, 50); N(t, "e", 62, 0); N(t, "ne", 22, -50);
        R(t, "a", "b", "urban_street"); R(t, "w", "a", "urban_street"); R(t, "n", "a", "residential_street");
        R(t, "a", "s", "residential_street"); R(t, "b", "e", "urban_street"); R(t, "ne", "b", "green_street");
        list.Add(new("short_link", "Two junctions close together", t, (-35, -32, 84, 64)));

        t = New("bends");
        N(t, "a", -60, -20); N(t, "b", 60, 25);
        R(t, "a", "b", "boulevard", (-20, -20), (0, 20)).Curve = CurveKind.Straight;
        list.Add(new("bends", "Bends", t, (-55, -35, 110, 75)));

        t = New("mixed_corner");
        N(t, "c", 0, 0, NodeKind.Auto); N(t, "w", -45, 0); N(t, "e", 45, 0); N(t, "s", 5, 45); N(t, "n", -8, -45);
        R(t, "w", "c", "urban_street"); R(t, "c", "e", "one_sided_street"); R(t, "c", "s", "dirt_road"); R(t, "c", "n", "gravel_road");
        list.Add(new("mixed_corner", "Streets with and without pavements", t, (-35, -30, 70, 60)));

        t = New("square");
        N(t, "w", -60, 0); N(t, "c", 0, 0, NodeKind.Auto); N(t, "e", 60, 4); N(t, "s", 6, 60);
        R(t, "w", "c", "boulevard"); R(t, "c", "e", "urban_street"); R(t, "c", "s", "residential_street");
        t.Areas.Add(new() { Id = "square", Outline = { new(13, 11), new(58, 11.5), new(54, 52), new(9.5, 50) } });
        t.Areas.Add(new() { Id = "lawn", Kind = AreaKind.Green, Outline = { new(-50, 13.4), new(-8, 13.4), new(-3, 50), new(-45, 46) } });
        t.Crossings.Add(new() { At = new(-18, 0) }); t.Crossings.Add(new() { At = new(15, 1) }); t.Crossings.Add(new() { At = new(1, 14) }); t.Crossings.Add(new() { At = new(1.2, 15) });
        t.KerbDrops.Add(new() { At = new(40, 8) });
        list.Add(new("square", "A square, a lawn and crossings", t, (-50, -18, 110, 74)));

        t = New("car_park");
        N(t, "w", -60, 0); N(t, "c", 0, 0, NodeKind.Auto); N(t, "e", 60, 0); N(t, "p", 2, 24, NodeKind.Auto);
        R(t, "w", "c", "urban_street"); R(t, "c", "e", "urban_street"); R(t, "c", "p", "residential_street");
        t.Areas.Add(new() { Id = "parking", Kind = AreaKind.CarPark, Bays = true, Outline = { new(-34, 14), new(38, 14), new(38, 47), new(-34, 47) } });
        list.Add(new("car_park", "Car park", t, (-45, -14, 94, 66)));

        t = New("driveways");
        N(t, "w", -50, 0); N(t, "a", -18, 0, NodeKind.Auto); N(t, "b", 14, 0, NodeKind.Auto); N(t, "e", 50, 0); N(t, "c", -18, 24, NodeKind.Auto); N(t, "d", 14, 26, NodeKind.Auto); N(t, "f", 14, -24, NodeKind.Auto);
        R(t, "w", "a", "green_street"); R(t, "a", "b", "green_street"); R(t, "b", "e", "green_street");
        foreach (var r in new[] { R(t, "a", "c", "forest_track"), R(t, "b", "d", "forest_track"), R(t, "c", "d", "forest_track"), R(t, "f", "b", "cobbled_street") }) r.Driveway = true;
        t.Areas.Add(new() { Id = "bays", Kind = AreaKind.CarPark, OpenToRoad = true, Outline = { new(-12, 3), new(7, 3), new(7, 8), new(-12, 8) } });
        t.Areas.Add(new() { Id = "along", Kind = AreaKind.CarPark, OpenToRoad = true, Outline = { new(-40, -3), new(-5, -3), new(-5, -5.6), new(-40, -5.6) } });
        list.Add(new("driveways", "Driveways and roadside parking", t, (-44, -28, 88, 60)));

        t = New("bridge");
        N(t, "w", -110, 0); N(t, "a", -60, 0, NodeKind.Auto); N(t, "b", 60, 6, NodeKind.Auto); N(t, "e", 110, 10); N(t, "n", 4, -60); N(t, "s", -4, 60);
        R(t, "w", "a", "urban_street"); R(t, "a", "b", "urban_street").Structure = Structure.Bridge; R(t, "b", "e", "urban_street"); R(t, "n", "s", "boulevard");
        list.Add(new("bridge", "A bridge over a boulevard", t, (-90, -45, 180, 90)));

        t = New("underpass");
        N(t, "w", -150, 0); N(t, "a", -90, 0, NodeKind.Auto); N(t, "b", 90, 0, NodeKind.Auto); N(t, "e", 150, 0); N(t, "n", 0, -60); N(t, "c", 0, -20, NodeKind.Auto); N(t, "s", 0, 60);
        R(t, "w", "a", "boulevard"); var deep = R(t, "a", "b", "boulevard"); deep.Structure = Structure.Tunnel; deep.Rise = 8; R(t, "b", "e", "boulevard");
        R(t, "n", "c", "urban_street"); R(t, "c", "s", "urban_street");
        list.Add(new("underpass", "An underpass", t, (-125, -45, 250, 90)));

        t = New("trams");
        N(t, "w", -95, 0); N(t, "c", 0, 0, NodeKind.Roundabout).Roundabout = new() { IslandRadius = 14, RingWidth = 8 }; N(t, "e", 95, 0); N(t, "s", 0, 70); N(t, "n", 0, -60);
        t.Types.Add(new() { Id = "wide_boulevard", LaneWidth = 3.25, Median = 8, Right = new() { Lanes = 2, Kerb = 0.15, Pavement = 3 } });
        R(t, "w", "c", "wide_boulevard"); R(t, "c", "e", "wide_boulevard"); R(t, "c", "s", "urban_street"); R(t, "n", "c", "urban_street");
        t.Areas.Add(new() { Id = "square", Outline = { new(26, 16), new(80, 16), new(80, 60), new(26, 60) } });
        foreach (var (id, off) in new[] { ("east", 1.5), ("west", -1.5) })
        {
            t.Tracks.Add(new() { Id = id, Points = { new(-95, off), new(95, off) } });
            t.Tracks.Add(new() { Id = id + "_branch", Points = { new(-40, off), new(-10, off), new(22, 16 + off), new(40 - off, 36), new(44 - off, 70) } });
        }
        list.Add(new("trams", "Trams: median, roundabout, square, branch", t, (-70, -35, 155, 105)));

        list.Add(new("small_town", "A small piece of town", Town(), null));
        return list;
    }
}
