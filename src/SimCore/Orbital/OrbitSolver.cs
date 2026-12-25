using Apogee.SimCore.Math;

namespace Apogee.SimCore.Orbital;

public readonly record struct OrbitalFrame(Vector3d Prograde, Vector3d Normal, Vector3d RadialOut);

/// <summary>
/// High-precision 64-bit Keplerian orbital solver supporting elliptical and hyperbolic orbits,
/// exact Cartesian &lt;-&gt; Kepler roundtrips, orbital basis computation, and anomaly timing.
/// </summary>
public static class OrbitSolver
{
    private const double CircularEpsilon = 1e-8;
    private const double EquatorialEpsilon = 1e-8;
    private const double ParabolicGuard = 1e-6;

    /// <summary>
    /// Converts Cartesian position (m) and velocity (m/s) relative to parent body into classical Keplerian elements.
    /// </summary>
    public static KeplerElements FromStateVectors(Vector3d r, Vector3d v, double mu, double epoch)
    {
        double rMag = r.Length;
        double vSq = v.LengthSquared;
        if (rMag < 1e-6 || mu <= 0.0)
            return new KeplerElements(1.0, 0.0, 0.0, 0.0, 0.0, 0.0, epoch, System.Math.Max(mu, 1.0));

        Vector3d h = Vector3d.Cross(r, v);
        double hMag = h.Length;
        if (hMag < 1e-9)
        {
            // Radial/degenerate orbit fallback
            double energyDeg = 0.5 * vSq - mu / rMag;
            double aDeg = System.Math.Abs(energyDeg) > 1e-12 ? -mu / (2.0 * energyDeg) : rMag;
            return new KeplerElements(aDeg, 0.9999, 0.0, 0.0, 0.0, 0.0, epoch, mu);
        }

        Vector3d hHat = h / hMag;

        // K = +Y (north), I = +X, J = -Z
        double incl = System.Math.Acos(System.Math.Clamp(hHat.Y, -1.0, 1.0));

        // Node vector n = K x h = (h.Z, 0, -h.X)
        Vector3d n = Vector3d.Cross(Vector3d.UnitY, h);
        double nMag = n.Length;

        // Eccentricity vector
        Vector3d eVec = ((vSq - mu / rMag) * r - Vector3d.Dot(r, v) * v) / mu;
        double e = eVec.Length;

        // Guard exact parabolic boundary (e == 1) with tiny hyperbolic/elliptical offset
        double energy = 0.5 * vSq - mu / rMag;
        if (System.Math.Abs(e - 1.0) < ParabolicGuard || System.Math.Abs(energy) < 1e-12)
        {
            e = energy >= 0.0 ? 1.0 + ParabolicGuard : 1.0 - ParabolicGuard;
            energy = energy >= 0.0 ? 1e-6 : -1e-6;
        }

        double a = -mu / (2.0 * energy);

        double lan;
        double argPe;
        double trueAnomaly;

        bool isEquatorial = nMag < EquatorialEpsilon * hMag;
        bool isCircular = e < CircularEpsilon;

        if (isEquatorial && isCircular)
        {
            lan = 0.0;
            argPe = 0.0;
            double rI = r.X;
            double rJ = -r.Z;
            trueAnomaly = hHat.Y >= 0.0 ? System.Math.Atan2(rJ, rI) : System.Math.Atan2(-rJ, rI);
        }
        else if (isEquatorial)
        {
            lan = 0.0;
            double eI = eVec.X;
            double eJ = -eVec.Z;
            argPe = hHat.Y >= 0.0 ? System.Math.Atan2(eJ, eI) : System.Math.Atan2(-eJ, eI);
            trueAnomaly = SignedAngleInPlane(eVec, r, hHat);
        }
        else if (isCircular)
        {
            lan = NormalizeAngleZeroToTwoPi(System.Math.Atan2(-n.Z, n.X));
            argPe = 0.0;
            trueAnomaly = SignedAngleInPlane(n, r, hHat);
        }
        else
        {
            lan = NormalizeAngleZeroToTwoPi(System.Math.Atan2(-n.Z, n.X));
            argPe = NormalizeAngleZeroToTwoPi(SignedAngleInPlane(n, eVec, hHat));
            trueAnomaly = SignedAngleInPlane(eVec, r, hHat);
        }

        double meanAnomaly = TrueToMeanAnomaly(trueAnomaly, e);

        return new KeplerElements(
            SemiMajorAxis: a,
            Eccentricity: isCircular ? 0.0 : e,
            Inclination: incl,
            LongitudeOfAscendingNode: lan,
            ArgumentOfPeriapsis: argPe,
            MeanAnomalyAtEpoch: meanAnomaly,
            Epoch: epoch,
            GravitationalParameter: mu);
    }

