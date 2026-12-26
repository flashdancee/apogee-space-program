using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Godot;

namespace Apogee.Game.Flight;

/// <summary>
/// Docking Port Alignment Indicator (DPAI) mod equivalent:
/// Apollo-style 2D MFD crosshair that renders port alignment needles, relative velocity vector,
/// range, closure speed, and magnetic capture status when within 2.5 km of a docking target.
/// </summary>
public partial class DockingAlignmentMfd : Control
{
    private RendezvousTelemetry? _telem;
    private Quaterniond _vesselOri = Quaterniond.Identity;

    public DockingAlignmentMfd()
    {
        CustomMinimumSize = new Vector2(180, 180);
    }

    public void UpdateAlignment(RendezvousTelemetry? telem, Quaterniond vesselOrientation)
    {
        _telem = telem;
        _vesselOri = vesselOrientation;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var rect = GetRect();
        Vector2 c = rect.Size * 0.5f;
        float r = System.Math.Min(rect.Size.X, rect.Size.Y) * 0.44f;

        // Dark instrument scope backdrop & concentric reticle rings
        DrawRect(new Rect2(Vector2.Zero, rect.Size), new Color(0.03f, 0.06f, 0.09f, 0.94f));
        DrawArc(c, r, 0, Mathf.Tau, 40, new Color(0.24f, 0.65f, 0.48f, 0.7f), 1.5f);
        DrawArc(c, r * 0.5f, 0, Mathf.Tau, 32, new Color(0.24f, 0.65f, 0.48f, 0.4f), 1.0f);
        DrawLine(new Vector2(c.X - r, c.Y), new Vector2(c.X + r, c.Y), new Color(0.22f, 0.48f, 0.38f, 0.5f), 1.0f);
        DrawLine(new Vector2(c.X, c.Y - r), new Vector2(c.X, c.Y + r), new Color(0.22f, 0.48f, 0.38f, 0.5f), 1.0f);

        if (_telem is not { HasTarget: true } t)
            return;

        // Transform target direction and relative velocity into vessel-local docking frame (+Y = nose)
        Quaterniond invOri = _vesselOri.Conjugate;
        Vector3d dirLocal = invOri.Rotate(t.TargetDirectionWorld);
        Vector3d relVelLocal = invOri.Rotate(t.RelativeVelocityWorld);

        // Green alignment needles (X = starboard/port, Z = dorsal/ventral)
        float gx = Mathf.Clamp((float)dirLocal.X * 1.4f, -0.95f, 0.95f) * r;
        float gy = Mathf.Clamp((float)(-dirLocal.Z) * 1.4f, -0.95f, 0.95f) * r;
        Color needleCol = t.WithinMagneticCapture ? new Color(0.35f, 1.0f, 0.50f) : new Color(0.25f, 0.92f, 0.45f);
        DrawLine(new Vector2(c.X + gx, c.Y - r), new Vector2(c.X + gx, c.Y + r), needleCol, 2.0f);
        DrawLine(new Vector2(c.X - r, c.Y + gy), new Vector2(c.X + r, c.Y + gy), needleCol, 2.0f);

        // Orange relative velocity marker (translate with IJKL until centered on green crosshairs!)
        float vx = Mathf.Clamp((float)(relVelLocal.X / 8.0), -0.92f, 0.92f) * r;
        float vy = Mathf.Clamp((float)(-relVelLocal.Z / 8.0), -0.92f, 0.92f) * r;
        Vector2 vPos = c + new Vector2(vx, vy);
        DrawArc(vPos, 6.5f, 0, Mathf.Tau, 16, new Color(1.0f, 0.68f, 0.16f), 2.2f);
        DrawLine(vPos + new Vector2(-10, 0), vPos + new Vector2(-6.5f, 0), new Color(1.0f, 0.68f, 0.16f), 2.0f);
        DrawLine(vPos + new Vector2(6.5f, 0), vPos + new Vector2(10, 0), new Color(1.0f, 0.68f, 0.16f), 2.0f);

        // Fixed yellow center boresight
        DrawCircle(c, 3.0f, new Color(1.0f, 0.95f, 0.35f));
    }
}
