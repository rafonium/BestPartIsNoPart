<div align="center">

<h1>BestPartIsNoPart</h1>

<p>Five reversible in-editor part-consolidation tools, a Smart RCS Balancer, and five flight and pre-launch performance systems that cut Kerbal Space Program 1.12.5 part counts by 50% to 85% while keeping thrust, mass, resources, plumes, SystemHeat loops, and staging intact.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-2.9.1-0284c7?style=flat-square" alt="Version 2.9.1">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/Harmony-26%20hooks-334155?style=flat-square" alt="26 Harmony hooks">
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

Large KSP vehicles slow down because Unity simulates a separate `Rigidbody`, joint chain, drag evaluation, thermal loop, and render submission for every physical part. BestPartIsNoPart removes that overhead in the VAB and SPH without forcing players to build simpler craft. Five reversible tools consolidate engine clusters, RCS rings, deployable panels, symmetric leaf parts, and connected structural, tank, cryo, or RCS subtrees into single parts that retain original mass, cost, center of mass, propellant capacity, thrust, gimbals, thermal loops, and visual plumes.

Every tool is reversible through Part Action Window actions or editor `Ctrl+Z` undo, persists inside `.craft` and `.sfs` files, and disables its own flight `Update` loop whenever active animation or differential steering is unnecessary.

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
| Soft-optional integrations | TweakScale, B9PartSwitch, Waterfall, SystemHeat, CryoTanks, DynamicBatteryStorage, NearFutureElectrical, InternalRCS, Mk3ShuttleTPS, NFLVSpaceplane, OPTAeroProfile, ProceduralParts, ProceduralFairings, DeployableEngines, ReStock, FarFutureTechnologies, Kopernicus, z_BetterRCS, FARRedux, MechJeb2, ExtraplanetaryLaunchpads, Keelworks |
| Editor HUD hotkey | `Alt+W` in VAB and SPH for the pure-vector uGUI 4-tab Weld, Optimizer, Cluster Studio, and Smart RCS Balancer window (zero IMGUI, VectorHUD stepped matte tactical aerospace design) |
| Runtime guards panel | Stock Difficulty Options under `BestPartIsNoPart` |

## The five consolidation tools

```mermaid
flowchart LR
    VAB[VAB and SPH Craft] --> T1[1. Engine Cluster\n1 to 50 nozzles, 36 presets,\nCluster Studio, diff thrust]
    VAB --> T2[2. RCS Array\nUp to 32 blocks,\nauto cylinder fit]
    VAB --> T3[3. Deployable Array\nUp to 64 panels,\n2 Hz multi-point sun LOS]
    VAB --> T4[4. Symmetry Merge\nUp to 32 same-parent\nleaf parts or lights]
    VAB --> T5[5. Dynamic Part Weld\nUp to 120 parts, Cryo/SH,\nUnified RCS + Pre-Launch Compiler]
    T1 --> Baker[Flight Static Mesh Baker\n60,000-vertex UInt16 chunks\nFARRedux-safe]
    T2 --> Baker
    T4 --> Baker
    T5 --> Baker
```

### 1. Engine cluster and differential thrust steering

`ModuleBPNPEngineCluster` attaches via `BestPartIsNoPart_EngineCluster.cfg` to stack-mounted liquid, cryogenic, nuclear, and electric engines while excluding solid boosters, intakes, command pods, launch clamps, and SSTU clusters.

