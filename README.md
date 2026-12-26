# Apogee Space Program

An open, moddable, **64-bit spiritual successor to Kerbal Space Program** built with **Godot 4.8 (`.NET / C#`)** and **Jolt 3D Physics**.

## Key Architectural Highlights

- **Zero Space Kraken (64-bit `SimCore`)**: All orbital mechanics, Keplerian elements, patched conics, Sphere of Influence (SoI) transitions, and maneuver nodes live in a pure 64-bit `double` C# library (`src/SimCore`) completely decoupled from the 3D engine.
- **No Wobbly Noodle Rockets**: Contiguous rocket stages are simulated as a **single compound Jolt `RigidBody3D`** with dynamically computed Center of Mass and composite Moment of Inertia tensor (Parallel Axis Theorem), paired with an analytical structural stress & G-load model. Decoupling cleanly splits the vessel graph into independent rigid bodies.
- **Data-Driven & Moddable from Day One**: Every rocket part (`src/Game/data/parts/*.json`), celestial body (`src/Game/data/bodies/starter_system.json`), tech node & contract (`src/Game/data/career/*.json`), science experiment (`src/Game/data/science/experiments.json`), and craft preset (`src/Game/data/crafts/*.craft.json`) is plain JSON.
- **Authentic KSP Career Progression Foundation**:
  - **Space Center Hub (`SpaceCenter.tscn`)**: Manage **Funds**, **Science**, and **Reputation**, view contextual "Next Step" guidance, inspect active contracts, and upgrade **6 Space Center Facilities (Levels 1–3)**: Launch Pad (18 t → 140 t → Unlimited), VAB (30 → 255 → Unlimited parts), Mission Control (3 → 7 → Unlimited active contracts), R&D (≤ 100 Sci cap & Surface Sample lock → ≤ 500 → Unlimited), Tracking Station (L2 unlocks Maneuver Nodes), and Astronaut Complex (L2 unlocks Orbital EVA).
  - **Mission Control & World-Firsts**: Explicitly **Accept** (with upfront `AdvanceFunds`), **Decline**, or **Cancel** storyline contracts—starting with *"Launch our first vessel! (Reach 1,000 m)"* and *"Gather scientific data from Aurelia"*—plus Reputation-scaled procedural contracts and automatic **World-Firsts** altitude/speed/distance/orbital milestone rewards.
  - **KSP Science & R&D Tech Tree**: 7 biome/situation-aware experiments (*Crew Report*, *EVA Report*, *Mystery Goo*, *2HOT Thermometer*, *PresMat Barometer*, *SC-1 Materials*, *Surface Sample*) with **Keep (100% on Recovery)** vs. **Transmit (partial % via Communotron-16 Antenna)**, diminishing archive returns, Craft Flight Recovery Science bonuses, distance-scaled part funds refunds (98% near Space Center → 50% far side), and an **11-node Tech Tree** spanning Tier 0 (*Start* with the **Flea-1** SRB starter rocket) to Tier 4 (*Heavy Rocketry*). Auto-saves persistently to `user://career_save.json` across Career, Science, and Sandbox modes.
- **Complete Orbital & Spaceplane Operations (Milestones 1 & 2)**:
  - **VAB & Spaceplane Hangar (SPH)**: **32 moddable JSON parts**, 1x–8x radial symmetry, CoM/CoT/CoL overlays, live stage-by-stage Δv/TWR, Career facility/budget/tech-tree launch checks, and 6 starter crafts (*Flea-1*, *Hopper*, *Orbiter-1*, *Gemini Docking Shuttle*, *Selene Explorer III*, and *AeroDart Mk1 Jet*).
  - **Flight Scene & Procedural Spaceflight Audio**: Floating origin, procedural planetary terrain + Aurelia Launchpad & 1,400 m Runway, lifting-wing airfoil & air-breathing jet physics, real-time procedural DSP audio (`AudioStreamGenerator`), 3D **NavBall** with orbital/maneuver/target rendezvous markers, PID **SAS**, 6-DOF **RCS** translation, live **Apogee Station Alpha** orbital docking & undocking, reentry heating & ablative heat shields, parachutes, and QuickSave/QuickLoad (`F5`/`F9`).
  - **3D Astronaut EVA & Map View**: Step out on EVA (`V`), hop across low-gravity moons or fly orbital MMU jetpacks, plant persistent 3D expedition flags (`F`), toggle 3D Map View (`M`) with patched conics & 6-axis Maneuver Nodes, and On-Rails Time Warp (`1x`–`100,000x`).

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
2. Press **F5** (Build & Run) to launch into the Main Menu, Mission Control / R&D, VAB/SPH, or starter crafts.

### Headless Smoke Verification (Linux/CI)
```bash
dotnet build src/Game/ApogeeGame.csproj
godot --headless --path src/Game --import --quit
godot --headless --path src/Game res://scenes/HeadlessSmokeTest.tscn
```

## Flight, RCS & EVA Controls

| Input | Action |
| :--- | :--- |
| `W` / `S` / `A` / `D` / `Q` / `E` | Pitch / Yaw / Roll attitude (or EVA walk/jetpack) |
| `Shift` / `Ctrl` / `Z` / `X` | Throttle up / down / full / cut (or EVA jetpack up/down) |
| `Space` | Activate next stage (or EVA surface jump) |
| `T` | Toggle SAS Stability Assist |
| `R` + `I`/`J`/`K`/`L`/`H`/`N` | Toggle RCS & 6-DOF orbital translation for docking |
| `U` | Undock joined docking ports |
| `V` / `F` / `B` | Go EVA / Plant Expedition Flag / Board Capsule |
| `G` | Toggle Landing Legs / Runway Gear |
| `M` | Toggle Flight View / 3D Map View |
| `.` / `,` | Increase / decrease Time Warp |
| `F5` / `F9` | QuickSave / QuickLoad |
| Right-Drag / Scroll | Orbit camera / zoom |

## Documentation
- [Architecture Specification](docs/architecture.md)
- [Design Pillars & KSP Lessons](docs/design-pillars.md)

## License
MIT License — see [LICENSE](LICENSE).
