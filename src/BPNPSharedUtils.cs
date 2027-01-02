using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// Unified zero-allocation interop interface implemented by all BPNP geometry/scaling modules
    /// (EngineCluster, RcsArray, SymmetryMerge, Weld) so Harmony hooks dispatch in a single loop.
    /// </summary>
    internal interface IBPNPInteropTarget
    {
        void OnBeforeExternalModuleChange();
        void OnAfterTweakScaleChanged();
        void OnAfterB9SubtypeChanged();
        void OnAfterPartVariantRefreshed();
        void OnAfterWaterfallInitialized();
    }

    /// <summary>
    /// Centralized safety gates for Symmetry/Sibling Leaf-Part Merge and Runtime Multi-Select Weld.
    /// Zero hard DLL dependencies on third-party mods; checks module type names safely.
    /// </summary>
    internal static class BPNPPartSafety
    {
        // Modules that are ALWAYS unsafe to merge or weld (physics joints, aero, wheels, solar raycasts, decouplers, crew, etc.)
        private static readonly HashSet<string> HardBlacklistBoth = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleCommand",
            "KerbalSeat",
            "ModuleLiftingSurface",
            "ModuleControlSurface",
            "ModuleAeroSurface",
            "FARWingAerodynamicModel",
            "FARControllableSurface",
            "WingProcedural",
            "ModuleWheelBase",
            "ModuleWheelSuspension",
            "KSPWheelBase",
            "ModuleDeployableSolarPanel",
            "ModuleDeployableRadiator",
            "ModuleDeployableAntenna",
            "ModuleDeployablePart",
            "ModuleDeployableHabitat",
            "ModuleAdjustableLeg",
            "ModuleLevelingBase",
            "ModuleScalarLinkedLight",
            "ModuleDecouple",
            "ModuleAnchoredDecoupler",
            "ModuleDockingNode",
            "ModuleGrappleNode",
            "ModuleParachute",
            "RealChuteModule",
            "RealChuteFAR",
            "LaunchClamp",
            "ModuleProceduralFairing",
            "ProceduralFairingBase",
            "ProceduralFairingSide",
            "ProceduralPart",
            "ModuleInventoryPart",
            "ModuleCargoBay",
            "ModuleAnimateGeneric",
            "ModuleScienceExperiment",
            "ModuleScienceContainer",
            "ModuleResourceHarvester",
            "ModuleResourceConverter",
            "ModuleAsteroidDrill",
            "ModuleCometDrill",
            "ModuleRoboticServoHinge",
            "ModuleRoboticServoPiston",
            "ModuleRoboticServoRotor",
            "ModuleRoboticRotationServo",
            "ModuleRoboticController",
            "ModuleConformalDecal",
            "ModuleAblativeDecal",
            "ModuleAblativeDecalFinish",
            "SmartSensorModuleBase",
            "Valve",
            "ModuleTundraRCSAnimation",
            "LifeSupportModule",
            "CModuleStrut",
            "CModuleFuelLine",
            "CompoundPartModule",
            "WBIPropSpinner",
            "WBIHoverController"
        };

        // Optional data-driven compatibility overrides loaded once from BPNP_PART_SAFETY {} ConfigNodes
        // (lets users/modpacks allow, anchor-only, or block any third-party PartModule via MM patch without recompiling!)
        private static bool _cfgOverridesLoaded;
        private static readonly HashSet<string> CfgAllowModules = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> CfgAnchorOnlyModules = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> CfgBlockModules = new HashSet<string>(StringComparer.Ordinal);

        private static void EnsureConfigOverridesLoaded()
        {
            if (_cfgOverridesLoaded) return;
            if (GameDatabase.Instance == null) return;
            _cfgOverridesLoaded = true;

            try
            {
                ConfigNode[] nodes = GameDatabase.Instance.GetConfigNodes("BPNP_PART_SAFETY");
                if (nodes == null || nodes.Length == 0) return;

                for (int i = 0; i < nodes.Length; i++)
                {
                    ConfigNode n = nodes[i];
                    if (n == null) continue;
                    string[] allows = n.GetValues("allowModule");
                    for (int k = 0; k < allows.Length; k++)
                        if (!string.IsNullOrEmpty(allows[k])) CfgAllowModules.Add(allows[k].Trim());

                    string[] anchors = n.GetValues("anchorOnlyModule");
                    for (int k = 0; k < anchors.Length; k++)
                        if (!string.IsNullOrEmpty(anchors[k])) CfgAnchorOnlyModules.Add(anchors[k].Trim());

                    string[] blocks = n.GetValues("blockModule");
                    for (int k = 0; k < blocks.Length; k++)
                        if (!string.IsNullOrEmpty(blocks[k])) CfgBlockModules.Add(blocks[k].Trim());
                }

                if (CfgAllowModules.Count > 0 || CfgAnchorOnlyModules.Count > 0 || CfgBlockModules.Count > 0)
                {
                    Debug.Log($"[BestPartIsNoPart] Loaded BPNP_PART_SAFETY overrides: allow={CfgAllowModules.Count}, anchorOnly={CfgAnchorOnlyModules.Count}, block={CfgBlockModules.Count}.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[BestPartIsNoPart] Failed to load BPNP_PART_SAFETY overrides: " + ex.Message);
            }
        }

        private static bool IsExplicitlyAllowedByConfig(string typeName)
        {
            EnsureConfigOverridesLoaded();
            return CfgAllowModules.Count > 0 && CfgAllowModules.Contains(typeName);
        }

        private static bool IsAnchorOnlyByConfig(string typeName)
        {
            EnsureConfigOverridesLoaded();
            return CfgAnchorOnlyModules.Count > 0 && CfgAnchorOnlyModules.Contains(typeName);
        }

        private static bool IsBlockedByConfig(string typeName)
        {
            EnsureConfigOverridesLoaded();
            return CfgBlockModules.Count > 0 && CfgBlockModules.Contains(typeName);
        }

        // Additional modules disallowed for Structural/Tank Multi-Select Weld (but allowed in SymmetryMerge!)
        // Note: ModuleReactionWheel and always-on zero-input RTG ModuleGenerator ARE absorbed cleanly by ModuleBPNPWeld!
        private static readonly HashSet<string> WeldExtraBlacklist = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleEngines",
            "ModuleEnginesFX",
            "ModuleRCS",
            "ModuleRCSFX",
            "ModuleLight",
            "ModuleGimbal",
            "ModuleResourceIntake",
            "ModuleDataTransmitter",
            "ModuleActiveRadiator",
            "ModuleSystemHeatRadiator",
            "ModuleSystemHeatSink",
            "ModuleSystemHeatExchanger",
            "ModuleSystemHeatEngine",
            "ModuleSystemHeatBaseConverterAdapter",
            "ModuleSystemHeatFissionFuelContainer",
            "ModuleSystemHeatCometHarvester",
            "ModuleRadioisotopeGenerator",
            "FissionReactor",
            "ModuleSystemHeatFissionReactor",
            "ModuleAlternator",
            "ModuleBPNPEngineCluster",
            "ModuleBPNPRcsArray"
        };

        public static bool IsSymmetryMergeEligiblePart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null)
            {
                reason = "Invalid part";
                return false;
            }
            if (part.CrewCapacity > 0)
            {
                reason = "Crewed parts cannot be merged";
                return false;
            }
            if (part is CompoundPart)
            {
                reason = "Compound parts (struts/fuel lines) cannot be merged";
                return false;
            }

            // Stack engines are handled by ModuleBPNPEngineCluster; radial engines & Sepratrons are allowed here
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string typeName = pm.GetType().Name;

                    if (typeName == "ModuleBPNPEngineCluster")
                    {
                        reason = "Use Engine Cluster on stack engines";
                        return false;
                    }
                    if (pm is ModuleBPNPRcsArray rcsArr && rcsArr.TotalBlockCount > 1)
                    {
                        reason = "Disable RCS Array ring first";
                        return false;
                    }
                    if (pm is ModuleBPNPWeld weld && weld.IsWelded)
                    {
                        reason = "Unweld assembly first";
                        return false;
                    }
                    if (IsBlockedByConfig(typeName))
                    {
                        reason = "Blocked by BPNP_PART_SAFETY: " + typeName;
                        return false;
                    }
                    if (IsExplicitlyAllowedByConfig(typeName))
                        continue;
                    if (IsHardBlacklisted(typeName, pm))
                    {
                        reason = "Unsupported module: " + typeName;
                        return false;
                    }
                }
            }

            return true;
        }

        // Modules disallowed even on a Crewed/Probe Anchor-Only Part (physics/propulsion/control-surface/docking/staging/robotics).
        // Note: Passive capsule/fuselage body-lift ModuleLiftingSurface (e.g. Mk1-3 Pod, Mk2 Crew Cabin, OPT Cockpits)
        // IS permitted on Crewed/Probe Anchors because the Anchor retains its own ModuleLiftingSurface & meshes intact!
        private static readonly HashSet<string> CrewedAnchorBlacklist = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleEngines",
            "ModuleEnginesFX",
            "ModuleControlSurface",
            "ModuleAeroSurface",
            "FARControllableSurface",
            "WingProcedural",
            "ModuleWheelBase",
            "ModuleWheelSuspension",
            "KSPWheelBase",
            "ModuleDecouple",
            "ModuleAnchoredDecoupler",
            "ModuleDockingNode",
            "ModuleGrappleNode",
            "ModuleParachute",
            "RealChuteModule",
            "RealChuteFAR",
            "LaunchClamp",
            "ModuleProceduralFairing",
            "ProceduralFairingBase",
            "ProceduralFairingSide",
            "ProceduralPart",
            "CModuleStrut",
            "CModuleFuelLine",
            "CompoundPartModule",
            "ModuleBPNPEngineCluster",
            "ModuleBPNPRcsArray",
            "ModuleBPNPDeployableArray",
            "WBIPropSpinner",
            "WBIHoverController"
        };

        /// <summary>
        /// Returns true if a ModuleGenerator is a pure always-on, zero-input ElectricCharge RTG safe for weld absorption.
        /// </summary>
        public static bool IsSafeAbsorbableGenerator(ModuleGenerator gen, out float ecPerSec)
        {
            ecPerSec = 0f;
            if (gen == null || !gen.isAlwaysActive || gen.isThrottleControlled) return false;
            if (gen.resHandler == null) return false;
            if (gen.resHandler.inputResources != null && gen.resHandler.inputResources.Count > 0) return false;
            if (gen.resHandler.outputResources == null || gen.resHandler.outputResources.Count == 0) return false;

            double totalEc = 0.0;
            for (int i = 0; i < gen.resHandler.outputResources.Count; i++)
            {
                ModuleResource mr = gen.resHandler.outputResources[i];
                if (mr == null) continue;
                if (!string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                    return false;
                if (mr.rate > 0.0) totalEc += mr.rate;
            }
            if (totalEc <= 0.0) return false;
            ecPerSec = (float)totalEc;
            return true;
        }

        // Modules disallowed on RCS-Host-Only Anchors (never host RCS on moving control surfaces, B9 PWings,
        // wheels, robotics, engines, jettisonable fairing walls, docking/parachutes, deployables, launch clamps, or struts).
        // Note: ProceduralPart tanks/cones, stock ModuleProceduralFairing bases, and Keramzit.ProceduralFairingBase rings
        // ARE permitted as RCS-Host-Only Anchors (never ProceduralFairingSide panels!).
        private static readonly HashSet<string> RcsHostBlacklist = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleEngines",
            "ModuleEnginesFX",
            "ModuleControlSurface",
            "ModuleAeroSurface",
            "FARControllableSurface",
            "WingProcedural",
            "ModuleWheelBase",
            "ModuleWheelSuspension",
            "KSPWheelBase",
            "ModuleDeployableSolarPanel",
            "ModuleDeployableRadiator",
            "ModuleDeployableAntenna",
            "ModuleDeployablePart",
            "ModuleDeployableHabitat",
            "ModuleAdjustableLeg",
            "ModuleLevelingBase",
            "ModuleDockingNode",
            "ModuleGrappleNode",
            "ModuleParachute",
            "RealChuteModule",
            "RealChuteFAR",
            "LaunchClamp",
            "ProceduralFairingSide",
            "CModuleStrut",
            "CModuleFuelLine",
            "CompoundPartModule",
            "ModuleBPNPEngineCluster",
            "ModuleBPNPRcsArray",
            "ModuleBPNPDeployableArray",
            "WBIPropSpinner",
            "WBIHoverController"
        };

        // Extra modules disallowed on an absorbable standalone RCS part
        private static readonly HashSet<string> RcsAbsorbExtraBlacklist = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleEngines",
            "ModuleEnginesFX",
            "ModuleLight",
            "ModuleGimbal",
            "ModuleResourceIntake",
            "ModuleDataTransmitter",
            "ModuleActiveRadiator",
            "ModuleSystemHeatRadiator",
            "ModuleSystemHeatSink",
            "ModuleSystemHeatExchanger",
            "ModuleSystemHeatEngine",
            "ModuleSystemHeatBaseConverterAdapter",
            "ModuleSystemHeatFissionFuelContainer",
            "ModuleSystemHeatCometHarvester",
            "ModuleRadioisotopeGenerator",
            "FissionReactor",
            "ModuleSystemHeatFissionReactor",
            "ModuleAlternator",
            "ModuleBPNPEngineCluster",
            "ModuleBPNPDeployableArray"
        };

        /// <summary>
        /// Returns true if this part is a standalone single-block RCS part safe to absorb into its host part
        /// (including InternalRCS, stock RV-105 / Linear RCS, ReStock, and modded chemical/cold-gas/electric RCS).
        /// </summary>
        public static bool IsAbsorbableRcsPart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null)
            {
                reason = "Invalid part";
                return false;
            }
            if (part.CrewCapacity > 0)
            {
                reason = "Crewed part (Anchor-Only)";
                return false;
            }
            if (part is CompoundPart)
            {
                reason = "Strut / Fuel Line";
                return false;
            }

            bool hasRcs = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string typeName = pm.GetType().Name;

                    if (pm is ModuleRCS)
                    {
                        hasRcs = true;
                        continue;
                    }
                    if (pm is ModuleBPNPRcsArray rcsArr)
                    {
                        if (rcsArr.TotalBlockCount > 1)
                        {
                            reason = "RCS Array active (set to 1x to absorb)";
                            return false;
                        }
                        continue;
                    }
                    if (pm is ModuleBPNPSymmetryMerge sm)
                    {
                        if (sm.IsMerged)
                        {
                            reason = "Unmerge symmetry first";
                            return false;
                        }
                        continue;
                    }
                    if (pm is ModuleBPNPWeld weld)
                    {
                        if (weld.IsWelded)
                        {
                            reason = "Already welded";
                            return false;
                        }
                        continue;
                    }
                    if (pm is ModuleGenerator gen)
                    {
                        if (!IsSafeAbsorbableGenerator(gen, out _))
                        {
                            reason = "Unsupported generator";
                            return false;
                        }
                        continue;
                    }
                    if (IsBlockedByConfig(typeName))
                    {
                        reason = "Blocked by BPNP_PART_SAFETY: " + typeName;
                        return false;
                    }
                    if (IsExplicitlyAllowedByConfig(typeName))
                        continue;
                    if (IsAnchorOnlyByConfig(typeName))
                    {
                        reason = "Anchor-only module: " + typeName;
                        return false;
                    }
                    if (RcsAbsorbExtraBlacklist.Contains(typeName) || pm is ModuleEngines || pm is ModuleLight ||
                        typeName.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        typeName.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        reason = "Active module: " + typeName;
                        return false;
                    }
                    if (IsHardBlacklisted(typeName, pm))
                    {
                        reason = "Blacklisted: " + typeName;
                        return false;
                    }
                }
            }

            if (!hasRcs)
            {
                reason = "No ModuleRCS";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Returns true if an absorbable RCS part is a flush/internal/physicsless RCS thruster
        /// (e.g. InternalRCS mod parts, DepthMask-recessed RCS, or PhysicsSignificance = 1 RCS blocks).
        /// </summary>
        public static bool IsInternalOrFlushRcsPart(Part part)
        {
            if (part == null || part.partInfo == null) return false;
            string name = part.partInfo.name;
            if (!string.IsNullOrEmpty(name) && name.StartsWith("nesdIR", StringComparison.OrdinalIgnoreCase))
                return true;
            if (part.physicalSignificance == Part.PhysicalSignificance.NONE)
                return true;
            return SoftInterop.TryReadDepthMaskConfig(part, out _, out _, out _, out _, out _);
        }

        /// <summary>
        /// Returns true if this part is a standalone static light safe to absorb into any weld Anchor
        /// (domeLight, navLight, spotLight, stripLight, headlights; excludes animated ladders/bays/crewed parts).
        /// </summary>
        public static bool IsAbsorbableStaticLightPart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null) { reason = "Invalid part"; return false; }
            if (part.CrewCapacity > 0 || part is CompoundPart) { reason = "Not a standalone light"; return false; }

            bool hasLight = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (pm is ModuleLight) { hasLight = true; continue; }
                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) { reason = "Unmerge symmetry first"; return false; }
                    if (pm is ModuleBPNPWeld w && w.IsWelded) { reason = "Already welded"; return false; }
                    if (tn == "RetractableLadder" || tn == "RetractableLadderLightController" || tn == "ModuleScalarLinkedLight")
                    {
                        reason = "Animated/linked light: " + tn;
                        return false;
                    }
                    if (IsBlockedByConfig(tn)) { reason = "Blocked: " + tn; return false; }
                    if (IsExplicitlyAllowedByConfig(tn)) continue;
                    if (pm is ModuleEngines || pm is ModuleRCS || pm is ModuleResourceIntake ||
                        pm is ModuleActiveRadiator || pm is ModuleDataTransmitter || pm is ModuleScienceExperiment ||
                        tn.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        IsHardBlacklisted(tn, pm))
                    {
                        reason = "Unsupported on light: " + tn;
                        return false;
                    }
                }
            }
            if (!hasLight) { reason = "No ModuleLight"; return false; }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a standalone fixed/static non-deployable radiator (Stock or SystemHeat)
        /// safe to absorb into a weld Anchor.
        /// </summary>
        public static bool IsAbsorbableStaticRadiatorPart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null) { reason = "Invalid part"; return false; }
            if (part.CrewCapacity > 0 || part is CompoundPart) { reason = "Not a standalone radiator"; return false; }

            bool hasRad = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (pm is ModuleActiveRadiator || tn == "ModuleSystemHeatRadiator") { hasRad = true; continue; }
                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) { reason = "Unmerge symmetry first"; return false; }
                    if (pm is ModuleBPNPWeld w && w.IsWelded) { reason = "Already welded"; return false; }
                    if (IsBlockedByConfig(tn)) { reason = "Blocked: " + tn; return false; }
                    if (IsExplicitlyAllowedByConfig(tn)) continue;
                    if (pm is ModuleEngines || pm is ModuleRCS || pm is ModuleLight || pm is ModuleResourceIntake ||
                        pm is ModuleDataTransmitter || pm is ModuleScienceExperiment ||
                        tn == "ModuleSystemHeatSink" || tn == "ModuleSystemHeatExchanger" ||
                        tn == "ModuleSystemHeatEngine" || tn == "ModuleSystemHeatConverter" ||
                        tn.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        IsHardBlacklisted(tn, pm))
                    {
                        reason = "Unsupported on radiator: " + tn;
                        return false;
                    }
                }
            }
            if (!hasRad) { reason = "No static radiator"; return false; }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a standalone NearFutureElectrical decaying RTG (ModuleRadioisotopeGenerator)
        /// safe to absorb into a weld Anchor.
        /// </summary>
        public static bool IsAbsorbableNfeRtgPart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null) { reason = "Invalid part"; return false; }
            if (part.CrewCapacity > 0 || part is CompoundPart) { reason = "Not a standalone RTG"; return false; }
            SoftInterop.EnsureInitialized();
            if (SoftInterop.NfeRtgType == null) { reason = "NFE not installed"; return false; }

            bool hasRtg = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (SoftInterop.NfeRtgType.IsAssignableFrom(pm.GetType())) { hasRtg = true; continue; }
                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) { reason = "Unmerge symmetry first"; return false; }
                    if (pm is ModuleBPNPWeld w && w.IsWelded) { reason = "Already welded"; return false; }
                    if (IsBlockedByConfig(tn)) { reason = "Blocked: " + tn; return false; }
                    if (IsExplicitlyAllowedByConfig(tn)) continue;
                    if (pm is ModuleEngines || pm is ModuleRCS || pm is ModuleLight || pm is ModuleActiveRadiator ||
                        pm is ModuleDataTransmitter || pm is ModuleScienceExperiment ||
                        tn.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        IsHardBlacklisted(tn, pm))
                    {
                        reason = "Unsupported on RTG: " + tn;
                        return false;
                    }
                }
            }
            if (!hasRtg) { reason = "No ModuleRadioisotopeGenerator"; return false; }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a standalone static non-animated science sensor (e.g. Thermometer, Barometer,
        /// Accelerometer, Gravimeter, Atmosphere Sensor) safe to absorb into an Anchor when experimentID is unique.
        /// </summary>
        public static bool IsAbsorbableStaticSciencePart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null) { reason = "Invalid part"; return false; }
            if (part.CrewCapacity > 0 || part is CompoundPart) { reason = "Not a static sensor"; return false; }

            bool hasSci = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (pm is ModuleScienceExperiment exp)
                    {
                        if (string.IsNullOrEmpty(exp.experimentID) || exp.requiresInventoryPart ||
                            (exp.fxModuleIndices != null && exp.fxModuleIndices.Length > 0))
                        {
                            reason = "Animated/special experiment: " + (exp.experimentID ?? tn);
                            return false;
                        }
                        hasSci = true;
                        continue;
                    }
                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) { reason = "Unmerge symmetry first"; return false; }
                    if (pm is ModuleBPNPWeld w && w.IsWelded) { reason = "Already welded"; return false; }
                    if (IsBlockedByConfig(tn)) { reason = "Blocked: " + tn; return false; }
                    if (IsExplicitlyAllowedByConfig(tn)) continue;
                    if (pm is ModuleEngines || pm is ModuleRCS || pm is ModuleLight || pm is ModuleActiveRadiator ||
                        pm is ModuleDataTransmitter || tn == "ModuleOrbitalSurveyor" || tn == "ModuleResourceScanner" ||
                        tn.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        IsHardBlacklisted(tn, pm))
                    {
                        reason = "Unsupported on sensor: " + tn;
                        return false;
                    }
                }
            }
            if (!hasSci) { reason = "No static science sensor"; return false; }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a standalone static non-deployable antenna (ModuleDataTransmitter without
        /// deploy animation) safe to absorb into a weld Anchor.
        /// </summary>
        public static bool IsAbsorbableStaticAntennaPart(Part part, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null) { reason = "Invalid part"; return false; }
            if (part.CrewCapacity > 0 || part is CompoundPart) { reason = "Not a static antenna"; return false; }

            bool hasAnt = false;
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string tn = pm.GetType().Name;
                    if (pm is ModuleDataTransmitter ant)
                    {
                        if (ant.animationModuleIndex >= 0 ||
                            (ant.DeployFxModuleIndices != null && ant.DeployFxModuleIndices.Length > 0))
                        {
                            reason = "Animated antenna";
                            return false;
                        }
                        hasAnt = true;
                        continue;
                    }
                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) { reason = "Unmerge symmetry first"; return false; }
                    if (pm is ModuleBPNPWeld w && w.IsWelded) { reason = "Already welded"; return false; }
                    if (IsBlockedByConfig(tn)) { reason = "Blocked: " + tn; return false; }
                    if (IsExplicitlyAllowedByConfig(tn)) continue;
                    if (pm is ModuleEngines || pm is ModuleRCS || pm is ModuleLight || pm is ModuleActiveRadiator ||
                        pm is ModuleScienceExperiment || tn == "ModuleDeployableReflector" ||
                        tn.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        IsHardBlacklisted(tn, pm))
                    {
                        reason = "Unsupported on antenna: " + tn;
                        return false;
                    }
                }
            }
            if (!hasAnt) { reason = "No static antenna"; return false; }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a functional absorbable leaf part (RCS, static Light, fixed Radiator,
        /// NFE decaying RTG, static Science Sensor, or static Antenna) absorbed via dynamic module attachment.
        /// </summary>
        public static bool IsAbsorbableFunctionalLeafPart(Part part, out string kind)
        {
            if (IsAbsorbableRcsPart(part, out _)) { kind = "RCS"; return true; }
            if (IsAbsorbableStaticLightPart(part, out _)) { kind = "Light"; return true; }
            if (IsAbsorbableStaticRadiatorPart(part, out _)) { kind = "Radiator"; return true; }
            if (IsAbsorbableNfeRtgPart(part, out _)) { kind = "RTG"; return true; }
            if (IsAbsorbableStaticSciencePart(part, out _)) { kind = "Sensor"; return true; }
            if (IsAbsorbableStaticAntennaPart(part, out _)) { kind = "Antenna"; return true; }
            kind = null;
            return false;
        }

        /// <summary>
        /// Returns true if this part is safe to be ABSORBED into a welded assembly
        /// (uncrewed passive structural/tank/lifting-fuselage/static-wing/battery/RW/RTG/ore-tank OR
        /// standalone absorbable RCS, static Light, fixed Radiator, NFE RTG, static Sensor, or static Antenna).
        /// </summary>
        public static bool IsWeldAbsorbablePart(Part part, out string reason)
        {
            if (IsWeldEligiblePart(part, out reason))
                return true;
            if (IsAbsorbableRcsPart(part, out string rcsReason)) { reason = null; return true; }
            if (IsAbsorbableStaticLightPart(part, out _)) { reason = null; return true; }
            if (IsAbsorbableStaticRadiatorPart(part, out _)) { reason = null; return true; }
            if (IsAbsorbableNfeRtgPart(part, out _)) { reason = null; return true; }
            if (IsAbsorbableStaticSciencePart(part, out string sciReason)) { reason = null; return true; }
            if (IsAbsorbableStaticAntennaPart(part, out _)) { reason = null; return true; }

            if (part != null && part.FindModuleImplementing<ModuleRCS>() != null && !string.IsNullOrEmpty(rcsReason))
                reason = rcsReason;
            else if (part != null && part.FindModuleImplementing<ModuleScienceExperiment>() != null && !string.IsNullOrEmpty(sciReason))
                reason = sciReason;
            return false;
        }

        /// <summary>
        /// Returns true if this part is an RCS-Host-Only Anchor (Cargo Bay, Static Lifting Fuselage, Intake,
        /// ProceduralPart tank/cone, or Stock/PF Fairing Base ring) that may host absorbed RCS thrusters cleanly
        /// while never absorbing structural tank chains.
        /// </summary>
        public static bool IsRcsHostOnlyAnchorPart(Part part, bool allowAlreadyWelded = false)
        {
            if (part == null || part.partInfo == null) return false;
            if (part is CompoundPart) return false;
            if (IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded, out _)) return false;

            bool isFairingBase = false;
            bool isProcPart = false;
            bool hasAllowedHostFeature = false;

            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string typeName = pm.GetType().Name;

                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged) return false;
                    if (!allowAlreadyWelded && pm is ModuleBPNPWeld weld && weld.IsWelded) return false;

                    if (pm is ModuleProceduralFairing || typeName == "ProceduralFairingBase")
                    {
                        isFairingBase = true;
                        hasAllowedHostFeature = true;
                    }
                    else if (typeName == "ProceduralPart")
                    {
                        isProcPart = true;
                        hasAllowedHostFeature = true;
                    }
                    else if (pm is ModuleCargoBay || pm is ModuleLiftingSurface || pm is ModuleResourceIntake ||
                             typeName == "FARWingAerodynamicModel")
                    {
                        hasAllowedHostFeature = true;
                    }

                    if (IsBlockedByConfig(typeName))
                        return false;
                    if (IsExplicitlyAllowedByConfig(typeName))
                        continue;
                    if (RcsHostBlacklist.Contains(typeName) ||
                        pm is ModuleEngines || pm is ModuleControlSurface || pm is ModuleAeroSurface ||
                        pm is ModuleWheelBase || pm is ModuleDeployablePart ||
                        pm is ModuleDockingNode || pm is ModuleParachute ||
                        typeName.StartsWith("ModuleRobotic", StringComparison.Ordinal) ||
                        typeName.StartsWith("KSPWheel", StringComparison.Ordinal) ||
                        typeName.StartsWith("FARControllable", StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                // Allow ModuleDecouple ONLY on ProceduralFairingBase (which has optional interstage decoupler);
                // disallow decouplers on ProceduralPart decouplers, cargo bays, lifting fuselages, etc.
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    if ((pm is ModuleDecouple || pm is ModuleAnchoredDecoupler) && !isFairingBase)
                        return false;
                    if (pm is ModuleRCS && !hasAllowedHostFeature && part.CrewCapacity <= 0 && !HasCommandModule(part))
                        return false;
                }
            }

            if (!hasAllowedHostFeature && !isProcPart && !isFairingBase)
                return false;

            return part.FindModuleImplementing<ModuleBPNPWeld>() != null;
        }

        /// <summary>
        /// Returns true if this part is a ProceduralPart or Stock/PF Fairing Base host whose procedural meshes,
        /// ColliderHolder, and DragCubes must never be touched by BPNP baking or DragCube updates.
        /// </summary>
        public static bool IsProceduralOrFairingHost(Part part)
        {
            if (part == null || part.Modules == null) return false;
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm == null) continue;
                if (pm is ModuleProceduralFairing) return true;
                string tn = pm.GetType().Name;
                if (tn == "ProceduralPart" || tn == "ProceduralFairingBase") return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true if this part uses TexturesUnlimited live texture/recolor switching (skipped during
        /// Pre-Launch structural auto-compact because TU applies shaders after OnStart).
        /// </summary>
        public static bool HasTexturesUnlimitedSwitcher(Part part)
        {
            if (part == null || part.Modules == null) return false;
            SoftInterop.EnsureInitialized();
            if (SoftInterop.TuTextureSwitchType == null && SoftInterop.TuRecolorGuiType == null && SoftInterop.TuPartVariantType == null)
                return false;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm == null) continue;
                Type t = pm.GetType();
                if ((SoftInterop.TuTextureSwitchType != null && SoftInterop.TuTextureSwitchType.IsAssignableFrom(t)) ||
                    (SoftInterop.TuRecolorGuiType != null && SoftInterop.TuRecolorGuiType.IsAssignableFrom(t)) ||
                    (SoftInterop.TuPartVariantType != null && SoftInterop.TuPartVariantType.IsAssignableFrom(t)))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Stateful CryoTanks &amp; SystemHeat loop/cooling validator for a welded assembly.
        /// Allows a non-SystemHeat / non-Cryo Anchor (e.g. Command Pod, Probe Core, Structural Part) to absorb
        /// Cryo/SystemHeat fuel tanks cleanly (ModuleBPNPWeld dynamically attaches ModuleSystemHeat &amp;
        /// ModuleSystemHeatCryoTank/ModuleCryoTank onto the Anchor!), while strictly rejecting mixed SystemHeat
        /// loops, mismatched coolant types, mixed CryoTank module families, or mismatched CoolingEnabled states!
        /// </summary>
        internal struct CryoSystemHeatWeldContext
        {
            public bool HasCryo;
            public bool IsShCryo;
            public bool IsSimpleCryo;
            public bool CoolingEnabled;

            public bool HasSystemHeat;
            public int LoopId;
            public string CoolantName;

            public bool TryAccept(Part part, out string reason)
            {
                reason = null;
                if (part == null) return true;

                bool pHasCryo = SoftInterop.TryGetCryoInfo(part, out bool pSimple, out bool pShCryo, out bool pCool);
                bool pHasSh = SoftInterop.TryGetSystemHeatInfo(part, out int pLoop, out _, out _, out string pCoolant, out _, out _, out _, out _);

                if (pHasCryo)
                {
                    if (!HasCryo)
                    {
                        HasCryo = true;
                        IsShCryo = pShCryo;
                        IsSimpleCryo = pSimple;
                        CoolingEnabled = pCool;
                    }
                    else
                    {
                        if (pShCryo != IsShCryo || pSimple != IsSimpleCryo)
                        {
                            reason = "CryoTank module type mismatch within welded assembly";
                            return false;
                        }
                        if (pCool != CoolingEnabled)
                        {
                            reason = "CryoTank cooling state mismatch (match Cooling Enabled first)";
                            return false;
                        }
                    }
                }

                if (pHasSh)
                {
                    if (!HasSystemHeat)
                    {
                        HasSystemHeat = true;
                        LoopId = pLoop;
                        CoolantName = pCoolant ?? "default";
                    }
                    else
                    {
                        if (pLoop != LoopId)
                        {
                            reason = $"SystemHeat loop mismatch (Loop {pLoop} vs Loop {LoopId})";
                            return false;
                        }
                        if (!string.Equals(pCoolant ?? "default", CoolantName ?? "default", StringComparison.Ordinal))
                        {
                            reason = $"SystemHeat coolant mismatch ({pCoolant} vs {CoolantName})";
                            return false;
                        }
                    }
                }

                return true;
            }
        }

        /// <summary>
        /// CryoTanks &amp; SystemHeat compatibility guard for an Anchor + full list of absorbed parts.
        /// Standalone non-cryo RCS parts are always compatible. Non-SystemHeat/non-Cryo Anchors (e.g. Command
        /// Cores) ARE permitted to absorb compatible Cryo/SystemHeat tanks because ModuleBPNPWeld dynamically
        /// transfers ModuleSystemHeat + ModuleSystemHeatCryoTank/ModuleCryoTank onto the Anchor!
        /// </summary>
        public static bool AreCryoAndSystemHeatCompatibleForWeldBatch(Part anchor, IList<Part> absorbedParts, out string reason)
        {
            reason = null;
            var ctx = default(CryoSystemHeatWeldContext);
            if (!ctx.TryAccept(anchor, out reason)) return false;

            if (absorbedParts != null)
            {
                for (int i = 0; i < absorbedParts.Count; i++)
                {
                    Part p = absorbedParts[i];
                    if (p == null) continue;
                    if (IsAbsorbableRcsPart(p, out _)) continue;
                    if (!ctx.TryAccept(p, out reason)) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Pairwise CryoTanks &amp; SystemHeat compatibility check between Anchor and a single candidate absorbed part.
        /// </summary>
        public static bool AreCryoAndSystemHeatCompatibleForWeld(Part anchor, Part absorbed, out string reason)
        {
            var ctx = default(CryoSystemHeatWeldContext);
            if (!ctx.TryAccept(anchor, out reason)) return false;
            return ctx.TryAccept(absorbed, out reason);
        }

        /// <summary>
        /// Stateful Thermal Protection System (ModuleMk3ShuttleTPS / ModuleNFLVSpaceplaneTPS) validator for welds.
        /// Ensures:
        ///   - All TPS-capable structural/tank parts in one welded assembly share the same active TPS state
        ///     (all Shuttle TPS or all Standard) so thermal limits stay physically honest and reentry-safe.
        ///   - A non-TPS Anchor never silently strips Shuttle TPS heat protection from an absorbed TPS-active tank.
        ///   - A TPS-active Anchor CAN freely absorb non-TPS passive internals (batteries, RW, RTGs, RCS, adapters).
        /// </summary>
        internal struct TpsWeldContext
        {
            public bool AnchorSet;
            public bool AnchorHasTps;
            public bool SawTps;
            public bool ExpectedTpsActive;

            public bool TryAcceptAnchor(Part anchor, out string reason)
            {
                reason = null;
                AnchorSet = true;
                if (anchor != null && SoftInterop.TryGetTpsOverlayInfo(anchor, out bool act, out _, out _, out _, out _, out _))
                {
                    AnchorHasTps = true;
                    SawTps = true;
                    ExpectedTpsActive = act;
                }
                else
                {
                    AnchorHasTps = false;
                }
                return true;
            }

            public bool TryAcceptAbsorbed(Part part, out string reason)
            {
                reason = null;
                if (part == null) return true;
                if (!SoftInterop.TryGetTpsOverlayInfo(part, out bool pAct, out _, out _, out _, out _, out _))
                    return true;

                if (AnchorSet && !AnchorHasTps && pAct)
                {
                    reason = "Anchor lacks Shuttle TPS (use a TPS part as Anchor or switch to Standard)";
                    return false;
                }

                if (!SawTps)
                {
                    SawTps = true;
                    ExpectedTpsActive = pAct;
                }
                else if (pAct != ExpectedTpsActive)
                {
                    reason = "Thermal Protection mismatch (match Shuttle TPS / Standard first)";
                    return false;
                }

                return true;
            }
        }

        public static bool AreTpsStatesCompatibleForWeldBatch(Part anchor, IList<Part> absorbedParts, out string reason)
        {
            reason = null;
            var ctx = default(TpsWeldContext);
            if (!ctx.TryAcceptAnchor(anchor, out reason)) return false;

            if (absorbedParts != null)
            {
                for (int i = 0; i < absorbedParts.Count; i++)
                {
                    Part p = absorbedParts[i];
                    if (p == null) continue;
                    if (IsAbsorbableRcsPart(p, out _)) continue;
                    if (!ctx.TryAcceptAbsorbed(p, out reason)) return false;
                }
            }
            return true;
        }

        public static bool AreTpsStatesCompatibleForWeld(Part anchor, Part absorbed, out string reason)
        {
            var ctx = default(TpsWeldContext);
            if (!ctx.TryAcceptAnchor(anchor, out reason)) return false;
            return ctx.TryAcceptAbsorbed(absorbed, out reason);
        }

        /// <summary>
        /// Returns true if this part may host absorbed RCS thrusters (either any normal Weld Anchor
        /// OR an RCS-Host-Only Anchor like a Cargo Bay / Lifting Fuselage / Intake).
        /// </summary>
        public static bool IsRcsHostAnchorEligiblePart(Part part, out string reason, bool allowAlreadyWelded = false)
        {
            if (IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded, out reason))
                return true;
            if (IsRcsHostOnlyAnchorPart(part, allowAlreadyWelded))
            {
                reason = null;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true if this part is a Crewed habitat/pod that may act ONLY as the surviving Weld Anchor.
        /// </summary>
        public static bool IsCrewedAnchorOnly(Part part) =>
            part != null && part.CrewCapacity > 0 && IsWeldAnchorEligiblePart(part, out _);

        /// <summary>
        /// Returns true if this part is an uncrewed Probe/Command Core that may act ONLY as the surviving Weld Anchor.
        /// </summary>
        public static bool IsProbeAnchorOnly(Part part) =>
            part != null && part.CrewCapacity <= 0 && HasCommandModule(part) && IsWeldAnchorEligiblePart(part, out _);

        /// <summary>
        /// Computes the world-space lift normal direction of a ModuleLiftingSurface on part.
        /// </summary>
        public static Vector3 GetLiftingSurfaceNormalWorld(Part part, ModuleLiftingSurface ls)
        {
            if (part == null || ls == null) return Vector3.up;
            Transform tf = part.transform;
            if (!string.IsNullOrEmpty(ls.transformName))
            {
                Transform named = part.FindModelTransform(ls.transformName);
                if (named != null) tf = named;
            }
            Vector3 dir;
            switch (ls.transformDir)
            {
                case ModuleLiftingSurface.TransformDir.X: dir = tf.right; break;
                case ModuleLiftingSurface.TransformDir.Z: dir = tf.forward; break;
                default: dir = tf.up; break;
            }
            if (ls.transformSign < 0f) dir = -dir;
            return dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.up;
        }

        /// <summary>
        /// Validates aerodynamic compatibility when welding lifting-body fuselages or coplanar static wing panels.
        /// - Anchor must carry ModuleLiftingSurface if any absorbed part carries ModuleLiftingSurface (never silently lose lift).
        /// - Coplanar lift normals must align within ~20 deg (|dot| >= 0.94) and share useInternalDragModel &amp; liftingSurfaceCurve.
        /// </summary>
        public static bool AreLiftingSurfacesCompatibleForWeldBatch(Part anchor, IList<Part> absorbedParts, out string reason)
        {
            reason = null;
            if (anchor == null || absorbedParts == null || absorbedParts.Count == 0) return true;

            ModuleLiftingSurface anchorLs = anchor.FindModuleImplementing<ModuleLiftingSurface>();
            Vector3 anchorNorm = anchorLs != null ? GetLiftingSurfaceNormalWorld(anchor, anchorLs) : Vector3.zero;

            for (int i = 0; i < absorbedParts.Count; i++)
            {
                Part p = absorbedParts[i];
                if (p == null) continue;
                ModuleLiftingSurface pls = p.FindModuleImplementing<ModuleLiftingSurface>();
                if (pls == null) continue;

                if (anchorLs == null)
                {
                    reason = "Anchor lacks Lifting Surface (make lifting fuselage/wing the Anchor)";
                    return false;
                }
                if (pls.useInternalDragModel != anchorLs.useInternalDragModel)
                {
                    reason = "Cannot mix lifting-body fuselage with wing drag-model surface";
                    return false;
                }
                if (!string.Equals(pls.liftingSurfaceCurve ?? string.Empty, anchorLs.liftingSurfaceCurve ?? string.Empty, StringComparison.Ordinal))
                {
                    reason = "Lifting surface curve mismatch";
                    return false;
                }
                Vector3 pNorm = GetLiftingSurfaceNormalWorld(p, pls);
                if (Mathf.Abs(Vector3.Dot(anchorNorm, pNorm)) < 0.94f)
                {
                    reason = "Lifting surfaces not coplanar (aligned panels only)";
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Validates that absorbed static science sensors do not duplicate an experimentID already on Anchor or another sensor.
        /// </summary>
        public static bool AreScienceExperimentsCompatibleForWeldBatch(Part anchor, IList<Part> absorbedParts, out string reason)
        {
            reason = null;
            if (anchor == null || absorbedParts == null || absorbedParts.Count == 0) return true;

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (anchor.Modules != null)
            {
                for (int i = 0; i < anchor.Modules.Count; i++)
                {
                    if (anchor.Modules[i] is ModuleScienceExperiment exp && !string.IsNullOrEmpty(exp.experimentID))
                        seenIds.Add(exp.experimentID);
                }
            }

            for (int i = 0; i < absorbedParts.Count; i++)
            {
                Part p = absorbedParts[i];
                if (p == null || p.Modules == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    if (p.Modules[m] is ModuleScienceExperiment exp && !string.IsNullOrEmpty(exp.experimentID))
                    {
                        if (!seenIds.Add(exp.experimentID))
                        {
                            reason = "Duplicate science sensor: " + exp.experimentID + " (weld unique sensors only)";
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Returns true if this part is a Crewed, Probe Command, Cargo Bay/Tube, Cargo Container, or config Anchor-Only part (never absorbed).
        /// </summary>
        public static bool IsAnchorOnlyPart(Part part) =>
            part != null && (part.CrewCapacity > 0 || HasCommandModule(part) || HasCargoBayAnchorModule(part) ||
                             HasInventoryContainerAnchorModule(part) || HasAnchorOnlyConfigModule(part)) &&
            IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded: true, out _);

        /// <summary>
        /// Returns true if Auto-Compact may automatically promote this Anchor-Only part as a weld root
        /// (Crewed/Probe/Config anchors only — excludes Cargo Bays &amp; Cargo Containers so interior payloads are never auto-welded!).
        /// </summary>
        public static bool IsAutoCompactPromotableAnchor(Part part) =>
            part != null && (part.CrewCapacity > 0 || HasCommandModule(part) || HasAnchorOnlyConfigModule(part)) &&
            !HasCargoBayAnchorModule(part) && !HasInventoryContainerAnchorModule(part) &&
            IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded: true, out _);

        /// <summary>
        /// Human-readable short tag for special Anchor-Only parts in the VectorHUD Studio.
        /// </summary>
        public static string GetAnchorKindLabel(Part part)
        {
            if (part == null) return string.Empty;
            if (part.CrewCapacity > 0) return "CREWED ANCHOR";
            if (HasCommandModule(part)) return "PROBE ANCHOR";
            if (HasCargoBayAnchorModule(part)) return "BAY ANCHOR";
            if (HasInventoryContainerAnchorModule(part)) return "CARGO ANCHOR";
            if (HasAnchorOnlyConfigModule(part)) return "ANCHOR-ONLY";
            if (IsRcsHostOnlyAnchorPart(part)) return "RCS HOST";
            return string.Empty;
        }

        private static bool HasCommandModule(Part part)
        {
            if (part == null || part.Modules == null) return false;
            for (int i = 0; i < part.Modules.Count; i++)
                if (part.Modules[i] is ModuleCommand) return true;
            return false;
        }

        internal static bool HasCargoBayAnchorModule(Part part)
        {
            if (part == null || part.Modules == null) return false;
            bool hasBay = false;
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm == null) continue;
                if (pm is ModuleCargoBay) hasBay = true;
                if (pm is ModuleProceduralFairing) return false;
                string tn = pm.GetType().Name;
                if (tn == "ProceduralFairingBase" || tn == "ProceduralFairingSide" || tn == "ProceduralPart")
                    return false;
            }
            return hasBay;
        }

        internal static bool HasInventoryContainerAnchorModule(Part part)
        {
            if (part == null || part.Modules == null) return false;
            bool hasInv = false;
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm == null) continue;
                if (pm is ModuleInventoryPart) hasInv = true;
                if (pm is ModuleScienceExperiment && part.CrewCapacity <= 0) return false; // Exclude kerbalEVA
            }
            return hasInv;
        }

        private static bool HasAnchorOnlyConfigModule(Part part)
        {
            EnsureConfigOverridesLoaded();
            if (CfgAnchorOnlyModules.Count == 0 || part == null || part.Modules == null) return false;
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm != null && CfgAnchorOnlyModules.Contains(pm.GetType().Name))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true if this part may serve as the surviving root Anchor of a welded assembly
        /// (either any passive/lifting weldable part OR a safe Crewed habitat/lab/pod, Probe Core, Cargo Bay, or Cargo Container).
        /// </summary>
        public static bool IsWeldAnchorEligiblePart(Part part, out string reason) =>
            IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded: false, out reason);

        private static bool IsWeldAnchorEligiblePartInternal(Part part, bool allowAlreadyWelded, out string reason)
        {
            if (part == null || part.partInfo == null)
            {
                reason = "Invalid part";
                return false;
            }
            bool isSpecialAnchor = part.CrewCapacity > 0 || HasCommandModule(part) ||
                                   HasCargoBayAnchorModule(part) || HasInventoryContainerAnchorModule(part) ||
                                   HasAnchorOnlyConfigModule(part);
            if (!isSpecialAnchor)
                return IsWeldEligiblePartInternal(part, allowAlreadyWelded, out reason);

            reason = null;
            if (part is CompoundPart)
            {
                reason = "Strut / Fuel Line";
                return false;
            }

            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string typeName = pm.GetType().Name;

                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged)
                    {
                        reason = "Unmerge symmetry first";
                        return false;
                    }
                    if (!allowAlreadyWelded && pm is ModuleBPNPWeld weld && weld.IsWelded)
                    {
                        reason = "Already welded (Unweld first)";
                        return false;
                    }
                    if (IsBlockedByConfig(typeName))
                    {
                        reason = "Blocked by BPNP_PART_SAFETY: " + typeName;
                        return false;
                    }
                    if (IsExplicitlyAllowedByConfig(typeName) || IsAnchorOnlyByConfig(typeName))
                        continue;
                    if (CrewedAnchorBlacklist.Contains(typeName) ||
                        pm is ModuleEngines || pm is ModuleControlSurface || pm is ModuleAeroSurface ||
                        pm is ModuleWheelBase || pm is ModuleDecouple || pm is ModuleAnchoredDecoupler ||
                        pm is ModuleDockingNode || pm is ModuleParachute || pm is ModuleProceduralFairing ||
                        typeName.StartsWith("ModuleRobotic", StringComparison.Ordinal) ||
                        typeName.StartsWith("KSPWheel", StringComparison.Ordinal) ||
                        typeName.StartsWith("Procedural", StringComparison.Ordinal) ||
                        typeName.StartsWith("FARControllable", StringComparison.Ordinal))
                    {
                        reason = "Unsupported on anchor: " + typeName;
                        return false;
                    }
                }
            }

            return true;
        }

        public static bool IsWeldEligiblePart(Part part, out string reason) =>
            IsWeldEligiblePartInternal(part, allowAlreadyWelded: false, out reason);

        private static bool IsWeldEligiblePartInternal(Part part, bool allowAlreadyWelded, out string reason)
        {
            reason = null;
            if (part == null || part.partInfo == null)
            {
                reason = "Invalid part";
                return false;
            }
            if (part.CrewCapacity > 0)
            {
                reason = "Crewed part (Anchor-Only)";
                return false;
            }
            if (part is CompoundPart)
            {
                reason = "Strut / Fuel Line";
                return false;
            }

            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    string typeName = pm.GetType().Name;

                    if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged)
                    {
                        reason = "Unmerge symmetry first";
                        return false;
                    }
                    if (!allowAlreadyWelded && pm is ModuleBPNPWeld weld && weld.IsWelded)
                    {
                        reason = "Already welded (Unweld first)";
                        return false;
                    }
                    if (pm is ModuleCommand)
                    {
                        reason = "Probe/Command core (Anchor-Only)";
                        return false;
                    }
                    if (pm is ModuleGenerator gen)
                    {
                        if (!IsSafeAbsorbableGenerator(gen, out _))
                        {
                            reason = "Unsupported generator (toggle/fuel)";
                            return false;
                        }
                        continue;
                    }
                    if (IsBlockedByConfig(typeName))
                    {
                        reason = "Blocked by BPNP_PART_SAFETY: " + typeName;
                        return false;
                    }
                    if (IsExplicitlyAllowedByConfig(typeName))
                        continue;
                    if (IsAnchorOnlyByConfig(typeName))
                    {
                        reason = "Anchor-only module: " + typeName;
                        return false;
                    }
                    if (pm is ModuleLiftingSurface && !(pm is ModuleControlSurface) && !(pm is ModuleAeroSurface))
                        continue;
                    if (typeName == "FARWingAerodynamicModel")
                        continue;
                    if (pm is ModuleFuelJettison)
                        continue;
                    if (WeldExtraBlacklist.Contains(typeName) || pm is ModuleEngines || pm is ModuleRCS || pm is ModuleLight ||
                        typeName.IndexOf("Fission", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        typeName.IndexOf("Radioisotope", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        reason = "Active module: " + typeName;
                        return false;
                    }
                    if (IsHardBlacklisted(typeName, pm))
                    {
                        reason = "Blacklisted: " + typeName;
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsHardBlacklisted(string typeName, PartModule pm)
        {
            if (HardBlacklistBoth.Contains(typeName)) return true;
            if (pm is ModuleCommand || pm is ModuleDeployablePart || pm is ModuleLiftingSurface ||
                pm is ModuleDecouple || pm is ModuleAnchoredDecoupler || pm is ModuleDockingNode ||
                pm is ModuleParachute || pm is ModuleWheelBase || pm is ModuleScienceExperiment ||
                pm is ModuleProceduralFairing || pm is ModuleAnimateGeneric || pm is ModuleCargoBay ||
                pm is ModuleInventoryPart)
                return true;

            // Prefix guards for modded robotics / FAR control surfaces / KSPWheel / ProceduralParts
            if (typeName.StartsWith("ModuleRobotic", StringComparison.Ordinal) ||
                typeName.StartsWith("KSPWheel", StringComparison.Ordinal) ||
                typeName.StartsWith("Procedural", StringComparison.Ordinal) ||
                typeName.StartsWith("FARControllable", StringComparison.Ordinal) ||
                typeName == "FARWingAerodynamicModel")
                return true;

            return false;
        }

        /// <summary>
        /// Checks whether two identical parts match in TweakScale factor and active B9PartSwitch subtype(s).
        /// </summary>
        public static bool ArePartsConfigCompatible(Part a, Part b)
        {
            if (a == null || b == null || a.partInfo == null || b.partInfo == null) return false;
            if (!string.Equals(a.partInfo.name, b.partInfo.name, StringComparison.Ordinal)) return false;

            float scaleA = BPNPTransformUtils.GetTweakScaleFactor(a);
            float scaleB = BPNPTransformUtils.GetTweakScaleFactor(b);
            if (Mathf.Abs(scaleA - scaleB) > 0.005f) return false;

            // Compare B9PartSwitch active subtypes if present
            SoftInterop.EnsureInitialized();
            if (SoftInterop.B9PartSwitchType != null && SoftInterop.B9CurrentSubtypeName != null)
            {
                int idxB = 0;
                for (int i = 0; i < a.Modules.Count; i++)
                {
                    PartModule ma = a.Modules[i];
                    if (ma == null || !SoftInterop.B9PartSwitchType.IsAssignableFrom(ma.GetType())) continue;

                    PartModule mb = null;
                    while (idxB < b.Modules.Count)
                    {
                        PartModule cand = b.Modules[idxB++];
                        if (cand != null && SoftInterop.B9PartSwitchType.IsAssignableFrom(cand.GetType()))
                        {
                            mb = cand;
                            break;
                        }
                    }
                    if (mb == null) return false;

                    string subA = SoftInterop.B9CurrentSubtypeName.GetValue(ma, null) as string;
                    string subB = SoftInterop.B9CurrentSubtypeName.GetValue(mb, null) as string;
                    if (!string.Equals(subA, subB, StringComparison.Ordinal)) return false;
                }
            }

            // Compare stock ModulePartVariants if present
            var pvA = a.FindModuleImplementing<ModulePartVariants>();
            var pvB = b.FindModuleImplementing<ModulePartVariants>();
            if (pvA != null && pvB != null)
            {
                if (pvA.GetCurrentVariantIndex() != pvB.GetCurrentVariantIndex()) return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Shared zero-leak geometry cloning, TweakScale offset compensation, visual diff serialization,
    /// lossless Part snapshot spawn/capture (for Unmerge/Unweld), and RCS/Light/Passive module adapters.
    /// </summary>
    internal static class BPNPTransformUtils
    {
        public static float GetTweakScaleFactor(Part part)
        {
            if (part == null) return 1f;
            SoftInterop.EnsureInitialized();
            if (SoftInterop.TweakScaleType == null || SoftInterop.TsCurrentScaleFactor == null) return 1f;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule pm = part.Modules[i];
                if (pm != null && SoftInterop.TweakScaleType.IsAssignableFrom(pm.GetType()))
                {
                    try
                    {
                        float f = (float)SoftInterop.TsCurrentScaleFactor.GetValue(pm);
                        if (f > 0.001f && !float.IsNaN(f) && !float.IsInfinity(f))
                            return f;
                    }
                    catch { }
                }
            }
            return 1f;
        }

        public static Vector3 GetSafeModelScale(Transform modelRoot)
        {
            if (modelRoot == null) return Vector3.one;
            Vector3 s = modelRoot.localScale;
            return new Vector3(
                Mathf.Abs(s.x) > 1e-4f ? s.x : 1f,
                Mathf.Abs(s.y) > 1e-4f ? s.y : 1f,
                Mathf.Abs(s.z) > 1e-4f ? s.z : 1f);
        }

        /// <summary>
        /// Converts a position in part.transform local space into modelRoot local space,
        /// compensating for TweakScale / modelRoot.localScale so slots stay glued to external attachment points.
        /// </summary>
        public static Vector3 PartLocalToModelLocalPos(Transform partTf, Transform modelRoot, Vector3 partLocalPos)
        {
            if (modelRoot == null) return partLocalPos;
            Vector3 s = GetSafeModelScale(modelRoot);
            Vector3 rel = partLocalPos - modelRoot.localPosition;
            if (modelRoot.localRotation != Quaternion.identity)
                rel = Quaternion.Inverse(modelRoot.localRotation) * rel;
            return new Vector3(rel.x / s.x, rel.y / s.y, rel.z / s.z);
        }

        public static Quaternion PartLocalToModelLocalRot(Transform modelRoot, Quaternion partLocalRot)
        {
            if (modelRoot == null || modelRoot.localRotation == Quaternion.identity) return partLocalRot;
            return Quaternion.Inverse(modelRoot.localRotation) * partLocalRot;
        }

        public static Vector3 CompensateScale(Vector3 desiredScaleInPartSpace, Transform modelRoot)
        {
            Vector3 ms = GetSafeModelScale(modelRoot);
            return new Vector3(
                desiredScaleInPartSpace.x / ms.x,
                desiredScaleInPartSpace.y / ms.y,
                desiredScaleInPartSpace.z / ms.z);
        }

        /// <summary>
        /// Wraps direct children of modelRoot into a named Slot 0 wrapper (idempotent).
        /// Skips existing children whose names start with any BPNP_ prefix.
        /// </summary>
        public static Transform EnsureSlotZeroWrapped(Transform modelRoot, string slotPrefix)
        {
            if (modelRoot == null) return null;
            string slotZeroName = slotPrefix + "0";

            Transform existing = modelRoot.Find(slotZeroName);
            if (existing != null)
            {
                existing.localScale = Vector3.one;
                return existing;
            }

            int childCount = modelRoot.childCount;
            var originals = new Transform[childCount];
            for (int i = 0; i < childCount; i++)
                originals[i] = modelRoot.GetChild(i);

            var slotZeroGo = new GameObject(slotZeroName);
            Transform slotZero = slotZeroGo.transform;
            slotZero.SetParent(modelRoot, false);
            slotZero.localPosition = Vector3.zero;
            slotZero.localRotation = Quaternion.identity;
            slotZero.localScale = Vector3.one;

            for (int i = 0; i < childCount; i++)
            {
                Transform child = originals[i];
                if (child == null) continue;
                if (child.name.StartsWith(slotPrefix, StringComparison.Ordinal)) continue;
                child.SetParent(slotZero, false);
            }

            return slotZero;
        }

        /// <summary>
        /// Destroys all cloned slots for slotPrefix and unwraps Slot 0 back to modelRoot.
        /// </summary>
        public static void UnwrapSlots(Transform modelRoot, string slotPrefix)
        {
            if (modelRoot == null) return;
            string slotZeroName = slotPrefix + "0";

            var toDestroy = new List<GameObject>();
            Transform slotZero = null;
            for (int i = 0; i < modelRoot.childCount; i++)
            {
                Transform child = modelRoot.GetChild(i);
                if (child.name == slotZeroName)
                    slotZero = child;
                else if (child.name.StartsWith(slotPrefix, StringComparison.Ordinal))
                    toDestroy.Add(child.gameObject);
            }

            for (int i = 0; i < toDestroy.Count; i++)
                UnityEngine.Object.DestroyImmediate(toDestroy[i]);

            if (slotZero != null)
            {
                var cols = slotZero.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                    if (cols[i] != null) cols[i].enabled = true;

                int childCount = slotZero.childCount;
                var children = new Transform[childCount];
                for (int i = 0; i < childCount; i++)
                    children[i] = slotZero.GetChild(i);

                for (int i = 0; i < childCount; i++)
                    children[i].SetParent(modelRoot, false);

                UnityEngine.Object.DestroyImmediate(slotZero.gameObject);
            }
        }

        /// <summary>
        /// Rebuilds slot roots 0..targetCount-1 under modelRoot by cloning pristine partPrefab geometry
        /// and syncing active/material state from slotZero.
        /// </summary>
        public static Transform[] RebuildIdenticalSlots(Part part, Transform modelRoot, string slotPrefix, int targetCount)
        {
            if (modelRoot == null || targetCount <= 1) return null;

            Transform slotZero = EnsureSlotZeroWrapped(modelRoot, slotPrefix);
            if (slotZero == null) return null;

            var existingClones = new Dictionary<int, Transform>();
            var staleClones = new List<GameObject>();

            for (int i = 0; i < modelRoot.childCount; i++)
            {
                Transform child = modelRoot.GetChild(i);
                if (!child.name.StartsWith(slotPrefix, StringComparison.Ordinal)) continue;
                if (child == slotZero) continue;

                if (int.TryParse(child.name.Substring(slotPrefix.Length), out int idx)
                    && idx >= 1 && idx < targetCount
                    && !existingClones.ContainsKey(idx))
                {
                    existingClones[idx] = child;
                }
                else
                {
                    staleClones.Add(child.gameObject);
                }
            }

            for (int i = 0; i < staleClones.Count; i++)
                UnityEngine.Object.DestroyImmediate(staleClones[i]);

            Transform prefabModel = ClusterGeometryBuilder.FindPrefabModelRoot(part);
            var slots = new Transform[targetCount];
            slots[0] = slotZero;

            for (int i = 1; i < targetCount; i++)
            {
                if (existingClones.TryGetValue(i, out Transform reused) && reused != null)
                {
                    reused.localScale = Vector3.one;
                    slots[i] = reused;
                    continue;
                }

                var slotGo = new GameObject(slotPrefix + i);
                Transform slotTf = slotGo.transform;
                slotTf.SetParent(modelRoot, false);
                slotTf.localPosition = Vector3.zero;
                slotTf.localRotation = Quaternion.identity;
                slotTf.localScale = Vector3.one;

                Transform sourceParent = (prefabModel != null && prefabModel.childCount > 0) ? prefabModel : slotZero;
                for (int c = 0; c < sourceParent.childCount; c++)
                {
                    Transform srcChild = sourceParent.GetChild(c);
                    if (srcChild == null) continue;
                    GameObject clone = UnityEngine.Object.Instantiate(srcChild.gameObject, slotTf, false);
                    clone.name = srcChild.name;
                    clone.transform.localPosition = srcChild.localPosition;
                    clone.transform.localRotation = srcChild.localRotation;
                    clone.transform.localScale = srcChild.localScale;
                }

                ClusterGeometryBuilder.SyncSubtreeVisualState(slotZero, slotTf);
                slots[i] = slotTf;
            }

            return slots;
        }

        /// <summary>
        /// Clones a foreign part's pristine prefab model children into a named weld slot under dstParent.
        /// Strips any non-visual components if needed while keeping MeshFilter/Renderer/Collider intact.
        /// </summary>
        public static Transform CloneForeignPartPrefab(AvailablePart ap, Transform dstParent, string slotName)
        {
            if (ap == null || ap.partPrefab == null || dstParent == null) return null;
            Transform prefabModel = ap.partPrefab.transform.Find("model");
            if (prefabModel == null) return null;

            var slotGo = new GameObject(slotName);
            Transform slotTf = slotGo.transform;
            slotTf.SetParent(dstParent, false);
            slotTf.localPosition = Vector3.zero;
            slotTf.localRotation = Quaternion.identity;
            slotTf.localScale = Vector3.one;

            for (int c = 0; c < prefabModel.childCount; c++)
            {
                Transform srcChild = prefabModel.GetChild(c);
                if (srcChild == null) continue;
                GameObject clone = UnityEngine.Object.Instantiate(srcChild.gameObject, slotTf, false);
                clone.name = srcChild.name;
                clone.transform.localPosition = srcChild.localPosition;
                clone.transform.localRotation = srcChild.localRotation;
                clone.transform.localScale = srcChild.localScale;
            }

            return slotTf;
        }

        /// <summary>
        /// Applies collider LOD: keeps Slot 0 plus up to maxExtraSlots evenly spread slots enabled
        /// to eliminate PhysX broadphase overhead on large arrays/merges/welds.
        /// </summary>
        public static void ApplyUniformColliderLod(Transform[] slots, bool optimize, int maxTotalColliderSlots)
        {
            if (slots == null || slots.Length == 0) return;
            int n = slots.Length;
            if (!optimize || n <= maxTotalColliderSlots)
            {
                for (int i = 0; i < n; i++)
                    SetSubtreeColliders(slots[i], true);
                return;
            }

            var keep = new bool[n];
            keep[0] = true;
            int extra = Mathf.Max(1, maxTotalColliderSlots - 1);
            float step = (float)(n - 1) / extra;
            for (int k = 0; k < extra; k++)
            {
                int idx = Mathf.Clamp(1 + Mathf.FloorToInt(k * step), 1, n - 1);
                keep[idx] = true;
            }

            for (int i = 0; i < n; i++)
                SetSubtreeColliders(slots[i], keep[i]);
        }

        public static void SetSubtreeColliders(Transform root, bool enabled)
        {
            if (root == null) return;
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null)
                    cols[i].enabled = enabled;
            }
        }

        /// <summary>
        /// Refreshes KSP's cached renderer lists, Highlighter materials, and MaterialColorUpdater
        /// after adding or removing cloned/welded meshes under part/model so ALL clones highlight
        /// uniformly in VAB/SPH (green/cyan/yellow/red) with 0.000 ms per-frame cost.
        /// </summary>
        public static void RefreshPartHighlighters(Part part)
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            try
            {
                bool wasActive = part.HighlightActive;
                Color prevColor = part.highlightColor;
                Part.HighlightType prevType = part.highlightType;

                part.ResetModelRenderersCache();

                if (SoftInterop.PartRendererListsCreated != null)
                    SoftInterop.PartRendererListsCreated.SetValue(part, false);

                if (SoftInterop.PartHighlightRenderer != null &&
                    SoftInterop.PartHighlightRenderer.GetValue(part) is List<Renderer> hr)
                {
                    hr.Clear();
                }

                if (SoftInterop.PartCreateRendererLists != null)
                    SoftInterop.PartCreateRendererLists.Invoke(part, null);

                part.RefreshHighlighter();
                part.ResetMPB();

                if (wasActive || prevType == Part.HighlightType.AlwaysOn)
                {
                    part.SetHighlightType(prevType);
                    part.SetHighlightColor(prevColor);
                    part.SetHighlight(true, false);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[BestPartIsNoPart] RefreshPartHighlighters warning: " + ex.Message);
            }
        }

        #region Visual Diff Capture & Replay (B9PartSwitch + ModulePartVariants)

        /// <summary>
        /// Captures active/inactive transform &amp; renderer states and texture overrides using exact
        /// integer child-index paths (e.g. "0,2,1") instead of Unity Transform.Find("/"), because
        /// KSP MODEL {} nodes literally contain '/' slashes in Transform.name!
        /// </summary>
        public static void CaptureVisualDiff(Part part, ConfigNode dst)
        {
            if (part == null || dst == null) return;

            var mpv = part.FindModuleImplementing<ModulePartVariants>();
            if (mpv != null && mpv.SelectedVariant != null && !string.IsNullOrEmpty(mpv.SelectedVariant.Name))
                dst.AddValue("variantName", mpv.SelectedVariant.Name);

            Transform liveModel = ClusterGeometryBuilder.FindModelRoot(part);
            Transform prefabModel = ClusterGeometryBuilder.FindPrefabModelRoot(part);
            if (liveModel == null || prefabModel == null) return;

            bool skipTpsSubtrees = SoftInterop.TryGetTpsOverlayInfo(part, out _, out bool isMk3Tps, out _, out _, out _, out _) && isMk3Tps;
            CaptureVisualDiffRecursive(prefabModel, liveModel, string.Empty, dst, skipTpsSubtrees);
        }

        /// <summary>
        /// Pre-launch visual diff capture for parts whose OnStart() has not executed yet
        /// (e.g. fresh ShipConstruct loaded right before AssembleForLaunch).
        /// Records ModulePartVariants.SelectedVariant without polluting disIdx from unstarted prefab transforms.
        /// </summary>
        public static void CaptureVisualDiffForPreLaunch(Part part, ConfigNode dst)
        {
            if (part == null || dst == null) return;

            var mpv = part.FindModuleImplementing<ModulePartVariants>();
            if (mpv != null && mpv.variantList != null && mpv.variantList.Count > 0)
            {
                try
                {
                    PartVariant sel = mpv.SelectedVariant;
                    if (sel != null && !string.IsNullOrEmpty(sel.Name))
                        dst.AddValue("variantName", sel.Name);
                }
                catch { }
                return;
            }

            // If no ModulePartVariants but B9PartSwitch ran UpdateOnStart during pre-launch prep, capture its mesh diff
            SoftInterop.EnsureInitialized();
            if (SoftInterop.B9PartSwitchType != null && part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm != null && SoftInterop.B9PartSwitchType.IsAssignableFrom(pm.GetType()))
                    {
                        CaptureVisualDiff(part, dst);
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// Returns true iff every transform along the chain from target up to root (inclusive) has activeSelf == true.
        /// Works reliably even when an ancestor above root is temporarily inactive.
        /// </summary>
        public static bool IsTransformActiveWithinRoot(Transform target, Transform root)
        {
            Transform cur = target;
            while (cur != null)
            {
                if (!cur.gameObject.activeSelf) return false;
                if (cur == root) return true;
                cur = cur.parent;
            }
            return true;
        }

        private static bool IsTpsManagedTransformName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.StartsWith("TPS_", StringComparison.Ordinal) ||
                   name.StartsWith("Mk3ShuttleTPS/", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Mk3TPS_Root", StringComparison.Ordinal);
        }

        private static void CaptureVisualDiffRecursive(Transform pref, Transform live, string idxPath, ConfigNode dst, bool skipTpsSubtrees)
        {
            int prefCount = pref.childCount;
            int liveCount = live.childCount;
            if (prefCount == 0) return;

            bool[] usedLive = null;
            for (int i = 0; i < prefCount; i++)
            {
                Transform pc = pref.GetChild(i);
                if (pc == null) continue;
                if (pc.name.StartsWith("BPNP_", StringComparison.Ordinal) || pc.name.StartsWith("Waterfall_FX_", StringComparison.Ordinal))
                    continue;
                if (skipTpsSubtrees && IsTpsManagedTransformName(pc.name))
                    continue;

                // O(1) fast path: exact name match at same child index; fallback scans live children by exact name
                // so any mod that re-parents/inserts/removes sibling transforms (e.g. Mk3ShuttleTPS bindMap) never misaligns indices!
                Transform lc = null;
                if (i < liveCount && (usedLive == null || !usedLive[i]))
                {
                    Transform cand = live.GetChild(i);
                    if (cand != null && string.Equals(cand.name, pc.name, StringComparison.Ordinal))
                    {
                        lc = cand;
                        if (usedLive != null) usedLive[i] = true;
                    }
                }

                if (lc == null && liveCount > 0)
                {
                    if (usedLive == null)
                    {
                        usedLive = new bool[liveCount];
                        for (int k = 0; k < i && k < liveCount; k++)
                        {
                            Transform prevPc = pref.GetChild(k);
                            Transform prevLc = live.GetChild(k);
                            if (prevPc != null && prevLc != null && string.Equals(prevPc.name, prevLc.name, StringComparison.Ordinal))
                                usedLive[k] = true;
                        }
                    }
                    for (int j = 0; j < liveCount; j++)
                    {
                        if (usedLive[j]) continue;
                        Transform cand = live.GetChild(j);
                        if (cand != null && string.Equals(cand.name, pc.name, StringComparison.Ordinal))
                        {
                            lc = cand;
                            usedLive[j] = true;
                            break;
                        }
                    }
                }

                if (lc == null) continue;

                string childIdx = string.IsNullOrEmpty(idxPath) ? i.ToString() : (idxPath + "," + i);

                // Always explicitly record inactive transforms & diffs so B9PartSwitch / PartVariants never Z-fight
                if (!lc.gameObject.activeSelf)
                {
                    dst.AddValue("disIdx", childIdx);
                }
                else if (!pc.gameObject.activeSelf)
                {
                    dst.AddValue("enIdx", childIdx);
                }

                var pr = pc.GetComponent<Renderer>();
                var lr = lc.GetComponent<Renderer>();
                if (pr != null && lr != null)
                {
                    if (!lr.enabled)
                        dst.AddValue("renOffIdx", childIdx);
                    else if (!pr.enabled)
                        dst.AddValue("renOnIdx", childIdx);

                    // Capture mainTexture & normal map swaps (e.g. B9PartSwitch texture switcher / ModulePartVariants)
                    Material pm = pr.sharedMaterial;
                    Material lm = lr.sharedMaterial;
                    if (lm != null && pm != null)
                    {
                        if (lm.HasProperty("_MainTex") && pm.HasProperty("_MainTex"))
                        {
                            Texture pt = pm.GetTexture("_MainTex");
                            Texture lt = lm.GetTexture("_MainTex");
                            if (lt != null && lt != pt && !string.IsNullOrEmpty(lt.name))
                                dst.AddValue("texIdx", childIdx + "|" + lt.name);
                        }
                        if (lm.HasProperty("_BumpMap") && pm.HasProperty("_BumpMap"))
                        {
                            Texture pb = pm.GetTexture("_BumpMap");
                            Texture lb = lm.GetTexture("_BumpMap");
                            if (lb != null && lb != pb && !string.IsNullOrEmpty(lb.name))
                                dst.AddValue("bumpIdx", childIdx + "|" + lb.name);
                        }
                    }
                }

                if (pc.childCount > 0 && lc.childCount > 0)
                    CaptureVisualDiffRecursive(pc, lc, childIdx, dst, skipTpsSubtrees);
            }
        }

        private static Transform ResolveByIndexPath(Transform root, string idxPath)
        {
            if (root == null || string.IsNullOrEmpty(idxPath)) return null;
            Transform cur = root;
            int start = 0;
            int len = idxPath.Length;
            while (start < len)
            {
                int comma = idxPath.IndexOf(',', start);
                int end = comma < 0 ? len : comma;
                int idx = 0;
                for (int k = start; k < end; k++)
                {
                    char ch = idxPath[k];
                    if (ch < '0' || ch > '9') return null;
                    idx = idx * 10 + (ch - '0');
                }
                if (idx < 0 || idx >= cur.childCount) return null;
                cur = cur.GetChild(idx);
                if (cur == null) return null;
                start = comma < 0 ? len : (comma + 1);
            }
            return cur;
        }

        public static void ApplyVisualDiff(Part anchorPart, AvailablePart sourceAp, Transform slotRoot, ConfigNode src)
        {
            if (slotRoot == null || src == null) return;

            // 1. Apply stock ModulePartVariants first (for material/shader properties)
            string variantName = src.GetValue("variantName");
            if (!string.IsNullOrEmpty(variantName) && sourceAp != null && sourceAp.partPrefab != null)
            {
                var prefMpv = sourceAp.partPrefab.FindModuleImplementing<ModulePartVariants>();
                if (prefMpv != null && prefMpv.variantList != null)
                {
                    for (int i = 0; i < prefMpv.variantList.Count; i++)
                    {
                        PartVariant v = prefMpv.variantList[i];
                        if (v != null && v.Name == variantName)
                        {
                            try
                            {
                                var rends = slotRoot.GetComponentsInChildren<Renderer>(true);
                                var mats = new List<Material>(rends.Length);
                                for (int r = 0; r < rends.Length; r++)
                                {
                                    if (rends[r] != null && rends[r].materials != null)
                                        mats.AddRange(rends[r].materials);
                                }
                                ModulePartVariants.ApplyVariant(anchorPart, slotRoot, v, mats.ToArray(), false);
                            }
                            catch { /* fall back to explicit index toggles below */ }
                            break;
                        }
                    }
                }
            }

            // 2. Apply exact integer child-index active/inactive toggles (immune to '/' in KSP MODEL {} names!)
            string[] enIdx = src.GetValues("enIdx");
            for (int i = 0; i < enIdx.Length; i++)
            {
                Transform t = ResolveByIndexPath(slotRoot, enIdx[i]);
                if (t != null) t.gameObject.SetActive(true);
            }

            string[] disIdx = src.GetValues("disIdx");
            for (int i = 0; i < disIdx.Length; i++)
            {
                Transform t = ResolveByIndexPath(slotRoot, disIdx[i]);
                if (t != null) t.gameObject.SetActive(false);
            }

            string[] renOnIdx = src.GetValues("renOnIdx");
            for (int i = 0; i < renOnIdx.Length; i++)
            {
                Transform t = ResolveByIndexPath(slotRoot, renOnIdx[i]);
                var r = t != null ? t.GetComponent<Renderer>() : null;
                if (r != null) r.enabled = true;
            }

            string[] renOffIdx = src.GetValues("renOffIdx");
            for (int i = 0; i < renOffIdx.Length; i++)
            {
                Transform t = ResolveByIndexPath(slotRoot, renOffIdx[i]);
                var r = t != null ? t.GetComponent<Renderer>() : null;
                if (r != null) r.enabled = false;
            }

            // 3. Apply texture overrides by index path (_MainTex and _BumpMap)
            string[] texIdx = src.GetValues("texIdx");
            if (texIdx.Length > 0 && GameDatabase.Instance != null)
            {
                for (int i = 0; i < texIdx.Length; i++)
                {
                    int sep = texIdx[i].IndexOf('|');
                    if (sep <= 0 || sep >= texIdx[i].Length - 1) continue;
                    string idxPath = texIdx[i].Substring(0, sep);
                    string texName = texIdx[i].Substring(sep + 1);
                    Transform t = ResolveByIndexPath(slotRoot, idxPath);
                    var r = t != null ? t.GetComponent<Renderer>() : null;
                    if (r == null) continue;

                    Texture2D tex = GameDatabase.Instance.GetTexture(texName, false);
                    if (tex != null && r.material != null && r.material.HasProperty("_MainTex"))
                        r.material.SetTexture("_MainTex", tex);
                }
            }

            string[] bumpIdx = src.GetValues("bumpIdx");
            if (bumpIdx.Length > 0 && GameDatabase.Instance != null)
            {
                for (int i = 0; i < bumpIdx.Length; i++)
                {
                    int sep = bumpIdx[i].IndexOf('|');
                    if (sep <= 0 || sep >= bumpIdx[i].Length - 1) continue;
                    string idxPath = bumpIdx[i].Substring(0, sep);
                    string texName = bumpIdx[i].Substring(sep + 1);
                    Transform t = ResolveByIndexPath(slotRoot, idxPath);
                    var r = t != null ? t.GetComponent<Renderer>() : null;
                    if (r == null) continue;

                    Texture2D bumpTex = GameDatabase.Instance.GetTexture(texName, true);
                    if (bumpTex != null && r.material != null && r.material.HasProperty("_BumpMap"))
                        r.material.SetTexture("_BumpMap", bumpTex);
                }
            }
        }

        #region Mk3ShuttleTPS Visual Overlay Replay (bindMap, TPS_* visibility, smooth OML tucking & mirror reflection)

        private const string TpsModelUrlPrefix = "Mk3ShuttleTPS/";
        private const string TpsRootName = "Mk3TPS_Root";
        private const string TpsVisualPrefix = "TPS_";
        private const string TpsBindPrefix = "TPS_Bind__";

        private static readonly Dictionary<string, Mesh> TpsTuckedMeshCache = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Mesh> TpsMirroredMeshCache = new Dictionary<string, Mesh>(StringComparer.Ordinal);

        private sealed class TpsTuckSpec
        {
            public string RawProfile;
            public int AxisMode; // 0 = +Z, 1 = -X, 2 = +X
            public HashSet<string> TargetNames;
            public float[] Heights;
            public float[] Radii;

            public float GetWindwardCoord(Vector3 vp) => AxisMode == 1 ? -vp.x : (AxisMode == 2 ? vp.x : vp.z);

            public bool IsInHeightRange(float y) =>
                Heights != null && Heights.Length > 0 && y >= Heights[0] - 0.02f && y <= Heights[Heights.Length - 1] + 0.02f;

            public float SampleRadius(float y)
            {
                int n = Heights.Length;
                if (n == 1 || y <= Heights[0]) return Radii[0];
                if (y >= Heights[n - 1]) return Radii[n - 1];
                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) >> 1;
                    if (Heights[mid] <= y) lo = mid;
                    else hi = mid;
                }
                float span = Heights[hi] - Heights[lo];
                float frac = span > 1e-6f ? (y - Heights[lo]) / span : 0f;
                return Mathf.Lerp(Radii[lo], Radii[hi], frac);
            }
        }

        /// <summary>
        /// Synchronizes Mk3ShuttleTPS visual overlays (bindMap reparenting, TPS_* toggle, windward tucking,
        /// and mirror reflection) from a live primary part onto identical cloned slots (SymmetryMerge / RcsArray).
        /// Fast no-op when part does not carry ModuleMk3ShuttleTPS.
        /// </summary>
        public static void SyncTpsOverlaysToIdenticalClones(Part sourcePart, Transform[] slotRoots)
        {
            if (sourcePart == null || slotRoots == null || slotRoots.Length <= 1) return;
            if (!SoftInterop.TryGetTpsOverlayInfo(sourcePart, out bool tpsActive, out bool isMk3Tps,
                    out string bindMap, out string tuckProfile, out bool mirrorFlipped, out Vector3 ventralAxis) || !isMk3Tps)
                return;

            for (int i = 1; i < slotRoots.Length; i++)
            {
                if (slotRoots[i] != null)
                    ApplyTpsOverlayToSlot(slotRoots[i], tpsActive, bindMap, tuckProfile, mirrorFlipped, ventralAxis);
            }
        }

        /// <summary>
        /// Replays ModuleMk3ShuttleTPS visual state strictly inside a cloned slot subtree:
        ///   1. Re-parents TPS_Bind__* children onto their matching host transforms inside slotRoot.
        ///   2. Toggles all TPS_* GameObjects active/inactive to match tpsActive.
        ///   3. Applies smooth-OML windward protrusion tucking (tpsTuckProfile) when tpsActive == true.
        ///   4. Applies positive-winding Householder mesh reflection when tpsActive &amp;&amp; mirrorFlipped.
        /// Zero hard dependency on Mk3ShuttleTPS.dll and zero mutation outside slotRoot.
        /// </summary>
        public static void ApplyTpsOverlayToSlot(
            Transform slotRoot,
            bool tpsActive,
            string bindMap,
            string tuckProfile,
            bool mirrorFlipped,
            Vector3 ventralAxis)
        {
            if (slotRoot == null) return;

            var tpsRoots = new List<Transform>(2);
            CollectTpsModelRoots(slotRoot, tpsRoots);

            // 1. Re-parent TPS_Bind__* children onto their local host transforms inside slotRoot (idempotent)
            var bindTransforms = new List<Transform>(8);
            CollectTransformsByPrefix(slotRoot, TpsBindPrefix, bindTransforms);
            if (bindTransforms.Count > 0)
            {
                var explicitMap = ParseTpsBindMap(bindMap);
                for (int i = 0; i < bindTransforms.Count; i++)
                {
                    Transform bindChild = bindTransforms[i];
                    if (bindChild == null) continue;
                    string childName = bindChild.name;
                    if (!explicitMap.TryGetValue(childName, out string targetHint) || string.IsNullOrEmpty(targetHint))
                        targetHint = childName.Substring(TpsBindPrefix.Length);

                    Transform target = FindTpsHostTargetTransform(slotRoot, tpsRoots, targetHint);
                    if (target != null)
                    {
                        if (bindChild.parent != target)
                            bindChild.SetParent(target, false);
                        bindChild.localPosition = Vector3.zero;
                        bindChild.localRotation = Quaternion.identity;
                        bindChild.localScale = Vector3.one;
                    }
                }
            }

            // 2. Toggle all TPS_* visual GameObjects strictly within slotRoot
            var tpsVisuals = new List<GameObject>(8);
            CollectAllTpsVisualObjects(slotRoot, tpsVisuals);
            for (int i = 0; i < tpsRoots.Count; i++)
            {
                if (tpsRoots[i] != null && tpsRoots[i].GetComponent<Renderer>() != null && !tpsVisuals.Contains(tpsRoots[i].gameObject))
                    tpsVisuals.Add(tpsRoots[i].gameObject);
            }
            for (int i = 0; i < tpsVisuals.Count; i++)
            {
                GameObject go = tpsVisuals[i];
                if (go != null && go.activeSelf != tpsActive)
                    go.SetActive(tpsActive);
            }

            if (!tpsActive) return;

            // 3. Apply windward host-protrusion tucking (smooth OML under tiles)
            if (!string.IsNullOrEmpty(tuckProfile))
            {
                TpsTuckSpec spec = ParseTpsTuckProfile(tuckProfile);
                if (spec != null)
                    ApplyTpsHostTuckToSlot(slotRoot, tpsRoots, spec);
            }

            // 4. Apply positive-winding Householder mirror reflection if captured in mirrored state
            if (mirrorFlipped && tpsVisuals.Count > 0)
                ApplyTpsMirrorToSlot(slotRoot, tpsVisuals, ventralAxis);
        }

        private static void CollectTpsModelRoots(Transform root, List<Transform> results)
        {
            var stack = new Stack<Transform>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Transform cur = stack.Pop();
                if (cur != root &&
                    (cur.name.StartsWith(TpsModelUrlPrefix, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cur.name, TpsRootName, StringComparison.Ordinal)))
                {
                    results.Add(cur);
                    continue;
                }
                for (int i = 0; i < cur.childCount; i++)
                    stack.Push(cur.GetChild(i));
            }
        }

        private static void CollectTransformsByPrefix(Transform root, string prefix, List<Transform> results)
        {
            var stack = new Stack<Transform>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Transform cur = stack.Pop();
                if (cur != root && cur.name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    results.Add(cur);
                    continue;
                }
                for (int i = 0; i < cur.childCount; i++)
                    stack.Push(cur.GetChild(i));
            }
        }

        private static void CollectAllTpsVisualObjects(Transform root, List<GameObject> results)
        {
            var stack = new Stack<Transform>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Transform cur = stack.Pop();
                if (cur != root && cur.name.StartsWith(TpsVisualPrefix, StringComparison.Ordinal))
                {
                    if (!results.Contains(cur.gameObject)) results.Add(cur.gameObject);
                    continue;
                }
                for (int i = 0; i < cur.childCount; i++)
                    stack.Push(cur.GetChild(i));
            }
        }

        private static bool IsTpsExcluded(Transform t, List<Transform> tpsRoots)
        {
            if (t == null || t.name.StartsWith(TpsVisualPrefix, StringComparison.Ordinal)) return true;
            for (int i = 0; i < tpsRoots.Count; i++)
                if (t == tpsRoots[i]) return true;
            return false;
        }

        private static Dictionary<string, string> ParseTpsBindMap(string raw)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(raw)) return map;
            string[] entries = raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < entries.Length; i++)
            {
                int eq = entries[i].IndexOf('=');
                if (eq <= 0 || eq >= entries[i].Length - 1) continue;
                string k = entries[i].Substring(0, eq).Trim();
                string v = entries[i].Substring(eq + 1).Trim();
                if (k.Length > 0 && v.Length > 0) map[k] = v;
            }
            return map;
        }

        private static Transform FindTpsHostTargetTransform(Transform slotRoot, List<Transform> tpsRoots, string targetHint)
        {
            if (slotRoot == null || string.IsNullOrEmpty(targetHint)) return null;
            if (targetHint.IndexOf('/') >= 0)
            {
                string normSuffix = targetHint.Trim('/');
                var stack = new Stack<KeyValuePair<Transform, string>>();
                stack.Push(new KeyValuePair<Transform, string>(slotRoot, string.Empty));
                while (stack.Count > 0)
                {
                    var item = stack.Pop();
                    Transform cur = item.Key;
                    string curPath = item.Value;
                    if (IsTpsExcluded(cur, tpsRoots)) continue;
                    if (curPath.Length > 0 &&
                        (string.Equals(curPath, normSuffix, StringComparison.Ordinal) ||
                         curPath.EndsWith("/" + normSuffix, StringComparison.Ordinal)))
                        return cur;
                    for (int i = 0; i < cur.childCount; i++)
                    {
                        Transform ch = cur.GetChild(i);
                        string next = curPath.Length == 0 ? ch.name : (curPath + "/" + ch.name);
                        stack.Push(new KeyValuePair<Transform, string>(ch, next));
                    }
                }
                int slash = targetHint.LastIndexOf('/');
                targetHint = targetHint.Substring(slash + 1);
                if (string.IsNullOrEmpty(targetHint)) return null;
            }

            var leafStack = new Stack<Transform>();
            leafStack.Push(slotRoot);
            while (leafStack.Count > 0)
            {
                Transform cur = leafStack.Pop();
                if (IsTpsExcluded(cur, tpsRoots)) continue;
                if (cur != slotRoot && string.Equals(cur.name, targetHint, StringComparison.Ordinal))
                    return cur;
                for (int i = 0; i < cur.childCount; i++)
                    leafStack.Push(cur.GetChild(i));
            }
            return null;
        }

        private static TpsTuckSpec ParseTpsTuckProfile(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string[] segs = raw.Split('|');
            if (segs.Length != 3) return null;

            string axisTok = segs[0].Trim();
            int axisMode = 0;
            if (string.Equals(axisTok, "-X", StringComparison.OrdinalIgnoreCase)) axisMode = 1;
            else if (string.Equals(axisTok, "+X", StringComparison.OrdinalIgnoreCase)) axisMode = 2;

            var targets = new HashSet<string>(StringComparer.Ordinal);
            string[] tks = segs[1].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tks.Length; i++)
            {
                string tn = tks[i].Trim();
                if (tn.Length > 0) targets.Add(tn);
            }

            var pairs = new List<KeyValuePair<float, float>>(8);
            string[] knots = segs[2].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < knots.Length; i++)
            {
                int colon = knots[i].IndexOf(':');
                if (colon <= 0 || colon >= knots[i].Length - 1) continue;
                if (float.TryParse(knots[i].Substring(0, colon).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float yVal) &&
                    float.TryParse(knots[i].Substring(colon + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rVal))
                {
                    pairs.Add(new KeyValuePair<float, float>(yVal, Mathf.Max(0f, rVal)));
                }
            }
            if (targets.Count == 0 || pairs.Count == 0) return null;

            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            var heights = new float[pairs.Count];
            var radii = new float[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                heights[i] = pairs[i].Key;
                radii[i] = pairs[i].Value;
            }
            return new TpsTuckSpec { RawProfile = raw, AxisMode = axisMode, TargetNames = targets, Heights = heights, Radii = radii };
        }

        private static void ApplyTpsHostTuckToSlot(Transform slotRoot, List<Transform> tpsRoots, TpsTuckSpec spec)
        {
            Matrix4x4 worldToSlot = slotRoot.worldToLocalMatrix;
            var stack = new Stack<Transform>();
            stack.Push(slotRoot);
            while (stack.Count > 0)
            {
                Transform cur = stack.Pop();
                if (IsTpsExcluded(cur, tpsRoots)) continue;
                if (cur != slotRoot && spec.TargetNames.Contains(cur.name))
                {
                    MeshFilter mf = cur.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                    {
                        if (mf.sharedMesh.name != null && mf.sharedMesh.name.EndsWith("_BPNP_SmoothTps", StringComparison.Ordinal))
                            continue;
                        Matrix4x4 meshToSlot = worldToSlot * mf.transform.localToWorldMatrix;
                        Mesh tucked = GetOrCreateTpsTuckedMesh(mf.sharedMesh, meshToSlot, meshToSlot.inverse, spec);
                        if (tucked != null && mf.sharedMesh != tucked)
                            mf.sharedMesh = tucked;
                    }
                }
                for (int i = 0; i < cur.childCount; i++)
                    stack.Push(cur.GetChild(i));
            }
        }

        private static Mesh GetOrCreateTpsTuckedMesh(Mesh source, Matrix4x4 meshToPart, Matrix4x4 partToMesh, TpsTuckSpec spec)
        {
            string key = BuildTpsMeshCacheKey(source, meshToPart) + "|" + spec.RawProfile;
            if (TpsTuckedMeshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            Vector3[] srcVerts = source.vertices;
            int vCount = srcVerts.Length;
            var dstVerts = new Vector3[vCount];
            bool anyMoved = false;

            for (int i = 0; i < vCount; i++)
            {
                Vector3 vp = meshToPart.MultiplyPoint3x4(srcVerts[i]);
                if (spec.IsInHeightRange(vp.y))
                {
                    float w = spec.GetWindwardCoord(vp);
                    if (w > -0.025f)
                    {
                        float r = Mathf.Sqrt(vp.x * vp.x + vp.z * vp.z);
                        float rLimit = spec.SampleRadius(vp.y);
                        if (r > rLimit && r > 1e-4f)
                        {
                            float t = Mathf.Clamp01((w + 0.025f) / 0.026f);
                            float alpha = t * t * (3f - 2f * t);
                            float scale = Mathf.Lerp(r, rLimit, alpha) / r;
                            vp.x *= scale;
                            vp.z *= scale;
                            dstVerts[i] = partToMesh.MultiplyPoint3x4(vp);
                            anyMoved = true;
                            continue;
                        }
                    }
                }
                dstVerts[i] = srcVerts[i];
            }

            if (!anyMoved)
            {
                TpsTuckedMeshCache[key] = source;
                return source;
            }

            var dst = new Mesh { name = source.name + "_BPNP_SmoothTps" };
            dst.vertices = dstVerts;
            if (source.normals != null && source.normals.Length == vCount) dst.normals = source.normals;
            if (source.tangents != null && source.tangents.Length == vCount) dst.tangents = source.tangents;
            dst.uv = source.uv;
            if (source.uv2 != null && source.uv2.Length == vCount) dst.uv2 = source.uv2;
            if (source.colors32 != null && source.colors32.Length == vCount) dst.colors32 = source.colors32;

            int subCount = source.subMeshCount;
            dst.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                dst.SetTriangles(source.GetTriangles(s), s);
            dst.RecalculateBounds();
            TpsTuckedMeshCache[key] = dst;
            return dst;
        }

        private static void ApplyTpsMirrorToSlot(Transform slotRoot, List<GameObject> tpsVisuals, Vector3 ventralAxis)
        {
            Vector3 n = ventralAxis.sqrMagnitude > 1e-6f ? ventralAxis.normalized : Vector3.forward;
            Matrix4x4 sSlot = Matrix4x4.identity;
            sSlot.m00 = 1f - 2f * n.x * n.x; sSlot.m01 = -2f * n.x * n.y; sSlot.m02 = -2f * n.x * n.z;
            sSlot.m10 = -2f * n.y * n.x;     sSlot.m11 = 1f - 2f * n.y * n.y; sSlot.m12 = -2f * n.y * n.z;
            sSlot.m20 = -2f * n.z * n.x;     sSlot.m21 = -2f * n.z * n.y; sSlot.m22 = 1f - 2f * n.z * n.z;

            Matrix4x4 slotToWorld = slotRoot.localToWorldMatrix;
            for (int i = 0; i < tpsVisuals.Count; i++)
            {
                GameObject go = tpsVisuals[i];
                if (go == null) continue;
                MeshFilter[] filters = go.GetComponentsInChildren<MeshFilter>(true);
                for (int j = 0; j < filters.Length; j++)
                {
                    MeshFilter mf = filters[j];
                    if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                    if (mf.sharedMesh.name != null && mf.sharedMesh.name.EndsWith("_BPNP_MirroredTps", StringComparison.Ordinal))
                        continue;
                    Matrix4x4 slotToMesh = mf.transform.worldToLocalMatrix * slotToWorld;
                    Matrix4x4 localReflect = slotToMesh * sSlot * slotToMesh.inverse;
                    Mesh mirrored = GetOrCreateTpsMirroredMesh(mf.sharedMesh, localReflect);
                    if (mirrored != null && mf.sharedMesh != mirrored)
                        mf.sharedMesh = mirrored;
                }
            }
        }

        private static Mesh GetOrCreateTpsMirroredMesh(Mesh source, Matrix4x4 reflect)
        {
            string key = BuildTpsMeshCacheKey(source, reflect);
            if (TpsMirroredMeshCache.TryGetValue(key, out Mesh cached) && cached != null) return cached;

            Vector3[] srcVerts = source.vertices;
            int vCount = srcVerts.Length;
            var dstVerts = new Vector3[vCount];
            for (int i = 0; i < vCount; i++)
                dstVerts[i] = reflect.MultiplyPoint3x4(srcVerts[i]);

            var dst = new Mesh { name = source.name + "_BPNP_MirroredTps" };
            dst.vertices = dstVerts;

            Vector3[] srcNorms = source.normals;
            if (srcNorms != null && srcNorms.Length == vCount)
            {
                var dstNorms = new Vector3[vCount];
                for (int i = 0; i < vCount; i++) dstNorms[i] = reflect.MultiplyVector(srcNorms[i]).normalized;
                dst.normals = dstNorms;
            }
            Vector4[] srcTans = source.tangents;
            if (srcTans != null && srcTans.Length == vCount)
            {
                var dstTans = new Vector4[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    Vector4 t = srcTans[i];
                    Vector3 rt = reflect.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized;
                    dstTans[i] = new Vector4(rt.x, rt.y, rt.z, -t.w);
                }
                dst.tangents = dstTans;
            }
            dst.uv = source.uv;
            if (source.uv2 != null && source.uv2.Length == vCount) dst.uv2 = source.uv2;
            if (source.colors32 != null && source.colors32.Length == vCount) dst.colors32 = source.colors32;

            int subCount = source.subMeshCount;
            dst.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
            {
                int[] tris = source.GetTriangles(s);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int tmp = tris[t + 1];
                    tris[t + 1] = tris[t + 2];
                    tris[t + 2] = tmp;
                }
                dst.SetTriangles(tris, s);
            }
            dst.RecalculateBounds();
            TpsMirroredMeshCache[key] = dst;
            return dst;
        }

        private static string BuildTpsMeshCacheKey(Mesh source, Matrix4x4 m)
        {
            return source.GetInstanceID().ToString() + ":" +
                   Mathf.RoundToInt(m.m00 * 1000f) + "," + Mathf.RoundToInt(m.m01 * 1000f) + "," + Mathf.RoundToInt(m.m02 * 1000f) + "," + Mathf.RoundToInt(m.m03 * 1000f) + ";" +
                   Mathf.RoundToInt(m.m10 * 1000f) + "," + Mathf.RoundToInt(m.m11 * 1000f) + "," + Mathf.RoundToInt(m.m12 * 1000f) + "," + Mathf.RoundToInt(m.m13 * 1000f) + ";" +
                   Mathf.RoundToInt(m.m20 * 1000f) + "," + Mathf.RoundToInt(m.m21 * 1000f) + "," + Mathf.RoundToInt(m.m22 * 1000f) + "," + Mathf.RoundToInt(m.m23 * 1000f);
        }

        #endregion

        #endregion

        #region Lossless Part Snapshot & Respawn (For VAB Unmerge & Unweld)

        public static ConfigNode CapturePartSnapshot(Part p, string nodeName = "ORIG_PART")
        {
            var node = new ConfigNode(nodeName);
            if (p == null || p.partInfo == null) return node;

            node.AddValue("partName", p.partInfo.name);
            node.AddValue("attPos", KSPUtil.WriteVector(p.attPos));
            node.AddValue("attPos0", KSPUtil.WriteVector(p.attPos0));
            node.AddValue("attRot", KSPUtil.WriteQuaternion(p.attRotation));
            node.AddValue("attRot0", KSPUtil.WriteQuaternion(p.attRotation0));
            node.AddValue("mir", KSPUtil.WriteVector(p.mirrorVector));
            node.AddValue("symMethod", p.symMethod.ToString());
            node.AddValue("autostrutMode", p.autoStrutMode.ToString());
            node.AddValue("rigidAttachment", p.rigidAttachment);
            node.AddValue("istg", p.inverseStage);
            node.AddValue("dstg", p.defaultInverseStage);
            node.AddValue("resPri", p.resourcePriorityOffset);
            node.AddValue("attm", (int)p.attachMode);
            node.AddValue("sameVesselCollision", p.sameVesselCollision);
            if (p.srfAttachNode != null && !string.IsNullOrEmpty(p.srfAttachNode.srfAttachMeshName))
                node.AddValue("srfMesh", p.srfAttachNode.srfAttachMeshName);

            for (int i = 0; i < p.Modules.Count; i++)
            {
                PartModule pm = p.Modules[i];
                if (pm == null) continue;
                ConfigNode mNode = node.AddNode("MODULE");
                pm.Save(mNode);
            }

            for (int i = 0; i < p.Resources.Count; i++)
            {
                PartResource res = p.Resources[i];
                if (res == null) continue;
                ConfigNode rNode = node.AddNode("RESOURCE");
                res.Save(rNode);
            }

            return node;
        }

        /// <summary>
        /// Spawns a genuine KSP Part in Editor from a captured ORIG_PART snapshot and attaches it cleanly.
        /// </summary>
        public static Part SpawnPartFromSnapshot(ConfigNode snap, Vector3 worldPos, Quaternion worldRot, Part newParent, ShipConstruct ship)
        {
            if (snap == null) return null;
            string partName = snap.GetValue("partName");
            if (string.IsNullOrEmpty(partName)) return null;

            AvailablePart ap = PartLoader.getPartInfoByName(partName);
            if (ap == null || ap.partPrefab == null)
            {
                Debug.LogError("[BestPartIsNoPart] Cannot respawn missing part prefab: " + partName);
                return null;
            }

            Part spawned = UnityEngine.Object.Instantiate(ap.partPrefab);
            spawned.gameObject.SetActive(true);
            spawned.name = ap.name;
            spawned.partInfo = ap;
            if (FlightGlobals.fetch != null)
            {
                FlightGlobals.PersistentLoadedPartIds.Remove(spawned.persistentId);
                spawned.persistentId = FlightGlobals.CheckPartpersistentId(0u, spawned, false, true);
                spawned.craftID = spawned.persistentId;
            }
            else
            {
                spawned.craftID = (uint)UnityEngine.Random.Range(100000, int.MaxValue);
            }

            spawned.transform.position = worldPos;
            spawned.transform.rotation = worldRot;

            if (snap.HasValue("mir")) spawned.mirrorVector = KSPUtil.ParseVector3(snap.GetValue("mir"));
            if (snap.HasValue("symMethod") && Enum.TryParse(snap.GetValue("symMethod"), out SymmetryMethod sm))
                spawned.symMethod = sm;
            if (snap.HasValue("autostrutMode") && Enum.TryParse(snap.GetValue("autostrutMode"), out Part.AutoStrutMode asm))
                spawned.autoStrutMode = asm;
            if (snap.HasValue("rigidAttachment") && bool.TryParse(snap.GetValue("rigidAttachment"), out bool ra))
                spawned.rigidAttachment = ra;
            if (snap.HasValue("istg") && int.TryParse(snap.GetValue("istg"), out int istg))
                spawned.inverseStage = istg;
            if (snap.HasValue("dstg") && int.TryParse(snap.GetValue("dstg"), out int dstg))
                spawned.defaultInverseStage = dstg;
            if (snap.HasValue("resPri") && int.TryParse(snap.GetValue("resPri"), out int rpri))
                spawned.resourcePriorityOffset = rpri;
            if (snap.HasValue("attm") && int.TryParse(snap.GetValue("attm"), out int attm))
                spawned.attachMode = (AttachModes)attm;
            if (snap.HasValue("sameVesselCollision") && bool.TryParse(snap.GetValue("sameVesselCollision"), out bool svc))
                spawned.sameVesselCollision = svc;

            // Load resources BEFORE modules
            ConfigNode[] resNodes = snap.GetNodes("RESOURCE");
            for (int i = 0; i < resNodes.Length; i++)
                spawned.SetResource(resNodes[i]);

            // Load modules (matching KSP's ShipConstruct.LoadShip pattern)
            ConfigNode[] modNodes = snap.GetNodes("MODULE");
            int modIdx = 0;
            for (int i = 0; i < modNodes.Length; i++)
                spawned.LoadModule(modNodes[i], ref modIdx);

            // Attach to parent
            if (newParent != null)
            {
                spawned.transform.SetParent(newParent.transform, true);
                spawned.parent = newParent;
                newParent.addChild(spawned);
                spawned.attPos = Vector3.zero;
                spawned.attPos0 = spawned.transform.localPosition;
                spawned.attRotation = Quaternion.identity;
                spawned.attRotation0 = spawned.transform.localRotation;

                if (spawned.attachMode == AttachModes.SRF_ATTACH && spawned.srfAttachNode != null)
                {
                    spawned.srfAttachNode.attachedPart = newParent;
                    if (snap.HasValue("srfMesh"))
                        spawned.srfAttachNode.srfAttachMeshName = snap.GetValue("srfMesh");
                }
            }

            if (ship != null && !ship.Contains(spawned))
                ship.Add(spawned);

            if (EditorLogic.RootPart != null)
                spawned.UpdateOrgPosAndRot(EditorLogic.RootPart);

            // Start modules in Editor state
            for (int i = 0; i < spawned.Modules.Count; i++)
            {
                try { spawned.Modules[i].OnStart(PartModule.StartState.Editor); }
                catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Spawn OnStart warning: " + ex.Message); }
            }
            for (int i = 0; i < spawned.Modules.Count; i++)
            {
                try { spawned.Modules[i].OnStartFinished(PartModule.StartState.Editor); }
                catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Spawn OnStartFinished warning: " + ex.Message); }
            }

            spawned.SetHighlightDefault();
            return spawned;
        }

        /// <summary>
        /// Cleanly removes a single detached leaf part from the ship construct & scene without nuking symmetry counterparts.
        /// </summary>
        public static void RemoveDetachedLeafPart(Part p, ShipConstruct ship)
        {
            if (p == null) return;

            // Unlink symmetry references pointing to p
            if (p.symmetryCounterparts != null)
            {
                for (int i = 0; i < p.symmetryCounterparts.Count; i++)
                {
                    Part other = p.symmetryCounterparts[i];
                    if (other != null && other.symmetryCounterparts != null)
                        other.symmetryCounterparts.Remove(p);
                }
                p.symmetryCounterparts.Clear();
            }

            // Clear parent attach nodes cleanly
            if (p.parent != null)
            {
                AttachNode parentNode = p.parent.FindAttachNodeByPart(p);
                if (parentNode != null) parentNode.attachedPart = null;
                p.parent.removeChild(p);
                p.parent = null;
            }

            if (p.srfAttachNode != null)
                p.srfAttachNode.attachedPart = null;

            for (int i = 0; i < p.attachNodes.Count; i++)
            {
                AttachNode an = p.attachNodes[i];
                if (an != null && an.attachedPart != null)
                {
                    AttachNode opp = an.FindOpposingNode();
                    if (opp != null) opp.attachedPart = null;
                    an.attachedPart = null;
                }
            }

            if (ship != null)
                ship.Remove(p);

            if (FlightGlobals.fetch != null)
                FlightGlobals.PersistentLoadedPartIds.Remove(p.persistentId);

            // Close PAW if open on this part
            if (UIPartActionController.Instance != null)
                UIPartActionController.Instance.Deselect(true);

            p.transform.SetParent(null, false);
            UnityEngine.Object.Destroy(p.gameObject);
        }

        /// <summary>
        /// In Flight, renames inactive-variant thruster transforms inside cloned RCS slots (e.g. InternalRCS's
        /// 5 unused angle variants 90/75/60/45/30/15) so ModuleRCS.FindThrusters(), FixedUpdate(), Waterfall,
        /// and RcsFxLimiter iterate ONLY active thrusters (up to 6x faster!).
        /// Must be called BEFORE RefreshRcsModules() and Waterfall.Initialize().
        /// </summary>
        public static void PruneInactiveRcsTransformsInFlight(Part part, Transform[] slotRoots)
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || slotRoots == null || slotRoots.Length == 0) return;
            var rcsList = part.GetComponents<ModuleRCS>();
            if (rcsList == null || rcsList.Length == 0) return;

            for (int r = 0; r < rcsList.Length; r++)
            {
                ModuleRCS rcs = rcsList[r];
                if (rcs == null || string.IsNullOrEmpty(rcs.thrusterTransformName)) continue;
                string targetName = rcs.thrusterTransformName;
                for (int s = 0; s < slotRoots.Length; s++)
                {
                    Transform slot = slotRoots[s];
                    if (slot == null) continue;
                    PruneInactiveRcsTransformsRecursive(slot, slot, targetName);
                }
            }
        }

        private static void PruneInactiveRcsTransformsRecursive(Transform cur, Transform slotRoot, string targetName)
        {
            if (cur == null) return;
            if (cur != slotRoot && string.Equals(cur.name, targetName, StringComparison.Ordinal))
            {
                if (!IsTransformActiveWithinRoot(cur, slotRoot))
                    cur.name = "_bpnp_inactive_rcs";
            }
            for (int i = 0; i < cur.childCount; i++)
                PruneInactiveRcsTransformsRecursive(cur.GetChild(i), slotRoot, targetName);
        }

        /// <summary>
        /// Flight-only scene-graph trimmer for locked absorbed BPNP_WELD_* slots:
        /// destroys inactive variant subtrees (e.g. 5 unused angle variants on InternalRCS or hidden B9 mesh variants)
        /// strictly inside slotRoot, trimming scene hierarchy, RAM, and FARRedux/Highlighter traversal.
        /// NEVER call on Anchor meshes or in VAB/SPH!
        /// </summary>
        public static int PruneInactiveVariantSubtreesInFlight(Transform slotRoot)
        {
            if (!HighLogic.LoadedSceneIsFlight || slotRoot == null) return 0;
            var toDestroy = new List<GameObject>(8);
            CollectInactiveSubtreesRecursive(slotRoot, slotRoot, toDestroy);
            for (int i = 0; i < toDestroy.Count; i++)
            {
                if (toDestroy[i] != null)
                    UnityEngine.Object.DestroyImmediate(toDestroy[i]);
            }
            return toDestroy.Count;
        }

        private static void CollectInactiveSubtreesRecursive(Transform cur, Transform slotRoot, List<GameObject> toDestroy)
        {
            if (cur == null) return;
            if (cur != slotRoot && !cur.gameObject.activeSelf)
            {
                toDestroy.Add(cur.gameObject);
                return; // Destroying parent destroys entire inactive subtree!
            }
            for (int i = 0; i < cur.childCount; i++)
                CollectInactiveSubtreesRecursive(cur.GetChild(i), slotRoot, toDestroy);
        }

        #endregion

        #region RCS & Light & Passive Module Adapters

        /// <summary>
        /// Re-scans ModuleRCS/ModuleRCSFX thrusterTransforms across all cloned slots, cleans/rebuilds stock FX,
        /// and refreshes Waterfall RCSController if already initialized in Flight.
        /// </summary>
        public static void RefreshRcsModules(Part part, bool reinitWaterfallIfFlight)
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            var rcsList = part.GetComponents<ModuleRCS>();
            for (int i = 0; i < rcsList.Length; i++)
            {
                ModuleRCS rcs = rcsList[i];
                if (rcs == null) continue;

                // Defensive guard: runtime-added ModuleRCS components have thrustForces == null until initialized
                if (rcs.thrustForces == null) rcs.thrustForces = Array.Empty<float>();
                if (rcs.thrusterTransforms == null) rcs.thrusterTransforms = new List<Transform>();
                if (rcs.thrusterFX == null) rcs.thrusterFX = new List<FXGroup>();

                // Clean up legacy stock ModuleRCS (non-ModuleRCSFX) instantiated particle prefabs before re-scanning
                if (!(rcs is ModuleRCSFX) && rcs.thrusterFX != null && rcs.thrusterFX.Count > 0)
                {
                    for (int f = 0; f < rcs.thrusterFX.Count; f++)
                    {
                        FXGroup grp = rcs.thrusterFX[f];
                        if (grp == null) continue;
                        if (grp.fxEmittersNewSystem != null)
                        {
                            for (int e = 0; e < grp.fxEmittersNewSystem.Count; e++)
                            {
                                ParticleSystem ps = grp.fxEmittersNewSystem[e];
                                if (ps != null) UnityEngine.Object.Destroy(ps.gameObject);
                            }
                        }
                        part.fxGroups.Remove(grp);
                    }
                    rcs.thrusterFX.Clear();
                }

                if (SoftInterop.RcsFindThrusters != null)
                {
                    try { SoftInterop.RcsFindThrusters.Invoke(rcs, null); }
                    catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] ModuleRCS.FindThrusters error: " + ex.Message); }
                }

                // Rebuild stock particle FX (safe for both ModuleRCS and ModuleRCSFX)
                if (SoftInterop.RcsSetupFX != null)
                {
                    try { SoftInterop.RcsSetupFX.Invoke(rcs, null); }
                    catch { }
                }
            }

            // Re-bind stock EFFECTS (MODEL_MULTI_PARTICLE for ModuleRCSFX)
            try { part.InitializeEffects(); }
            catch { }

            // In Flight, re-initialize Waterfall if it already ran before our clones existed
            if (reinitWaterfallIfFlight && HighLogic.LoadedSceneIsFlight && SoftInterop.WaterfallModuleType != null && SoftInterop.WfInitialize != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm != null && SoftInterop.WaterfallModuleType.IsAssignableFrom(pm.GetType()))
                    {
                        try { SoftInterop.WfInitialize.Invoke(pm, null); }
                        catch { }
                    }
                }
            }
        }

        /// <summary>
        /// Zero-CPU ModuleLight multi-slot refresh:
        /// 1. Re-discovers all cloned Light components and rebuilds brightnessLevels.
        /// 2. Shares Slot 0's live lightMeshRenderer.material & flareRenderer.material across all cloned
        ///    lens & flare renderers -> dimming, blinking, and RGB color changes update ALL clones for 0.000 ms CPU!
        /// 3. Optional GPU forward-lighting cap (disables realtime Light component on excess slots while keeping lens glow!).
        /// </summary>
        public static void RefreshLightModules(Part part, Transform[] slotRoots, int maxActiveLights)
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            var lightMods = part.GetComponents<ModuleLight>();
            for (int i = 0; i < lightMods.Length; i++)
            {
                ModuleLight ml = lightMods[i];
                if (ml == null) continue;

                List<Light> found = part.FindModelComponents<Light>(ml.lightName);
                if (found == null || found.Count == 0)
                    found = part.FindModelComponents<Light>();

                int foundCount = found != null ? found.Count : 0;
                if (ml.lights == null) ml.lights = new List<Light>(foundCount);
                else ml.lights.Clear();

                if (ml.brightnessLevels == null) ml.brightnessLevels = new List<float>(foundCount);
                else ml.brightnessLevels.Clear();

                // GPU forward-light cap: keep evenly spread realtime lights, disable excess Light components
                int cap = maxActiveLights > 0 ? maxActiveLights : foundCount;
                for (int k = 0; k < foundCount; k++)
                {
                    Light l = found[k];
                    if (l == null) continue;

                    bool allowRealtime = foundCount <= cap || ((k * cap) / foundCount != ((k - 1) * cap) / foundCount) || k == 0;
                    if (allowRealtime)
                    {
                        ml.lights.Add(l);
                        ml.brightnessLevels.Add(l.intensity > 0.001f ? l.intensity : 1f);
                    }
                    else
                    {
                        l.enabled = false;
                        l.intensity = 0f;
                    }
                }

                // Zero-CPU shared emissive/flare material across all cloned light meshes!
                if (slotRoots != null && slotRoots.Length > 1)
                {
                    var primaryMesh = SoftInterop.LightMeshRendererField != null
                        ? SoftInterop.LightMeshRendererField.GetValue(ml) as MeshRenderer
                        : null;
                    var primaryFlare = SoftInterop.LightFlareRendererField != null
                        ? SoftInterop.LightFlareRendererField.GetValue(ml) as Renderer
                        : null;

                    if (primaryMesh != null)
                    {
                        Material liveLensMat = primaryMesh.material;
                        string lensName = primaryMesh.gameObject.name;
                        for (int s = 1; s < slotRoots.Length; s++)
                        {
                            Transform ct = ClusterGeometryBuilder.FindChildRecursive(slotRoots[s], lensName);
                            var cr = ct != null ? ct.GetComponent<MeshRenderer>() : null;
                            if (cr != null) cr.sharedMaterial = liveLensMat;
                        }
                    }

                    if (primaryFlare != null)
                    {
                        Material liveFlareMat = primaryFlare.material;
                        string flareName = primaryFlare.gameObject.name;
                        for (int s = 1; s < slotRoots.Length; s++)
                        {
                            Transform ct = ClusterGeometryBuilder.FindChildRecursive(slotRoots[s], flareName);
                            var cr = ct != null ? ct.GetComponent<Renderer>() : null;
                            if (cr != null) cr.sharedMaterial = liveFlareMat;
                        }
                    }
                }

                // Sync current on/off visual state cleanly
                try { ml.SetLightState(ml.isOn, false); }
                catch { }
            }
        }

        #endregion
    }

    /// <summary>
    /// Re-entrant, TweakScale/B9-safe baseline & linear scaling helper for identical merged/array parts:
    /// PartResources, ModuleReactionWheel, ModuleActiveRadiator, ModuleSystemHeatRadiator,
    /// ModuleGenerator, ModuleDataTransmitter, ModuleLight EC rate, and ModuleSystemHeat volume.
    /// </summary>
    internal sealed class BPNPPassiveScaler
    {
        private struct ResourceBase
        {
            public string Name;
            public double BaseMaxAmount;
        }

        private struct WheelBase
        {
            public ModuleReactionWheel Wheel;
            public float Pitch;
            public float Yaw;
            public float Roll;
            public double[] InputRates;
        }

        private struct RadiatorBase
        {
            public ModuleActiveRadiator Rad;
            public double MaxEnergyTransfer;
            public double[] InputRates;
            public float ShConvectiveArea;
            public Keyframe[] ShTempCurveKeys;
            public bool IsSystemHeat;
        }

        private struct GeneratorBase
        {
            public ModuleGenerator Gen;
            public double[] OutputRates;
            public double[] InputRates;
        }

        private struct AntennaBase
        {
            public ModuleDataTransmitter Ant;
            public double BasePower;
        }

        private struct LightRateBase
        {
            public ModuleLight Light;
            public float BaseResourceAmount;
        }

        private struct SystemHeatVolBase
        {
            public PartModule Mod;
            public float BaseVolume;
        }

        private ResourceBase[] _resources = Array.Empty<ResourceBase>();
        private WheelBase[] _wheels = Array.Empty<WheelBase>();
        private RadiatorBase[] _radiators = Array.Empty<RadiatorBase>();
        private GeneratorBase[] _generators = Array.Empty<GeneratorBase>();
        private AntennaBase[] _antennas = Array.Empty<AntennaBase>();
        private LightRateBase[] _lights = Array.Empty<LightRateBase>();
        private SystemHeatVolBase[] _sysHeatVols = Array.Empty<SystemHeatVolBase>();

        public bool Captured { get; private set; }
        private int _externalDepth;
        private int _lastAppliedNonResourceFactor = 1;

        public void CaptureBaselines(Part part, int alreadyAppliedResourceFactor)
        {
            if (Captured || part == null) return;
            SoftInterop.EnsureInitialized();

            int resDiv = Mathf.Max(1, alreadyAppliedResourceFactor);

            // 1. Resources (divide by persisted resource factor so quicksave/reload NEVER double-multiplies!)
            int rc = part.Resources != null ? part.Resources.Count : 0;
            _resources = new ResourceBase[rc];
            for (int i = 0; i < rc; i++)
            {
                PartResource pr = part.Resources[i];
                _resources[i] = new ResourceBase
                {
                    Name = pr.resourceName,
                    BaseMaxAmount = pr.maxAmount / resDiv
                };
            }

            // 2. Reaction wheels (fields are non-persistent so always 1x at OnStart!)
            var wheels = part.GetComponents<ModuleReactionWheel>();
            _wheels = new WheelBase[wheels.Length];
            for (int i = 0; i < wheels.Length; i++)
            {
                ModuleReactionWheel w = wheels[i];
                double[] rates = Array.Empty<double>();
                if (w.resHandler != null && w.resHandler.inputResources != null)
                {
                    rates = new double[w.resHandler.inputResources.Count];
                    for (int r = 0; r < rates.Length; r++)
                        rates[r] = w.resHandler.inputResources[r].rate;
                }
                _wheels[i] = new WheelBase
                {
                    Wheel = w,
                    Pitch = w.PitchTorque,
                    Yaw = w.YawTorque,
                    Roll = w.RollTorque,
                    InputRates = rates
                };
            }

            // 3. Static Radiators (Stock + SystemHeat)
            var rads = part.GetComponents<ModuleActiveRadiator>();
            _radiators = new RadiatorBase[rads.Length];
            for (int i = 0; i < rads.Length; i++)
            {
                ModuleActiveRadiator rad = rads[i];
                bool isSh = SoftInterop.SystemHeatRadiatorType != null &&
                            SoftInterop.SystemHeatRadiatorType.IsAssignableFrom(rad.GetType());
                float conv = 0f;
                Keyframe[] keys = null;
                if (isSh)
                {
                    if (SoftInterop.ShRadConvectiveArea != null)
                        conv = (float)SoftInterop.ShRadConvectiveArea.GetValue(rad);
                    if (SoftInterop.ShRadTempCurve != null && SoftInterop.ShRadTempCurve.GetValue(rad) is FloatCurve fc && fc.Curve != null)
                        keys = fc.Curve.keys;
                }
                double[] radInRates = Array.Empty<double>();
                if (rad.resHandler != null && rad.resHandler.inputResources != null && rad.resHandler.inputResources.Count > 0)
                {
                    radInRates = new double[rad.resHandler.inputResources.Count];
                    for (int r = 0; r < radInRates.Length; r++)
                        radInRates[r] = rad.resHandler.inputResources[r].rate;
                }
                _radiators[i] = new RadiatorBase
                {
                    Rad = rad,
                    MaxEnergyTransfer = rad.maxEnergyTransfer,
                    InputRates = radInRates,
                    ShConvectiveArea = conv,
                    ShTempCurveKeys = keys,
                    IsSystemHeat = isSh
                };
            }

            // 4. Passive Generators (e.g. RTGs)
            var gens = part.GetComponents<ModuleGenerator>();
            _generators = new GeneratorBase[gens.Length];
            for (int i = 0; i < gens.Length; i++)
            {
                ModuleGenerator g = gens[i];
                double[] outR = Array.Empty<double>();
                double[] inR = Array.Empty<double>();
                if (g.resHandler != null)
                {
                    if (g.resHandler.outputResources != null)
                    {
                        outR = new double[g.resHandler.outputResources.Count];
                        for (int r = 0; r < outR.Length; r++) outR[r] = g.resHandler.outputResources[r].rate;
                    }
                    if (g.resHandler.inputResources != null)
                    {
                        inR = new double[g.resHandler.inputResources.Count];
                        for (int r = 0; r < inR.Length; r++) inR[r] = g.resHandler.inputResources[r].rate;
                    }
                }
                _generators[i] = new GeneratorBase { Gen = g, OutputRates = outR, InputRates = inR };
            }

            // 5. Static Antennas
            var ants = part.GetComponents<ModuleDataTransmitter>();
            _antennas = new AntennaBase[ants.Length];
            for (int i = 0; i < ants.Length; i++)
                _antennas[i] = new AntennaBase { Ant = ants[i], BasePower = ants[i].antennaPower };

            // 6. Lights EC rate
            var lts = part.GetComponents<ModuleLight>();
            _lights = new LightRateBase[lts.Length];
            for (int i = 0; i < lts.Length; i++)
                _lights[i] = new LightRateBase { Light = lts[i], BaseResourceAmount = lts[i].resourceAmount };

            // 7. SystemHeat loop volume
            if (SoftInterop.SystemHeatType != null && SoftInterop.ShVolume != null)
            {
                var shList = new List<SystemHeatVolBase>(2);
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm != null && SoftInterop.SystemHeatType.IsAssignableFrom(pm.GetType()))
                    {
                        shList.Add(new SystemHeatVolBase
                        {
                            Mod = pm,
                            BaseVolume = (float)SoftInterop.ShVolume.GetValue(pm)
                        });
                    }
                }
                _sysHeatVols = shList.ToArray();
            }

            Captured = true;
        }

        public void BeginExternalChange(Part part, ref int appliedResourceFactor)
        {
            if (!Captured || part == null) return;
            if (_externalDepth == 0)
            {
                // Restore 1x resource capacity & non-resource stats before TweakScale/B9 mutates them
                if (appliedResourceFactor > 1)
                {
                    for (int i = 0; i < _resources.Length; i++)
                    {
                        PartResource pr = part.Resources[_resources[i].Name];
                        if (pr == null) continue;
                        double ratio = pr.maxAmount > 1e-9 ? (pr.amount / pr.maxAmount) : 1.0;
                        pr.maxAmount = _resources[i].BaseMaxAmount;
                        pr.amount = ratio * pr.maxAmount;
                    }
                    appliedResourceFactor = 1;
                }
                ApplyNonResourceScaling(1);
            }
            _externalDepth++;
        }

        public bool EndExternalChangeAndRecapture(Part part)
        {
            if (!Captured || part == null) return false;
            if (_externalDepth > 0) _externalDepth--;
            if (_externalDepth > 0) return false;

            // Recapture updated 1x resource baselines (e.g. after TweakScale or B9 tank fuel switch!)
            int rc = part.Resources != null ? part.Resources.Count : 0;
            _resources = new ResourceBase[rc];
            for (int i = 0; i < rc; i++)
            {
                PartResource pr = part.Resources[i];
                _resources[i] = new ResourceBase { Name = pr.resourceName, BaseMaxAmount = pr.maxAmount };
            }

            for (int i = 0; i < _wheels.Length; i++)
            {
                ModuleReactionWheel w = _wheels[i].Wheel;
                if (w == null) continue;
                _wheels[i].Pitch = w.PitchTorque;
                _wheels[i].Yaw = w.YawTorque;
                _wheels[i].Roll = w.RollTorque;
            }
            for (int i = 0; i < _radiators.Length; i++)
            {
                ModuleActiveRadiator rad = _radiators[i].Rad;
                if (rad != null)
                {
                    _radiators[i].MaxEnergyTransfer = rad.maxEnergyTransfer;
                    if (rad.resHandler != null && rad.resHandler.inputResources != null)
                    {
                        int c = rad.resHandler.inputResources.Count;
                        double[] radInRates = c > 0 ? new double[c] : Array.Empty<double>();
                        for (int r = 0; r < c; r++)
                            radInRates[r] = rad.resHandler.inputResources[r].rate;
                        _radiators[i].InputRates = radInRates;
                    }
                    if (_radiators[i].IsSystemHeat)
                    {
                        if (SoftInterop.ShRadConvectiveArea != null)
                            _radiators[i].ShConvectiveArea = (float)SoftInterop.ShRadConvectiveArea.GetValue(rad);
                        if (SoftInterop.ShRadTempCurve != null && SoftInterop.ShRadTempCurve.GetValue(rad) is FloatCurve fc && fc.Curve != null)
                            _radiators[i].ShTempCurveKeys = fc.Curve.keys;
                    }
                }
            }
            for (int i = 0; i < _antennas.Length; i++)
            {
                if (_antennas[i].Ant != null)
                    _antennas[i].BasePower = _antennas[i].Ant.antennaPower;
            }
            for (int i = 0; i < _lights.Length; i++)
            {
                if (_lights[i].Light != null)
                    _lights[i].BaseResourceAmount = _lights[i].Light.resourceAmount;
            }
            for (int i = 0; i < _sysHeatVols.Length; i++)
            {
                if (_sysHeatVols[i].Mod != null && SoftInterop.ShVolume != null)
                    _sysHeatVols[i].BaseVolume = (float)SoftInterop.ShVolume.GetValue(_sysHeatVols[i].Mod);
            }

            return true;
        }

        public void ApplyScaling(Part part, int targetCount, ref int appliedResourceFactor, Dictionary<string, double> explicitResourceAmounts = null)
        {
            if (!Captured || part == null || _externalDepth > 0) return;
            int n = Mathf.Max(1, targetCount);

            // 1. Resources: ONLY touch when appliedResourceFactor != n (preserves Flight burn/drain across reload!)
            if (appliedResourceFactor != n || explicitResourceAmounts != null)
            {
                for (int i = 0; i < _resources.Length; i++)
                {
                    PartResource pr = part.Resources[_resources[i].Name];
                    if (pr == null) continue;
                    double ratio = pr.maxAmount > 1e-9 ? (pr.amount / pr.maxAmount) : 1.0;
                    double newMax = _resources[i].BaseMaxAmount * n;
                    pr.maxAmount = newMax;
                    if (explicitResourceAmounts != null && explicitResourceAmounts.TryGetValue(pr.resourceName, out double exactAmt))
                        pr.amount = Math.Min(newMax, Math.Max(0.0, exactAmt));
                    else
                        pr.amount = Math.Min(newMax, Math.Max(0.0, ratio * newMax));
                }
                appliedResourceFactor = n;
            }

            // 2. Non-persistent module stats (always safe to re-apply at OnStart & in Editor)
            ApplyNonResourceScaling(n);
        }

        private void ApplyNonResourceScaling(int n)
        {
            _lastAppliedNonResourceFactor = n;

            for (int i = 0; i < _wheels.Length; i++)
            {
                WheelBase wb = _wheels[i];
                if (wb.Wheel == null) continue;
                wb.Wheel.PitchTorque = wb.Pitch * n;
                wb.Wheel.YawTorque = wb.Yaw * n;
                wb.Wheel.RollTorque = wb.Roll * n;
                if (wb.Wheel.resHandler != null && wb.Wheel.resHandler.inputResources != null)
                {
                    int c = Mathf.Min(wb.InputRates.Length, wb.Wheel.resHandler.inputResources.Count);
                    for (int r = 0; r < c; r++)
                        wb.Wheel.resHandler.inputResources[r].rate = wb.InputRates[r] * n;
                }
            }

            for (int i = 0; i < _radiators.Length; i++)
            {
                RadiatorBase rb = _radiators[i];
                if (rb.Rad == null) continue;
                rb.Rad.maxEnergyTransfer = rb.MaxEnergyTransfer * n;
                if (rb.Rad.resHandler != null && rb.Rad.resHandler.inputResources != null && rb.InputRates != null)
                {
                    int c = Mathf.Min(rb.InputRates.Length, rb.Rad.resHandler.inputResources.Count);
                    for (int r = 0; r < c; r++)
                        rb.Rad.resHandler.inputResources[r].rate = rb.InputRates[r] * n;
                }
                if (rb.IsSystemHeat)
                {
                    if (SoftInterop.ShRadConvectiveArea != null)
                        SoftInterop.ShRadConvectiveArea.SetValue(rb.Rad, rb.ShConvectiveArea * n);
                    if (SoftInterop.ShRadTempCurve != null && rb.ShTempCurveKeys != null && rb.ShTempCurveKeys.Length > 0)
                    {
                        var scaled = new FloatCurve();
                        for (int k = 0; k < rb.ShTempCurveKeys.Length; k++)
                        {
                            Keyframe kf = rb.ShTempCurveKeys[k];
                            scaled.Add(kf.time, kf.value * n, kf.inTangent * n, kf.outTangent * n);
                        }
                        SoftInterop.ShRadTempCurve.SetValue(rb.Rad, scaled);
                    }
                }
            }

            for (int i = 0; i < _generators.Length; i++)
            {
                GeneratorBase gb = _generators[i];
                if (gb.Gen == null || gb.Gen.resHandler == null) continue;
                if (gb.Gen.resHandler.outputResources != null)
                {
                    int c = Mathf.Min(gb.OutputRates.Length, gb.Gen.resHandler.outputResources.Count);
                    for (int r = 0; r < c; r++)
                        gb.Gen.resHandler.outputResources[r].rate = gb.OutputRates[r] * n;
                }
                if (gb.Gen.resHandler.inputResources != null)
                {
                    int c = Mathf.Min(gb.InputRates.Length, gb.Gen.resHandler.inputResources.Count);
                    for (int r = 0; r < c; r++)
                        gb.Gen.resHandler.inputResources[r].rate = gb.InputRates[r] * n;
                }
            }

            for (int i = 0; i < _antennas.Length; i++)
            {
                AntennaBase ab = _antennas[i];
                if (ab.Ant == null) continue;
                if (ab.Ant.antennaCombinable && n > 1)
                    ab.Ant.antennaPower = ab.BasePower * Math.Pow(n, ab.Ant.antennaCombinableExponent);
                else
                    ab.Ant.antennaPower = ab.BasePower;
            }

            for (int i = 0; i < _lights.Length; i++)
            {
                LightRateBase lb = _lights[i];
                if (lb.Light != null)
                    lb.Light.resourceAmount = lb.BaseResourceAmount * n;
            }

            for (int i = 0; i < _sysHeatVols.Length; i++)
            {
                SystemHeatVolBase sb = _sysHeatVols[i];
                if (sb.Mod != null && SoftInterop.ShVolume != null)
                    SoftInterop.ShVolume.SetValue(sb.Mod, sb.BaseVolume * n);
            }
        }

        public int LastAppliedNonResourceFactor => _lastAppliedNonResourceFactor;
    }

    /// <summary>
    /// Shared DepthMask material pooler for ModuleBPNPRcsArray &amp; ModuleBPNPSymmetryMerge
    /// (and helper utilities for ModuleBPNPWeld).
    /// Replaces ReStock ModuleRestockDepthMask's per-renderer material.Clone() instances across cloned slots
    /// with 1 pooled lowered-queue body material + 1 shared DepthMask cutout material, eliminating duplicate
    /// material instances and enabling BPNPStaticMeshBaker to collapse 2-32 recessed InternalRCS nozzles into 1 draw call
    /// while preserving Z-buffer cutout rendering under Stock and Blackrack's Deferred!
    /// </summary>
    internal sealed class BPNPDepthMaskPool
    {
        private struct BodyMatKey : IEquatable<BodyMatKey>
        {
            public readonly int ShaderId;
            public readonly int MainTexId;
            public readonly int BumpTexId;
            public readonly int Queue;

            public BodyMatKey(Material mat, int queue)
            {
                ShaderId = mat.shader != null ? mat.shader.GetInstanceID() : 0;
                Texture mt = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
                Texture bt = mat.HasProperty("_BumpMap") ? mat.GetTexture("_BumpMap") : null;
                MainTexId = mt != null ? mt.GetInstanceID() : 0;
                BumpTexId = bt != null ? bt.GetInstanceID() : 0;
                Queue = queue;
            }

            public bool Equals(BodyMatKey other) =>
                ShaderId == other.ShaderId && MainTexId == other.MainTexId &&
                BumpTexId == other.BumpTexId && Queue == other.Queue;

            public override bool Equals(object obj) => obj is BodyMatKey o && Equals(o);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = ShaderId;
                    h = (h * 397) ^ MainTexId;
                    h = (h * 397) ^ BumpTexId;
                    h = (h * 397) ^ Queue;
                    return h;
                }
            }
        }

        private readonly List<Material> _owned = new List<Material>(4);
        private readonly Dictionary<BodyMatKey, Material> _bodyPool = new Dictionary<BodyMatKey, Material>(4);
        private Material _sharedMaskMat;

        public bool PoolDepthMaskAcrossSlots(Part part, Transform[] slotRoots)
        {
            if (part == null || slotRoots == null || slotRoots.Length <= 1) return false;
            if (!SoftInterop.TryReadDepthMaskConfig(part, out string maskTfName, out string bodyTfName,
                    out string shaderName, out int meshQ, out int maskQ))
                return false;

            Shader depthShader = Shader.Find(string.IsNullOrEmpty(shaderName) ? "DepthMask" : shaderName)
                                 ?? Shader.Find("DepthMask");
            if (depthShader == null) return false;

            Dispose();

            _sharedMaskMat = new Material(depthShader)
            {
                name = "BPNP_PooledDepthMask",
                renderQueue = maskQ
            };
            _owned.Add(_sharedMaskMat);

            var maskSet = new HashSet<Transform>();
            for (int s = 0; s < slotRoots.Length; s++)
            {
                Transform slot = slotRoots[s];
                if (slot == null) continue;
                maskSet.Clear();
                CollectNamedRecursive(slot, maskTfName, maskSet);

                Transform bodyRoot = string.IsNullOrEmpty(bodyTfName)
                    ? slot
                    : (ClusterGeometryBuilder.FindChildRecursive(slot, bodyTfName) ?? slot);

                var rends = bodyRoot.GetComponentsInChildren<Renderer>(includeInactive: true);
                for (int i = 0; i < rends.Length; i++)
                {
                    Renderer r = rends[i];
                    if (r == null || maskSet.Contains(r.transform)) continue;

                    Material[] mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0) continue;
                    bool changed = false;
                    for (int m = 0; m < mats.Length; m++)
                    {
                        Material src = mats[m];
                        if (src == null) continue;
                        if (src.shader != null && src.shader.name != null &&
                            src.shader.name.IndexOf("DepthMask", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;

                        int rq = src.renderQueue;
                        int targetQ = rq > maskQ ? (meshQ + (rq - 2000) / 2) : rq;
                        var key = new BodyMatKey(src, targetQ);
                        if (!_bodyPool.TryGetValue(key, out Material pooled) || pooled == null)
                        {
                            pooled = new Material(src)
                            {
                                name = "BPNP_PooledRecess_Q" + targetQ,
                                renderQueue = targetQ
                            };
                            _bodyPool[key] = pooled;
                            _owned.Add(pooled);
                        }
                        if (mats[m] != pooled)
                        {
                            mats[m] = pooled;
                            changed = true;
                        }
                    }
                    if (changed) r.sharedMaterials = mats;
                }

                foreach (Transform mTf in maskSet)
                {
                    Renderer mr = mTf != null ? mTf.GetComponent<Renderer>() : null;
                    if (mr != null) mr.sharedMaterial = _sharedMaskMat;
                }
            }

            return true;
        }

        public void Dispose()
        {
            for (int i = 0; i < _owned.Count; i++)
            {
                Material m = _owned[i];
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            _owned.Clear();
            _bodyPool.Clear();
            _sharedMaskMat = null;
        }

        private static void CollectNamedRecursive(Transform cur, string name, HashSet<Transform> results)
        {
            if (cur == null) return;
            if (string.Equals(cur.name, name, StringComparison.Ordinal))
                results.Add(cur);
            for (int i = 0; i < cur.childCount; i++)
                CollectNamedRecursive(cur.GetChild(i), name, results);
        }
    }
}
