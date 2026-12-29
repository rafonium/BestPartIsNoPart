<div align="center">

<h1>BestPartIsNoPart</h1>

<p>Five reversible in-editor part-consolidation tools and three flight-performance guards that cut Kerbal Space Program 1.12.5 part counts by 50% to 85% while keeping thrust, mass, resources, plumes, and staging intact.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-2.8.0-0284c7?style=flat-square" alt="Version 2.8.0">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/Harmony-2.x-334155?style=flat-square" alt="Harmony 2">
  <img src="https://img.shields.io/badge/ModuleManager-4.2%2B-334155?style=flat-square" alt="ModuleManager 4.2+">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

<p>
  <a href="#overview">Overview</a> |
  <a href="#the-five-consolidation-tools">Five tools</a> |
  <a href="#flight-mesh-baking-and-performance-guards">Performance guards</a> |
  <a href="#compatibility-and-exclusions">Compatibility</a> |
  <a href="#installation">Installation</a> |
  <a href="#building-from-source">Build</a>
</p>

</div>

## Overview

Large KSP vehicles slow down because Unity simulates a separate `Rigidbody`, joint chain, drag evaluation, thermal loop, and render submission for every physical part. BestPartIsNoPart removes that overhead in the VAB and SPH without forcing players to build simpler craft. Five reversible tools consolidate engine clusters, RCS rings, deployable panels, symmetric leaf parts, and arbitrary connected structural or tank subtrees into single parts that retain original mass, cost, center of mass, propellant capacity, thrust, gimbals, and visual plumes.

Every tool is reversible through Part Action Window actions or editor `Ctrl+Z` undo, persists natively inside `.craft` and `.sfs` files, and disables its own flight `Update` loop whenever active animation or differential steering is unnecessary.

| Craft example | Unmodified build | With BestPartIsNoPart | Eliminated overhead |
|---|---:|---:|---|
| Heavy booster with 33 engines, 16 RCS blocks, and 8 lights | `57 parts` | `3 parts` | 54 rigidbodies, 54 joints, and 29 plume lights |
| Four-booster launch vehicle with 16 Sepratrons and 12 stacked tanks | `28 parts` | `8 parts` | 20 parts while stage separation boundaries stay unchanged |
| Orbital station spine with 24 truss, tank, and battery segments plus 8 solar panels | `32 parts` | `2 parts` | 30 parts and up to 90% of static G-Buffer and shadow draw calls |

| Property | Value |
|---|---|
| Target game | Kerbal Space Program 1.12.5 |
| Runtime framework | .NET Framework 4.7.2 |
| Hard dependencies | `ModuleManager` 4.2 or newer, `000_Harmony` |
| Soft-optional integrations | TweakScale, B9PartSwitch, Waterfall, SystemHeat, DeployableEngines, ReStock, FarFutureTechnologies, Kopernicus, z_BetterRCS, FARRedux |
| Weld and Optimizer hotkey | `Alt+W` in VAB and SPH, or toolbar button |
| Performance guards panel | Stock Difficulty Options under `BestPartIsNoPart` |

## The five consolidation tools

```mermaid
flowchart LR
    VAB[VAB and SPH Craft] --> T1[1. Engine Cluster\n1 to 50 nozzles, 36 presets,\nring shutdown, diff thrust]
    VAB --> T2[2. RCS Array\nUp to 32 blocks,\nauto cylinder fit]
    VAB --> T3[3. Deployable Array\nUp to 64 panels,\n2 Hz multi-point sun LOS]
    VAB --> T4[4. Symmetry Merge\nUp to 32 same-parent\nleaf parts or lights]
    VAB --> T5[5. Dynamic Part Weld\nUp to 120 connected parts\nplus Craft Optimizer]
    T1 --> Baker[Flight Static Mesh Baker\n60,000-vertex UInt16 chunks\nFARRedux-safe]
    T2 --> Baker
    T4 --> Baker
    T5 --> Baker
```

### 1. Engine cluster and differential thrust steering

`ModuleBPNPEngineCluster` attaches via `BestPartIsNoPart_EngineCluster.cfg` to stack-mounted liquid, cryogenic, nuclear, and electric engines while excluding solid boosters, intakes, command pods, launch clamps, and SSTU clusters.

