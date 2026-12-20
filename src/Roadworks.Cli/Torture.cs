using Roadworks.Export;
using Roadworks.Recipes;

namespace Roadworks.Cli;

/// <summary>Builds random networks and checks every one; a failing seed is named and drawn.</summary>
public static class Torture
{
    public sealed record Failure(ulong Seed, string What);

    /// <summary>What is wrong with one seed's network, or null.</summary>
    public static string? Try(ulong seed, bool extras = true)
    {
        var recipe = RandomNetworks.Make(seed, extras);
        if (recipe.Roads.Count == 0) return null;
        try
        {
            var deck = RandomNetworks.Deck(seed, recipe);
            var result = Roadbuilder.Build(recipe, deck: deck);
            var bad = ResultCheck.Check(result);
            if (result.Triangles == 0) bad.Add("Nothing was built.");
            bad.AddRange(SenseCheck.Check(recipe, result));
            if (ResultCheck.Fingerprint(result) != ResultCheck.Fingerprint(Roadbuilder.Build(RecipeFile.Parse(RecipeFile.Write(recipe)), deck: deck))) bad.Add("The same recipe gave two different results.");
            bad.AddRange(ResultCheck.Check(Roadbuilder.Build(recipe, BuildOptions.Distant, deck: deck)).Select(b => "Distant version: " + b));
            return bad.Count == 0 ? null : string.Join("; ", bad.Take(4)) + (bad.Count > 4 ? $" and {bad.Count - 4} more" : "");
        }
        catch (Exception e) { return $"{e.GetType().Name}: {e.Message} {e.StackTrace?.Split('\n')[0].Trim()}"; }
    }

    public static List<Failure> Run(ulong from, int count, int threads, string? pictures) =>
        Run(Enumerable.Range(0, count).Select(i => from + (ulong)i).ToList(), threads, pictures);

    public static List<Failure> Run(IReadOnlyList<ulong> seeds, int threads, string? pictures)
    {
        var failures = new List<Failure>();
        Parallel.For(0, seeds.Count, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
        {
            ulong seed = seeds[i];
            if (Try(seed) is not { } what) return;
            lock (failures)
            {
                failures.Add(new(seed, what));
                if (pictures != null && failures.Count <= 20) Draw(seed, pictures);
            }
        });
        return failures.OrderBy(f => f.Seed).ToList();
    }

    /// <summary>The network of a seed as recipe and, when it can be built at all, as picture.</summary>
    public static void Draw(ulong seed, string folder)
    {
        Directory.CreateDirectory(folder);
        var recipe = RandomNetworks.Make(seed);
        File.WriteAllText(Path.Combine(folder, $"seed_{seed}.recipe.json"), RecipeFile.Write(recipe));
        try
        {
            var r = Roadbuilder.Build(recipe, deck: RandomNetworks.Deck(seed, recipe));
            var v = TopView.Frame(r);
            File.WriteAllBytes(Path.Combine(folder, $"seed_{seed}.png"), TopView.Draw(r, v.X, v.Z, v.Width, v.Height, Math.Max(v.Width, v.Height) / 1400).ToPng());
        }
        catch (Exception) { /* no picture of what cannot be built; the recipe is there */ }
    }
}
