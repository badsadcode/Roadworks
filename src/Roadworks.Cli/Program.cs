using System.Diagnostics;
using Roadworks.Export;
using Roadworks.Recipes;

namespace Roadworks.Cli;

public static partial class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "bench") return Bench.Run();
            if (args.Length > 0 && args[0] == "look") return Look(args[1..]);
            if (args.Length > 0 && args[0] == "torture")
            {
                var w = Stopwatch.StartNew();
                var f = Torture.Run(ulong.Parse(args[1]), int.Parse(args[2]), 8, "out/torture");
                foreach (var x in f.Take(40)) Console.WriteLine($"{x.Seed}: {x.What}");
                Console.WriteLine($"{f.Count} of {args[2]} failed, {w.Elapsed.TotalSeconds:0} s");
                return f.Count == 0 ? 0 : 1;
            }
            return 2;
        }
        catch (RecipeException e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    private static int Look(string[] a)
    {
        string dir = a[0];
        Directory.CreateDirectory(dir);
        foreach (var s in Samples.All())
        {
            if (a.Length > 1 && !a[1..].Contains(s.Name)) continue;
            var w = Stopwatch.StartNew();
            try
            {
                var r = Roadbuilder.Build(s.Recipe);
                var ms = w.ElapsedMilliseconds;
                var v = s.View ?? TopView.Frame(r);
                double px = Math.Max(v.Item3, v.Item4) / 900;
                var p = TopView.Draw(r, v.Item1, v.Item2, v.Item3, v.Item4, px);
                File.WriteAllBytes(Path.Combine(dir, s.Name + ".png"), p.ToPng());
                File.WriteAllBytes(Path.Combine(dir, s.Name + "_wires.png"), TopView.Draw(r, v.Item1, v.Item2, v.Item3, v.Item4, px, true).ToPng());
                Console.WriteLine($"{s.Name}: {ms} ms, {r.RoadLength:0} m, surface {r.Meshes.Where(m => !m.Material.StartsWith("mark")).Sum(m => m.Triangles)}, paint {r.Meshes.Where(m => m.Material.StartsWith("mark")).Sum(m => m.Triangles)}, twice {p.CoveredTwice:0.00}");
                foreach (var b in ResultCheck.Check(r).Take(6)) Console.WriteLine("   " + b);
            }
            catch (Exception e) when (e is not RecipeException) { Console.WriteLine($"{s.Name}: {e.GetType().Name} {e.Message} {e.StackTrace?.Split('\n')[0]}"); }
        }
        return 0;
    }
}