    /// <summary>
    /// Evaluates exact 64-bit position (m) and velocity (m/s) along a Keplerian conic at Universal Time ut.
    /// </summary>
    public static (Vector3d Position, Vector3d Velocity) ToStateVectors(KeplerElements el, double ut)
    {
        ComputePerifocalBasis(el, out Vector3d pAxis, out Vector3d qAxis);

        double dt = ut - el.Epoch;
        double mu = el.GravitationalParameter;
        double e = el.Eccentricity;

        if (el.IsElliptical)
        {
            double a = el.SemiMajorAxis;
            double n = System.Math.Sqrt(mu / (a * a * a));
            double M = NormalizeAngleMinusPiToPi(el.MeanAnomalyAtEpoch + n * dt);
            double E = SolveEllipticalKepler(M, e);

            double cosE = System.Math.Cos(E);
            double sinE = System.Math.Sin(E);
            double sqrtOneMinusESq = System.Math.Sqrt(System.Math.Max(0.0, 1.0 - e * e));

            double xp = a * (cosE - e);
            double yp = a * sqrtOneMinusESq * sinE;
            double r = a * (1.0 - e * cosE);

            double vFactor = System.Math.Sqrt(mu * a) / System.Math.Max(1e-9, r);
            double vxp = -vFactor * sinE;
            double vyp = vFactor * sqrtOneMinusESq * cosE;

            return (xp * pAxis + yp * qAxis, vxp * pAxis + vyp * qAxis);
        }
        else
        {
            double ah = -el.SemiMajorAxis;
            double nh = System.Math.Sqrt(mu / (ah * ah * ah));
            double Mh = el.MeanAnomalyAtEpoch + nh * dt;
            double H = SolveHyperbolicKepler(Mh, e);

            double coshH = System.Math.Cosh(H);
            double sinhH = System.Math.Sinh(H);
            double sqrtESqMinusOne = System.Math.Sqrt(System.Math.Max(0.0, e * e - 1.0));

            double xp = ah * (e - coshH);
            double yp = ah * sqrtESqMinusOne * sinhH;
            double r = ah * (e * coshH - 1.0);

            double vFactor = System.Math.Sqrt(mu * ah) / System.Math.Max(1e-9, r);
            double vxp = -vFactor * sinhH;
            double vyp = vFactor * sqrtESqMinusOne * coshH;

            return (xp * pAxis + yp * qAxis, vxp * pAxis + vyp * qAxis);
        }
    }

    public static void ComputePerifocalBasis(KeplerElements el, out Vector3d pAxis, out Vector3d qAxis)
    {
        double cosO = System.Math.Cos(el.LongitudeOfAscendingNode);
        double sinO = System.Math.Sin(el.LongitudeOfAscendingNode);
        double cosW = System.Math.Cos(el.ArgumentOfPeriapsis);
        double sinW = System.Math.Sin(el.ArgumentOfPeriapsis);
        double cosI = System.Math.Cos(el.Inclination);
        double sinI = System.Math.Sin(el.Inclination);

        double pI = cosO * cosW - sinO * sinW * cosI;
        double pJ = sinO * cosW + cosO * sinW * cosI;
        double pK = sinW * sinI;

        double qI = -cosO * sinW - sinO * cosW * cosI;
        double qJ = -sinO * sinW + cosO * cosW * cosI;
        double qK = cosW * sinI;

        // Map (I, J, K) -> Y-up Godot (+X, -Z, +Y)
        pAxis = new Vector3d(pI, pK, -pJ);
        qAxis = new Vector3d(qI, qK, -qJ);
    }

