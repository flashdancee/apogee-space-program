namespace Apogee.SimCore.Math;

/// <summary>
/// Allocation-free 64-bit double-precision 3D vector in right-handed Y-up coordinates
/// matching Godot 3D (+X reference, +Y celestial north/up, -Z eastward prograde at +X).
/// </summary>
public readonly struct Vector3d : IEquatable<Vector3d>
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    public static readonly Vector3d Zero = new(0.0, 0.0, 0.0);
    public static readonly Vector3d One = new(1.0, 1.0, 1.0);
    public static readonly Vector3d UnitX = new(1.0, 0.0, 0.0);
    public static readonly Vector3d UnitY = new(0.0, 1.0, 0.0);
    public static readonly Vector3d UnitZ = new(0.0, 0.0, 1.0);

    public Vector3d(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double LengthSquared => X * X + Y * Y + Z * Z;
    public double Length => System.Math.Sqrt(LengthSquared);

    public Vector3d Normalized
    {
        get
        {
            double len = Length;
            return len > 1e-15 ? new Vector3d(X / len, Y / len, Z / len) : Zero;
        }
    }

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vector3d Cross(Vector3d a, Vector3d b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X
    );

    public static double Distance(Vector3d a, Vector3d b) => (a - b).Length;

    public static double DistanceSquared(Vector3d a, Vector3d b) => (a - b).LengthSquared;

    public static Vector3d Lerp(Vector3d a, Vector3d b, double t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t
    );

    public static Vector3d ProjectOnPlane(Vector3d vector, Vector3d planeNormal)
    {
        Vector3d n = planeNormal.Normalized;
        return vector - n * Dot(vector, n);
    }

    public static double AngleBetween(Vector3d a, Vector3d b)
    {
        double denom = System.Math.Sqrt(a.LengthSquared * b.LengthSquared);
        if (denom < 1e-15) return 0.0;
        double cos = System.Math.Clamp(Dot(a, b) / denom, -1.0, 1.0);
        return System.Math.Acos(cos);
    }

    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3d operator -(Vector3d a) => new(-a.X, -a.Y, -a.Z);
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3d operator *(double s, Vector3d a) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vector3d operator /(Vector3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public bool Equals(Vector3d other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    public override bool Equals(object? obj) => obj is Vector3d other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public static bool operator ==(Vector3d a, Vector3d b) => a.Equals(b);
    public static bool operator !=(Vector3d a, Vector3d b) => !a.Equals(b);

    public override string ToString() => $"({X:G6}, {Y:G6}, {Z:G6})";
}
