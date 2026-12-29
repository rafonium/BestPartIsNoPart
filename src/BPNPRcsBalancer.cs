using System;
using System.Collections.Generic;
using UnityEngine;

namespace BestPartIsNoPart
{
    internal enum RcsBalanceComMode
    {
        Mid = 0,
        Wet = 1,
        Dry = 2
    }

    internal struct RcsBalanceReport
    {
        public int ModuleCount;
        public int ActiveNozzleCount;
        public float CoMShiftMeters;
        public float MaxTranslationTorqueKNm;
        public float XTorqueKNm;
        public float YTorqueKNm;
        public float ZTorqueKNm;
        public float XForceKN;
        public float YForceKN;
        public float ZForceKN;
        public bool HasPitch;
        public bool HasYaw;
        public bool HasRoll;
        public bool HasX;
        public bool HasY;
        public bool HasZ;
        public bool HasLongHostUnbalanced;
    }

    /// <summary>
    /// Editor-only Smart Auto-Axis &amp; Zero-Torque RCS Balancer for BestPartIsNoPart (0.000 ms Flight CPU!).
    /// Works seamlessly across standalone RCS blocks (including InternalRCS), ModuleBPNPRcsArray,
    /// ModuleBPNPSymmetryMerge, and absorbed ModuleBPNPWeld RCS groups.
    /// Complements MechJeb2's live Flight RCS Balancer by pre-balancing thrustPercentage and eliminating
    /// low-lever rotational cross-coupling statically in VAB/SPH under a single Ctrl+Z undo snapshot.
    /// </summary>
    internal static class BPNPRcsBalancer
    {
        private static readonly Vector3[] TransDirs =
        {
            Vector3.right,   // +X
            Vector3.left,    // -X
            Vector3.forward, // +Y (KSP dorsal/ventral in ship root frame)
            Vector3.back,    // -Y
            Vector3.up,      // +Z (KSP fore/aft along ship root up)
            Vector3.down     // -Z
        };

        private sealed class RcsEntry
        {
            public Part Part;
            public ModuleRCS Module;
            public int NozzleCount;
            public Vector3 AvgLeverLocal;
            public float PitchLever;
            public float YawLever;
            public float RollLever;
            public readonly Vector3[] UnitTorque = new Vector3[6]; // Torque at 100% thrustPercentage per TransDir
            public readonly Vector3[] UnitForce = new Vector3[6];  // Force at 100% thrustPercentage per TransDir
            public bool CanX, CanY, CanZ;
            public bool CanPitch, CanYaw, CanRoll;
            public float CurrentScale; // thrustPercentage * 0.01f
            public float SolvedScale;
        }

        public static RcsBalanceReport AnalyzeShip(ShipConstruct ship, RcsBalanceComMode comMode)
        {
            var report = new RcsBalanceReport();
            if (ship == null || ship.Parts == null || ship.Parts.Count == 0)
                return report;

            ComputeVesselCoMs(ship, out Vector3 wetCoM, out Vector3 dryCoM, out Vector3 midCoM);
            report.CoMShiftMeters = Vector3.Distance(wetCoM, dryCoM);

            Vector3 targetCoM = SelectTargetCoM(comMode, wetCoM, dryCoM, midCoM);
            List<RcsEntry> entries = CollectRcsEntries(ship, targetCoM, out int totalNozzles, out bool hasLongHost);
            report.ModuleCount = entries.Count;
            report.ActiveNozzleCount = totalNozzles;
            report.HasLongHostUnbalanced = hasLongHost;

            if (entries.Count == 0)
                return report;

            EvaluateEntries(entries, useSolvedScale: false, ref report);
            return report;
        }

