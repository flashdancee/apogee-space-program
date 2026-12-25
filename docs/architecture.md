# Apogee Space Program — Architecture Specification

## 1. Separation of Simulation and Rendering

Apogee strictly separates **64-bit authoritative simulation** (`src/SimCore`) from **32-bit real-time rendering and local collision** (`src/Game`):

- `Apogee.SimCore` has **zero Godot dependencies**. Every coordinate, orbital element, velocity, inertia tensor, atmospheric curve, and thermal calculation uses IEEE 754 `double` (`Vector3d`, `Quaterniond`, `Matrix3d`).
- `Apogee.Game` runs on **Godot 4.8 (.NET)** with **Jolt 3D Physics** enabled and Godot's default gravity & damping set to `0.0`. `SimCore` computes spherical gravitational acceleration, atmospheric drag/lift, thrust forces, and SAS PID torque each fixed physics step.

## 2. Coordinate Frames & Zero-Kraken Floating Origin

1. **Heliocentric / Parent-Body Inertial Frame (`double`, meters)**:
   - Every celestial body orbits its parent on deterministic analytical Keplerian rails.
   - Each vessel tracks its current `CelestialBody` (Sphere of Influence), `Position` ($\vec{r}$ in meters relative to parent body center), and `Velocity` ($\vec{v}$ in m/s).
2. **Active Flight Local Frame (`float`, meters, recentered at 500 m)**:
   - The active vessel spawns as a single Jolt `RigidBody3D` near `(0, 0, 0)`.
   - `FloatingOriginManager` shifts the local origin whenever the vessel drifts more than 500 m from `(0, 0, 0)`, keeping Jolt collision shapes and GPU vertex transforms in the high-precision range around the origin.
3. **On-Rails Analytical Mode (Time Warp > 1x)**:
   - Switching to rail warp freezes Jolt integration, converts $(\vec{r}, \vec{v})$ to Keplerian `OrbitState`, and steps mean anomaly analytically with zero drift up to `100,000x`.
   - Returning to `1x` converts exact Keplerian state back to $(\vec{r}, \vec{v})$ and resumes compound rigid-body flight.

## 3. Compound Rigid-Body Vessels (No Noodle Rockets)

Instead of connecting every rocket part via fragile spring joints:
- A vessel is represented as a **Part Tree (`VesselGraph`)** supporting `stack` and `radial` attachments.
- `CompoundBodySolver` computes total mass, exact Center of Mass ($\vec{c}$), and the composite 3×3 Moment of Inertia tensor $\mathbf{I}$ via the **Parallel Axis Theorem**:
  $$\mathbf{I} = \sum_i \left(\mathbf{I}_i + m_i \left(\|\vec{d}_i\|^2 \mathbf{E} - \vec{d}_i \vec{d}_i^T\right)\right)$$
- In Godot, all parts belonging to the vessel attach their `CollisionShape3D` and procedural `MeshInstance3D` under a single `RigidBody3D`.
- `StructuralStressModel` evaluates axial G-loads, aerodynamic dynamic pressure ($q$), and part heat temperatures analytically. Exceeding structural or thermal limits detaches affected subtrees into independent vessels/debris.

## 4. Data-Driven Modding

All content is loaded dynamically from JSON under `src/Game/data/`:
- `data/bodies/*.json`: Stars, planets, moons, Keplerian orbits, atmosphere pressure/temperature curves, surface biome palette.
- `data/parts/*.json`: Part geometry descriptors, dry mass, attach nodes, engines (`thrustKN`, `ispSeaLevel`, `ispVacuum`, `gimbalDeg`), fuel capacity, decouplers, parachutes, heat shields, landing legs, reaction wheels, and science modules.
- `data/science/experiments.json`: Situation multipliers (Surface, Flying Low/High, In Space Low/High) and experiment definitions.
- `data/crafts/*.craft.json`: Portable human-readable craft blueprints shared between VAB and Flight scenes.
