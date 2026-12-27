# BestPartIsNoPart

BestPartIsNoPart cuts Kerbal Space Program 1.12.5 part counts by 50% to 85% without removing engines, tanks, RCS thrusters, lights, or deployable panels. Five reversible editor tools replace multi-part assemblies with single parts that keep original thrust, mass, resources, and visual plumes intact.

| Craft example | Unmodified build | With BestPartIsNoPart | Eliminated overhead |
|---|---:|---:|---|
| Heavy booster with 33 engines, 16 RCS blocks, and 8 lights | 57 parts | 3 parts | 54 rigidbodies, 54 joints, and 29 plume lights |
| Four-booster launch vehicle with 16 Sepratrons and 12 stacked tanks | 28 parts | 8 parts | 20 parts while preserving clean stage separation |
| Multi-module space station with 6 modules and 2 docked ships | 420 parts | 95 parts | 325 physics joints |
| Crew capsule with 8 RCS blocks, 4 batteries, and 4 lights | 16 parts | 3 parts | 13 parts on a conical hull |

## Core tools

### Engine cluster and differential thrust steering

`ModuleBPNPEngineCluster` turns any stack liquid, cryogenic, nuclear, ion, or fusion engine into a 1 to 50 engine cluster inside one part.

- Built-in presets include Saturn V (1+4), Falcon 9 (1+8), N1 (6+24), Starship (3+10+20), single-row inline layouts (3 to 10 engines), twin-row boxes (2x2 to 2x6), Shuttle Tri (1+2), and grids (3x4 and 3x5). Custom three-ring mode lets you set center, inner, and outer counts directly.
- Per-ring offset controls adjust radius multiplier, ring rotation, vertical offset, and nozzle spin from -180 degrees to +180 degrees for all rings or for the center, inner, or outer ring independently.
- Independent ring shutdown turns off the outer or inner ring during flight or through Action Groups, extinguishes Waterfall plumes and `ModuleColorChanger` bell glow on disabled nozzles, and updates live thrust and delta-v readouts.
- Differential thrust steering controls pitch and yaw by throttling outer nozzles inside a cluster or across separate boosters. A `Min Throttle Floor (%)` slider from 0% to 95% keeps throttled nozzles above flameout, while `Uncovered + Roll` gimbal coordination keeps `ModuleGimbal` active on roll and on any axis without differential lever arms.
- `ITorqueProvider` reports cluster torque directly to Stock SAS and MechJeb2. Plume light culling and perimeter collider LOD keep clusters above 8 engines lightweight.

### Auto-fitted RCS array

`ModuleBPNPRcsArray` wraps a single placed RCS block around its parent tank into a complete thruster ring.

- Automatic parent-axis detection reads the parent cylinder axis and radius on attach or offset, with manual radius offset, angle offset, and ring axis overrides.
- Dual-ring mode mirrors the ring to both ends of a stage across a vertical span from -25 m to +25 m, with an optional mirrored second-ring orientation for angled five-way blocks.
- Nozzle packs place 1 to 4 blocks side by side at each station. Automatic center-of-mass centering keeps dry mass on the vehicle axis, and TweakScale resizing scales blocks in place on the tank wall.
- `ModuleRCS`, `ModuleRCSFX`, `Waterfall.RCSController`, and `z_BetterRCS` rebind automatically with 0.000 ms flight CPU overhead.

### Deployable solar, radiator, and antenna arrays

`ModuleBPNPDeployableArray` consolidates up to 64 identical solar panels, deployable radiators, or deployable antennas into one part.

- Unified `Linear Count` (1 to 8) and `Radial Count` (1 to 8) sliders build linear rows, radial rings, mirrored pairs, or cylindrical grids with optional row staggering.
- Deployment animations, broken states, and per-slot tracking synchronize across every slot. Multi-point sun occlusion runs at 2 Hz for stock and `KopernicusSolarPanel` arrays.
- Radiator cooling and pump ElectricCharge draw scale accurately across `ModuleActiveRadiator` and `SystemHeat`, and antenna arrays apply KSP combinable CommNet range math (`basePower * N^combinableExponent`).

### One-click symmetry and sibling leaf merge

`ModuleBPNPSymmetryMerge` merges identical leaf parts attached to the same parent and stage directly from the right-click menu.

- Supported parts include RCS blocks, radial engines and Sepratrons, lights and spotlights, radial batteries, propellant and life-support tanks, RTGs, static radiators, static antennas, radial reaction wheels, and structural greebles.
- Merged spotlights share one GPU material for zero-CPU color and blink updates, with a `Max Active Lights` cap to limit forward lighting passes.
- `Merge All Siblings` broadcasts across symmetric side boosters while preserving staging and decouple boundaries. Clicking `Unmerge` or pressing `Ctrl+Z` restores every original part and symmetry link.

