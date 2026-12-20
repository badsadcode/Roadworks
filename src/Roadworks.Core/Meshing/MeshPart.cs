using System.Numerics;

namespace Roadworks.Meshing;

/// <summary>
/// Triangles of one material. Positions in metres, +Y up, right-handed; triangles are counter-clockwise seen from their
/// front, as glTF and most engines want. <see cref="Uv"/> is in metres on the ground (along the wall for kerb faces), so a
/// texture's size is set in the material. On "track_gravel" it is (metres to the right of the track's middle, metres along
/// the track), so that a texture can draw sleepers.
/// </summary>
public sealed class MeshPart(string material, string layer = "ground")
{
    public string Material { get; } = material;
    /// <summary>"ground", or the bridge, cutting or tunnel it belongs to, e.g. "bridge_1": a game can hide a bridge that covers the player.</summary>
    public string Layer { get; } = layer;
    /// <summary>Whether it is painted or laid on the surface (lines, rails) instead of being part of it.</summary>
    public bool Laid => Material == "rail" || Material.StartsWith("marking");
    public List<Vector3> Positions { get; } = [];
    public List<Vector3> Normals { get; } = [];
    public List<Vector2> Uv { get; } = [];
    public List<int> Indices { get; } = [];
    public int Triangles => Indices.Count / 3;
    internal void Add(int a, int b, int c) { Indices.Add(a); Indices.Add(b); Indices.Add(c); }
}

/// <summary>Colours for materials, for files and pictures; games put their own textures on the material's name.</summary>
public static class Palette
{
    public static (byte R, byte G, byte B) Of(string material)
    {
        if (material == "kerb") return (150, 153, 156);
        if (material == "marking_white") return (235, 235, 230);
        if (material == "rail") return (205, 208, 214);
        if (material == "parapet") return (190, 188, 180);
        if (material == "bridge_concrete") return (140, 140, 136);
        if (material == "tunnel_concrete") return (112, 112, 110);
        int cut = material.LastIndexOf('_');
        string kind = material[..cut], surface = material[(cut + 1)..];
        if (kind == "bike_lane") return (126, 74, 66);
        if (kind is "island" or "median" && surface == "grass") return (80, 130, 70);
        if (kind == "track") return surface switch { "grass" => (104, 132, 72), "paving" => (166, 156, 140), _ => (128, 112, 98) };
        if (kind == "verge") return (84, 118, 70);
        if (kind == "green") return (74, 112, 64);
        if (kind == "square" && surface == "paving") return (188, 178, 160);
        if (kind == "car_park" && surface == "asphalt") return (82, 85, 93);
        return surface switch
        {
            "asphalt" => kind == "shoulder" ? ((byte)88, (byte)91, (byte)99) : ((byte)70, (byte)74, (byte)84),
            "concrete" => (132, 136, 140),
            "cobble" => (104, 98, 96),
            "paving" => kind == "carriageway" ? ((byte)150, (byte)142, (byte)130) : ((byte)176, (byte)181, (byte)187),
            "gravel" => (140, 125, 105),
            "dirt" => (118, 94, 70),
            _ => (92, 112, 74),
        };
    }
}
