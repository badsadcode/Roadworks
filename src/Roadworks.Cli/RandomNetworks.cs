using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>Makes up road networks from a seed, on purpose nastier than real ones: hair-thin forks, links shorter than the roads are wide, roads that cross without a junction.</summary>
public static class RandomNetworks
{
    /// <summary>A small generator of our own (SplitMix64), so that a seed means the same network in every .NET version.</summary>
    private sealed class Dice(ulong number)
    {
        // scrambled first: seeds one apart would otherwise give the same numbers, one place further on
        private ulong _s = Mix(number + 1);
        private static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
        private ulong Next() => Mix(_s += 0x9E3779B97F4A7C15);
        public double To(double lo, double hi) => lo + (hi - lo) * ((Next() >> 11) / (double)(1UL << 53));
        public int Of(int n) => (int)(Next() % (ulong)n);
        public bool Chance(double p) => To(0, 1) < p;
    }

    private static readonly string[] Types = RoadTypes.All.Select(t => t.Id).ToArray();

    /// <summary>Networks from this seed on have tram tracks as well; those before stay what they always were.</summary>
    public const ulong WithTracks = 10_000_000;

    /// <param name="seed">Which network.</param>
    /// <param name="extras">With areas, crossings, lowered kerbs, bridges and tunnels.</param>
    public static Recipe Make(ulong seed, bool extras = true)
    {
        var r = Roads(seed);
        if (extras && r.Roads.Count > 0) Extras(r, new Dice(seed ^ 0x5EED5EED));
        if (extras && seed >= WithTracks && r.Roads.Count > 0) Tracks(r, new Dice(seed ^ 0x7A3C));
        return r;
    }

    /// <summary>Tracks along streets and leaving them, straight across everything, through each other at flat angles, beside bridges and over them.</summary>
    private static void Tracks(Recipe r, Dice d)
    {
        double x0 = r.Nodes.Min(n => n.At.X) - 20, x1 = r.Nodes.Max(n => n.At.X) + 20, z0 = r.Nodes.Min(n => n.At.Z) - 20, z1 = r.Nodes.Max(n => n.At.Z) + 20;
        static P2 Rounded(P2 p) => new(Math.Round(p.X, 2), Math.Round(p.Z, 2));
        void Add(List<P2> line, Structure structure)
        {
            double length = line.Zip(line.Skip(1), P2.Distance).Sum();
            if (length < 2) return;
            double width = d.Chance(0.7) ? 3 : Round(d.To(2.2, 4.5)), gauge = d.Chance(0.8) ? 1.435 : 1;
            TrackBed? bed = d.Chance(0.6) ? null : (TrackBed)d.Of(3);
            double? rise = structure == Structure.Bridge && d.Chance(0.4) ? Round(d.To(0, 12)) : null;
            void Put(List<P2> p)
            {
                if (p.Zip(p.Skip(1), P2.Distance).Sum() > 0.5) r.Tracks.Add(new() { Id = "t" + r.Tracks.Count, Points = p, Width = width, Gauge = gauge, Bed = bed, Structure = structure, Rise = rise });
            }
            int twins = d.Chance(0.5) ? 1 : 0;
            double apart = d.Chance(0.7) ? 3 : Round(d.To(2.5, 6));
            for (int k = 0; k <= twins; k++)
            {
                var p = Beside(line, k * apart);
                // in one piece, or in two that end on the same point
                if (p.Count > 2 && d.Chance(0.4)) { int cut = 1 + d.Of(p.Count - 2); Put(p.Take(cut + 1).ToList()); Put(p.Skip(cut).ToList()); } else Put(p);
                // a switch: another track leaves here
                if (p.Count > 2 && d.Chance(0.3))
                {
                    int at = 1 + d.Of(p.Count - 2);
                    P2 way = (p[at] - p[at - 1]).Unit();
                    Put([p[at], Rounded(p[at] + way * 10 + way.Right * d.To(-2, 2)), Rounded(p[at] + way * d.To(25, 60) + way.Right * d.To(-25, 25))]);
                }
            }
        }
        static List<P2> Beside(List<P2> line, double by) => line.Select((p, i) =>
        {
            P2 way = ((i > 0 ? (p - line[i - 1]).Unit() : default) + (i + 1 < line.Count ? (line[i + 1] - p).Unit() : default)).Unit();
            return Rounded(p + way.Right * by);
        }).ToList();
        for (int i = d.Of(3); i >= 0; i--)
        {
            if (d.Chance(0.6))
            {
                // along a road, in it or beside it, and then perhaps away from it
                var road = r.Roads[d.Of(r.Roads.Count)];
                var line = road.Via.Prepend(r.Nodes.First(n => n.Id == road.From).At).Append(r.Nodes.First(n => n.Id == road.To).At).ToList();
                line = Beside(line, d.Chance(0.2) ? 0 : d.To(-14, 14));
                if (d.Chance(0.4)) line.Add(Rounded(line[^1] + (line[^1] - line[^2]).Unit() * d.To(10, 60) + new P2(d.To(-20, 20), d.To(-20, 20))));
                Add(line, road.Structure != Structure.Ground && d.Chance(0.85) ? Structure.Bridge : Structure.Ground);
            }
            else
            {
                // from edge to edge with a bend, across whatever is there
                bool flat = d.Chance(0.5);
                P2 a = flat ? new(x0, d.To(z0, z1)) : new(d.To(x0, x1), z0), b = flat ? new(x1, d.To(z0, z1)) : new(d.To(x0, x1), z1);
                var line = new List<P2> { Rounded(a) };
                int n = 1 + d.Of(5);
                for (int k = 1; k < n; k++) line.Add(Rounded(P2.Lerp(a, b, (double)k / n) + new P2(d.To(-6, 6), d.To(-6, 6))));
                line.Add(Rounded(b));
                Add(line, d.Chance(0.2) ? Structure.Bridge : Structure.Ground);
            }
        }
    }

