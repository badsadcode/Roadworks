using System.Numerics;
using Roadworks.Meshing;
using Roadworks.Planning;

namespace Roadworks.Export;

/// <summary>
/// Draws the finished meshes straight from above (+X right, +Z down). What two surfaces cover shows red, as in the
/// reference pictures of NoorRoads; a gap would show the background.
/// </summary>
public static class TopView
{
    public sealed record Picture(int Width, int Height, byte[] Rgb, double CoveredTwice)
    {
        public byte[] ToPng() => Png.Write(Width, Height, Rgb);
    }

    public static (double X, double Z, double Width, double Height) Frame(RoadworksResult r, double margin = 4)
    {
        var all = r.Meshes.SelectMany(m => m.Positions).ToList();
        if (all.Count == 0) return (0, 0, 10, 10);
        double x0 = all.Min(p => p.X) - margin, x1 = all.Max(p => p.X) + margin;
        double z0 = all.Min(p => p.Z) - margin, z1 = all.Max(p => p.Z) + margin;
        return (x0, z0, x1 - x0, z1 - z0);
    }

    /// <param name="wires">Draws the triangles' edges too.</param>
    /// <param name="smooth">Samples per pixel in each direction.</param>
    public static Picture Draw(RoadworksResult r, double x0, double z0, double width, double height, double metresPerPixel, bool wires = false, int smooth = 3)
    {
        int s = smooth, w = Math.Max(1, (int)Math.Round(width / metresPerPixel)), h = Math.Max(1, (int)Math.Round(height / metresPerPixel));
        double px = metresPerPixel / s;
        int W = w * s, H = h * s;
        var col = new byte[W * H * 3];
        var top = new short[W * H];
        for (int i = 0; i < W * H; i++) { col[i * 3] = 46; col[i * 3 + 1] = 62; col[i * 3 + 2] = 48; }
        long twice = 0;
        // from the lowest layer up: tunnels, cuttings, the ground, bridges. Only within one layer is covering twice a fault
        static int Order(BuiltLayer l) => l.Kind switch { LayerKind.Tunnel => 0, LayerKind.Trench => 1, LayerKind.Ground => 2, _ => 3 };
        string layer = "";
        foreach (var m in r.Layers.OrderBy(Order).SelectMany(l => l.Meshes.OrderBy(m => m.Material.StartsWith("marking"))))
        {
            if (m.Layer != layer) { layer = m.Layer; for (int i = 0; i < top.Length; i++) if (top[i] == 1) top[i] = 0; }
            if (m.Material is "bridge_concrete" or "tunnel_concrete") continue; // undersides, walls and piers: hidden from above
            bool paint = m.Material.StartsWith("marking");
            var c = Palette.Of(m.Material);
            for (int i = 0; i < m.Indices.Count; i += 3)
            {
                Vector3 a = m.Positions[m.Indices[i]], b = m.Positions[m.Indices[i + 1]], d = m.Positions[m.Indices[i + 2]];
                double area = ((double)b.X - a.X) * ((double)d.Z - a.Z) - ((double)b.Z - a.Z) * ((double)d.X - a.X);
                if (area > -1e-7) continue; // walls have no area from above
                // a little light from the north-west, so that slopes show
                var n = Vector3.Normalize(Vector3.Cross(b - a, d - a));
                float light = Math.Clamp(1 + (Vector3.Dot(n, Vector3.Normalize(new(-1, 2.2f, -1))) - 0.841f) * 1.6f, 0.6f, 1.3f);
                int u0 = Math.Max(0, (int)((Min(a.X, b.X, d.X) - x0) / px)), u1 = Math.Min(W - 1, (int)((Max(a.X, b.X, d.X) - x0) / px) + 1);
                int v0 = Math.Max(0, (int)((Min(a.Z, b.Z, d.Z) - z0) / px)), v1 = Math.Min(H - 1, (int)((Max(a.Z, b.Z, d.Z) - z0) / px) + 1);
                for (int v = v0; v <= v1; v++)
                    for (int u = u0; u <= u1; u++)
                    {
                        double x = x0 + (u + .5) * px, z = z0 + (v + .5) * px;
                        double e1 = (((double)b.X - a.X) * (z - a.Z) - ((double)b.Z - a.Z) * (x - a.X)) / area;
                        double e2 = (((double)d.X - b.X) * (z - b.Z) - ((double)d.Z - b.Z) * (x - b.X)) / area;
                        double e3 = 1 - e1 - e2;
                        if (e1 < 0 || e2 < 0 || e3 < 0) continue;
                        int k = v * W + u;
                        // a spot exactly on a shared edge belongs to both sides; only real overlap counts
                        bool inside = e1 > 1e-6 && e2 > 1e-6 && e3 > 1e-6;
                        if (!paint && inside && top[k] == 1) { twice++; top[k] = 2; col[k * 3] = 240; col[k * 3 + 1] = 60; col[k * 3 + 2] = 50; continue; }
                        if (top[k] == 2) continue;
                        if (!paint && inside) top[k] = 1;
                        col[k * 3] = Shade(c.R); col[k * 3 + 1] = Shade(c.G); col[k * 3 + 2] = Shade(c.B);
                    }
                byte Shade(byte q) => (byte)Math.Clamp(q * light, 0, 255);
            }
        }
        if (wires)
            foreach (var m in r.Meshes)
                for (int i = 0; i < m.Indices.Count; i += 3)
                    for (int k = 0; k < 3; k++) Wire(m.Positions[m.Indices[i + k]], m.Positions[m.Indices[i + (k + 1) % 3]]);
        var small = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int j = 0; j < s; j++) for (int i = 0; i < s; i++) sum += col[((y * s + j) * W + x * s + i) * 3 + c];
                    small[(y * w + x) * 3 + c] = (byte)((sum + s * s / 2) / (s * s));
                }
        return new(w, h, small, twice * px * px);

        void Wire(Vector3 a, Vector3 b)
        {
            double ax = (a.X - x0) / px, az = (a.Z - z0) / px, bx = (b.X - x0) / px, bz = (b.Z - z0) / px;
            int n = (int)Math.Min(20000, Math.Ceiling(Math.Max(Math.Abs(bx - ax), Math.Abs(bz - az))));
            for (int i = 0; i <= n; i++)
            {
                double t = n == 0 ? 0 : (double)i / n;
                int u = (int)(ax + (bx - ax) * t), v = (int)(az + (bz - az) * t);
                for (int j = 0; j < Math.Max(1, s - 1); j++) for (int q = 0; q < Math.Max(1, s - 1); q++)
                    if (u + q >= 0 && v + j >= 0 && u + q < W && v + j < H) { int k = ((v + j) * W + u + q) * 3; col[k] = 250; col[k + 1] = 200; col[k + 2] = 90; }
            }
        }
        static float Min(float a, float b, float c) => Math.Min(a, Math.Min(b, c));
        static float Max(float a, float b, float c) => Math.Max(a, Math.Max(b, c));
    }
}