        public static bool ApplyAutoBalance(
            ShipConstruct ship,
            RcsBalanceComMode comMode,
            bool optimizeAxisToggles,
            bool balanceTranslationLimiters,
            out RcsBalanceReport beforeReport,
            out RcsBalanceReport afterReport,
            out int modifiedModules)
        {
            beforeReport = AnalyzeShip(ship, comMode);
            afterReport = beforeReport;
            modifiedModules = 0;

            if (ship == null || ship.Parts == null || ship.Parts.Count == 0 || beforeReport.ModuleCount == 0)
                return false;

            ComputeVesselCoMs(ship, out Vector3 wetCoM, out Vector3 dryCoM, out Vector3 midCoM);
            Vector3 targetCoM = SelectTargetCoM(comMode, wetCoM, dryCoM, midCoM);
            List<RcsEntry> entries = CollectRcsEntries(ship, targetCoM, out _, out _);
            if (entries.Count == 0) return false;

            // Step 1: Smart rotational axis assignment (disable wasteful low-lever rotation near CoM)
            var wantPitch = new bool[entries.Count];
            var wantYaw = new bool[entries.Count];
            var wantRoll = new bool[entries.Count];

            for (int i = 0; i < entries.Count; i++)
            {
                wantPitch[i] = entries[i].Module.enablePitch;
                wantYaw[i] = entries[i].Module.enableYaw;
                wantRoll[i] = entries[i].Module.enableRoll;
            }

            if (optimizeAxisToggles)
            {
                float maxPitchArm = 0f, maxYawArm = 0f, maxRollArm = 0f;
                for (int i = 0; i < entries.Count; i++)
                {
                    RcsEntry e = entries[i];
                    if (e.CanPitch && e.PitchLever > maxPitchArm) maxPitchArm = e.PitchLever;
                    if (e.CanYaw && e.YawLever > maxYawArm) maxYawArm = e.YawLever;
                    if (e.CanRoll && e.RollLever > maxRollArm) maxRollArm = e.RollLever;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    RcsEntry e = entries[i];
                    // Near-CoM thrusters (< 0.75 m and < 30% of best vessel lever when vessel has >= 1.8 m lever)
                    // waste monopropellant fighting SAS without meaningful torque -> dedicate them to pure translation!
                    wantPitch[i] = e.CanPitch && !(maxPitchArm >= 1.8f && e.PitchLever < Mathf.Min(0.75f, maxPitchArm * 0.30f));
                    wantYaw[i] = e.CanYaw && !(maxYawArm >= 1.8f && e.YawLever < Mathf.Min(0.75f, maxYawArm * 0.30f));
                    wantRoll[i] = e.CanRoll && !(maxRollArm >= 1.2f && e.RollLever < Mathf.Min(0.35f, maxRollArm * 0.25f));
                }

                // Safety guarantee: never disable ALL capable thrusters on any rotational axis!
                EnsureAtLeastOneEnabled(entries, wantPitch, e => e.CanPitch);
                EnsureAtLeastOneEnabled(entries, wantYaw, e => e.CanYaw);
                EnsureAtLeastOneEnabled(entries, wantRoll, e => e.CanRoll);
            }

            // Step 2: Projected convex quadratic coordinate descent for Zero-Torque Translation Limiters
            for (int i = 0; i < entries.Count; i++)
                entries[i].SolvedScale = balanceTranslationLimiters ? 1f : entries[i].CurrentScale;

            if (balanceTranslationLimiters && entries.Count >= 2)
                SolveZeroTorqueScales(entries);

            // Step 3: Apply results to live ModuleRCS components (single Undo snapshot taken by caller!)
            for (int i = 0; i < entries.Count; i++)
            {
                ModuleRCS mod = entries[i].Module;
                if (mod == null) continue;
                bool changed = false;

                if (optimizeAxisToggles)
                {
                    if (mod.enablePitch != wantPitch[i]) { mod.enablePitch = wantPitch[i]; changed = true; }
                    if (mod.enableYaw != wantYaw[i]) { mod.enableYaw = wantYaw[i]; changed = true; }
                    if (mod.enableRoll != wantRoll[i]) { mod.enableRoll = wantRoll[i]; changed = true; }
                    // Ensure translation axes remain enabled on capable modules
                    if (entries[i].CanX && !mod.enableX) { mod.enableX = true; changed = true; }
                    if (entries[i].CanY && !mod.enableY) { mod.enableY = true; changed = true; }
                    if (entries[i].CanZ && !mod.enableZ) { mod.enableZ = true; changed = true; }
                }

                if (balanceTranslationLimiters)
                {
                    // Snap to stock KSP UI_FloatRange 0.5% step increment
                    float pct = Mathf.Clamp(Mathf.Round(entries[i].SolvedScale * 200f) * 0.5f, 10f, 100f);
                    if (Mathf.Abs(mod.thrustPercentage - pct) > 0.25f)
                    {
                        mod.thrustPercentage = pct;
                        changed = true;
                    }
                }

                if (changed) modifiedModules++;
            }

            afterReport = AnalyzeShip(ship, comMode);
            return modifiedModules > 0;
        }