- **Presets, 3-ring geometry, and Cluster Studio.** Packs `1` to `50` nozzles into a single part across `36` built-in layouts across `Basic`, `Inline`, `Grid`, `Ring`, `Heavy`, and `Custom` categories including Saturn V `Five_1_4`, Falcon 9 `Nine_1_8`, `SuperHeavy_29`, `N1_30`, `SuperHeavy_33`, and `ThirtySeven_Hex3`, plus custom `BPNP_CLUSTER_LAYOUT` ConfigNodes loaded from `GameDatabase`. Custom 3-ring mode allows `0` to `6` center, `0` to `16` inner, and `0` to `28` outer nozzles up to `50` total, with live spacing, per-ring radius, orbital rotation, vertical offset, nozzle spin, radial or uniform yaw, one-click `Auto-Fit to Parent Tank`, and a 2D top-down blueprint with parent rim outline, spin heading ticks, and overlap detection inside the `Alt+W` Cluster tab.
- **Exact physics, partial mesh baking, and heat scaling.** Scales dry mass and cost via `IPartMassModifier` and `IPartCostModifier`, multiplies `minThrust`, `maxThrust`, fuel flow, `ModuleAlternator` rates, `ModuleSystemHeatEngine.systemPower` by active nozzle count, and `ModuleSystemHeat.volume` plus Far Future `ModuleChargeableEngine` values by total nozzle count. Suppresses `ModuleJettison` shrouds when count exceeds `1`, caps realtime Waterfall plume `Light` components to `4` evenly spaced active nozzles, keeps Slot `0` plus `8` outermost colliders when count exceeds `8`, and bakes rigid non-gimbal, non-emissive hardware on `4+` engine clusters during Flight while leaving gimbaled nozzles, pistons, and emissive bells untouched.
- **Independent ring shutdown and bell glow.** Toggle `Center`, `Inner`, and `Outer` rings independently through PAW buttons or `8` action groups including `Step Down Active Rings` cycling `C+I+O`, `C+I`, `C`, and `All`. Off rings silence Waterfall `EffectRoot`s and particle emitters while `ClusterColorChangerGuard` isolates `Part.mpb` so hover highlights and thermal overlays never illuminate shut-down bells.
- **Differential thrust steering.** `BPNPDifferentialThrustVesselModule` computes pitch and yaw torque across intra-cluster nozzles and cross-booster engines via `DifferentialThrustRegistry` and a Harmony postfix on `ModuleEngines.UpdateThrottle`. Opposing nozzles throttle down to a configurable floor from `0%` to `95%` with default `50%`, and `ITorqueProvider` reports live pitch and yaw torque to Stock SAS and MechJeb2. In default `Uncovered + Roll` mode, `ModuleGimbal` disables pitch or yaw only on axes covered by differential thrust while keeping roll gimbal active. Waterfall plumes shrink proportionally to each nozzle's throttle factor and extinguish at or below `3%`.

### 2. Auto-fitted RCS array

`ModuleBPNPRcsArray` turns a single radial RCS thruster block into up to `32` blocks in `1` part. It supports ring counts of `1`, `2`, `3`, `4`, `6`, or `8`, optional dual top-and-bottom rings across a `-25 m` to `+25 m` vertical span with optional `180 deg` second-ring flip, and linear packs of `1` to `4` blocks spaced from `0.05 m` to `1.0 m`.

The module detects the parent cylinder axis on attach or move, centers `part.CoMOffset` across all blocks, compensates TweakScale scaling, scales monopropellant without double-scaling on flight reload, pools `ModuleRestockDepthMask` and `ModuleDepthMask` materials, and rebinds both stock `ModuleRCSFX` and Waterfall `RCSController`. Collider LOD retains `5` active colliders when count exceeds `4`, and the module runs with `enabled = false` for `0.000 ms` CPU cost in every scene.

### 3. Deployable solar, radiator, and antenna array

`ModuleBPNPDeployableArray` multiplies standalone solar panels, deployable radiators, and deployable antennas into linear by radial grids of `1` to `8` by `1` to `8`, up to `64` panels in `1` part, with automatic spacing estimation at `1.15x` bounding span and optional odd-row radial stagger.

- **Orientation-leader sun tracking.** Slots sharing the same orientation group behind one leader so pivot rotation runs in `O(radialCount)` and skips updates when delta stays at or below `0.15 deg`.
- **Multi-point sun occlusion at 2 Hz.** Runs one ScaledSpace planet-eclipse raycast plus per-slot `Physics.Raycast` checks up to `10,000 m`. A Harmony postfix on `ModuleDeployableSolarPanel.CalculateTrackingLOS` stops Slot `0` self-shadowing from zeroing lit panels and scales stock `efficiencyMult` or `KopernicusSolarPanel.nominalRate` by `litCount / totalCount`.
- **Radiator and antenna math.** Scales `ModuleActiveRadiator` transfer and pump draw, `ModuleSystemHeatRadiator` `convectiveArea` and `temperatureCurve`, `ModuleSystemHeat.volume`, and `ModuleDataTransmitter.antennaPower` via `basePower * N^antennaCombinableExponent`. The module disables itself at `0.000 ms` whenever single, retracted, broken, or static non-solar.

### 4. One-click same-parent symmetry and sibling merge

