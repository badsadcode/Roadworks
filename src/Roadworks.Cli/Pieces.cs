using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Roadworks.Geometry;
using Roadworks.Osm;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>
/// What a game does that builds a whole country while it is played: a large map in pieces of 256 m, several at once.
/// Says how long that takes and how much memory it throws away, because the game stops while that is cleared up.
/// </summary>
public static class Pieces
{
    /// <summary>Squares of a map around its origin; every road that comes within 60 m of a square is in it, whole.</summary>
    public static List<Recipe> Of(Recipe map, double size = 256, int across = 4, double margin = 60)
    {
        var pieces = new List<Recipe>();
        for (int x = -across / 2; x < across - across / 2; x++)
            for (int z = -across / 2; z < across - across / 2; z++)
                if (Crop(map, new P2(x * size - margin, z * size - margin), new P2((x + 1) * size + margin, (z + 1) * size + margin)) is { Roads.Count: > 0 } r) pieces.Add(r);
        return pieces;
    }

    private static Recipe Copy(Recipe r) => RecipeFile.Parse(RecipeFile.Write(r));

    private static Recipe Crop(Recipe map, P2 min, P2 max)
    {
        var r = new Recipe { Name = "piece", Place = map.Place, Types = map.Types };
        bool Near(P2 a, P2 b) => Math.Min(a.X, b.X) <= max.X && Math.Max(a.X, b.X) >= min.X && Math.Min(a.Z, b.Z) <= max.Z && Math.Max(a.Z, b.Z) >= min.Z;
        bool Box(IEnumerable<P2> p) => Near(new P2(p.Min(q => q.X), p.Min(q => q.Z)), new P2(p.Max(q => q.X), p.Max(q => q.Z)));
        var at = map.Nodes.ToDictionary(n => n.Id);
        var used = new SortedDictionary<string, Node>(StringComparer.Ordinal);
        foreach (var road in map.Roads)
        {
            P2[] line = [at[road.From].At, .. road.Via, at[road.To].At];
            if (!Enumerable.Range(0, line.Length - 1).Any(i => Near(line[i], line[i + 1]))) continue;
            r.Roads.Add(road);
            foreach (string n in new[] { road.From, road.To }) used[n] = at[n];
        }
        r.Nodes = [.. used.Values];
        r.Areas = map.Areas.Where(a => Box(a.Outline)).ToList();
        r.Tracks = map.Tracks.Where(t => Box(t.Points)).ToList();
        r.Crossings = map.Crossings.Where(c => Near(c.At, c.At)).ToList();
        return Copy(r);
    }

    /// <summary>One run over all pieces, so many at once.</summary>
    public sealed record Run(int AtOnce, double Seconds, double SecondsEach, double MegabytesEach, int Gen0, int Gen2, double Paused);

