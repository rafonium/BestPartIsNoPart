using System;
using System.Collections.Generic;
using CompoundParts;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// Transparent Pre-Launch Compiler for BestPartIsNoPart (Phase 5):
    ///   - Auto-Absorb RCS on Launch (enabled by default): absorbs standalone leaf RCS blocks (including InternalRCS)
    ///     into their host parts (tanks, pods, probes, cargo bays, lifting fuselages, intakes, ProceduralPart tanks,
    ///     and fairing base rings).
    ///   - Full Pre-Launch Auto-Compact (opt-in): additionally compiles Stage-Safe Weld Islands (Cryo/SystemHeat
    ///     loop-aware), Same-Parent Leaf Merges, and CModuleStrut -> Rigid Autostrut transparently on launch!
    ///   - Official ExtraplanetaryLaunchpads / Keelworks orbital drydock support (detects FlightDriver.flightStarted).
    ///
    /// Runs via Harmony Prefix on ShipConstruction.AssembleForLaunch — AFTER ShipConstruction.CreateBackup
    /// (so VAB/SPH .craft and Revert to VAB/SPH remain 100% unmodified &amp; editable!) and BEFORE Vessel creation,
    /// Part.Start(), FARRedux voxelization, Waterfall init, or PostInitState snapshots.
    /// </summary>
    internal static class BPNPPreLaunchRcsBaker
    {
        private static string _pendingBannerMsg;
        private static bool _flightReadyHooked;
        private static int _byeWobbleState; // 0 = unknown, 1 = not detected, 2 = detected
        private static bool _loggedByeWobbleYield;

        private static bool IsByeWobbleInstalled()
        {
            if (_byeWobbleState != 0)
                return _byeWobbleState == 2;

            bool found = false;
            if (AssemblyLoader.loadedAssemblies != null)
            {
                for (int i = 0; i < AssemblyLoader.loadedAssemblies.Count; i++)
                {
                    var asm = AssemblyLoader.loadedAssemblies[i];
                    if (asm != null && string.Equals(asm.name, "ByeWobble", StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
            }
            _byeWobbleState = found ? 2 : 1;
            return found;
        }

        public static void TryAutoAbsorbOnLaunch(ShipConstruct ship)
        {
            if (!HighLogic.LoadedSceneIsFlight || ship == null || ship.Parts == null || ship.Parts.Count < 2)
                return;

            // Auto-yield pre-launch RCS absorption & full auto-compact when ByeWobble is installed
            // (ByeWobble handles compound rigid-body + stage-chunk mesh baking in Flight; BPNP Engine Clusters,
            // Differential Thrust, and manual VAB tools stay 100% active with zero launch exceptions!).
            if (IsByeWobbleInstalled())
            {
                if (!_loggedByeWobbleYield)
                {
                    _loggedByeWobbleYield = true;
                    Debug.Log("[BestPartIsNoPart] ByeWobble detected — auto-yielding Pre-Launch RCS Auto-Bake & Auto-Compact (Engine Clusters & Differential Thrust stay 100% active).");
                }
                return;
            }

            BPNPPerformanceSettings settings = BPNPPerformanceSettings.Current;
            bool doFullCompact = settings != null && settings.enableFullPreLaunchAutoCompact;
            bool doRcsAutoBake = settings == null || settings.enableAutoAbsorbRcsOnLaunch || doFullCompact;
            if (!doRcsAutoBake && !doFullCompact)
                return;

            bool internalRcsOnly = settings != null && settings.autoAbsorbInternalRcsOnly && !doFullCompact;
            bool doStruts = doFullCompact && (settings == null || settings.preLaunchCompactStruts);
            bool isMidFlightSpawn = FlightDriver.flightStarted; // True for Keelworks / ExtraplanetaryLaunchpads orbital drydock builds!

            SoftInterop.EnsureInitialized();

            int weldedParts = 0;
            int rcsAbsorbed = 0;
            int rcsHosts = 0;
            int rcsGroups = 0;
            int mergedLeafs = 0;
            int convertedStruts = 0;

            // 1. Optional Full Pre-Launch Auto-Compact: Stage-Safe Structural/Tank/RW/RTG Weld Islands (bottom-up)
            if (doFullCompact)
                weldedParts = RunPreLaunchWeldIslands(ship, isMidFlightSpawn);

            // 2. Standalone Leaf RCS Absorption (works on both fresh hosts AND newly-welded islands!)
            if (doRcsAutoBake)
                rcsAbsorbed = RunPreLaunchRcsAbsorption(ship, internalRcsOnly, isMidFlightSpawn, out rcsHosts, out rcsGroups);

            // 3. Optional Full Pre-Launch Auto-Compact: Same-Parent Safe Leaf Merges & Struts -> Rigid Autostrut
            if (doFullCompact)
            {
                mergedLeafs = RunPreLaunchLeafMerges(ship, isMidFlightSpawn);
                if (doStruts)
                    convertedStruts = RunPreLaunchStrutsToAutostrut(ship);
            }

            int totalSaved = weldedParts + rcsAbsorbed + mergedLeafs + convertedStruts;
            if (totalSaved <= 0) return;

            string spawnTag = isMidFlightSpawn ? "Orbital Build Auto-Compact" : (doFullCompact ? "Pre-Launch Auto-Compact" : "Launch Auto-Bake");
            string detail;
            if (doFullCompact)
            {
                detail = $"eliminated {totalSaved} part{(totalSaved == 1 ? "" : "s")} " +
                         $"(Weld: -{weldedParts}, RCS: -{rcsAbsorbed}, Merge: -{mergedLeafs}, Struts: -{convertedStruts})";
            }
            else
            {
                detail = $"absorbed {rcsAbsorbed} RCS part{(rcsAbsorbed == 1 ? "" : "s")} into {rcsHosts} host{(rcsHosts == 1 ? "" : "s")} " +
                         $"({rcsGroups} RCS mod{(rcsGroups == 1 ? "" : "s")})";
            }

            Debug.Log($"[BestPartIsNoPart] {spawnTag}: {detail}. VAB/SPH craft backup untouched.");
            string banner = $"[BPNP] {spawnTag}: {detail}.";

            if (isMidFlightSpawn)
                ScreenMessages.PostScreenMessage(banner, 4.5f, ScreenMessageStyle.UPPER_CENTER);
            else
                QueueFlightReadyBanner(banner);
        }

        private static int RunPreLaunchRcsAbsorption(
            ShipConstruct ship,
            bool internalOnly,
            bool isMidFlightSpawn,
            out int touchedHosts,
            out int totalRcsGroups)
        {
            touchedHosts = 0;
            totalRcsGroups = 0;

            var hostToRcs = new Dictionary<Part, List<Part>>(8);
            var hostOrder = new List<Part>(8);
            List<Part> parts = ship.Parts;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.parent == null) continue;
                if (p.children != null && p.children.Count > 0) continue; // Leaf RCS parts only

                if (!BPNPPartSafety.IsAbsorbableRcsPart(p, out _)) continue;
                if (internalOnly && !BPNPPartSafety.IsInternalOrFlushRcsPart(p)) continue;
                // On mid-flight EL spawns, TweakScale skips CallHandlers() when flightStarted == true; avoid absorbing rescaled RCS there
                if (isMidFlightSpawn && HasNonDefaultTweakScale(p)) continue;

                Part host = p.parent;
                if (host == null || !ship.Contains(host)) continue;
                if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(host, out _, allowAlreadyWelded: true)) continue;
                if (host.FindModuleImplementing<ModuleBPNPWeld>() == null) continue;

                if (!hostToRcs.TryGetValue(host, out List<Part> list))
                {
                    list = new List<Part>(8);
                    hostToRcs[host] = list;
                    hostOrder.Add(host);
                }
                list.Add(p);
            }

            if (hostOrder.Count == 0) return 0;

            int totalAbsorbed = 0;
            for (int h = 0; h < hostOrder.Count; h++)
            {
                Part host = hostOrder[h];
                List<Part> rcsList = hostToRcs[host];
                if (host == null || !ship.Contains(host) || rcsList == null || rcsList.Count == 0) continue;

                var hostWeld = host.FindModuleImplementing<ModuleBPNPWeld>();
                if (hostWeld == null) continue;

                for (int r = 0; r < rcsList.Count; r++)
                    PrepareUnstartedPartForCapture(rcsList[r]);

                int groupsBefore = hostWeld.AbsorbedRcsGroupCount;
                if (hostWeld.AppendAbsorbedRcsParts(rcsList, ship, isPreLaunch: true, out string err))
                {
                    totalAbsorbed += rcsList.Count;
                    touchedHosts++;
                    totalRcsGroups += Mathf.Max(0, hostWeld.AbsorbedRcsGroupCount - groupsBefore);
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    Debug.LogWarning("[BestPartIsNoPart] Pre-Launch RCS Auto-Bake skipped host '" +
                                     (host.partInfo?.title ?? host.name) + "': " + err);
                }
            }

            return totalAbsorbed;
        }

        private sealed class PreLaunchIsland
        {
            public Part Anchor;
            public List<Part> Absorbed;
            public int RootDepth;
        }

        private static int RunPreLaunchWeldIslands(ShipConstruct ship, bool isMidFlightSpawn)
        {
            if (ship == null || ship.Parts == null || ship.Parts.Count < 2) return 0;

            // Collect passive weldable pool (skipping TexturesUnlimited switchers & mid-flight EL TweakScaled parts)
            var passivePool = new HashSet<Part>();
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null) continue;
                if (!BPNPPartSafety.IsWeldEligiblePart(p, out _)) continue;
                if (p.FindModuleImplementing<ModuleBPNPWeld>() == null) continue;
                if (BPNPPartSafety.HasTexturesUnlimitedSwitcher(p)) continue;
                if (isMidFlightSpawn && HasNonDefaultTweakScale(p)) continue;
                passivePool.Add(p);
            }
            if (passivePool.Count == 0) return 0;

            var visited = new HashSet<Part>();
            var usedSpecialAnchors = new HashSet<Part>();
            var islands = new List<PreLaunchIsland>(8);
            var queue = new Queue<Part>();

            foreach (Part start in passivePool)
            {
                if (start == null || visited.Contains(start)) continue;

                var comp = new List<Part>(8);
                visited.Add(start);
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    Part cur = queue.Dequeue();
                    comp.Add(cur);
                    if (cur.parent != null && passivePool.Contains(cur.parent) && visited.Add(cur.parent))
                        queue.Enqueue(cur.parent);
                    if (cur.children != null)
                    {
                        for (int c = 0; c < cur.children.Count; c++)
                        {
                            Part ch = cur.children[c];
                            if (ch != null && passivePool.Contains(ch) && visited.Add(ch))
                                queue.Enqueue(ch);
                        }
                    }
                }

                Part compRoot = null;
                for (int i = 0; i < comp.Count; i++)
                {
                    if (comp[i].parent == null || !passivePool.Contains(comp[i].parent))
                    {
                        compRoot = comp[i];
                        break;
                    }
                }
                if (compRoot == null) continue;

                Part anchor = compRoot;
                if (compRoot.parent != null &&
                    !usedSpecialAnchors.Contains(compRoot.parent) &&
                    BPNPPartSafety.IsAutoCompactPromotableAnchor(compRoot.parent) &&
                    compRoot.parent.FindModuleImplementing<ModuleBPNPWeld>() != null &&
                    BPNPPartSafety.AreTpsStatesCompatibleForWeld(compRoot.parent, compRoot, out _) &&
                    BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(compRoot.parent, new List<Part> { compRoot }, out _))
                {
                    usedSpecialAnchors.Add(compRoot.parent);
                    anchor = compRoot.parent;
                    comp.Insert(0, anchor);
                }
                if (comp.Count < 2) continue;

                // Build Cryo/SystemHeat, TPS & Lifting-Surface-compatible BFS subtree strictly rooted at anchor
                var compSet = new HashSet<Part>(comp);
                var bfs = new List<Part>(comp.Count - 1);
                var bfsQ = new Queue<Part>();
                var thermalCtx = default(BPNPPartSafety.CryoSystemHeatWeldContext);
                thermalCtx.TryAccept(anchor, out _);
                var tpsCtx = default(BPNPPartSafety.TpsWeldContext);
                tpsCtx.TryAcceptAnchor(anchor, out _);
                bfsQ.Enqueue(anchor);
                while (bfsQ.Count > 0)
                {
                    Part cur = bfsQ.Dequeue();
                    if (cur.children == null) continue;
                    for (int c = 0; c < cur.children.Count; c++)
                    {
                        Part ch = cur.children[c];
                        if (ch == null || !compSet.Contains(ch)) continue;
                        if (!thermalCtx.TryAccept(ch, out _)) continue;
                        if (!tpsCtx.TryAcceptAbsorbed(ch, out _)) continue;
                        if (!BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(anchor, new List<Part> { ch }, out _)) continue;
                        bfs.Add(ch);
                        bfsQ.Enqueue(ch);
                    }
                }
                if (bfs.Count == 0) continue;

                islands.Add(new PreLaunchIsland
                {
                    Anchor = anchor,
                    Absorbed = bfs,
                    RootDepth = ComputeTreeDepth(anchor)
                });
            }

            if (islands.Count == 0) return 0;

            // Execute deepest-first (bottom-up) so parent anchors stay valid!
            islands.Sort((a, b) => b.RootDepth.CompareTo(a.RootDepth));

            int totalWelded = 0;
            for (int i = 0; i < islands.Count; i++)
            {
                PreLaunchIsland isl = islands[i];
                if (isl.Anchor == null || !ship.Contains(isl.Anchor)) continue;
                var wm = isl.Anchor.FindModuleImplementing<ModuleBPNPWeld>();
                if (wm == null || wm.IsWelded) continue;

                var liveAbs = new List<Part>(isl.Absorbed.Count);
                var liveThermalCtx = default(BPNPPartSafety.CryoSystemHeatWeldContext);
                liveThermalCtx.TryAccept(isl.Anchor, out _);
                var liveTpsCtx = default(BPNPPartSafety.TpsWeldContext);
                liveTpsCtx.TryAcceptAnchor(isl.Anchor, out _);
                for (int k = 0; k < isl.Absorbed.Count; k++)
                {
                    Part ap = isl.Absorbed[k];
                    if (ap != null && ship.Contains(ap) &&
                        BPNPPartSafety.IsWeldEligiblePart(ap, out _) &&
                        liveThermalCtx.TryAccept(ap, out _) &&
                        liveTpsCtx.TryAcceptAbsorbed(ap, out _) &&
                        BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(isl.Anchor, new List<Part> { ap }, out _))
                    {
                        PrepareUnstartedPartForCapture(ap);
                        liveAbs.Add(ap);
                    }
                }
                if (liveAbs.Count == 0) continue;

                if (wm.ExecuteWeld(liveAbs, ship, isPreLaunch: true, out _))
                    totalWelded += liveAbs.Count;
            }

            return totalWelded;
        }

        private static int RunPreLaunchLeafMerges(ShipConstruct ship, bool isMidFlightSpawn)
        {
            if (ship == null || ship.Parts == null) return 0;

            var primaries = new List<ModuleBPNPSymmetryMerge>(16);
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null) continue;
                if (isMidFlightSpawn && HasNonDefaultTweakScale(p)) continue;
                var sm = p.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                if (sm != null && !sm.IsMerged && sm.GetEligibleCandidatesForOptimizer(symmetryOnly: false).Count > 0)
                    primaries.Add(sm);
            }
            if (primaries.Count == 0) return 0;

            int totalMerged = 0;
            for (int i = 0; i < primaries.Count; i++)
            {
                ModuleBPNPSymmetryMerge sm = primaries[i];
                if (sm == null || sm.part == null || sm.IsMerged || !ship.Contains(sm.part)) continue;
                totalMerged += sm.ExecutePreLaunchMerge(ship);
            }
            return totalMerged;
        }

        private static int RunPreLaunchStrutsToAutostrut(ShipConstruct ship)
        {
            if (ship == null || ship.Parts == null) return 0;
            Part root = ship.Parts.Count > 0 ? ship.Parts[0] : null;

            var struts = new List<CompoundPart>(16);
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p is CompoundPart cp && p.FindModuleImplementing<CModuleStrut>() != null)
                    struts.Add(cp);
            }
            if (struts.Count == 0) return 0;

            int removed = 0;
            for (int i = 0; i < struts.Count; i++)
            {
                CompoundPart strut = struts[i];
                if (strut == null || !ship.Contains(strut)) continue;
                ApplySafeRigidAutostrut(strut.parent, root);
                ApplySafeRigidAutostrut(strut.target, root);
                strut.target = null;
                BPNPTransformUtils.RemoveDetachedLeafPart(strut, ship);
                removed++;
            }
            return removed;
        }

        private static void ApplySafeRigidAutostrut(Part p, Part rootPart)
        {
            if (p == null) return;
            if (p.FindModuleImplementing<ModuleWheelBase>() != null) return;
            if (p.Modules != null)
            {
                for (int i = 0; i < p.Modules.Count; i++)
                {
                    PartModule pm = p.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (tn.StartsWith("ModuleRobotic", StringComparison.Ordinal) || tn.StartsWith("KSPWheel", StringComparison.Ordinal))
                        return;
                }
            }

            p.rigidAttachment = true;
            if (p.autoStrutMode == Part.AutoStrutMode.Off && p != rootPart)
            {
                p.autoStrutMode = (p.parent != null && p.parent.parent != null)
                    ? Part.AutoStrutMode.Grandparent
                    : Part.AutoStrutMode.Heaviest;
            }
        }

        private static int ComputeTreeDepth(Part p)
        {
            int d = 0;
            Part cur = p;
            while (cur != null && cur.parent != null && d < 512)
            {
                d++;
                cur = cur.parent;
            }
            return d;
        }

        private static bool HasNonDefaultTweakScale(Part p)
        {
            if (p == null || p.Modules == null || SoftInterop.TweakScaleType == null) return false;
            float f = BPNPTransformUtils.GetTweakScaleFactor(p);
            return Mathf.Abs(f - 1f) > 0.005f;
        }

        private static void PrepareUnstartedPartForCapture(Part p)
        {
            if (p == null || p.started || p.Modules == null) return;

            for (int i = 0; i < p.Modules.Count; i++)
            {
                PartModule pm = p.Modules[i];
                if (pm == null) continue;
                Type t = pm.GetType();

                if (SoftInterop.TweakScaleType != null &&
                    SoftInterop.TsOnStartApplyScale != null &&
                    SoftInterop.TweakScaleType.IsAssignableFrom(t))
                {
                    try { SoftInterop.TsOnStartApplyScale.Invoke(pm, null); }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[BestPartIsNoPart] Pre-Launch TweakScale capture warning on " + p.name + ": " + ex.Message);
                    }
                }
                else if (SoftInterop.B9PartSwitchType != null &&
                         SoftInterop.B9UpdateOnStart != null &&
                         SoftInterop.B9PartSwitchType.IsAssignableFrom(t))
                {
                    try { SoftInterop.B9UpdateOnStart.Invoke(pm, null); }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[BestPartIsNoPart] Pre-Launch B9PartSwitch capture warning on " + p.name + ": " + ex.Message);
                    }
                }
            }
        }

        private static void QueueFlightReadyBanner(string msg)
        {
            _pendingBannerMsg = msg;
            if (!_flightReadyHooked)
            {
                GameEvents.onFlightReady.Add(OnFlightReady);
                _flightReadyHooked = true;
            }
        }

        private static void OnFlightReady()
        {
            if (_flightReadyHooked)
            {
                GameEvents.onFlightReady.Remove(OnFlightReady);
                _flightReadyHooked = false;
            }

            if (string.IsNullOrEmpty(_pendingBannerMsg)) return;
            string msg = _pendingBannerMsg;
            _pendingBannerMsg = null;
            ScreenMessages.PostScreenMessage(msg, 4.5f, ScreenMessageStyle.UPPER_CENTER);
        }
    }
}
