using Apogee.SimCore.Celestial;
using Apogee.SimCore.Math;
using Apogee.SimCore.Orbital;
using Xunit;

namespace Apogee.SimCore.Tests;

public sealed class OrbitSolverTests
{
    private readonly SolarSystem _system = SolarSystem.CreateDefaultStarterSystem();

    [Theory]
    [InlineData(680_000.0, 2278.93, 0.0, 0.0)]       // Circular equatorial LEO (~80 km)
    [InlineData(680_000.0, 2950.0, 0.35, 0.0)]       // Inclined elliptical transfer
    [InlineData(700_000.0, 2100.0, 0.9, 1.2)]        // High-inclination eccentric
    [InlineData(700_000.0, 3400.0, 0.25, 0.5)]       // Hyperbolic escape trajectory
    [InlineData(680_000.0, -2278.93, 0.0, 0.0)]      // Retrograde equatorial circular
    public void StateVectorRoundtrip_PreservesPositionAndVelocity(double r0, double vTan, double inclRad, double radialVel)
    {
        var aurelia = _system.Homeworld;
        double mu = aurelia.GravitationalParameter;

        Vector3d r = new(r0, 0.0, 0.0);
        // Prograde east is -Z; tilting by inclRad adds +Y component
        Vector3d v = new(radialVel, System.Math.Sin(inclRad) * System.Math.Abs(vTan), -System.Math.Cos(inclRad) * vTan);

        KeplerElements el = OrbitSolver.FromStateVectors(r, v, mu, epoch: 100.0);
        var (rOut, vOut) = OrbitSolver.ToStateVectors(el, ut: 100.0);

        Assert.True(Vector3d.Distance(r, rOut) < 1e-4, $"Position mismatch: {r} vs {rOut}");
        Assert.True(Vector3d.Distance(v, vOut) < 1e-6, $"Velocity mismatch: {v} vs {vOut}");
    }

    [Fact]
    public void EllipticalOrbit_ConservesEnergyAndAngularMomentum_Over100Orbits()
    {
        var aurelia = _system.Homeworld;
        double mu = aurelia.GravitationalParameter;

        Vector3d r0 = new(680_000.0, 0.0, 0.0);
        Vector3d v0 = new(120.0, 400.0, -2650.0); // Eccentric inclined orbit

        KeplerElements el = OrbitSolver.FromStateVectors(r0, v0, mu, epoch: 0.0);
        Assert.True(el.IsElliptical);

        double energy0 = 0.5 * v0.LengthSquared - mu / r0.Length;
        Vector3d h0 = Vector3d.Cross(r0, v0);

        double period = el.OrbitalPeriod;
        // Propagate 100 full orbits + fractional phase (equivalent to long 100,000x time warp)
        for (int k = 1; k <= 10; k++)
        {
            double t = period * (k * 10.173);
            var (r, v) = OrbitSolver.ToStateVectors(el, t);
            double energy = 0.5 * v.LengthSquared - mu / r.Length;
            Vector3d h = Vector3d.Cross(r, v);

            Assert.True(System.Math.Abs((energy - energy0) / energy0) < 1e-11);
            Assert.True(Vector3d.Distance(h, h0) / h0.Length < 1e-11);
        }

        // Exact return after 1 full orbital period
        var (rPeriod, vPeriod) = OrbitSolver.ToStateVectors(el, period);
        Assert.True(Vector3d.Distance(r0, rPeriod) < 1e-3);
        Assert.True(Vector3d.Distance(v0, vPeriod) < 1e-5);
    }

    [Fact]
    public void HyperbolicTrajectory_ConservesEnergyAndMatchesEscapeVelocity()
    {
        var aurelia = _system.Homeworld;
        double mu = aurelia.GravitationalParameter;
        double r0 = 700_000.0;
        double vEscape = System.Math.Sqrt(2.0 * mu / r0);
        double vHyper = vEscape * 1.25;

        Vector3d r = new(r0, 0.0, 0.0);
        Vector3d v = new(0.0, 0.0, -vHyper);

        KeplerElements el = OrbitSolver.FromStateVectors(r, v, mu, 0.0);
        Assert.True(el.IsHyperbolic);
        Assert.True(el.Eccentricity > 1.0);
        Assert.True(el.SemiMajorAxis < 0.0);

        double e0 = 0.5 * v.LengthSquared - mu / r.Length;
        var (rLater, vLater) = OrbitSolver.ToStateVectors(el, 3600.0);
        double eLater = 0.5 * vLater.LengthSquared - mu / rLater.Length;

        Assert.True(rLater.Length > r0 * 5.0);
        Assert.True(System.Math.Abs((eLater - e0) / e0) < 1e-11);
    }

    [Fact]
    public void AtmosphereModel_DecaysSmoothlyToExactZeroAtCutoff()
    {
        var atmo = _system.Homeworld.Atmosphere;
        Assert.True(atmo.HasAtmosphere);
        Assert.InRange(atmo.GetPressurePa(0.0), 101_324.0, 101_326.0);
        Assert.True(atmo.GetDensityKgPerM3(0.0) > 1.1 && atmo.GetDensityKgPerM3(0.0) < 1.3);
        Assert.True(atmo.GetDensityKgPerM3(20_000.0) < atmo.GetDensityKgPerM3(5_000.0));
        Assert.Equal(0.0, atmo.GetPressurePa(atmo.HeightMeters));
        Assert.Equal(0.0, atmo.GetDensityKgPerM3(atmo.HeightMeters + 1000.0));
    }
}
