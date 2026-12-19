using System.Numerics;
using System.Text.Json;
using Roadworks.Meshing;

namespace Roadworks.Export;

/// <summary>
/// glTF 2.0 binary (.glb), written by hand like Tecton's, so nothing has to come along for it. One root node, one mesh
/// node per material, and in the close-up file the same surface as one collision node.
/// </summary>
public static class GlbWriter
{
    private const int Float = 5126, UnsignedInt = 5125, UnsignedShort = 5123, Vertices = 34962, Elements = 34963;

    /// <param name="parts">The meshes of a <see cref="RoadworksResult"/>.</param>
    /// <param name="name">Name of the root node.</param>
    /// <param name="id">The asset's lasting identity.</param>
    /// <param name="pivot">Taken off every position; the file's origin.</param>
    /// <param name="lod">Which level of detail this is, 0 for close up.</param>
    /// <param name="collision">Whether to add the collision node.</param>
    public static byte[] Write(IReadOnlyList<MeshPart> parts, string name, Guid id, Vector3 pivot, int lod, bool collision)
    {
        var bin = new MemoryStream();
        var views = new List<object>();
        var accessors = new List<object>();
        var meshes = new List<object>();
        var materials = new List<object>();
        var nodes = new List<object> { new() }; // the root, filled in at the end

        int View(byte[] data, int target)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            views.Add(new { buffer = 0, byteOffset = (int)bin.Length, byteLength = data.Length, target });
            bin.Write(data);
            return views.Count - 1;
        }
        int Floats(IEnumerable<float> values, int count, string type, float[]? min = null, float[]? max = null)
        {
            var all = values.ToArray();
            var bytes = new byte[all.Length * 4];
            Buffer.BlockCopy(all, 0, bytes, 0, bytes.Length);
            int view = View(bytes, Vertices);
            accessors.Add(min == null ? new { bufferView = view, componentType = Float, count, type } : new { bufferView = view, componentType = Float, count, type, min, max });
            return accessors.Count - 1;
        }
        int Positions(IReadOnlyList<Vector3> p)
        {
            var moved = p.Select(q => q - pivot).ToList();
            return Floats(moved.SelectMany(q => new[] { q.X, q.Y, q.Z }), p.Count, "VEC3",
                [moved.Min(q => q.X), moved.Min(q => q.Y), moved.Min(q => q.Z)], [moved.Max(q => q.X), moved.Max(q => q.Y), moved.Max(q => q.Z)]);
        }
        int Indices(IReadOnlyList<int> index, int vertices)
        {
            bool small = vertices < 65535;
            var bytes = new byte[index.Count * (small ? 2 : 4)];
            for (int i = 0; i < index.Count; i++)
                if (small) BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (ushort)index[i]);
                else BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), (uint)index[i]);
            accessors.Add(new { bufferView = View(bytes, Elements), componentType = small ? UnsignedShort : UnsignedInt, count = index.Count, type = "SCALAR" });
            return accessors.Count - 1;
        }

        var known = new Dictionary<string, int>();
        foreach (var part in parts)
        {
            var c = Palette.Of(part.Material);
            string node = part.Layer == "ground" ? part.Material : part.Layer + "." + part.Material;
            if (!known.TryGetValue(part.Material, out int material))
            {
                known[part.Material] = material = materials.Count;
                materials.Add(new { name = part.Material, pbrMetallicRoughness = new { baseColorFactor = new[] { Linear(c.R), Linear(c.G), Linear(c.B), 1f }, metallicFactor = 0f, roughnessFactor = 0.9f } });
            }
            meshes.Add(new
            {
                name = node,
                primitives = new[]
                {
                    new
                    {
                        attributes = new Dictionary<string, int>
                        {
                            ["POSITION"] = Positions(part.Positions),
                            ["NORMAL"] = Floats(part.Normals.SelectMany(n => new[] { n.X, n.Y, n.Z }), part.Normals.Count, "VEC3"),
                            ["TEXCOORD_0"] = Floats(part.Uv.SelectMany(u => new[] { u.X, u.Y }), part.Uv.Count, "VEC2"),
                        },
                        indices = Indices(part.Indices, part.Positions.Count),
                        material,
                    },
                },
            });
            nodes.Add(new { name = node, mesh = meshes.Count - 1, extras = Noor(new() { ["part"] = "detail", ["props"] = new { ground = part.Material, layer = part.Layer } }) });
        }
        if (collision)
        {
            var positions = new List<Vector3>();
            var index = new List<int>();
            var seen = new Dictionary<Vector3, int>();
            foreach (var part in parts.Where(p => !p.Material.StartsWith("marking")))
                foreach (int i in part.Indices)
                {
                    var p = part.Positions[i];
                    if (!seen.TryGetValue(p, out int at)) { seen[p] = at = positions.Count; positions.Add(p); }
                    index.Add(at);
                }
            meshes.Add(new { name = "Roads-colonly", primitives = new[] { new { attributes = new Dictionary<string, int> { ["POSITION"] = Positions(positions) }, indices = Indices(index, positions.Count) } } });
            nodes.Add(new { name = "Roads-colonly", mesh = meshes.Count - 1, extras = Noor(new() { ["collision"] = "mesh" }) });
        }
        nodes[0] = new
        {
            name,
            children = Enumerable.Range(1, nodes.Count - 1).ToArray(),
            extras = Noor(new() { ["id"] = id.ToString("D"), ["kind"] = "road", ["lod"] = lod, ["props"] = new { pivot_in_recipe_space = new[] { pivot.X, pivot.Y, pivot.Z } } }),
        };

        while (bin.Length % 4 != 0) bin.WriteByte(0);
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0", generator = "Roadworks " + Roadbuilder.Version },
            scene = 0,
            scenes = new[] { new { name, nodes = new[] { 0 } } },
            nodes, meshes, materials, accessors,
            bufferViews = views,
            buffers = new[] { new { byteLength = (int)bin.Length } },
        });
        int pad = (4 - json.Length % 4) % 4;
        using var o = new MemoryStream();
        using var w = new BinaryWriter(o);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + json.Length + pad + 8 + bin.Length));
        w.Write((uint)(json.Length + pad)); w.Write(0x4E4F534Au); w.Write(json);
        for (int i = 0; i < pad; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.ToArray());
        w.Flush();
        return o.ToArray();
    }

    private static float Linear(byte v)
    {
        double c = v / 255.0;
        return (float)Math.Round(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4), 4);
    }

    private static object Noor(Dictionary<string, object> fields)
    {
        var block = new Dictionary<string, object> { ["v"] = 1 };
        foreach (var (k, v) in fields) block[k] = v;
        return new { noor = block };
    }
}