- **Presets, 3-ring geometry, and auto-fit.** Packs `1` to `50` nozzles into a single part across `36` built-in layouts including Saturn V `Five_1_4`, Falcon 9 `Nine_1_8`, `SuperHeavy_29`, `N1_30`, `SuperHeavy_33`, and `ThirtySeven_Hex3`, plus custom `BPNP_CLUSTER_LAYOUT` ConfigNodes loaded from `GameDatabase`. Custom 3-ring mode allows `0` to `6` center, `0` to `16` inner, and `0` to `28` outer nozzles up to `50` total, with live spacing, per-ring radius, orbital rotation, vertical offset, nozzle spin, radial or uniform yaw adjustments, and one-click `Auto-Fit to Parent Tank` measuring the parent attachment-plane diameter. Also accessible through the visual **Cluster Studio** tab inside the `Alt+W` HUD with a live 2D top-down nozzle blueprint, parent rim outline, spin heading ticks, and overlap detection.
- **Exact physics, partial mesh baking, and heat scaling.** Scales dry mass and cost via `IPartMassModifier` and `IPartCostModifier`, multiplies `minThrust`, `maxThrust`, fuel flow, `ModuleAlternator` rates, `ModuleSystemHeatEngine.systemPower` by active nozzle count, and `ModuleSystemHeat.volume` plus Far Future `ModuleChargeableEngine` values by total nozzle count. Suppresses `ModuleJettison` shrouds when count exceeds `1`, caps realtime Waterfall plume `Light` components to `4` evenly spaced active nozzles, keeps Slot `0` plus `8` outermost colliders when count exceeds `8`, and optionally bakes rigid non-gimbal, non-emissive hardware on `4+` engine clusters during Flight while leaving gimbaled nozzles, pistons, and emissive bells untouched.
- **Independent ring shutdown and bell glow.** Toggle `Center`, `Inner`, and `Outer` rings independently through PAW buttons or `8` action groups including `Step Down Active Rings` cycling `C+I+O`, `C+I`, `C`, and `All`. Off rings silence Waterfall `EffectRoot`s and particle emitters while `ClusterColorChangerGuard` isolates `Part.mpb` so hover highlights and thermal overlays never illuminate shut-down bells.
- **Differential thrust steering.** `BPNPDifferentialThrustVesselModule` computes pitch and yaw torque across both intra-cluster nozzles and cross-booster engines via `DifferentialThrustRegistry` and a Harmony postfix on `ModuleEngines.UpdateThrottle`. Opposing nozzles throttle down to a configurable floor from `0%` to `95%` with default `50%`, and `ITorqueProvider` reports live pitch and yaw torque to Stock SAS and MechJeb2. In default `Uncovered + Roll` mode, `ModuleGimbal` disables pitch or yaw only on axes covered by differential thrust while keeping roll gimbal active and restoring original gimbal masks losslessly. Waterfall plumes shrink in width and length proportionally to each nozzle's throttle factor and extinguish at or below `3%`.

### 2. Auto-fitted RCS array

`ModuleBPNPRcsArray` turns a single radial RCS thruster block into up to `32` blocks in `1` part. It supports ring counts of `1`, `2`, `3`, `4`, `6`, or `8`, optional dual top-and-bottom rings across a `-25 m` to `+25 m` vertical span with optional `180 deg` second-ring flip, and linear packs of `1` to `4` blocks spaced from `0.05 m` to `1.0 m`.

The module detects the parent cylinder axis automatically on attach or move, centers `part.CoMOffset` across all blocks, compensates TweakScale scaling, scales monopropellant without double-scaling on flight reload, and rebinds both stock `ModuleRCSFX` and Waterfall `RCSController` natively. Its collider LOD retains `5` active colliders when count exceeds `4`, and the module runs with `enabled = false` for `0.000 ms` CPU cost in every scene.

### 3. Deployable solar, radiator, and antenna array

`ModuleBPNPDeployableArray` multiplies standalone solar panels, deployable radiators, and deployable antennas into linear by radial grids of `1` to `8` by `1` to `8`, up to `64` panels in `1` part, with automatic spacing estimation at `1.15x` bounding span and optional odd-row radial stagger.