        public static int ResetAllRcsToDefault(ShipConstruct ship)
        {
            if (ship == null || ship.Parts == null) return 0;
            int resetCount = 0;
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null || p.Modules == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    if (!(p.Modules[m] is ModuleRCS rcs)) continue;
                    bool changed =
                        Mathf.Abs(rcs.thrustPercentage - 100f) > 0.1f ||
                        !rcs.enablePitch || !rcs.enableYaw || !rcs.enableRoll ||
                        !rcs.enableX || !rcs.enableY || !rcs.enableZ;
                    if (!changed) continue;

                    rcs.thrustPercentage = 100f;
                    rcs.enablePitch = true;
                    rcs.enableYaw = true;
                    rcs.enableRoll = true;
                    rcs.enableX = true;
                    rcs.enableY = true;
                    rcs.enableZ = true;
                    resetCount++;
                }
            }
            return resetCount;
        }

        private static void SolveZeroTorqueScales(List<RcsEntry> entries)
        {
            int n = entries.Count;
            // Precompute current net torque sum for each of the 6 translation directions
            var netTau = new Vector3[6];
            for (int d = 0; d < 6; d++)
            {
                Vector3 sum = Vector3.zero;
                for (int i = 0; i < n; i++)
                {
                    if (!IsTransAxisEnabledForDir(entries[i].Module, d)) continue;
                    sum += entries[i].UnitTorque[d] * entries[i].SolvedScale;
                }
                netTau[d] = sum;
            }

            // Tiny regularization keeps balanced nozzles at 100% rather than shrinking everything uniformly
            const float regLambda = 1.5e-3f;
            const int iterations = 48;

            for (int iter = 0; iter < iterations; iter++)
            {
                float maxDelta = 0f;
                for (int i = 0; i < n; i++)
                {
                    RcsEntry e = entries[i];
                    float oldS = e.SolvedScale;

                    // Minimize sum_d || (netTau[d] - oldS * tau_i[d]) + s * tau_i[d] ||^2 + regLambda * (1 - s)^2
                    float denom = regLambda;
                    float numer = regLambda; // from regLambda * (1 - s)

                    for (int d = 0; d < 6; d++)
                    {
                        if (!IsTransAxisEnabledForDir(e.Module, d)) continue;
                        Vector3 ti = e.UnitTorque[d];
                        float tiSq = ti.sqrMagnitude;
                        if (tiSq < 1e-8f) continue;

                        Vector3 rest = netTau[d] - ti * oldS;
                        denom += tiSq;
                        numer -= Vector3.Dot(rest, ti);
                    }

                    if (denom <= 1e-8f) continue;

                    float newS = Mathf.Clamp(numer / denom, 0.10f, 1.00f);
                    float delta = newS - oldS;
                    if (Mathf.Abs(delta) > 1e-5f)
                    {
                        e.SolvedScale = newS;
                        for (int d = 0; d < 6; d++)
                        {
                            if (!IsTransAxisEnabledForDir(e.Module, d)) continue;
                            netTau[d] += e.UnitTorque[d] * delta;
                        }
                        if (Mathf.Abs(delta) > maxDelta) maxDelta = Mathf.Abs(delta);
                    }
                }
                if (maxDelta < 1e-4f) break;
            }

            // Re-normalize if every active translating module dropped below 1.0 so we never waste peak thrust
            float maxScale = 0f;
            for (int i = 0; i < n; i++)
            {
                if (entries[i].SolvedScale > maxScale)
                    maxScale = entries[i].SolvedScale;
            }
            if (maxScale > 0.10f && maxScale < 0.995f)
            {
                float boost = 1f / maxScale;
                for (int i = 0; i < n; i++)
                    entries[i].SolvedScale = Mathf.Clamp(entries[i].SolvedScale * boost, 0.10f, 1.00f);
            }
        }

        private static bool IsTransAxisEnabledForDir(ModuleRCS rcs, int dirIdx)
        {
            if (rcs == null || !rcs.rcsEnabled) return false;
            if (dirIdx <= 1) return rcs.enableX;
            if (dirIdx <= 3) return rcs.enableY;
            return rcs.enableZ;
        }

        private static void EnsureAtLeastOneEnabled(List<RcsEntry> entries, bool[] flags, Func<RcsEntry, bool> capable)
        {
            bool any = false;
            for (int i = 0; i < flags.Length; i++)
                if (flags[i]) { any = true; break; }
            if (any) return;

            for (int i = 0; i < entries.Count; i++)
                if (capable(entries[i])) flags[i] = true;
        }

        private static List<RcsEntry> CollectRcsEntries(ShipConstruct ship, Vector3 targetCoMWorld, out int totalNozzles, out bool hasLongHost)
        {
            totalNozzles = 0;
            hasLongHost = false;

            var entries = new List<RcsEntry>(16);
            Part root = ship.Parts[0];
            if (root == null) return entries;

            Quaternion invRootRot = Quaternion.Inverse(root.transform.rotation);
            Vector3 rootUp = root.transform.up;

            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null || p.Modules == null) continue;

                for (int m = 0; m < p.Modules.Count; m++)
                {
                    if (!(p.Modules[m] is ModuleRCS rcs) || !rcs.moduleIsEnabled) continue;

                    List<Transform> activeTfs = GetActiveThrusterTransforms(p, rcs);
                    if (activeTfs.Count == 0) continue;

                    var entry = new RcsEntry
                    {
                        Part = p,
                        Module = rcs,
                        NozzleCount = activeTfs.Count,
                        CurrentScale = Mathf.Clamp01(rcs.thrustPercentage * 0.01f),
                        SolvedScale = Mathf.Clamp01(rcs.thrustPercentage * 0.01f)
                    };

                    Vector3 leverSum = Vector3.zero;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    float eps = Mathf.Max(0.05f, rcs.EPSILON);

                    for (int t = 0; t < activeTfs.Count; t++)
                    {
                        Transform tf = activeTfs[t];
                        if (tf == null) continue;

                        Vector3 rWorld = tf.position - targetCoMWorld;
                        Vector3 rLocal = invRootRot * rWorld;
                        leverSum += rLocal;

                        float axial = Vector3.Dot(rWorld, rootUp);
                        if (axial < minZ) minZ = axial;
                        if (axial > maxZ) maxZ = axial;

                        // Stock ModuleRCS thrust force vector is -(useZaxis ? forward : up)
                        Vector3 forceDirWorld = rcs.useZaxis ? -tf.forward : -tf.up;
                        if (forceDirWorld.sqrMagnitude < 1e-6f) continue;
                        forceDirWorld.Normalize();

                        Vector3 forceDirLocal = invRootRot * forceDirWorld;
                        Vector3 unitF = forceDirLocal * rcs.thrusterPower;
                        Vector3 unitTau = Vector3.Cross(rLocal, unitF);

                        // Check rotational authority
                        if (Mathf.Abs(unitTau.x) > 0.02f) entry.CanPitch = true;
                        if (Mathf.Abs(unitTau.z) > 0.02f) entry.CanYaw = true;
                        if (Mathf.Abs(unitTau.y) > 0.02f) entry.CanRoll = true;

                        // Accumulate translation forces & torques across the 6 canonical directions
                        for (int d = 0; d < 6; d++)
                        {
                            float align = Vector3.Dot(forceDirLocal, TransDirs[d]);
                            if (align <= eps) continue;

                            entry.UnitForce[d] += unitF * align;
                            entry.UnitTorque[d] += unitTau * align;

                            if (d <= 1) entry.CanX = true;
                            else if (d <= 3) entry.CanY = true;
                            else entry.CanZ = true;
                        }
                    }

                    if (activeTfs.Count >= 2 && (maxZ - minZ) > 2.5f && minZ < -0.5f && maxZ > 0.5f)
                        hasLongHost = true;

                    Vector3 avgR = leverSum / activeTfs.Count;
                    entry.AvgLeverLocal = avgR;
                    entry.PitchLever = Mathf.Sqrt(avgR.y * avgR.y + avgR.z * avgR.z);
                    entry.YawLever = Mathf.Sqrt(avgR.x * avgR.x + avgR.y * avgR.y);
                    entry.RollLever = Mathf.Sqrt(avgR.x * avgR.x + avgR.z * avgR.z);

                    entries.Add(entry);
                    totalNozzles += activeTfs.Count;
                }
            }

            return entries;
        }

        private static List<Transform> GetActiveThrusterTransforms(Part p, ModuleRCS rcs)
        {
            var result = new List<Transform>(8);
            if (rcs.thrusterTransforms != null && rcs.thrusterTransforms.Count > 0)
            {
                for (int i = 0; i < rcs.thrusterTransforms.Count; i++)
                {
                    Transform tf = rcs.thrusterTransforms[i];
                    if (tf != null && tf.gameObject.activeInHierarchy)
                        result.Add(tf);
                }
                if (result.Count > 0) return result;
            }

            if (!string.IsNullOrEmpty(rcs.thrusterTransformName))
            {
                Transform[] found = p.FindModelTransforms(rcs.thrusterTransformName);
                if (found != null)
                {
                    for (int i = 0; i < found.Length; i++)
                    {
                        if (found[i] != null && found[i].gameObject.activeInHierarchy)
                            result.Add(found[i]);
                    }
                }
            }
            return result;
        }

        private static void EvaluateEntries(List<RcsEntry> entries, bool useSolvedScale, ref RcsBalanceReport report)
        {
            var netForce = new Vector3[6];
            var netTau = new Vector3[6];

            for (int i = 0; i < entries.Count; i++)
            {
                RcsEntry e = entries[i];
                ModuleRCS rcs = e.Module;
                if (rcs == null || !rcs.rcsEnabled) continue;

                float s = useSolvedScale ? e.SolvedScale : e.CurrentScale;
                if (s <= 1e-4f) continue;

                if (e.CanPitch && rcs.enablePitch) report.HasPitch = true;
                if (e.CanYaw && rcs.enableYaw) report.HasYaw = true;
                if (e.CanRoll && rcs.enableRoll) report.HasRoll = true;
                if (e.CanX && rcs.enableX) report.HasX = true;
                if (e.CanY && rcs.enableY) report.HasY = true;
                if (e.CanZ && rcs.enableZ) report.HasZ = true;

                for (int d = 0; d < 6; d++)
                {
                    if (!IsTransAxisEnabledForDir(rcs, d)) continue;
                    netForce[d] += e.UnitForce[d] * s;
                    netTau[d] += e.UnitTorque[d] * s;
                }
            }

            report.XTorqueKNm = Mathf.Max(netTau[0].magnitude, netTau[1].magnitude);
            report.YTorqueKNm = Mathf.Max(netTau[2].magnitude, netTau[3].magnitude);
            report.ZTorqueKNm = Mathf.Max(netTau[4].magnitude, netTau[5].magnitude);
            report.MaxTranslationTorqueKNm = Mathf.Max(report.XTorqueKNm, Mathf.Max(report.YTorqueKNm, report.ZTorqueKNm));

            report.XForceKN = Mathf.Max(Vector3.Dot(netForce[0], TransDirs[0]), Vector3.Dot(netForce[1], TransDirs[1]));
            report.YForceKN = Mathf.Max(Vector3.Dot(netForce[2], TransDirs[2]), Vector3.Dot(netForce[3], TransDirs[3]));
            report.ZForceKN = Mathf.Max(Vector3.Dot(netForce[4], TransDirs[4]), Vector3.Dot(netForce[5], TransDirs[5]));
        }

        private static Vector3 SelectTargetCoM(RcsBalanceComMode mode, Vector3 wet, Vector3 dry, Vector3 mid)
        {
            switch (mode)
            {
                case RcsBalanceComMode.Wet: return wet;
                case RcsBalanceComMode.Dry: return dry;
                default: return mid;
            }
        }

        private static void ComputeVesselCoMs(ShipConstruct ship, out Vector3 wetCoM, out Vector3 dryCoM, out Vector3 midCoM)
        {
            Vector3 wetSum = Vector3.zero, drySum = Vector3.zero, midSum = Vector3.zero;
            double wetM = 0.0, dryM = 0.0, midM = 0.0;

            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null) continue;

                float baseM = p.partInfo != null && p.partInfo.partPrefab != null ? p.partInfo.partPrefab.mass : p.mass;
                float dMass = Mathf.Max(0.0001f, baseM + p.GetModuleMass(baseM));
                float rMass = Mathf.Max(0f, p.GetResourceMass());
                float wMass = dMass + rMass;
                float mMass = dMass + rMass * 0.5f;

                Vector3 worldCoM = p.transform.TransformPoint(p.CoMOffset);
                drySum += worldCoM * dMass;
                wetSum += worldCoM * wMass;
                midSum += worldCoM * mMass;

                dryM += dMass;
                wetM += wMass;
                midM += mMass;
            }

            Vector3 fallback = ship.Parts[0] != null ? ship.Parts[0].transform.position : Vector3.zero;
            dryCoM = dryM > 1e-6 ? (drySum / (float)dryM) : fallback;
            wetCoM = wetM > 1e-6 ? (wetSum / (float)wetM) : fallback;
            midCoM = midM > 1e-6 ? (midSum / (float)midM) : fallback;
        }
    }
}