    public static Run Measure(List<Recipe> pieces, int atOnce, bool hills = false)
    {
        // building puts things in order in the recipe itself, so everyone gets a fresh one
        var work = pieces.Select(Copy).ToList();
        GC.Collect();
        long bytes = GC.GetTotalAllocatedBytes(true);
        int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
        var paused = GC.GetTotalPauseDuration();
        var clock = Stopwatch.StartNew();
        var each = new double[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = atOnce }, i =>
        {
            var own = Stopwatch.StartNew();
            Roadbuilder.Build(work[i], null, hills ? Hills : null);
            each[i] = own.Elapsed.TotalSeconds;
        });
        double seconds = clock.Elapsed.TotalSeconds;
        return new(atOnce, seconds, each.Average(), (GC.GetTotalAllocatedBytes(true) - bytes) / 1e6 / work.Count,
            GC.CollectionCount(0) - gen0, GC.CollectionCount(2) - gen2, (GC.GetTotalPauseDuration() - paused).TotalSeconds);
    }

    private static double Hills(double x, double z) => Math.Sin(x / 90) * 2 + Math.Cos(z / 70) * 2;

    public static int Print(string map)
    {
        var pieces = Read(map);
        Console.WriteLine($"{pieces.Count} pieces of 256 m, {pieces.Average(p => p.Roads.Count):0} roads each; .NET {Environment.Version}, {Environment.ProcessorCount} threads, {(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")} garbage collector");
        long before = GC.GetTotalMemory(true);
        foreach (var p in pieces) { Roadbuilder.Build(Copy(p)); Roadbuilder.Build(Copy(p)); } // warm
        Console.WriteLine("ground  at once   all      each    MB each  gen0  gen2  paused   times one at a time");
        foreach (bool hills in new[] { false, true })
        {
            double alone = 0;
            foreach (int n in new[] { 1, 2, 4, 8, 16 })
            {
                var r = new[] { Measure(pieces, n, hills), Measure(pieces, n, hills), Measure(pieces, n, hills) }.OrderBy(r => r.Seconds).ElementAt(1);
                if (n == 1) alone = r.Seconds;
                Console.WriteLine($"{(hills ? "hills" : "flat"),-6} {n,5} {r.Seconds,8:0.00} s {r.SecondsEach,6:0.00} s {r.MegabytesEach,8:0} {r.Gen0,6} {r.Gen2,5} {r.Paused,6:0.00} s {alone / r.Seconds,8:0.0}");
            }
        }
        Console.WriteLine($"{(GC.GetTotalMemory(true) - before) / 1e6:0} MB kept, to be used again");
        Roadbuilder.ForgetMemory();
        Console.WriteLine($"{(GC.GetTotalMemory(true) - before) / 1e6:0} MB after ForgetMemory");
        return 0;
    }

    public static List<Recipe> Read(string map) => Of(map.EndsWith(".recipe.json") ? RecipeFile.Load(map) : OsmImport.Read(File.ReadAllText(map), "map", Projection.Baltic));

    /// <summary>One line for each recipe in a folder and each piece of a map (and for 5+3: the random networks 5, 6, 7): a fingerprint of absolutely everything that comes out.</summary>
    public static int Prints(string[] from)
    {
        var work = from.SelectMany(f => f.Split('+') is [var seed, var count] && ulong.TryParse(seed, out ulong first)
            ? Enumerable.Range(0, int.Parse(count)).Select(i => (Name: $"seed {first + (ulong)i}", Recipe: RandomNetworks.Make(first + (ulong)i)))
            : Directory.Exists(f)
            ? Directory.GetFiles(f, "*.recipe.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(p => (Name: p, Recipe: RecipeFile.Load(p)))
            : Read(f).Select((p, i) => (Name: $"{f} {i}", Recipe: p))).ToList();
        var lines = new string[work.Count];
        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
        {
            var (name, recipe) = work[n];
            foreach (var (how, options, hills) in new[] { ("close", (BuildOptions?)null, false), ("hills", null, true), ("distant", BuildOptions.Distant, false) })
            {
                string print;
                try { print = Everything(Roadbuilder.Build(Copy(recipe), options, hills ? Hills : null)); }
                catch (Exception e) { print = e.Message; }
                lines[n] += $"{name} {how} {print}\n";
            }
        });
        foreach (string l in lines) Console.Write(l);
        return 0;
    }

    private static string Everything(RoadworksResult r)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Text(string s) => hash.AppendData(Encoding.UTF8.GetBytes(s + "\n"));
        void Many<T>(IEnumerable<T> v) where T : unmanaged => hash.AppendData(MemoryMarshal.AsBytes(v.ToArray().AsSpan()));
        foreach (var m in r.Meshes) { Text(m.Layer + m.Material); Many(m.Positions); Many(m.Normals); Many(m.Uv); Many(m.Indices); }
        foreach (var l in r.Layers) { Text(l.Name); Many(l.Plan.Vertices); Many(l.Plan.Height); Many(l.Plan.Lift); Many(l.Plan.Across); foreach (var o in l.Plan.Owner) Many([(int)o.Kind, (int)o.Surface, o.Track]); }
        foreach (var m in r.Markings) { Text((m with { Path = [] }).ToString()); Many(m.Path); }
        foreach (string s in r.Remarks) Text(s);
        foreach (var o in r.Openings) Many(o);
        return Convert.ToHexString(hash.GetHashAndReset())[..24];
    }
}