- **Orientation-leader sun tracking.** Slots sharing the same orientation group behind a single leader so pivot rotation runs in `O(radialCount)` and skips updates when delta stays at or below `0.15 deg`.
- **Multi-point sun occlusion at 2 Hz.** Runs one ScaledSpace planet-eclipse raycast plus per-slot `Physics.Raycast` checks up to `10,000 m`. A Harmony postfix on `ModuleDeployableSolarPanel.CalculateTrackingLOS` prevents Slot `0` self-shadowing from zeroing lit panels and scales stock `efficiencyMult` or `KopernicusSolarPanel.nominalRate` by `litCount / totalCount`.
- **Radiator and antenna math.** Scales `ModuleActiveRadiator` transfer and pump draw, `ModuleSystemHeatRadiator` `convectiveArea` and `temperatureCurve`, `ModuleSystemHeat.volume`, and `ModuleDataTransmitter.antennaPower` via KSP combinable math `basePower * N^antennaCombinableExponent`. The module disables itself at `0.000 ms` whenever single, retracted, broken, or static non-solar.

### 4. One-click same-parent symmetry and sibling merge

`ModuleBPNPSymmetryMerge` merges up to `32` identical, childless, same-parent, same-stage parts into `1` part whenever matching `partInfo.name`, `TweakScale` factor within `0.005`, `B9PartSwitch` subtype, and `ModulePartVariants` index align. Eligible categories cover standalone RCS blocks, radial-only solid or liquid motors such as Sepratrons, standalone `ModuleLight` fixtures, and safe surface-attached passive tanks, batteries, RTGs, reaction wheels, static radiators, and antennas.

- **Symmetric booster awareness.** Merging one group on a radial booster automatically mirrors the identical per-parent merge across all symmetric boosters without crossing decoupler or staging boundaries.
- **Light optimization.** Cloned lights share Slot `0`'s live emissive lens and flare materials at `0.000 ms` sync cost while `maxActiveLights` caps realtime Unity `Light` sources between `1` and `8` with default `4`.
- **Lossless unmerge.** Persists full `ORIG_PART` snapshots inside `BPNP_MERGE_DATA` so `Unmerge` or `Ctrl+Z` respawns every part at its exact pose, fill ratio, and symmetry group.

### 5. Dynamic multi-select part weld and craft optimizer

Press `Alt+W` in the VAB or SPH, or click the BestPartIsNoPart toolbar icon, to open the `BPNPWeldEditorAddon` HUD. Raycast picking highlights the Anchor in cyan, selected parts in green, valid hover targets in yellow or cyan-teal for Crewed Anchor-Only habitats, blocked parts in red with the exact reason, and existing welded assemblies in magenta for one-click unwelding.

- **Part Weld tab.** Supports manual multi-select and `+ Connected Safe` breadth-first flood fill up to `120` parts without climbing past a Crewed, Probe Command, or RCS-Host-Only Anchor root. Enforces a single connected subtree, mirrors welds across symmetric booster stacks, and guards **CryoTanks / SystemHeat** loop compatibility (never absorbing CryoTanks into non-cryo anchors or across mismatched `currentLoopID` loops, while aggregating `ModuleSystemHeat.volume`). Crewed pods, habitats, labs, airlocks, and uncrewed Probe Cores (`ModuleCommand`) act strictly as Anchors while absorbing adjacent passive tanks, batteries, structure, `ModuleReactionWheel`, always-on zero-input RTG `ModuleGenerator` parts, and standalone RCS thrusters (including `InternalRCS`). Cargo Bays, Static Lifting Fuselages, Air Intakes, `ProceduralPart` tanks/cones, and Stock/`ProceduralFairings` base rings act as **RCS-Host-Only Anchors**, absorbing attached RCS blocks cleanly without touching doors, lifting surfaces, procedural meshes, or `DragCubes`.
- **RCS Absorption, Fore/Aft Zone Splitting, & Transparent Pre-Launch Compiler.** Absorbed RCS parts (including `InternalRCS`, Stock RV-105, Linear RCS, and ReStock/Waterfall/z_BetterRCS thrusters) deduplicate identical specs into native `ModuleRCSFX` groups (automatically splitting **Fore / Mid / Aft** zones on hosts spanning `> 2.5 m` or straddling CoM so `MechJeb2 RCS Balancer` and BPNP can throttle nose vs tail independently), preserve Custom Action Groups and `ModuleRestockDepthMask`/`ModuleDepthMask` recessed hull cutouts via shared material pooling (extended to `ModuleBPNPRcsArray` & `ModuleBPNPSymmetryMerge` as well), prune unused inactive variant subtrees and thruster transforms in Flight (cutting `InternalRCS` traversal & `ModuleRCS.FixedUpdate()` overhead up to `6x`), and spawn `ModuleWaterfallFX` components cleanly in Flight. Enabled by default, **Auto-Absorb RCS on Launch** — plus opt-in **Full Pre-Launch Auto-Compact** (Weld + RCS + Leaf Merge + Struts) — runs via Harmony prefix on `ShipConstruction.AssembleForLaunch` (including **ExtraplanetaryLaunchpads / Keelworks** orbital drydock spawns!) *after* KSP backs up the unmodified craft to `ShipConstruction.ShipConfig`, keeping VAB/SPH `.craft` files and `Revert to VAB/SPH` 100% editable.
- **Stage-aware Auto-Compact, Craft Optimizer, & Smart RCS Balancer (`Alt+W` HUD).** Audits the whole craft across five buckets with **Preview 3D**, 1-click **`Auto-Compact Ship`**, and **`Unweld All Assemblies`**. The dedicated **RCS** tab adds a `0.000 ms` Flight-overhead Editor solver (`BPNPRcsBalancer`) measuring Wet/Dry CoM shift and parasitic translation torque across all standalone, array, merged, and absorbed RCS modules, with 1-click **Smart Axis Toggles** (dedicating near-CoM thrusters to pure translation) and convex quadratic **Zero-Torque Translation Limiter** balancing (`10%–100%`) under `Ctrl+Z` undo.
- **Lossless persistence and synthetic attach nodes.** `ModuleBPNPWeld` aggregates dry mass, cost, mass-weighted `weldedCoMOffset`, and all `PartResources`, replays B9PartSwitch and `ModulePartVariants` visual diffs by integer child-index paths, hides Anchor variant controls while welded to prevent state drift, updates `DragCubes`, and creates `bpnp_weld_*` synthetic `AttachNode`s for external children and open stack nodes. A Harmony postfix on `Part.FindAttachNode` stubs synthetic nodes during `.craft` load before `OnLoad` runs. `Unweld` restores every absorbed part, base resource, and external stack or surface attachment in breadth-first order.

