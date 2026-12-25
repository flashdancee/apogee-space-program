# Apogee Space Program

An open, moddable, **64-bit spiritual successor to Kerbal Space Program** built with **Godot 4.8 (`.NET / C#`)** and **Jolt 3D Physics**.

## Key Architectural Highlights

- **Zero Space Kraken (64-bit `SimCore`)**: All orbital mechanics, Keplerian elements, patched conics, Sphere of Influence (SoI) transitions, and maneuver nodes live in a pure 64-bit `double` C# library (`src/SimCore`) completely decoupled from the 3D engine.
- **No Wobbly Noodle Rockets**: Contiguous rocket stages are simulated as a **single compound Jolt `RigidBody3D`** with dynamically computed Center of Mass and composite Moment of Inertia tensor (Parallel Axis Theorem), paired with an analytical structural stress & G-load model. Decoupling cleanly splits the vessel graph into independent rigid bodies.
- **Data-Driven & Moddable from Day One**: Every rocket part (`src/Game/data/parts/*.json`), celestial body (`src/Game/data/bodies/starter_system.json`), science experiment (`src/Game/data/science/experiments.json`), and craft preset (`src/Game/data/crafts/*.craft.json`) is plain JSON.
- **Complete Launch → Orbit → Moon → Return Loop**:
  - **Vehicle Assembly Building (VAB)**: 3D snap-node building, 1x–8x radial symmetry, CoM/CoT/CoL overlays, live stage-by-stage Δv & TWR calculator, drag/reorder staging, `.craft.json` save/load, and 3 starter rockets (*Hopper*, *Orbiter-1*, *Lunar Lander*).
  - **Flight Scene**: Floating origin recentering, procedural quadtree cube-sphere planetary terrain, Rayleigh/Mie atmospheric limb scattering shader, 3D **NavBall** with orbital/maneuver markers, 3-axis PID **SAS** flight computer, vacuum-expanding exhaust plumes, reentry heating & ablative heat shields, parachutes, landing legs, and QuickSave/QuickLoad (`F5`/`F9`).
  - **3D Map View & Maneuver Nodes**: Seamless toggle (`M`), analytical conic orbit trajectories, patched-conic Moon encounter prediction, interactive 6-axis Maneuver Node gizmo with burn-time countdown, On-Rails Time Warp (`1x`–`100,000x`), and Science & Mission Recovery.

## Starter Solar System (1/10th Scale)

| Body | Type | Radius | Surface Gravity | Atmosphere | Orbit Radius |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Solis** | Star | 261,600 km | 17.1 m/s² | — | Center |
| **Aurelia** | Homeworld | 600 km | 9.81 m/s² | 70 km (1 atm SL) | 13,599,840 km |
| **Selene** | Inner Moon | 200 km | 1.63 m/s² | Vacuum | 12,000 km (around Aurelia) |
| **Mintaka** | Outer Icy Moon | 60 km | 0.49 m/s² | Vacuum | 47,000 km (6° inclined) |

## Quick Start

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/) (10.0+, required by Godot 4.8)
- [Godot Engine 4.8 (.NET / C# edition)](https://godotengine.org/download/)

### Run Automated Tests
```bash
dotnet test SpaceProgram.sln --configuration Release
```

### Run the Game
1. Open **Godot 4.8 (.NET)** and import `src/Game/project.godot`.
2. Press **F5** (Build & Run) to launch into the Main Menu, VAB, or starter crafts.

### Headless Smoke Verification (Linux/CI)
```bash
dotnet build src/Game/ApogeeGame.csproj
godot --headless --path src/Game --import --quit
godot --headless --path src/Game --scene res://scenes/HeadlessSmokeTest.tscn --quit
```

## Flight Controls

| Input | Action |
| :--- | :--- |
| `W` / `S` | Pitch down / up |
| `A` / `D` | Yaw left / right |
| `Q` / `E` | Roll left / right |
| `Shift` / `Ctrl` | Throttle up / down |
| `Z` / `X` | Full throttle / Cut throttle |
| `Space` | Activate next stage |
| `T` | Toggle SAS Stability Assist |
| `G` | Toggle Landing Legs |
| `M` | Toggle Flight View / 3D Map View |
| `.` / `,` | Increase / decrease Time Warp |
| `F5` / `F9` | QuickSave / QuickLoad |
| Right-Drag / Scroll | Orbit camera / zoom |

## Documentation
- [Architecture Specification](docs/architecture.md)
- [Design Pillars & KSP Lessons](docs/design-pillars.md)

## License
MIT License — see [LICENSE](LICENSE).
