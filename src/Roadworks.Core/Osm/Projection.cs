using Roadworks.Geometry;

namespace Roadworks.Osm;

/// <summary>Lambert's conformal conic projection on the WGS 84 ellipsoid: the one Baltic Drive uses, or one fitted to a small area.</summary>
public sealed class Projection
{
    private const double A = 6378137, F = 1 / 298.257223563;
    private static readonly double E = Math.Sqrt(2 * F - F * F);
    private readonly double _n, _c, _rho0, _lon0;

    /// <summary>The projection as a PROJ string, as it goes into a recipe.</summary>
    public string Name { get; }

    private Projection(double lat1, double lat2, double lat0, double lon0)
    {
        Name = FormattableString.Invariant($"+proj=lcc +lat_1={lat1} +lat_2={lat2} +lat_0={lat0} +lon_0={lon0} +ellps=WGS84 +units=m");
        double r = Math.PI / 180;
        double M(double p) => Math.Cos(p) / Math.Sqrt(1 - E * E * Math.Sin(p) * Math.Sin(p));
        double m1 = M(lat1 * r), t1 = T(lat1 * r);
        _n = Math.Abs(lat1 - lat2) < 1e-9 ? Math.Sin(lat1 * r) : Math.Log(m1 / M(lat2 * r)) / Math.Log(t1 / T(lat2 * r));
        _c = m1 / (_n * Math.Pow(t1, _n));
        _rho0 = A * _c * Math.Pow(T(lat0 * r), _n);
        _lon0 = lon0 * r;
    }

    /// <summary>Baltic Drive's and MIST's world projection.</summary>
    public static Projection Baltic { get; } = new(53, 67, 58, 20);

    /// <summary>True to scale around one place.</summary>
    public static Projection Around(double lat, double lon)
    {
        double a = Math.Round(lat, 3), b = Math.Round(lon, 3);
        return new(a, a, a, b);
    }

    private static double T(double p) =>
        Math.Tan(Math.PI / 4 - p / 2) / Math.Pow((1 - E * Math.Sin(p)) / (1 + E * Math.Sin(p)), E / 2);

    /// <summary>Metres east, and metres <b>south</b> (so that north is up in a picture).</summary>
    public P2 ToMetres(double lat, double lon)
    {
        double r = Math.PI / 180, rho = A * _c * Math.Pow(T(lat * r), _n), q = _n * (lon * r - _lon0);
        return new(rho * Math.Sin(q), -(_rho0 - rho * Math.Cos(q)));
    }
}