## Flight mesh baking and performance guards

### Static mesh baker

`BPNPStaticMeshBaker` executes once during Flight `OnStartFinished` when `bakeStaticMeshes` is enabled on `ModuleBPNPWeld` with `3` or more parts, `ModuleBPNPEngineCluster` with `4` or more engines (rigid non-gimbal/non-emissive sub-meshes only), non-engine `ModuleBPNPSymmetryMerge` with `2` or more parts, and `ModuleBPNPRcsArray` with more than `1` block. On Crewed and Probe Anchor-Only welds, baking touches only absorbed passive slots so IVA windows and probe blinkers remain untouched.

Readable, positive-determinant static meshes group by exact material, shadow casting, shadow receiving, and layer into `60,000`-vertex `UInt16` chunks, upload with `markNoLongerReadable: true` to free system RAM (automatically keeping meshes CPU-readable when `FerramAerospaceResearch` / `FARRedux` is detected so voxelization reads the combined hull cleanly), disable original `MeshRenderer`s while leaving colliders active, and destroy runtime meshes explicitly in `OnDestroy` to prevent VRAM leaks.

### Difficulty Options performance guards

Configure three optional runtime guards under `ESC`, `Settings`, `Difficulty Options`, `BestPartIsNoPart`:

| Guard | Default | Configurable range | Behavior |
|---|---|---|---|
| Background base physics sleep | Enabled at `120 m` sleep, `90 m` wake, `>= 30` parts | Sleep `50` to `350 m`, wake `30` to `300 m`, minimum `10` to `200` parts | Checks loaded vessels at `2 Hz`. Stationary background `LANDED` or `PRELAUNCH` vessels below `0.1 m/s` and `0.05 rad/s` for `3.0 s` enter rails via tightened per-vessel `VesselRanges`, then wake automatically on approach, switch, collision, quicksave, or scene load. |
| IVA portrait camera rate limiter | `4 FPS`, pause when hidden | `1` to `15 FPS`, pause toggle | Harmony prefixes on `Kerbal.kerbalAvatarUpdate` and `kerbalSeatCamUpdate` throttle portrait renders and pause them in Map View, `F2` hidden HUD, IVA view, or inactive `KerbalPortraitGallery`. |
| PAW read-only label GC throttler | `15 Hz` | `5` to `30 Hz` | Harmony prefixes on `UIPartActionLabel`, `UIPartActionThermalDisplay`, and `UIPartActionAeroDisplay` throttle string rebuilds while interactive sliders and buttons stay at full frame rate. |
| Auto-Absorb RCS on Launch | Enabled (`All standalone RCS`) | Enable/disable, `InternalRCS Only`, `Fore/Aft Zone Split` | Transparently absorbs standalone leaf RCS blocks into their host parts during `ShipConstruction.AssembleForLaunch` (including Keelworks / EL orbital builds) while leaving VAB/SPH `.craft` files and `Revert to VAB/SPH` 100% unmodified. |
| Full Pre-Launch Auto-Compact | Disabled (Opt-In) | Enable/disable + `Convert Struts` toggle | Transparently compiles Stage-Safe Weld Islands (Cryo/SystemHeat loop-aware), Leaf Merges, Struts -> Autostrut, and RCS Absorption on launch while keeping VAB/SPH `.craft` 100% editable on Revert. |

