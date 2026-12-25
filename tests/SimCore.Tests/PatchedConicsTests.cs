using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Xunit;

namespace Apogee.SimCore.Tests;

public sealed class PatchedConicsTests
{
    private readonly SolarSystem _system = SolarSystem.CreateDefaultStarterSystem();

    [Fact]
    public void HohmannTransferManeuver_PredictsSeleneSoIEncounter()
    {
        var aurelia = _system.GetBody("aurelia");
        var selene = _system.GetBody("selene");

        // Circular 80 km equatorial parking orbit around Aurelia
        double r1 = aurelia.RadiusMeters + 80_000.0;
        double r2 = selene.Orbit!.Value.SemiMajorAxis;
        double mu = aurelia.GravitationalParameter;
        double vCirc = System.Math.Sqrt(mu / r1);

        // Hohmann transfer Delta-V to reach Selene's 12,000 km orbit
        double aTransfer = 0.5 * (r1 + r2);
        double vTransferPeri = System.Math.Sqrt(mu * (2.0 / r1 - 1.0 / aTransfer));
        double transferDv = vTransferPeri - vCirc;
        double tTransfer = System.Math.PI * System.Math.Sqrt(aTransfer * aTransfer * aTransfer / mu);

        // Compute required phase angle for Selene intercept at apoapsis
        double seleneOmega = selene.Orbit.Value.MeanMotion;
        double leadAngle = System.Math.PI - seleneOmega * tTransfer;

        // Place Selene at its UT=0 angle (45 deg), so vessel burns at (seleneAngle - leadAngle)
        double seleneAngle0 = selene.Orbit.Value.MeanAnomalyAtEpoch;
        double burnAngle = seleneAngle0 - leadAngle;

        // Position & velocity on circular orbit in Y-up frame: r = r1*(cos a, 0, -sin a), v = vCirc*(-sin a, 0, -cos a)
        Vector3d rStart = new(r1 * System.Math.Cos(burnAngle), 0.0, -r1 * System.Math.Sin(burnAngle));
        Vector3d vStart = new(-vCirc * System.Math.Sin(burnAngle), 0.0, -vCirc * System.Math.Cos(burnAngle));

        var transferNode = new ManeuverNode
        {
            BurnUt = 10.0,
            ProgradeDeltaV = transferDv
        };

        var patches = PatchedConics.PredictTrajectory(
            _system,
            "aurelia",
            rStart,
            vStart,
            startUt: 0.0,
            maneuvers: [transferNode],
            maxPatches: 4);

        Assert.True(patches.Count >= 3, $"Expected at least 3 patches (pre-burn, transfer, Selene encounter), got {patches.Count}");
        Assert.Equal(PatchTransitionType.Maneuver, patches[0].EndTransition);
        Assert.Equal(PatchTransitionType.EncounterChild, patches[1].EndTransition);
        Assert.Equal("selene", patches[1].NextBodyId);
        Assert.Equal("selene", patches[2].BodyId);
        Assert.True(patches[2].Elements.IsHyperbolic, "Unbraked moon arrival should be hyperbolic within Selene SoI");
    }

    [Fact]
    public void SuborbitalTrajectory_DetectsSurfaceImpact()
    {
        var aurelia = _system.Homeworld;
        Vector3d r = new(aurelia.RadiusMeters + 50_000.0, 0.0, 0.0);
        Vector3d v = new(400.0, 0.0, -500.0); // Suborbital hop

        var patches = PatchedConics.PredictTrajectory(_system, "aurelia", r, v, 0.0);
        Assert.Single(patches);
        Assert.Equal(PatchTransitionType.Impact, patches[0].EndTransition);
        Assert.True(double.IsFinite(patches[0].EndUt) && patches[0].EndUt > 0.0);
    }

    [Fact]
    public void EscapeVelocityBurn_DetectsSoIEscapeToSolis()
    {
        var aurelia = _system.Homeworld;
        double r0 = aurelia.RadiusMeters + 100_000.0;
        double vEsc = System.Math.Sqrt(2.0 * aurelia.GravitationalParameter / r0);

        Vector3d r = new(r0, 0.0, 0.0);
        Vector3d v = new(0.0, 0.0, -(vEsc * 1.15));

        var patches = PatchedConics.PredictTrajectory(_system, "aurelia", r, v, 0.0, maxPatches: 3);
        Assert.True(patches.Count >= 2);
        Assert.Equal(PatchTransitionType.EscapeSoI, patches[0].EndTransition);
        Assert.Equal("solis", patches[0].NextBodyId);
        Assert.Equal("solis", patches[1].BodyId);
    }

    [Fact]
    public void ManeuverNode_EstimatesBurnDurationWithTsiolkovsky()
    {
        var node = new ManeuverNode { BurnUt = 100.0, ProgradeDeltaV = 850.0 };
        double dur = node.EstimateBurnDurationSeconds(initialMassKg: 10_000.0, thrustNewtons: 60_000.0, ispSeconds: 345.0);
        // Constant-mass approx would be 10000*850/60000 = 141.7s; depleting mass makes real burn shorter (~125s)
        Assert.InRange(dur, 120.0, 132.0);
    }
}
