# BestPartIsNoPart — Agent Instructions

These instructions apply specifically to the **BestPartIsNoPart** KSP 1.12.5 mod repository (`D:\Game\ksp-mod-dev\projects\BestPartIsNoPart`). Always follow the workspace ICM SOP ([../../_shared/icm-sop.md](../../_shared/icm-sop.md)) and Git/GitHub Policy ([../../_shared/git-github-policy.md](../../_shared/git-github-policy.md)).

## Mandatory Git Remote & GitHub CLI Policy

- **GitHub CLI Account:** Always set `$env:GH_CONFIG_DIR = "$HOME\.config\gh-ksp"` (account **`rafonium`**) before running any `gh` command.
- **Canonical Git Remote (`origin`):** `git@github-ksp:rafonium/BestPartIsNoPart.git` *(historical `rafifgpt21-ai/bpnp` remote kept only as `legacy-origin`)*
- **Default Branch:** `main`
- **Commit & Push Workflow:** After completing code edits, bug fixes, patch updates, documentation changes, or version bumps (unless the user explicitly holds pushing):
  1. Verify the Release build compiles cleanly with `0 Warning(s), 0 Error(s)` and passes `Mono.Cecil` PE verification.
  2. Stage and commit all relevant changes with a clear, concise commit message.
  3. Push to `origin main` (`git push origin main`) when the user is ready to publish.
- Never commit build binaries (`src/bin/`, `src/obj/`, `*.dll`, `*.pdb`, `*.zip`) — compiled release packages belong in GitHub Releases / `D:\Game\ksp-mod-dev\dist\`.

## Build, Verification & Staging Workflow

Always invoke the portable toolchain from `D:\Game\ksp-mod-dev`:

```powershell
# 1. Build Release, run Mono.Cecil PE verification, and create release zip
& "D:\Game\ksp-mod-dev\ksp-dev.cmd" build BestPartIsNoPart -Configuration Release -Zip

# 2. Stage compiled DLL for live KSP testing inside the agent boundary
& "D:\Game\ksp-mod-dev\ksp-dev.cmd" stage BestPartIsNoPart -Target agent-plugins
```

- **Target framework:** `net472` (`<Private>false</Private>` on all KSP/Unity/Harmony references; zero hard dependencies on optional mods like Waterfall, TweakScale, B9PartSwitch, or SystemHeat).
- **ModuleManager patch sync:** Whenever any `.cfg` in `GameData/BestPartIsNoPart/Patches/` changes, mirror it to `D:\Game\KSP REAL DEAL\GameData\zzzzzz-agent-folder\patches\generated\BestPartIsNoPart\` and validate it with `ksp-graph.ps1 validate-patch`.
- **Version bumps:** Keep `src/Properties/AssemblyInfo.cs` (`AssemblyVersion`, `AssemblyFileVersion`, `[KSPAssembly]`), `GameData/BestPartIsNoPart/BestPartIsNoPart.version`, `CONTEXT.md`, and `README.md` in sync.

## Performance & Safety Invariants

- Maintain **zero-GC hot paths** and **`0.000 ms` Flight CPU overhead** (`enabled = false`) for `ModuleBPNPRcsArray`, `ModuleBPNPWeld`, non-constrained `ModuleBPNPSymmetryMerge`, single/non-constrained `ModuleBPNPEngineCluster`, and idle `BPNPDifferentialThrustVesselModule`.
- Never allow unsafe physics modules (wings/control surfaces, wheels/landing legs, solar panels, decouplers, docking ports, parachutes, crewed parts, `ProceduralPart`, launch clamps, robotics) into `SymmetryMerge` or `Weld`.
- Preserve full reversibility (`Unmerge`, `Unweld`, `EditorLogic.fetch.SetBackup()` Undo) and lossless `.craft` / Flight quicksave-quickload compatibility.