    /// <summary>
    /// Computes the right-handed orbital maneuver frame:
    /// Prograde = velocity direction, Normal = orbital angular momentum direction, RadialOut = Prograde x Normal.
    /// </summary>
    public static OrbitalFrame ComputeOrbitalFrame(Vector3d position, Vector3d velocity)
    {
        Vector3d prograde = velocity.Normalized;
        Vector3d normal = Vector3d.Cross(position, velocity).Normalized;
        if (normal.LengthSquared < 0.5)
            normal = Vector3d.UnitY;
        Vector3d radialOut = Vector3d.Cross(prograde, normal).Normalized;
        return new OrbitalFrame(prograde, normal, radialOut);
    }

    /// <summary>
    /// Computes the next future UT when the orbit reaches the given true anomaly (radians).
    /// Returns double.NaN if unreachable (e.g., past periapsis on a hyperbolic orbit).
    /// </summary>
    public static double GetNextTimeAtTrueAnomaly(KeplerElements el, double targetTrueAnomaly, double currentUt)
    {
        double targetM = TrueToMeanAnomaly(targetTrueAnomaly, el.Eccentricity);
        if (double.IsNaN(targetM))
            return double.NaN;

        double n = el.MeanMotion;
        if (n <= 1e-15)
            return double.NaN;

        if (el.IsElliptical)
        {
            double currentM = NormalizeAngleZeroToTwoPi(el.MeanAnomalyAtEpoch + n * (currentUt - el.Epoch));
            double desiredM = NormalizeAngleZeroToTwoPi(targetM);
            double dM = desiredM - currentM;
            if (dM <= 1e-9)
                dM += AstroConstants.TwoPi;
            return currentUt + dM / n;
        }
        else
        {
            double currentMh = el.MeanAnomalyAtEpoch + n * (currentUt - el.Epoch);
            double dt = (targetM - currentMh) / n;
            return dt >= 0.0 ? currentUt + dt : double.NaN;
        }
    }

    /// <summary>
    /// Computes the exact true anomaly magnitude where radius r(nu) == targetRadius, if intersecting.
    /// </summary>
    public static bool TryGetTrueAnomalyAtRadius(KeplerElements el, double targetRadius, out double positiveTrueAnomaly)
    {
        positiveTrueAnomaly = 0.0;
        if (el.Eccentricity < 1e-9 || targetRadius <= 0.0)
            return false;

        double p = el.SemiLatusRectum;
        double cosNu = (p / targetRadius - 1.0) / el.Eccentricity;
        if (cosNu < -1.0 || cosNu > 1.0)
            return false;

        positiveTrueAnomaly = System.Math.Acos(cosNu);
        return true;
    }

    /// <summary>
    /// Samples smooth 3D points along the orbit for rendering in 3D Map View.
    /// </summary>
    public static Vector3d[] SampleOrbitPositions(KeplerElements el, double startUt, double endUt, int segments = 128)
    {
        segments = System.Math.Max(8, segments);
        var points = new Vector3d[segments + 1];

        if (el.IsElliptical && double.IsPositiveInfinity(endUt))
        {
            double period = el.OrbitalPeriod;
            for (int i = 0; i <= segments; i++)
            {
                double t = startUt + period * i / segments;
                points[i] = ToStateVectors(el, t).Position;
            }
            return points;
        }

        double span = System.Math.Max(1.0, endUt - startUt);
        for (int i = 0; i <= segments; i++)
        {
            double t = startUt + span * i / segments;
            points[i] = ToStateVectors(el, t).Position;
        }
        return points;
    }

