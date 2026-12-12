using System;
using UnityEngine;

/// <summary>
/// Double precision unit quaternion for rotating <see cref="Vector3D"/> values without
/// rounding them to float. Same conventions as UnityEngine.Quaternion.
/// </summary>
[Serializable]
public struct QuaternionD : IEquatable<QuaternionD>
{
    public double x, y, z, w;

    public QuaternionD(double x, double y, double z, double w)
    {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    public QuaternionD(Quaternion q) : this(q.x, q.y, q.z, q.w)
    {
        this = Normalized(this);
    }

    public static QuaternionD identity => new(0, 0, 0, 1);

    public readonly QuaternionD inverse => new(-x, -y, -z, w);

    public static QuaternionD operator *(QuaternionD a, QuaternionD b) => new(
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
        a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

    public static Vector3D operator *(QuaternionD q, Vector3D v)
    {
        // v' = v + 2w(u x v) + 2 u x (u x v), u = (x, y, z)
        var u = new Vector3D(q.x, q.y, q.z);
        Vector3D t = 2.0 * Vector3D.Cross(u, v);
        return v + q.w * t + Vector3D.Cross(u, t);
    }

    public static QuaternionD AngleAxis(double radians, Vector3D axis)
    {
        Vector3D n = axis.normalized;
        double s = Math.Sin(radians * 0.5);
        return new QuaternionD(n.x * s, n.y * s, n.z * s, Math.Cos(radians * 0.5));
    }

    /// <summary>The shortest rotation that turns direction <paramref name="from"/> into <paramref name="to"/>.</summary>
    public static QuaternionD FromToRotation(Vector3D from, Vector3D to)
    {
        Vector3D a = from.normalized, b = to.normalized;
        double d = Vector3D.Dot(a, b);
        if (d < -1 + 1e-12)
        {
            // Opposite: turn half a revolution about any axis perpendicular to a.
            Vector3D axis = Vector3D.Cross(Vector3D.right, a);
            if (axis.sqrMagnitude < 1e-12)
                axis = Vector3D.Cross(Vector3D.up, a);
            return AngleAxis(Math.PI, axis);
        }
        Vector3D c = Vector3D.Cross(a, b);
        return Normalized(new QuaternionD(c.x, c.y, c.z, 1 + d));
    }

    public static QuaternionD Normalized(QuaternionD q)
    {
        double m = Math.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return m > 0 ? new QuaternionD(q.x / m, q.y / m, q.z / m, q.w / m) : identity;
    }

    /// <summary>
    /// The angular velocity (radians per second, world axes) that turns <paramref name="from"/>
    /// into <paramref name="to"/> in <paramref name="dt"/> seconds.
    /// </summary>
    public static Vector3D AngularVelocity(QuaternionD from, QuaternionD to, double dt)
    {
        QuaternionD d = to * from.inverse;
        if (d.w < 0)
            d = new QuaternionD(-d.x, -d.y, -d.z, -d.w);
        var v = new Vector3D(d.x, d.y, d.z);
        double s = v.magnitude;
        if (s < 1e-15 || dt <= 0)
            return Vector3D.zero;
        double angle = 2.0 * Math.Atan2(s, d.w);
        return v * (angle / (s * dt));
    }

    public readonly Quaternion ToQuaternion() => new((float)x, (float)y, (float)z, (float)w);

    public readonly bool Equals(QuaternionD o) => x == o.x && y == o.y && z == o.z && w == o.w;
    public override readonly bool Equals(object obj) => obj is QuaternionD o && Equals(o);
    public override readonly int GetHashCode() => HashCode.Combine(x, y, z, w);
    public override readonly string ToString() => $"({x:F6}, {y:F6}, {z:F6}, {w:F6})";
}