    /// <summary>What a game might know of its bridges' heights: for a third of the seeds nothing, for a third every deck, for the rest only those in half of the country.</summary>
    public static Func<double, double, double?>? Deck(ulong seed, Recipe r)
    {
        if (seed < WithTracks || seed % 3 == 0) return null;
        double Ground(double x, double z) => r.Ground?.At(x, z) ?? 0;
        return (x, z) => seed % 3 == 2 && x > 10 ? null : Ground(0, 0) + 4 + 1.5 * Math.Sin(x / 40);
    }

    /// <summary>Things on and over the roads, dropped without looking: half on junctions, through each other, across everything.</summary>
    private static void Extras(Recipe r, Dice d)
    {
        double x0 = r.Nodes.Min(n => n.At.X) - 20, x1 = r.Nodes.Max(n => n.At.X) + 20, z0 = r.Nodes.Min(n => n.At.Z) - 20, z1 = r.Nodes.Max(n => n.At.Z) + 20;
        P2 Near()
        {
            // somewhere on a road, give or take
            var road = r.Roads[d.Of(r.Roads.Count)];
            var p = P2.Lerp(r.Nodes.First(n => n.Id == road.From).At, r.Nodes.First(n => n.Id == road.To).At, d.To(0, 1));
            return new(Math.Round(p.X + d.To(-12, 12), 2), Math.Round(p.Z + d.To(-12, 12), 2));
        }
        if (d.Chance(0.6))
            for (int i = d.Of(4); i >= 0; i--)
            {
                var c = d.Chance(0.5) ? Near() : new P2(d.To(x0, x1), d.To(z0, z1));
                int n = 3 + d.Of(5);
                double turn = d.To(0, 7), size = d.To(4, 45);
                var a = new Area { Id = "area_" + i, Kind = (AreaKind)d.Of(3), OverRoads = d.Chance(0.15), Bays = d.Chance(0.6), Join = d.Chance(0.6) ? 1.5 : Round(d.To(0, 5)), Kerb = d.Chance(0.7) ? 0.15 : 0, Height = Round(d.To(0, 0.25)) };
                for (int k = 0; k < n; k++)
                {
                    double q = turn + 2 * Math.PI * k / n, l = size * d.To(0.4, 1);
                    a.Outline.Add(new(Math.Round(c.X + Math.Cos(q) * l, 2), Math.Round(c.Z + Math.Sin(q) * l, 2)));
                }
                if (Math.Abs(P2.Area(a.Outline)) > 2) r.Areas.Add(a);
            }
        if (d.Chance(0.6)) for (int i = d.Of(6); i >= 0; i--) r.Crossings.Add(new() { At = Near(), Width = d.Chance(0.7) ? 4 : Round(d.To(2, 10)), Stripes = d.Chance(0.9) });
        foreach (var a in r.Areas) a.OpenToRoad = a.Kind == AreaKind.CarPark && d.Chance(0.4);
        if (d.Chance(0.4)) foreach (var road in r.Roads) road.Driveway = d.Chance(0.25);
        if (d.Chance(0.4)) for (int i = d.Of(5); i >= 0; i--) r.KerbDrops.Add(new() { At = Near(), Width = Round(d.To(1, 12)), Height = Round(d.To(0, 0.1)) });
        if (d.Chance(0.4))
            foreach (var road in r.Roads)
                if (d.Chance(0.3)) { road.Structure = d.Chance(0.6) ? Structure.Bridge : Structure.Tunnel; if (d.Chance(0.5)) road.Rise = Round(d.To(0, 12)); }
    }

