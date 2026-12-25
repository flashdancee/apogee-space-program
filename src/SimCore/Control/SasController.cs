using Apogee.SimCore.Math;

namespace Apogee.SimCore.Control;

public enum SasMode
{
    Off,
    StabilityAssist,
    Prograde,
    Retrograde,
    Normal,
    AntiNormal,
    RadialOut,
    RadialIn,
    Maneuver
}

/// <summary>
/// KSP-style 3-axis inertia-aware PID Stability Augmentation System (SAS).
/// Outputs normalized body-frame torque commands in [-1, +1] for pitch (X), roll (Y), and yaw (Z).
/// </summary>
public sealed class SasController
{
    public SasMode Mode { get; private set; } = SasMode.StabilityAssist;
    public bool Enabled { get; private set; } = true;
    public Quaterniond HoldOrientation { get; private set; } = Quaterniond.Identity;

    private bool _hasHoldTarget;

    public void SetEnabled(bool enabled, Quaterniond currentOrientation)
    {
        Enabled = enabled;
        if (enabled && Mode == SasMode.Off)
            Mode = SasMode.StabilityAssist;
        if (enabled)
        {
            HoldOrientation = currentOrientation;
            _hasHoldTarget = true;
        }
    }

    public void SetMode(SasMode mode, Quaterniond currentOrientation)
    {
        Mode = mode;
        Enabled = mode != SasMode.Off;
        if (mode == SasMode.StabilityAssist)
        {
            HoldOrientation = currentOrientation;
            _hasHoldTarget = true;
        }
    }

    /// <summary>
    /// Computes normalized body-local control torques (X=pitch, Y=roll, Z=yaw) in [-1, +1].
    /// </summary>
    public Vector3d ComputeTorqueCommand(
        Quaterniond currentOrientation,
        Vector3d angularVelocityWorld,
        Vector3d pilotInputLocal,
        Vector3d? targetNoseDirectionWorld,
        Vector3d inertiaDiagonalLocal,
        double availableControlTorqueNm)
    {
        if (!Enabled || Mode == SasMode.Off)
            return ClampAxes(pilotInputLocal);

        // If player is actively steering, honor pilot input and update StabilityAssist hold attitude
        if (pilotInputLocal.LengthSquared > 0.01)
        {
            HoldOrientation = currentOrientation;
            _hasHoldTarget = true;
            return ClampAxes(pilotInputLocal);
        }

        if (!_hasHoldTarget)
        {
            HoldOrientation = currentOrientation;
            _hasHoldTarget = true;
        }

        // Convert angular velocity to body-local coordinates
        Quaterniond invOri = currentOrientation.Conjugate;
        Vector3d omegaLocal = invOri.Rotate(angularVelocityWorld);

        Vector3d angleErrorLocal;
        if (Mode == SasMode.StabilityAssist || targetNoseDirectionWorld is null || targetNoseDirectionWorld.Value.LengthSquared < 0.25)
        {
            // Hold full 3-axis orientation
            Quaterniond delta = invOri * HoldOrientation;
            if (delta.W < 0.0)
                delta = new Quaterniond(-delta.X, -delta.Y, -delta.Z, -delta.W);
            angleErrorLocal = new Vector3d(delta.X, delta.Y, delta.Z) * 2.0;
        }
        else
        {
            // Point rocket nose (+Y local) toward targetNoseDirectionWorld while damping roll
            Vector3d desiredLocal = invOri.Rotate(targetNoseDirectionWorld.Value.Normalized).Normalized;
            Vector3d noseLocal = Vector3d.UnitY;
            Vector3d axis = Vector3d.Cross(noseLocal, desiredLocal);
            double sinA = axis.Length;
            double cosA = System.Math.Clamp(Vector3d.Dot(noseLocal, desiredLocal), -1.0, 1.0);
            double angle = System.Math.Atan2(sinA, cosA);

            if (sinA > 1e-6)
                angleErrorLocal = (axis / sinA) * angle;
            else if (cosA < 0.0)
                angleErrorLocal = new Vector3d(System.Math.PI, 0.0, 0.0);
            else
                angleErrorLocal = Vector3d.Zero;
        }

        // Critically-damped inertia-aware PD gains so both light probes and heavy boosters feel crisp
        double torqueCap = System.Math.Max(500.0, availableControlTorqueNm);
        double cmdX = ComputeAxisPd(angleErrorLocal.X, omegaLocal.X, inertiaDiagonalLocal.X, torqueCap);
        double cmdY = ComputeAxisPd(angleErrorLocal.Y, omegaLocal.Y, inertiaDiagonalLocal.Y, torqueCap);
        double cmdZ = ComputeAxisPd(angleErrorLocal.Z, omegaLocal.Z, inertiaDiagonalLocal.Z, torqueCap);

        return ClampAxes(new Vector3d(cmdX, cmdY, cmdZ));
    }

    private static double ComputeAxisPd(double angleErrorRad, double omegaRadPerSec, double inertia, double maxTorque)
    {
        double iSafe = System.Math.Max(20.0, inertia);
        // Natural frequency scaled by available control authority (omega_n ~ sqrt(kp / I))
        double omegaN = System.Math.Clamp(System.Math.Sqrt(maxTorque / iSafe) * 0.85, 0.8, 4.5);
        double kp = iSafe * omegaN * omegaN;
        double kd = 2.0 * 0.95 * iSafe * omegaN; // Slightly under/critically damped (zeta = 0.95)
        double desiredTorque = kp * angleErrorRad - kd * omegaRadPerSec;
        return desiredTorque / maxTorque;
    }

    private static Vector3d ClampAxes(Vector3d v) => new(
        System.Math.Clamp(v.X, -1.0, 1.0),
        System.Math.Clamp(v.Y, -1.0, 1.0),
        System.Math.Clamp(v.Z, -1.0, 1.0));
}