<details>
<summary>Harmony patch inventory and architectural notes</summary>

`BPNPHarmonyBootstrap` runs at `[KSPAddon(Instantly, true)]` under Harmony ID `BestPartIsNoPart.Harmony` and installs 20 hooks:

1. `ModulePartVariants.RefreshVariant` postfix to sync clones.
2. `ModuleEngines.Activate` prefix to block ignition when all cluster rings are off.
3. `ModuleEngines.UpdateThrottle` postfix for `O(1)` cross-part differential thrust scaling.
4. `Part.FindAttachNode(string)` postfix to lazy-create `bpnp_weld_*` synthetic nodes on `.craft` load.
5. `ModuleColorChanger.Start` and `UpdateColor` hooks plus `Part.SetHighlight` and `MaterialColorUpdater.Update` postfixes to isolate active bell glow per ring.
6. `TweakScale.CallHandlers` and `ModuleB9PartSwitch.UpdateSubtype` and `UpdateOnStart` prefix and postfix pairs to unscale, protect merged resources, and resync clones.
7. `ModuleWaterfallFX.Initialize` last-priority postfix to bind per-slot plumes and 4-light culling after `TweakScale_Waterfall`.
8. `ModuleDeployablePart.Extend`, `Retract`, and `breakPanels` postfixes plus `ModuleDeployableSolarPanel.CalculateTrackingLOS` postfix for array sync and multi-point sun occlusion.
9. `Kerbal.kerbalAvatarUpdate`, `kerbalSeatCamUpdate`, `UIPartActionLabel.UpdateItem`, `UIPartActionThermalDisplay.UpdateItem`, and `UIPartActionAeroDisplay.UpdateItem` prefixes for flight performance guards.

</details>

## Compatibility and exclusions

- **Automatic safety exclusions.** Wings, control surfaces, FAR modules, wheels and `KSPWheel`, landing legs, decouplers, docking ports, parachutes and `RealChute`, fairings, launch clamps, robotics, science experiments, resource converters, harvesters, cargo inventories, struts, and fuel lines are blocked from Merge and Weld. `ProceduralParts` parts are excluded from Merge and Weld, and `SSTUModularEngineCluster` parts are excluded from Engine Cluster.
- **Mesh baker safeguards.** `BPNPStaticMeshBaker` skips non-readable meshes, negative-determinant mirrored parts, animated hierarchies, `Waterfall_FX_*`, `ModuleLight` lens and flare renderers, and engine merges.
- **GPU-bound craft.** Small vessels under 40 parts see smaller frame-rate improvements than high-part boosters and orbital stations.

## Installation

1. Install `ModuleManager` `4.2` or newer and [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP).
2. Download the latest release archive from [GitHub Releases](https://github.com/rafonium/BestPartIsNoPart/releases).
3. Extract `BestPartIsNoPart` into `GameData/`.

```text
GameData/
└── BestPartIsNoPart/
    ├── Patches/
    │   ├── BestPartIsNoPart_DeployableArray.cfg
    │   ├── BestPartIsNoPart_EngineCluster.cfg
    │   ├── BestPartIsNoPart_RcsArray.cfg
    │   ├── BestPartIsNoPart_SymmetryMerge.cfg
    │   └── BestPartIsNoPart_Weld.cfg
    ├── BestPartIsNoPart.dll
    └── BestPartIsNoPart.version
```

## Building from source

Targets `.NET Framework 4.7.2` against KSP 1.12.5 core, Unity extras, and `0Harmony.dll`.

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build BestPartIsNoPart -Configuration Release -Zip
```

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
