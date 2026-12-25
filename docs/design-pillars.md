# Apogee Space Program — Design Pillars

## Lessons Learned from KSP 1 and KSP 2

1. **Nail the Core Orbital Loop First**:
   Build → Launch → Stage → Orbit → Plan Maneuver → Transfer to Moon → Land → Re-enter → Recover must feel rock-solid, intuitive, and joyous before expanding to colonies or multiplayer.
2. **Rigid, Predictable Rockets Without Noodle Physics**:
   Rockets should fail because of poor staging, aerodynamic instability (CoL ahead of CoM), excessive G-forces, or missing heat shields — never because a physics solver turned a 30-part booster into cooked spaghetti.
3. **Approachable Real Astrodynamics**:
   The 3D NavBall, live stage-by-stage Δv/TWR display in the VAB, and 6-axis Maneuver Nodes in Map View let players intuit real orbital mechanics (gravity turns, Hohmann transfers, Oberth effect, inclination changes) without leaving the game.
4. **Performance & Precision by Construction**:
   64-bit astrodynamics, on-rails analytical time warp, quadtree planet LOD, and zero-GC simulation loops keep frame rates smooth even on modest hardware.
5. **Open & Moddable Ecosystem**:
   Every part, engine, planet, experiment, and craft is a clean JSON document, backed by an open MIT C# codebase with deterministic automated tests.