    private static Recipe Roads(ulong seed)
    {
        var d = new Dice(seed);
        var r = new Recipe { Name = "random_" + seed, Seed = seed };
        switch (seed % 4)
        {
            case 0: Star(r, d); break;
            case 1: Town(r, d); break;
            case 2: Links(r, d); break;
            default: Line(r, d); break;
        }
        if (d.Chance(0.3)) r.Ground = new() { Height = d.To(-5, 50), Slope = new(Math.Round(d.To(-.08, .08), 3), Math.Round(d.To(-.08, .08), 3)), WaveHeight = Math.Round(d.To(0, 4), 2), WaveLength = Math.Round(d.To(60, 200), 1) };
        return r;
    }

    private static string Type(Recipe r, Dice d)
    {
        if (d.Chance(0.75)) return Types[d.Of(Types.Length)];
        // a type of its own, with two different sides
        RoadSide Side()
        {
            bool soft = d.Chance(0.3);
            return new()
            {
                Lanes = 1 + d.Of(3), BikeLane = d.Chance(0.3) ? Round(d.To(1, 2.5)) : 0,
                Shoulder = soft && d.Chance(0.7) ? Round(d.To(0.3, 2.5)) : 0, ShoulderSurface = d.Chance(0.5) ? Surface.Gravel : Surface.Grass,
                Kerb = soft ? 0 : Round(d.To(0.1, 0.3)), KerbHeight = Round(d.To(0, 0.2)),
                Verge = !soft && d.Chance(0.4) ? Round(d.To(0.5, 4)) : 0, Pavement = !soft && d.Chance(0.7) ? Round(d.To(1, 5)) : 0,
                EdgeLine = d.Chance(0.3),
            };
        }
        var t = new RoadType
        {
            Id = "own_" + r.Types.Count, Surface = (Surface)d.Of(6), LaneWidth = Round(d.To(2.3, 4)), Median = d.Chance(0.4) ? Round(d.To(0.5, 8)) : 0,
            Right = Side(), Left = d.Chance(0.7) ? Side() : null, CentreLine = (CentreLine)d.Of(4),
        };
        r.Types.Add(t);
        return t.Id;
    }

    private static double Round(double v) => Math.Round(v, 2);

    private static void Node(Recipe r, Dice d, string id, double x, double z, double roundabout = 0.15)
    {
        var n = new Node { Id = id, At = new(Math.Round(x, 3), Math.Round(z, 3)), CornerRadius = d.Chance(0.5) ? 6 : Round(d.To(1, 15)) };
        if (d.Chance(roundabout)) { n.Kind = NodeKind.Roundabout; if (d.Chance(0.7)) n.Roundabout = new() { IslandRadius = Round(d.To(2, 25)), RingWidth = Round(d.To(4, 12)), FlareRadius = Round(d.To(3, 25)) }; }
        else if (d.Chance(0.15)) n.Kind = NodeKind.OpenEnd;
        r.Nodes.Add(n);
    }

    private static void Road(Recipe r, Dice d, string a, string b, double wobble)
    {
        var road = new Road { Id = "r" + r.Roads.Count, From = a, To = b, Type = Type(r, d), Curve = d.Chance(0.5) ? CurveKind.Smooth : CurveKind.Straight, BendRadius = d.Chance(0.6) ? 15 : Round(d.To(0, 60)) };
        P2 p = r.Nodes.First(n => n.Id == a).At, q = r.Nodes.First(n => n.Id == b).At;
        if (P2.Distance(p, q) < 0.6) return;
        int via = d.Chance(0.5) ? 0 : 1 + d.Of(3);
        for (int i = 1; i <= via; i++)
        {
            var m = P2.Lerp(p, q, (double)i / (via + 1));
            road.Via.Add(new(Math.Round(m.X + d.To(-wobble, wobble), 3), Math.Round(m.Z + d.To(-wobble, wobble), 3)));
        }
        r.Roads.Add(road);
    }

