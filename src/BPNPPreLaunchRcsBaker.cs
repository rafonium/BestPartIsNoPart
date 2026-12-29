using System;
using System.Collections.Generic;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// Transparent Pre-Launch RCS Auto-Bake compiler for BestPartIsNoPart.
    /// Invoked via Harmony Prefix on ShipConstruction.AssembleForLaunch — AFTER KSP has already backed up
    /// the unmodified craft into ShipConstruction.ShipConfig (so Revert to VAB/SPH restores every RCS part intact!)
    /// and BEFORE Vessel creation, Part.Start(), FAR voxelization, Waterfall init, or PostInitState snapshots.
    /// </summary>
    internal static class BPNPPreLaunchRcsBaker
    {
        private static int _pendingBannerAbsorbed;
        private static int _pendingBannerHosts;
        private static int _pendingBannerGroups;
        private static bool _flightReadyHooked;

        public static void TryAutoAbsorbOnLaunch(ShipConstruct ship)
        {
            if (!HighLogic.LoadedSceneIsFlight || ship == null || ship.Parts == null || ship.Parts.Count < 2)
                return;

            BPNPPerformanceSettings settings = BPNPPerformanceSettings.Current;
            if (settings != null && !settings.enableAutoAbsorbRcsOnLaunch)
                return;

            bool internalOnly = settings != null && settings.autoAbsorbInternalRcsOnly;

            SoftInterop.EnsureInitialized();

            // 1. Collect all eligible standalone leaf RCS parts grouped by their immediate host Part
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

                Part host = p.parent;
                if (host == null || !ship.Contains(host)) continue;
                if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(host, out _, allowAlreadyWelded: true)) continue;

                var hostWeld = host.FindModuleImplementing<ModuleBPNPWeld>();
                if (hostWeld == null) continue;

                if (!hostToRcs.TryGetValue(host, out List<Part> list))
                {
                    list = new List<Part>(8);
                    hostToRcs[host] = list;
                    hostOrder.Add(host);
                }
                list.Add(p);
            }

            if (hostOrder.Count == 0)
                return;

            // 2. Absorb each host's leaf RCS parts cleanly into its ModuleBPNPWeld
            int totalAbsorbed = 0;
            int touchedHosts = 0;
            int totalRcsGroups = 0;

            for (int h = 0; h < hostOrder.Count; h++)
            {
                Part host = hostOrder[h];
                List<Part> rcsList = hostToRcs[host];
                if (host == null || rcsList == null || rcsList.Count == 0) continue;

                var hostWeld = host.FindModuleImplementing<ModuleBPNPWeld>();
                if (hostWeld == null) continue;

                // Apply TweakScale / B9PartSwitch OnLoad->scale handlers on doomed RCS parts before capture
                // so model.localScale, mass, cost, and ModuleRCS.thrusterPower reflect exact scaled stats!
                for (int r = 0; r < rcsList.Count; r++)
                    PrepareUnstartedRcsPartForCapture(rcsList[r]);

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

            if (totalAbsorbed > 0)
            {
                Debug.Log($"[BestPartIsNoPart] Pre-Launch Auto-Bake: absorbed {totalAbsorbed} RCS part(s) into {touchedHosts} host part(s) ({totalRcsGroups} grouped ModuleRCSFX). VAB/SPH craft backup untouched.");
                QueueFlightReadyBanner(totalAbsorbed, touchedHosts, totalRcsGroups);
            }
        }

        private static void PrepareUnstartedRcsPartForCapture(Part p)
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

        private static void QueueFlightReadyBanner(int absorbed, int hosts, int groups)
        {
            _pendingBannerAbsorbed = absorbed;
            _pendingBannerHosts = hosts;
            _pendingBannerGroups = groups;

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

            if (_pendingBannerAbsorbed <= 0) return;
            int abs = _pendingBannerAbsorbed;
            int hosts = _pendingBannerHosts;
            int grps = _pendingBannerGroups;
            _pendingBannerAbsorbed = 0;
            _pendingBannerHosts = 0;
            _pendingBannerGroups = 0;

            ScreenMessages.PostScreenMessage(
                $"[BPNP] Launch Auto-Bake: absorbed {abs} RCS part{(abs == 1 ? "" : "s")} into {hosts} host{(hosts == 1 ? "" : "s")} ({grps} RCS mod{(grps == 1 ? "" : "s")}).",
                4f,
                ScreenMessageStyle.UPPER_CENTER);
        }
    }
}
