namespace Apogee.SimCore.Math;

/// <summary>
/// 64-bit 3x3 matrix for composite inertia tensors, basis transforms, and perifocal frame rotations.
/// Stored in row-major order.
/// </summary>
public readonly struct Matrix3d
{
    public readonly double M00, M01, M02;
    public readonly double M10, M11, M12;
    public readonly double M20, M21, M22;

    public static readonly Matrix3d Identity = new(
        1, 0, 0,
        0, 1, 0,
        0, 0, 1
    );

    public static readonly Matrix3d Zero = new(
        0, 0, 0,
        0, 0, 0,
        0, 0, 0
    );

    public Matrix3d(
        double m00, double m01, double m02,
        double m10, double m11, double m12,
        double m20, double m21, double m22)
    {
        M00 = m00; M01 = m01; M02 = m02;
        M10 = m10; M11 = m11; M12 = m12;
        M20 = m20; M21 = m21; M22 = m22;
    }

    public static Matrix3d FromDiagonal(double x, double y, double z) => new(
        x, 0, 0,
        0, y, 0,
        0, 0, z
    );

    public static Matrix3d FromColumns(Vector3d c0, Vector3d c1, Vector3d c2) => new(
        c0.X, c1.X, c2.X,
        c0.Y, c1.Y, c2.Y,
        c0.Z, c1.Z, c2.Z
    );

    public Vector3d Diagonal => new(M00, M11, M22);

    public double Determinant =>
        M00 * (M11 * M22 - M12 * M21) -
        M01 * (M10 * M22 - M12 * M20) +
        M02 * (M10 * M21 - M11 * M20);

    public Matrix3d Transposed => new(
        M00, M10, M20,
        M01, M11, M21,
        M02, M12, M22
    );

    public Matrix3d Inverse()
    {
        double det = Determinant;
        if (System.Math.Abs(det) < 1e-18)
            return Identity;

        double invDet = 1.0 / det;
        return new Matrix3d(
            (M11 * M22 - M12 * M21) * invDet,
            (M02 * M21 - M01 * M22) * invDet,
            (M01 * M12 - M02 * M11) * invDet,
            (M12 * M20 - M10 * M22) * invDet,
            (M00 * M22 - M02 * M20) * invDet,
            (M02 * M10 - M00 * M12) * invDet,
            (M10 * M21 - M11 * M20) * invDet,
            (M01 * M20 - M00 * M21) * invDet,
            (M00 * M11 - M01 * M10) * invDet
        );
    }

    public static Matrix3d operator +(Matrix3d a, Matrix3d b) => new(
        a.M00 + b.M00, a.M01 + b.M01, a.M02 + b.M02,
        a.M10 + b.M10, a.M11 + b.M11, a.M12 + b.M12,
        a.M20 + b.M20, a.M21 + b.M21, a.M22 + b.M22
    );

    public static Matrix3d operator *(Matrix3d a, double s) => new(
        a.M00 * s, a.M01 * s, a.M02 * s,
        a.M10 * s, a.M11 * s, a.M12 * s,
        a.M20 * s, a.M21 * s, a.M22 * s
    );

    public static Vector3d operator *(Matrix3d m, Vector3d v) => new(
        m.M00 * v.X + m.M01 * v.Y + m.M02 * v.Z,
        m.M10 * v.X + m.M11 * v.Y + m.M12 * v.Z,
        m.M20 * v.X + m.M21 * v.Y + m.M22 * v.Z
    );

    public static Matrix3d operator *(Matrix3d a, Matrix3d b) => new(
        a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
        a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
        a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
        a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
        a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
        a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
        a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
        a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
        a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22
    );
}
