using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Roadworks.Meshing;
using Roadworks.Recipes;

namespace Roadworks.Export;

/// <summary>
/// Writes a network as Noor Interchange v0.4 files: GLB, a distant GLB, the recipe, the painted lines as data, a picture
/// from above and the manifest (D11).
/// </summary>
public static class RoadFiles
{
    /// <summary>Roadworks' fixed namespace for asset ids: the same recipe name gives the same id everywhere. Never change it.</summary>
    public static readonly Guid Namespace = new("3d0f7c1e-8a54-4f0b-9b7e-61c2a9d4e385");

    /// <summary>Builds the recipe and writes everything; returns the paths. Files with the same names are replaced.</summary>
    public static List<string> Write(Recipe recipe, string folder, DateTimeOffset created, Func<double, double, double>? ground = null)
    {
        Directory.CreateDirectory(folder);
        string name = FileName(recipe.Name);
        var id = IdOf(recipe.Name);
        var near = Roadbuilder.Build(recipe, null, ground);
        var far = Roadbuilder.Build(recipe, BuildOptions.Distant, ground);
        if (near.Triangles == 0) throw new RecipeException("The recipe has no roads, so there is nothing to write.");

        // the origin: bottom centre of everything, on whole metres so that pieces are easy to place
        var all = near.Meshes.SelectMany(m => m.Positions).ToList();
        float low = near.Plan.Height.Count > 0 ? (float)near.Plan.Height.Min() : all.Min(p => p.Y);
        var pivot = new Vector3(MathF.Round((all.Min(p => p.X) + all.Max(p => p.X)) / 2), MathF.Round(low), MathF.Round((all.Min(p => p.Z) + all.Max(p => p.Z)) / 2));

        var files = new List<(string Name, string Role, int? Lod, byte[] Data)>
        {
            (name + ".glb", "model", null, GlbWriter.Write(near.Meshes, name, id, pivot, 0, true)),
            (name + ".lod1.glb", "lod", 1, GlbWriter.Write(far.Meshes, name, id, pivot, 1, false)),
            (name + ".recipe.json", "recipe", null, Encoding.UTF8.GetBytes(RecipeFile.Write(recipe))),
            (name + ".markings.json", "other", null, Markings(near.Markings)),
            (name + ".preview.png", "preview", null, Preview(near)),
        };
        var recipeFile = files.First(f => f.Role == "recipe");
        var manifest = new Dictionary<string, object?>
        {
            ["noor_interchange"] = "0.4",
            ["id"] = id.ToString("D"),
            ["name"] = recipe.Name,
            ["kind"] = "road",
            // Tom's choice; the exchange format's schema does not list the name yet (D11)
            ["generator"] = new { tool = "Roadworks", version = Roadbuilder.Version, determinism = "same_platform" },
            ["recipe"] = new { file = recipeFile.Name, seed = recipe.Seed, sha256 = Sha(recipeFile.Data) },
            ["created"] = created.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["space"] = new { up = "+Y", forward = "+Z", handedness = "right", units = "meters" },
            ["bounds"] = new
            {
                min = new[] { all.Min(p => p.X) - pivot.X, all.Min(p => p.Y) - pivot.Y, all.Min(p => p.Z) - pivot.Z },
                max = new[] { all.Max(p => p.X) - pivot.X, all.Max(p => p.Y) - pivot.Y, all.Max(p => p.Z) - pivot.Z },
            },
            ["files"] = files.Select(f =>
            {
                var e = new Dictionary<string, object> { ["path"] = f.Name, ["role"] = f.Role, ["sha256"] = Sha(f.Data) };
                if (f.Lod is { } l) e["lod"] = l;
                return e;
            }).ToList(),
            ["lods"] = new[] { new { level = 0, triangles = near.Triangles }, new { level = 1, triangles = far.Triangles } },
            ["collision"] = "mesh",
            ["tags"] = new[] { "road" },
            ["license"] = new { spdx = recipe.License ?? "NOASSERTION", author = "Bad Ideas Works", attribution = recipe.Attribution ?? "" },
            ["validation"] = new { gltf_validator = "not_run", errors = 0, warnings = 0 },
            ["roadworks"] = new
            {
                pivot_in_recipe_space = new[] { pivot.X, pivot.Y, pivot.Z },
                road_length = Math.Round(near.RoadLength, 1),
                materials = near.Meshes.Select(m => m.Material).Distinct().ToArray(),
                layers = near.Layers.Select(l => l.Name).ToArray(),
                // where a game has to take its terrain away, [x, z] as in the recipe
                openings = near.Openings.Select(o => o.Select(p => new[] { Math.Round(p.X, 3), Math.Round(p.Z, 3) })),
                remarks = near.Remarks,
            },
        };
        var written = new List<string>();
        foreach (var f in files) Put(f.Name, f.Data);
        // last, so that a manifest never names files that are not there yet
        Put(name + ".noor.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n"));
        return written;

        void Put(string file, byte[] data)
        {
            string path = Path.Combine(folder, file);
            File.WriteAllBytes(path, data);
            written.Add(path);
        }
    }

    private static byte[] Preview(RoadworksResult r)
    {
        var f = TopView.Frame(r);
        double side = Math.Max(f.Width, f.Height);
        return TopView.Draw(r, f.X - (side - f.Width) / 2, f.Z - (side - f.Height) / 2, side, side, side / 512).ToPng();
    }

    private static byte[] Markings(IReadOnlyList<Marking> markings) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        format = "roadworks-markings",
        version = 1,
        space = "recipe", // [x, z] as in the recipe, not moved by the pivot
        lines = markings.Select(m => new
        {
            kind = m.Kind switch { MarkingKind.BikeLane => "bike_lane", _ => m.Kind.ToString().ToLowerInvariant() },
            road = m.Road, width = m.Width, dash = m.Dash, gap = m.Gap,
            path = m.Path.Select(p => new[] { Math.Round(p.X, 3), Math.Round(p.Z, 3) }),
        }),
    });

    private static string FileName(string name)
    {
        var s = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray()).Trim('_');
        return s.Length == 0 ? "roads" : s;
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>A name-based id (UUID version 5), as the exchange format asks.</summary>
    internal static Guid IdOf(string name)
    {
        var hash = SHA1.HashData([.. Namespace.ToByteArray(true), .. Encoding.UTF8.GetBytes(name)]);
        var b = hash[..16];
        b[6] = (byte)((b[6] & 0x0F) | 0x50);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b, true);
    }
}
