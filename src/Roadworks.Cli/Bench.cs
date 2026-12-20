using System.Diagnostics;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>Measures triangles and time. Only meaningful with nothing else running.</summary>
public static class Bench
{
    /// <summary>A crooked town grid: blocks of about 80 by 80 m, boulevards every fifth street, roundabouts here and there.</summary>
    public static Recipe Town(int across)
    {
        var r = new Recipe { Name = $"town_{across}x{across}" };
        for (int z = 0; z < across; z++)
            for (int x = 0; x < across; x++)
                r.Nodes.Add(new Node
                {
                    Id = $"n{x}_{z}", At = new(x * 80 + (x * 37 + z * 91) % 23 - 11, z * 80 + (x * 53 + z * 29) % 19 - 9),
                    Kind = (x * 7 + z * 11) % 23 == 5 ? NodeKind.Roundabout : NodeKind.Auto,
                });
        void Road(string a, string b, int line, int along) => r.Roads.Add(new Road
        {
            Id = a + "_" + b, From = a, To = b,
            Type = line % 5 == 2 ? "boulevard" : (line + along / 3) % 4 == 0 ? "green_street" : line % 2 == 0 ? "urban_street" : "residential_street",
        });
        for (int z = 0; z < across; z++)
            for (int x = 0; x < across; x++)
            {
                if (x + 1 < across) Road($"n{x}_{z}", $"n{x + 1}_{z}", z, x);
                if (z + 1 < across && (x + z) % 7 != 3) Road($"n{x}_{z}", $"n{x}_{z + 1}", x, z);
            }
        return r;
    }

    /// <summary>The time a recipe takes: the middle one of five, after one to warm up.</summary>
    public static int RunFile(string path)
    {
        var recipe = RecipeFile.Load(path);
        var r = Roadbuilder.Build(recipe);
        var times = new List<double>();
        for (int i = 0; i < 5; i++) { var w = Stopwatch.StartNew(); Roadbuilder.Build(recipe); times.Add(w.Elapsed.TotalMilliseconds); }
        times.Sort();
        Console.WriteLine($"{recipe.Name}: {recipe.Roads.Count} roads, {r.RoadLength / 1000:0.0} km, {r.Triangles} triangles, {times[2]:0} ms");
        return 0;
    }

    public static int Run()
    {
        foreach (var type in new[] { "residential_street", "urban_street", "boulevard", "rural_road" })
            foreach (var (name, o) in new[] { ("close", new BuildOptions()), ("distant", BuildOptions.Distant) })
            {
                var r = Roadbuilder.Build(Samples.Straight(type), o);
                int paint = r.Meshes.Where(m => m.Material.StartsWith("marking")).Sum(m => m.Triangles);
                Console.WriteLine($"straight 100 m {type,-20} {name,-8} {r.Plan.Triangles.Count,4} flat + {r.Triangles - paint - r.Plan.Triangles.Count,3} kerb faces and skirts + {paint,3} paint");
            }
        foreach (int n in new[] { 8, 14 })
            foreach (bool hills in new[] { false, true })
            {
                var recipe = Town(n);
                if (hills) recipe.Ground = new() { WaveHeight = 3, WaveLength = 250 };
                foreach (var (name, o) in new[] { ("close", new BuildOptions()), ("distant", BuildOptions.Distant) })
                {
                    Roadbuilder.Build(recipe, o); // warm
                    var times = new List<double>();
                    RoadworksResult r = null!;
                    for (int i = 0; i < 5; i++) { var w = Stopwatch.StartNew(); r = Roadbuilder.Build(recipe, o); times.Add(w.Elapsed.TotalMilliseconds); }
                    times.Sort();
                    int paint = r.Meshes.Where(m => m.Material.StartsWith("marking")).Sum(m => m.Triangles);
                    Console.WriteLine($"town of {recipe.Roads.Count} roads, {r.RoadLength / 1000:0.0} km, {(hills ? "hills" : "flat"),-5} {name,-8} {times[2],6:0} ms, {(r.Triangles - paint) * 100 / r.RoadLength,5:0} triangles + {paint * 100 / r.RoadLength,3:0} paint per 100 m");
                }
            }
        return 0;
    }
}