`ModuleBPNPSymmetryMerge` merges up to `32` identical, childless, same-parent, same-stage parts into `1` part whenever `partInfo.name`, `TweakScale` factor within `0.005`, `B9PartSwitch` subtype, and `ModulePartVariants` index align. Eligible categories cover standalone RCS blocks, radial-only solid or liquid motors such as Sepratrons, standalone `ModuleLight` fixtures, and surface-attached passive tanks, batteries, RTGs, reaction wheels, static radiators, and antennas.

- **Symmetric booster awareness.** Merging one group on a radial booster mirrors the identical per-parent merge across all symmetric boosters without crossing decoupler or staging boundaries.
- **Light and depth-mask optimization.** Cloned lights share Slot `0`'s live emissive lens and flare materials at `0.000 ms` sync cost while `maxActiveLights` caps realtime Unity `Light` sources between `1` and `8` with default `4`, and absorbed depth masks share pooled materials.
- **Lossless unmerge.** Persists full `ORIG_PART` snapshots inside `BPNP_MERGE_DATA` so `Unmerge` or `Ctrl+Z` respawns every part at its exact pose, fill ratio, and symmetry group.

### 5. Dynamic multi-select part weld, RCS absorption, and craft optimizer

Press `Alt+W` in the VAB or SPH, or click the BestPartIsNoPart toolbar icon, to open the pure-vector uGUI `BPNPStudioWindow` (`420x456 px`, fixed layout across all 4 tabs, header-draggable, matte tactical aerospace styling matching VectorHUD with zero `OnGUI()` overhead) covering `WELD`, `OPT`, `CLUSTER`, and `RCS`. Raycast picking highlights the Anchor in cyan, selected parts in green, valid hover targets in amber or cyan for special Anchors, blocked parts in red with the exact reason, and existing welded assemblies in purple for one-click unwelding.

- **Part Weld, Lifting Fuselages/Static Wings, Cargo Bays/Containers & Dynamic Functional Subsystems.** Supports manual multi-select and `+ SAFE TREE` flood fill up to `120` parts without climbing past a Crewed, Probe Command, Cargo Bay, Cargo Container, or RCS-Host-Only Anchor root.
  - **Lifting-body fuselages & coplanar static wings** (`ModuleLiftingSurface` / `FARWingAerodynamicModel` — e.g. NFLVSpaceplane, OPT, Mk2, static wing panels) weld with linear `deflectionLiftCoeff` summation, lift-weighted `CoLOffset`, coplanarity/curve validation, and `ModuleOPTAeroProfile` lock/sync (moving control surfaces and procedural wings remain excluded).
  - **Cargo Bays, Service Bays, Structural Tubes (`ModuleCargoBay`) & Cargo Containers (`ModuleInventoryPart`)** operate as Full Anchor-Only hosts (retaining doors, inventories, and `DragCubes` untouched; never auto-promoted by Auto-Compact so interior payloads stay editable).
  - **Dynamic subsystem absorption:** Absorbs standalone `ModuleLight` fixtures (grouped `BPNP_LT_G*` dynamic `ModuleLight` with 4-light GPU cap & shared lens/flare materials), fixed non-deployable Stock/SystemHeat radiators (`ModuleActiveRadiator` / `ModuleSystemHeatRadiator`), NearFutureElectrical decaying RTGs (`ModuleRadioisotopeGenerator` grouped by `HalfLife`), unique non-animated static science sensors (`ModuleScienceExperiment`), static non-deployable antennas (`ModuleDataTransmitter`), Ore tanks (`ModuleFuelJettison`), plus dynamic `ModuleSystemHeat` and `ModuleCryoTank`/`ModuleSystemHeatCryoTank` transfer onto non-cryo anchors. `ProceduralPart` tanks/cones, Air Intakes, and Stock/`ProceduralFairings` base rings remain RCS-Host-Only Anchors.
