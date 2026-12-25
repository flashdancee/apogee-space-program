namespace Apogee.SimCore.Math;

/// <summary>
/// 64-bit unit quaternion for drift-free spacecraft attitude and planetary orientation.
/// </summary>
public readonly struct Quaterniond : IEquatable<Quaterniond>
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;
    public readonly double W;

    public static readonly Quaterniond Identity = new(0.0, 0.0, 0.0, 1.0);

    public Quaterniond(double x, double y, double z, double w)
    {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }

    public double LengthSquared => X * X + Y * Y + Z * Z + W * W;
    public double Length => System.Math.Sqrt(LengthSquared);

    public Quaterniond Normalized
    {
        get
        {
            double len = Length;
            return len > 1e-15 ? new Quaterniond(X / len, Y / len, Z / len, W / len) : Identity;
        }
    }

    public Quaterniond Conjugate => new(-X, -Y, -Z, W);

    public Quaterniond Inverse
    {
        get
        {
            double lenSq = LengthSquared;
            return lenSq > 1e-15 ? new Quaterniond(-X / lenSq, -Y / lenSq, -Z / lenSq, W / lenSq) : Identity;
        }
    }

    public static Quaterniond FromAxisAngle(Vector3d axis, double angleRad)
    {
        Vector3d n = axis.Normalized;
        double half = angleRad * 0.5;
        double s = System.Math.Sin(half);
        double c = System.Math.Cos(half);
        return new Quaterniond(n.X * s, n.Y * s, n.Z * s, c);
    }

    /// <summary>
    /// Builds a quaternion from a right-handed orthonormal rotation matrix (columns = X, Y, Z basis axes).
    /// </summary>
    public static Quaterniond FromBasis(Vector3d right, Vector3d up, Vector3d back)
    {
        double m00 = right.X, m01 = up.X, m02 = back.X;
        double m10 = right.Y, m11 = up.Y, m12 = back.Y;
        double m20 = right.Z, m21 = up.Z, m22 = back.Z;

        double trace = m00 + m11 + m22;
        if (trace > 0.0)
        {
            double s = System.Math.Sqrt(trace + 1.0) * 2.0;
            return new Quaterniond(
                (m21 - m12) / s,
                (m02 - m20) / s,
                (m10 - m01) / s,
                0.25 * s).Normalized;
        }
        if (m00 > m11 && m00 > m22)
        {
            double s = System.Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            return new Quaterniond(
                0.25 * s,
                (m01 + m10) / s,
                (m02 + m20) / s,
                (m21 - m12) / s).Normalized;
        }
        if (m11 > m22)
        {
            double s = System.Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            return new Quaterniond(
                (m01 + m10) / s,
                0.25 * s,
                (m12 + m21) / s,
                (m02 - m20) / s).Normalized;
        }
        else
        {
            double s = System.Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
            return new Quaterniond(
                (m02 + m20) / s,
                (m12 + m21) / s,
                0.25 * s,
                (m10 - m01) / s).Normalized;
        }
    }

    public static Quaterniond FromToRotation(Vector3d from, Vector3d to)
    {
        Vector3d f = from.Normalized;
        Vector3d t = to.Normalized;
        double dot = Vector3d.Dot(f, t);
        if (dot > 1.0 - 1e-12)
            return Identity;
        if (dot < -1.0 + 1e-12)
        {
            Vector3d ortho = System.Math.Abs(f.X) < 0.9 ? Vector3d.UnitX : Vector3d.UnitY;
            Vector3d axis = Vector3d.Cross(f, ortho).Normalized;
            return FromAxisAngle(axis, System.Math.PI);
        }
        Vector3d cross = Vector3d.Cross(f, t);
        return new Quaterniond(cross.X, cross.Y, cross.Z, 1.0 + dot).Normalized;
    }

    public Vector3d Rotate(Vector3d v)
    {
        Vector3d qVec = new(X, Y, Z);
        Vector3d t = 2.0 * Vector3d.Cross(qVec, v);
        return v + W * t + Vector3d.Cross(qVec, t);
    }

    public Matrix3d ToMatrix3d()
    {
        double xx = X * X, yy = Y * Y, zz = Z * Z;
        double xy = X * Y, xz = X * Z, yz = Y * Z;
        double wx = W * X, wy = W * Y, wz = W * Z;
        return new Matrix3d(
            1.0 - 2.0 * (yy + zz), 2.0 * (xy - wz),       2.0 * (xz + wy),
            2.0 * (xy + wz),       1.0 - 2.0 * (xx + zz), 2.0 * (yz - wx),
            2.0 * (xz - wy),       2.0 * (yz + wx),       1.0 - 2.0 * (xx + yy)
        );
    }

    public static Quaterniond operator *(Quaterniond a, Quaterniond b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z
    );

    public bool Equals(Quaterniond other) =>
        X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);
    public override bool Equals(object? obj) => obj is Quaterniond other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
    public static bool operator ==(Quaterniond a, Quaterniond b) => a.Equals(b);
    public static bool operator !=(Quaterniond a, Quaterniond b) => !a.Equals(b);
}
