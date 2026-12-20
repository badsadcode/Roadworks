using System.Globalization;
using Roadworks.Export;
using Roadworks.Recipes;

namespace Roadworks.Cli;

public static class Program
{
    private const string Help = """
        roadworks: recipes of roads in, game-ready surfaces out

          roadworks build <recipe.json> [--out <folder>]
              writes <name>.glb, <name>.lod1.glb, the recipe, the markings as data, a picture and <name>.noor.json
          roadworks picture <recipe.json> <picture.png> [--frame x,z,width,height] [--pixel metres] [--wires] [--heights game.heights]
              draws it from above; what is covered twice would show red
          roadworks check <recipe.json>
              builds it and says what is wrong with the result, if anything
          roadworks osm <data.osm.json> <recipe.json> [--baltic] [--centre lat,lon]
              makes a recipe from OpenStreetMap data (from Overpass, or cut out with tools/cut_map.py)
          roadworks types
              lists the built-in road types
          roadworks samples <folder>
              writes the sample networks as recipes and pictures
          roadworks random <seed> <recipe.json>
              writes the random network of a seed as a recipe
          roadworks torture <seed,seed,...>
          roadworks torture <first seed> <count> [--threads n]
              builds and checks random networks; failing seeds are printed and drawn in out/torture
          roadworks seams <recipe.json> <game.heights>
              builds with a game's own heights and says where a road onto a bridge is too steep or has a step
          roadworks bench [recipe.json]
              triangles and times; only meaningful with nothing else running
          roadworks pieces <map.osm.json or recipe.json>
              builds a map in pieces of 256 m, several at once: times and how much memory is thrown away
          roadworks prints <folder or map> ...
              a fingerprint of everything that comes out, to see whether a change of the program changed a result

        Exit codes: 0 fine, 1 something is wrong with the recipe or the result, 2 wrong use.
        """;

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var words = new List<string>();
        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) { words.Add(args[i]); continue; }
            if (args[i] is "--wires" or "--help" or "--baltic") options[args[i]] = "";
            else if (args[i] is "--out" or "--frame" or "--pixel" or "--centre" or "--threads" or "--heights" && i + 1 < args.Length) options[args[i]] = args[++i];
            else return Wrong($"Unknown option or missing value: {args[i]}");
        }
        try
        {
            switch (words.Count > 0 && !options.ContainsKey("--help") ? words[0] : "help", words.Count - 1)
            {
                case ("build", 1): return Build(words[1], options.GetValueOrDefault("--out", "out"));
                case ("picture", 2): return Picture(words[1], words[2], options);
                case ("check", 1): return Check(words[1]);
                case ("osm", 2):
                {
                    (double, double)? centre = options.TryGetValue("--centre", out string? c) && c.Split(',') is [var lat, var lon] ? (double.Parse(lat), double.Parse(lon)) : null;
                    var recipe = Osm.OsmImport.Read(File.ReadAllText(words[1]), Path.GetFileName(words[2]).Replace(".recipe.json", ""), options.ContainsKey("--baltic") ? Osm.Projection.Baltic : null, centre);
                    File.WriteAllText(words[2], RecipeFile.Write(recipe));
                    Console.WriteLine($"{recipe.Roads.Count} roads of {recipe.Types.Count} kinds, {recipe.Nodes.Count(n => n.Kind == NodeKind.Roundabout)} roundabouts, {recipe.Areas.Count} areas, {recipe.Crossings.Count} crossings, {recipe.Tracks.Count} pieces of tram track");
                    return 0;
                }
                case ("types", 0):
                    foreach (var t in RoadTypes.All) Console.WriteLine($"{t.Id,-20} {t.Name}, {t.Half * 2:0.0} m between the edges, {t.Surface.ToString().ToLowerInvariant()}");
                    return 0;
                case ("samples", 1): return WriteSamples(words[1]);
                case ("random", 2):
                    File.WriteAllText(words[2], RecipeFile.Write(RandomNetworks.Make(ulong.Parse(words[1]))));
                    return 0;
                case ("torture", 1):
                {
                    var bad = Torture.Run(words[1].Split(',').Select(ulong.Parse).ToList(), 8, null);
                    foreach (var f in bad) Console.WriteLine($"seed {f.Seed}: {f.What}");
                    Console.WriteLine($"{bad.Count} failed");
                    return bad.Count == 0 ? 0 : 1;
                }
                case ("torture", 2): return Torment(ulong.Parse(words[1]), int.Parse(words[2]), int.Parse(options.GetValueOrDefault("--threads", "8")));
                case ("seams", 2): SeamCheck.Print(RecipeFile.Load(words[1]), new HeightFile(words[2]), 0.12); return 0;
                case ("bench", 0): return Bench.Run();
                case ("bench", 1): return Bench.RunFile(words[1]);
                case ("pieces", 1): return Pieces.Print(words[1]);
                case ("prints", > 0): return Pieces.Prints(words.Skip(1).ToArray());
                case ("help", _): Console.WriteLine(Help); return words.Count > 0 || options.Count > 0 ? 0 : 2;
                default: return Wrong("Unknown command, or the wrong number of words after it.");
            }
        }
        catch (RecipeException e) { Console.Error.WriteLine(e.Message); return 1; }
        catch (IOException e) { Console.Error.WriteLine(e.Message); return 1; }
        catch (FormatException e) { return Wrong(e.Message); }
    }

    private static int Wrong(string what)
    {
        Console.Error.WriteLine(what + " Try: roadworks help");
        return 2;
    }

    private static int Build(string path, string folder)
    {
        foreach (string f in RoadFiles.Write(RecipeFile.Load(path), folder, DateTimeOffset.UtcNow)) Console.WriteLine(f);
        return 0;
    }

    private static int Picture(string path, string picture, Dictionary<string, string> options)
    {
        var heights = options.TryGetValue("--heights", out string? file) ? new HeightFile(file) : null;
        var r = Roadbuilder.Build(RecipeFile.Load(path), null, heights == null ? null : heights.Ground, heights == null ? null : heights.Deck);
        var f = TopView.Frame(r);
        if (options.TryGetValue("--frame", out string? text))
        {
            var n = text.Split(',').Select(double.Parse).ToArray();
            if (n.Length != 4 || n[2] <= 0 || n[3] <= 0) return Wrong("--frame wants x,z,width,height.");
            f = (n[0], n[1], n[2], n[3]);
        }
        double pixel = options.TryGetValue("--pixel", out text) ? double.Parse(text) : Math.Max(f.Width, f.Height) / 1600;
        if (!(pixel > 0) || f.Width / pixel > 12000 || f.Height / pixel > 12000) return Wrong("That picture would be too large.");
        var p = TopView.Draw(r, f.X, f.Z, f.Width, f.Height, pixel, options.ContainsKey("--wires"), Math.Max(f.Width, f.Height) / pixel > 4000 ? 1 : 3);
        File.WriteAllBytes(picture, p.ToPng());
        Console.WriteLine($"{r.RoadLength:0} m of road, {r.Triangles} triangles, {p.CoveredTwice:0.00} m2 covered twice");
        return 0;
    }

    private static int Check(string path)
    {
        var r = Roadbuilder.Build(RecipeFile.Load(path));
        foreach (string s in r.Remarks) Console.WriteLine("remark: " + s);
        Console.WriteLine("fingerprint " + ResultCheck.Fingerprint(r));
        var bad = ResultCheck.Check(r);
        foreach (string s in bad) Console.WriteLine("wrong: " + s);
        Console.WriteLine($"{r.RoadLength:0} m of road, {r.Triangles} triangles, {(bad.Count == 0 ? "nothing wrong" : bad.Count + " things wrong")}");
        return bad.Count == 0 ? 0 : 1;
    }

    private static int WriteSamples(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var s in Samples.All())
        {
            File.WriteAllText(Path.Combine(folder, s.Name + ".recipe.json"), RecipeFile.Write(s.Recipe));
            var r = Roadbuilder.Build(s.Recipe);
            var v = s.View ?? TopView.Frame(r);
            double pixel = Math.Max(v.Item3, v.Item4) / 900;
            var p = TopView.Draw(r, v.Item1, v.Item2, v.Item3, v.Item4, pixel);
            File.WriteAllBytes(Path.Combine(folder, s.Name + ".png"), p.ToPng());
            File.WriteAllBytes(Path.Combine(folder, s.Name + "_wires.png"), TopView.Draw(r, v.Item1, v.Item2, v.Item3, v.Item4, pixel, true).ToPng());
            var bad = ResultCheck.Check(r);
            Console.WriteLine($"{s.Name,-16} {r.RoadLength,5:0} m, {r.Triangles,5} triangles, {p.CoveredTwice:0.00} m2 covered twice, {(bad.Count == 0 ? "nothing wrong" : string.Join("; ", bad.Take(3)))}");
        }
        return 0;
    }

    private static int Torment(ulong from, int count, int threads)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var failures = Torture.Run(from, count, threads, Path.Combine("out", "torture"));
        foreach (var f in failures.Take(40)) Console.WriteLine($"seed {f.Seed}: {f.What}");
        Console.WriteLine($"{count - failures.Count} of {count} random networks are fine ({clock.Elapsed.TotalSeconds:0} s)");
        return failures.Count == 0 ? 0 : 1;
    }
}