    public static double TrueToMeanAnomaly(double trueAnomaly, double e)
    {
        if (e < 1.0)
        {
            double halfNu = trueAnomaly * 0.5;
            double E = 2.0 * System.Math.Atan2(
                System.Math.Sqrt(1.0 - e) * System.Math.Sin(halfNu),
                System.Math.Sqrt(1.0 + e) * System.Math.Cos(halfNu));
            return E - e * System.Math.Sin(E);
        }
        else
        {
            double maxNu = System.Math.Acos(-1.0 / e) - 1e-9;
            if (System.Math.Abs(trueAnomaly) >= maxNu)
                return double.NaN;

            double tanHalfH = System.Math.Sqrt((e - 1.0) / (e + 1.0)) * System.Math.Tan(trueAnomaly * 0.5);
            if (System.Math.Abs(tanHalfH) >= 1.0)
                return double.NaN;

            double H = 2.0 * System.Math.Atanh(tanHalfH);
            return e * System.Math.Sinh(H) - H;
        }
    }

    public static double SolveEllipticalKepler(double meanAnomaly, double e)
    {
        double M = NormalizeAngleMinusPiToPi(meanAnomaly);
        double E = e < 0.8 ? M : (M >= 0.0 ? System.Math.PI : -System.Math.PI);

        for (int i = 0; i < 16; i++)
        {
            double sinE = System.Math.Sin(E);
            double cosE = System.Math.Cos(E);
            double f = E - e * sinE - M;
            if (System.Math.Abs(f) < 1e-13)
                break;

            double f1 = 1.0 - e * cosE;
            double f2 = e * sinE;
            // Halley's cubic convergence step
            double delta = f / (f1 - 0.5 * f * f2 / f1);
            E -= delta;
            if (System.Math.Abs(delta) < 1e-13)
                break;
        }
        return E;
    }

    public static double SolveHyperbolicKepler(double meanAnomalyH, double e)
    {
        double H;
        if (System.Math.Abs(meanAnomalyH) < 1e-12)
            return 0.0;

        if (System.Math.Abs(meanAnomalyH) < 5.0)
        {
            H = meanAnomalyH / System.Math.Max(0.1, e - 1.0);
            H = System.Math.Clamp(H, -4.0, 4.0);
        }
        else
        {
            H = System.Math.Sign(meanAnomalyH) * System.Math.Log(2.0 * System.Math.Abs(meanAnomalyH) / e + 1.8);
        }

        for (int i = 0; i < 32; i++)
        {
            double sinhH = System.Math.Sinh(H);
            double coshH = System.Math.Cosh(H);
            double f = e * sinhH - H - meanAnomalyH;
            if (System.Math.Abs(f) < 1e-13)
                break;

            double f1 = e * coshH - 1.0;
            double delta = f / f1;
            H -= delta;
            if (System.Math.Abs(delta) < 1e-13)
                break;
        }
        return H;
    }

    private static double SignedAngleInPlane(Vector3d from, Vector3d to, Vector3d planeNormal)
    {
        double x = Vector3d.Dot(from, to);
        double y = Vector3d.Dot(planeNormal, Vector3d.Cross(from, to));
        return System.Math.Atan2(y, x);
    }

    public static double NormalizeAngleZeroToTwoPi(double angle)
    {
        double a = angle % AstroConstants.TwoPi;
        return a < 0.0 ? a + AstroConstants.TwoPi : a;
    }

    public static double NormalizeAngleMinusPiToPi(double angle)
    {
        double a = (angle + System.Math.PI) % AstroConstants.TwoPi;
        if (a < 0.0) a += AstroConstants.TwoPi;
        return a - System.Math.PI;
    }
}