- **Unified RCS absorption, Fore/Mid/Aft zones, and Pre-Launch Compiler.** Absorbed standalone RCS parts including `InternalRCS`, Stock RV-105, Linear RCS, ReStock, Waterfall, and `z_BetterRCS` deduplicate identical specs into native `ModuleRCSFX` groups. On hosts spanning over `2.5 m` axially or straddling CoM where `minZ < -0.6` and `maxZ > 0.6`, thrusters split into **Fore**, **Mid**, and **Aft** zones so MechJeb2 RCS Balancer and BPNP can throttle nose and tail independently. Custom Action Groups and `ModuleRestockDepthMask` cutouts carry over with shared material pooling, unused inactive variant subtrees and thruster transforms prune in Flight for up to `6x` lower `ModuleRCS.FixedUpdate` cost, and `ModuleWaterfallFX` spawns on Flight load with clean `fxVector` plume transforms. Enabled by default, **Auto-Absorb RCS on Launch**, plus opt-in **Full Pre-Launch Auto-Compact**, executes via Harmony prefix on `ShipConstruction.AssembleForLaunch` including ExtraplanetaryLaunchpads and Keelworks orbital drydock spawns after KSP snapshots `ShipConstruction.ShipConfig`, so `.craft` files and `Revert to VAB/SPH` stay editable.
- **Stage-aware Optimizer and Smart RCS Balancer.** The `Optimizer` tab audits `5` buckets covering `Mergeable`, `Struts`, `RcsSymmetry`, `AutoCompactPreview`, and `AbsorbableRcs` with `Preview 3D`, `Auto-Compact Ship`, and `Unweld All Assemblies`. The `Rcs` tab runs `BPNPRcsBalancer` in the editor at `0.000 ms` Flight overhead across `Mid`, `Wet`, and `Dry` CoM modes, toggling near-CoM rotational axes off when lever arm is below `0.75 m` and `30%` of best lever on craft at least `1.8 m` long, and running a 48-iteration convex quadratic zero-torque translation limiter solving `thrustPercentage` in `10%` to `100%` rounded to `0.5%` under single `Ctrl+Z` undo.
- **Lossless persistence and synthetic attach nodes.** `ModuleBPNPWeld` aggregates dry mass, cost, mass-weighted `weldedCoMOffset`, and all `PartResources`, replays B9PartSwitch and `ModulePartVariants` visual diffs by integer child-index paths, updates `DragCubes`, and creates `bpnp_weld_*` synthetic `AttachNode`s via a Harmony postfix on `Part.FindAttachNode`.

## Flight mesh baking and performance guards

### Static mesh baker

`BPNPStaticMeshBaker` executes once during Flight `OnStartFinished` when `bakeStaticMeshes` is enabled on `ModuleBPNPWeld` with `3` or more parts, `ModuleBPNPEngineCluster` with `4` or more engines for rigid non-gimbal sub-meshes, non-engine `ModuleBPNPSymmetryMerge` with `2` or more parts, and `ModuleBPNPRcsArray` with more than `1` block. On Crewed and Probe Anchor-Only welds, baking touches only absorbed passive slots so IVA windows and probe lights stay untouched.

Readable, positive-determinant static meshes group by exact material, shadow flags, and layer into `60,000`-vertex `UInt16` chunks, upload with `markNoLongerReadable: true` to free system RAM, keep meshes CPU-readable whenever `FerramAerospaceResearch` or `FARRedux` is detected so FAR voxelization reads combined hulls accurately, disable original `MeshRenderer`s while leaving colliders active, and destroy runtime meshes in `OnDestroy`.

### Difficulty Options guards and pre-launch compilers

Configure five optional runtime systems under `ESC`, `Settings`, `Difficulty Options`, `BestPartIsNoPart`:

| Option | Default | Configurable range | Behavior |
|---|---|---|---|
| Background base physics sleep | Enabled at `120 m` sleep, `90 m` wake, `>= 30` parts | Sleep `50` to `350 m`, wake `30` to `300 m`, min `10` to `200` parts | Checks loaded vessels at `2 Hz`. Stationary `LANDED` or `PRELAUNCH` bases below `0.1 m/s` and `0.05 rad/s` for `3.0 s` enter rails via per-vessel `VesselRanges`, then wake on approach, switch, collision, quicksave, or scene load. |
| IVA portrait camera rate limiter | `4 FPS`, pause when hidden | `1` to `15 FPS`, pause toggle | Prefixes on `Kerbal.kerbalAvatarUpdate` and `kerbalSeatCamUpdate` throttle portrait renders and pause in Map View, `F2` hidden HUD, IVA view, or inactive `KerbalPortraitGallery`. |
| PAW read-only label GC throttler | `15 Hz` | `5` to `30 Hz` | Prefixes on `UIPartActionLabel`, `UIPartActionThermalDisplay`, and `UIPartActionAeroDisplay` throttle string rebuilds while interactive controls stay at full frame rate. |
| Auto-Absorb RCS on Launch | Enabled, all standalone RCS | Enable, `InternalRCS Only`, `Fore/Aft Zone Split` | Absorbs standalone leaf RCS blocks into host parts during `ShipConstruction.AssembleForLaunch`, including Keelworks and EL orbital builds, while leaving VAB and SPH `.craft` files untouched on Revert. |
| Full Pre-Launch Auto-Compact | Disabled, opt-in | Enable plus `Convert Struts` toggle | Compiles Stage-Safe Weld Islands, Leaf Merges, Struts to Autostrut, and RCS Absorption on launch while keeping `.craft` files editable on Revert. |