    /// <summary>Three to eight roads at any angles, down to a degree apart.</summary>
    private static void Star(Recipe r, Dice d)
    {
        Node(r, d, "c", d.To(-200, 200), d.To(-200, 200), 0.3);
        r.Nodes[0].At = new(Math.Round(r.Nodes[0].At.X, 2), Math.Round(r.Nodes[0].At.Z, 2));
        int n = 3 + d.Of(6);
        double a = d.To(0, 7);
        for (int i = 0; i < n; i++)
        {
            a += d.Chance(0.25) ? d.To(0.02, 0.35) : d.To(0.35, 2 * Math.PI / n * 1.6);
            double l = d.To(5, 90);
            Node(r, d, "e" + i, r.Nodes[0].At.X + Math.Cos(a) * l, r.Nodes[0].At.Z + Math.Sin(a) * l, 0.03);
            if (d.Chance(0.5)) Road(r, d, "c", "e" + i, l * 0.12); else Road(r, d, "e" + i, "c", l * 0.12);
        }
    }

    /// <summary>A crooked grid with missing and diagonal streets.</summary>
    private static void Town(Recipe r, Dice d)
    {
        int w = 2 + d.Of(3), h = 2 + d.Of(3);
        double step = d.To(25, 90), off = step * d.To(0, 0.35);
        for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) Node(r, d, $"n{x}_{z}", x * step + d.To(-off, off), z * step + d.To(-off, off));
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                if (x + 1 < w && d.Chance(0.85)) Road(r, d, $"n{x}_{z}", $"n{x + 1}_{z}", step * 0.1);
                if (z + 1 < h && d.Chance(0.85)) Road(r, d, $"n{x}_{z}", $"n{x}_{z + 1}", step * 0.1);
                if (x + 1 < w && z + 1 < h && d.Chance(0.2)) Road(r, d, $"n{x}_{z}", $"n{x + 1}_{z + 1}", step * 0.1);
            }
        if (r.Roads.Count == 0) Road(r, d, "n0_0", "n1_1", 0);
    }

    /// <summary>Junctions a few metres apart, each with roads of its own.</summary>
    private static void Links(Recipe r, Dice d)
    {
        int n = 2 + d.Of(4);
        double x = 0, z = 0, way = d.To(0, 7);
        for (int i = 0; i < n; i++)
        {
            Node(r, d, "j" + i, x, z, 0.1);
            if (i > 0) Road(r, d, "j" + (i - 1), "j" + i, 1);
            int arms = 1 + d.Of(3);
            for (int k = 0; k < arms; k++)
            {
                double a = d.To(0, 7), l = d.To(15, 70);
                Node(r, d, $"e{i}_{k}", x + Math.Cos(a) * l, z + Math.Sin(a) * l, 0);
                Road(r, d, "j" + i, $"e{i}_{k}", l * 0.1);
            }
            way += d.To(-1, 1);
            double step = d.To(1.5, 30);
            x += Math.Cos(way) * step; z += Math.Sin(way) * step;
        }
    }

    /// <summary>One road that keeps changing its type, its width and its mind; sometimes a closed loop.</summary>
    private static void Line(Recipe r, Dice d)
    {
        int n = 3 + d.Of(6);
        bool loop = d.Chance(0.3);
        double x = 0, z = 0, way = d.To(0, 7);
        for (int i = 0; i < n; i++)
        {
            if (loop) { double a = 2 * Math.PI * i / n, q = d.To(30, 70); x = Math.Cos(a) * q; z = Math.Sin(a) * q; }
            Node(r, d, "p" + i, x, z, 0.05);
            if (i > 0) { if (d.Chance(0.5)) Road(r, d, "p" + (i - 1), "p" + i, 3); else Road(r, d, "p" + i, "p" + (i - 1), 3); }
            way += d.To(-1.2, 1.2);
            double step = d.To(3, 60);
            x += Math.Cos(way) * step; z += Math.Sin(way) * step;
        }
        if (loop) Road(r, d, "p" + (n - 1), "p0", 3);
    }
}