### Runtime multi-select part weld and craft optimizer

Press `Alt+W` or click the BPNP toolbar button in the VAB or SPH to weld connected structural frames, fuel tanks, and batteries in under 10 ms without restarting KSP.

- The editor HUD highlights the anchor part in cyan, selected parts in green, valid hover targets in yellow, blocked parts in red with a reason, and existing welded parts in magenta.
- Safe crewed habitats, labs, airlocks, and command pods can act as an anchor-only root that absorbs adjacent passive structure and keeps IVA, crew seats, hatches, and `ModuleCommand` intact.
- `+ Connected Safe` flood-fills eligible connected parts, and symmetric booster stacks weld identically in one click. Welds preserve exact dry mass, wet and dry cost, mass-weighted center of mass, merged resources, `TweakScale`, `ModulePartVariants`, `B9PartSwitch`, open attach nodes, and attached child parts. Clicking `Unweld Assembly` restores all original parts.
- Unsafe physics modules (wings, control surfaces, wheels, landing legs, decouplers, docking ports, parachutes, procedural parts, fairings, launch clamps, and robotics) are blocked from welding.
- The `Optimizer` tab audits the vessel for mergeable leaf groups, safe `CModuleStrut` conversions to rigid autostrut, weldable chains of 3 or more parts, and RCS symmetry groups, with a single-undo `Optimize All Safe` button.

### Flight static mesh baking and background optimizers

- `BPNPStaticMeshBaker` combines static readable meshes sharing material, shadow casting, and layer into chunked 16-bit meshes once during flight start on welded assemblies, merged leaf parts, and RCS arrays. This reduces G-Buffer and Shadow Cascade draw calls under Blackrack's Deferred renderer, skips dynamic light lenses and engine merges, and frees runtime meshes on destroy.
- Stock difficulty settings under `Difficulty Options`, `BestPartIsNoPart` expose three optional runtime optimizers: stationary landed background base sleep beyond 120 m (waking at 90 m), IVA portrait camera rate limiting (4 FPS default, paused in Map View or hidden HUD), and 15 Hz throttling on read-only PAW thermal and aero text labels.

## Performance summary

| Component | Flight CPU cost | Flight GC allocation | Mechanism |
|---|---|---|---|
| `ModuleBPNPRcsArray` | 0.000 ms (`enabled = false`) | 0 B per frame | Native `ModuleRCSFX`, `Waterfall.RCSController`, collider LOD |
| `ModuleBPNPWeld` | 0.000 ms (`enabled = false`) | 0 B per frame | Removes N-1 rigidbodies, joints, thermal loops, and aero cubes |
| `ModuleBPNPSymmetryMerge` | 0.000 ms (passive, RCS, lights, Sepratrons) | 0 B per frame | Shared light material and `Max Active Lights` cap |
| `ModuleBPNPEngineCluster` | 0.000 ms (no piston or throttle animations) | 0 B per frame | Flat value-type loop when active, plume light culling, collider LOD |
| `BPNPDifferentialThrustVesselModule` | 0.000 ms when off, O(N) flat array when on | 0 B per frame | Static bool Harmony guard and event-driven topology cache |
| `BPNPWeldEditorAddon` | Not loaded in flight (`EditorAny`) | 0 B | `Physics.RaycastNonAlloc` editor picking |

BestPartIsNoPart removes CPU physics, PhysX joints, thermal conduction, drag cubes, resource flow loops, and excess forward lights. Small GPU-bound vessels under 40 parts see smaller frame-rate gains than large ships and docked stations.

## Mod compatibility

All third-party integrations use cached soft reflection or Harmony interop with zero hard dependencies beyond ModuleManager and HarmonyKSP:

- Waterfall (`Engine` and `RCSController`)
- TweakScale and TweakScale Rescaled
- B9PartSwitch, `ModulePartVariants`, and ReStock
- CryoEngines, Near Future, Far Future Technologies, and SystemHeat
- `z_BetterRCS`, Stock SAS, MechJeb2, Kerbal Engineer Redux, and Stock delta-v
- ProceduralParts is excluded from Weld and Merge automatically

## Requirements and installation

Requirements:

- Kerbal Space Program 1.12.5
- ModuleManager 4.2.x or newer
- HarmonyKSP (`000_Harmony`)

Installation:

1. Download `BestPartIsNoPart.zip` from [GitHub Releases](https://github.com/rafonium/BestPartIsNoPart/releases).
2. Extract `GameData/BestPartIsNoPart/` into `<KSP>/GameData/`.

## Building from source

Compile `src/BestPartIsNoPart.csproj` against KSP 1.12.5 managed assemblies targeting `.NET Framework 4.7.2` with `<Private>false</Private>` on all KSP, Unity, and Harmony references.

## License

MIT License. See [LICENSE](LICENSE).