<details>
<summary>Complete 24-hook Harmony patch inventory</summary>

`BPNPHarmonyBootstrap` runs at `[KSPAddon(Instantly, true)]` under Harmony ID `BestPartIsNoPart.Harmony` and installs `24` hooks:

1. `ModulePartVariants.RefreshVariant` postfix to sync clones.
2. `ModuleEngines.Activate` prefix to block ignition when all cluster rings are off.
3. `ModuleEngines.UpdateThrottle` postfix for `O(1)` cross-part differential thrust scaling.
4. `Part.FindAttachNode(string)` postfix to lazy-create `bpnp_weld_*` synthetic nodes on `.craft` load.
5. `ModuleColorChanger.Start` postfix, `ModuleColorChanger.UpdateColor` prefix, `Part.SetHighlight` postfix, and `MaterialColorUpdater.Update` postfix to isolate active bell glow per ring.
6. `TweakScale.CallHandlers` prefix and postfix plus `ModuleB9PartSwitch.UpdateSubtype` and `UpdateOnStart` prefix and postfix pairs to unscale, protect merged resources, and resync clones.
7. `ModuleWaterfallFX.Initialize` last-priority postfix for per-slot plumes and 4-light culling, plus `TweakScale_Waterfall` null `Handlers` prefix guard.
8. `DynamicBatteryStorage.ModuleCryoTankPowerHandler.ReloadModuleNode` prefix for absorbed CryoTank electrical accounting.
9. `ModuleDeployablePart.Extend`, `Retract`, and `breakPanels` postfixes plus `ModuleDeployableSolarPanel.CalculateTrackingLOS` postfix for array sync and multi-point sun occlusion.
10. `Kerbal.kerbalAvatarUpdate`, `kerbalSeatCamUpdate`, `UIPartActionLabel.UpdateItem`, `UIPartActionThermalDisplay.UpdateItem`, and `UIPartActionAeroDisplay.UpdateItem` prefixes for flight performance guards.
11. `ShipConstruction.AssembleForLaunch` prefix for Pre-Launch RCS Auto-Bake and Full Pre-Launch Auto-Compact.

</details>

## Compatibility and exclusions

- **Automatic safety exclusions and config overrides.** Moving control surfaces (`ModuleControlSurface`, `ModuleAeroSurface`, `FARControllableSurface`), procedural wings (`WingProcedural`), wheels and `KSPWheel`, landing legs, decouplers, docking ports, parachutes and `RealChute`, launch clamps, robotics, animated or duplicate science experiments, resource converters, harvesters, `ModuleCometDrill`, active SystemHeat machines (`ModuleSystemHeatSink`, `ModuleSystemHeatExchanger`, `ModuleSystemHeatEngine`, `ModuleSystemHeatBaseConverterAdapter`, `ModuleSystemHeatFissionFuelContainer`, `ModuleSystemHeatCometHarvester`), struts, and fuel lines are blocked from Merge and Weld. `Mk3ShuttleTPS` and `NFLVSpaceplaneTPS` thermal-coated tanks, adapters, mounts, batteries, lifting fuselages, and RCS parts are supported natively with full `bindMap`, `tpsTuckProfile`, mirror-mesh replay, and thermal-state consistency checks. Cargo Bays and Cargo Containers act as Full Anchor-Only hosts; `ProceduralPart` tanks/cones, Air Intakes, and Stock/`ProceduralFairings` base rings act as RCS-Host-Only Anchors. Third-party module rules can also be extended via `BPNP_PART_SAFETY` (`allowModule`, `anchorOnlyModule`, `blockModule`) in `BestPartIsNoPart_SafetyCompat.cfg`. `SSTUModularEngineCluster` parts are excluded from Engine Cluster.
- **Mesh baker safeguards.** `BPNPStaticMeshBaker` skips non-readable meshes, negative-determinant mirrored parts, animated hierarchies, `Waterfall_FX_*`, `ModuleLight` lens and flare renderers, and engine merges.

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
    │   ├── BestPartIsNoPart_SafetyCompat.cfg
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
