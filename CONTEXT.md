---
title: "BestPartIsNoPart"
type: mod-record
description: "All-in-one KSP 1.12.5 part-count reduction suite: Engine Clusters, Differential Thrust, RCS Arrays, Deployable Arrays, Symmetry Merge, and Runtime Part Weld."
status: active
version: "2.5.0"
repo: "git@github-ksp:rafonium/BestPartIsNoPart.git"
---

# BestPartIsNoPart — Mod Record Contract (L2)

One job: maintain, build, and package the `BestPartIsNoPart` KSP 1.12.5 mod.

## Inputs
- Reference (every run): `../../_shared/ksp-1.12.5-rules.md`
- Reference (every run): `../../_shared/git-github-policy.md`
- Reference (every run): `AGENTS.md`
- Working (this run): `src/`
- Working (this run): `GameData/BestPartIsNoPart/`

Do NOT load: sibling mods under `../`, workspace `../../dist/`, or scratch `work/` directories.

## Process
1. Edit C# sources under `src/` and parts/patches/assets under `GameData/BestPartIsNoPart/`.
2. Build and PE-verify via `.\ksp-dev.cmd build BestPartIsNoPart -Configuration Release` from `D:\Game\ksp-mod-dev`.
3. Stage for live testing only per `../../_shared/ksp-1.12.5-rules.md` (`agent-plugins` by default; `gamedata` requires explicit approval + `sync-mods.ps1`).

## Outputs
- Release tree -> `../../dist/BestPartIsNoPart/GameData/BestPartIsNoPart/`
- Standalone Git repo -> `git@github-ksp:rafonium/BestPartIsNoPart.git`

## Check
`.\ksp-dev.cmd build BestPartIsNoPart` passes `Mono.Cecil` verification (`Net_4_0`, `net472`, zero leaked KSP DLLs) and `git status` shows no untracked binaries or `work/` files.
