using Unity.Mathematics;

/// <summary>Finding gentle ground on a <see cref="MoonSurface"/> for a base or a delivery zone. Directions are unit vectors in body axes.</summary>
public static class SurfaceSite
{
    /// <summary>The unit direction <paramref name="east"/> and <paramref name="north"/> metres from another.</summary>
    public static double3 Offset(MoonSurface surface, double3 dir, double east, double north)
    {
        double3 e = math.normalize(math.cross(math.abs(dir.y) < 0.99 ? new double3(0, 1, 0) : new double3(0, 0, 1), dir));
        double3 n = math.cross(dir, e);
        return math.normalize(dir * surface.Body.radius + e * east + n * north);
    }

    /// <summary>The steepest slope at the centre and on two circles around it, degrees; stops early once over <paramref name="limit"/>.</summary>
    public static double Steepest(MoonSurface surface, double3 centre, double radius, double limit)
    {
        double steepest = Slope(surface, centre);
        for (int c = 1; c <= 2; c++)
            for (int k = 0; k < 12 && steepest <= limit; k++)
            {
                double a = 2 * math.PI * k / 12, r = 0.5 * c * radius;
                steepest = math.max(steepest, Slope(surface, Offset(surface, centre, r * math.cos(a), r * math.sin(a))));
            }
        return steepest;
    }

    /// <summary>Ground slope at a direction, degrees, from heights 2 m apart.</summary>
    public static double Slope(MoonSurface surface, double3 dir)
    {
        const double d = 2;
        double h = math.length(surface.Ground(dir));
        double east = math.length(surface.Ground(Offset(surface, dir, d, 0))) - h;
        double north = math.length(surface.Ground(Offset(surface, dir, 0, d))) - h;
        return math.degrees(math.atan(math.sqrt(east * east + north * north) / d));
    }

    /// <summary>The ground's normal at a direction, from triangle heights <paramref name="span"/> metres to each side.</summary>
    public static double3 Normal(MoonSurface surface, double3 dir, double span)
    {
        double3 e = surface.Ground(Offset(surface, dir, span, 0)) - surface.Ground(Offset(surface, dir, -span, 0));
        double3 n = surface.Ground(Offset(surface, dir, 0, span)) - surface.Ground(Offset(surface, dir, 0, -span));
        double3 up = math.normalize(math.cross(e, n));
        return math.dot(up, dir) < 0 ? -up : up;
    }
}
