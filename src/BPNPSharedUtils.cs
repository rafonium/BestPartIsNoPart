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
            "ModuleFuelJettison",
            "ModuleConformalDecal",
            "ModuleAblativeDecal",
            "ModuleAblativeDecalFinish",
            "ModuleMk3ShuttleTPS",
            "SmartSensorModuleBase",
            "Valve",
            "ModuleTundraRCSAnimation",
            "ModuleTundraSoot",
            "LifeSupportModule",
            "CModuleStrut",
            "CModuleFuelLine",
            "CompoundPartModule",
            "WBIPropSpinner",
            "WBIHoverController"
        };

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
                    if (IsHardBlacklisted(typeName, pm))
                    {
                        reason = "Unsupported module: " + typeName;
                        return false;
                    }
                }
            }

            return true;
        }

        // Modules disallowed even on a Crewed Anchor-Only Part (physics/propulsion/aero/docking/staging/robotics)
        private static readonly HashSet<string> CrewedAnchorBlacklist = new HashSet<string>(StringComparer.Ordinal)
        {
            "ModuleEngines",
            "ModuleEnginesFX",
            "ModuleLiftingSurface",
            "ModuleControlSurface",
            "ModuleAeroSurface",
            "FARWingAerodynamicModel",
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
        /// Returns true if this part is safe to be ABSORBED into a welded assembly
        /// (uncrewed passive structural/tank/battery/RW/RTG OR standalone single-block RCS thruster).
        /// </summary>
        public static bool IsWeldAbsorbablePart(Part part, out string reason)
        {
            if (IsWeldEligiblePart(part, out reason))
                return true;
            if (IsAbsorbableRcsPart(part, out string rcsReason))
            {
                reason = null;
                return true;
            }
            // If part actually has ModuleRCS, surface the RCS-specific reason (e.g. "RCS Array active")
            if (part != null && part.FindModuleImplementing<ModuleRCS>() != null && !string.IsNullOrEmpty(rcsReason))
                reason = rcsReason;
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
        /// Returns true if this part is either a Crewed or Probe Command Anchor-Only part (never absorbed).
        /// </summary>
        public static bool IsAnchorOnlyPart(Part part) =>
            part != null && (part.CrewCapacity > 0 || HasCommandModule(part)) && IsWeldAnchorEligiblePartInternal(part, allowAlreadyWelded: true, out _);

        private static bool HasCommandModule(Part part)
        {
            if (part == null || part.Modules == null) return false;
            for (int i = 0; i < part.Modules.Count; i++)
                if (part.Modules[i] is ModuleCommand) return true;
            return false;
        }

        /// <summary>
        /// Returns true if this part may serve as the surviving root Anchor of a welded assembly
        /// (either any passive weldable part OR a safe Crewed habitat/lab/pod OR a safe Probe/Command Core).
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
            bool isSpecialAnchor = part.CrewCapacity > 0 || HasCommandModule(part);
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
                    if (CrewedAnchorBlacklist.Contains(typeName) ||
                        pm is ModuleEngines || pm is ModuleLiftingSurface ||
                        pm is ModuleWheelBase || pm is ModuleDecouple || pm is ModuleAnchoredDecoupler ||
                        pm is ModuleDockingNode || pm is ModuleParachute || pm is ModuleProceduralFairing ||
                        typeName.StartsWith("ModuleRobotic", StringComparison.Ordinal) ||
                        typeName.StartsWith("KSPWheel", StringComparison.Ordinal) ||
                        typeName.StartsWith("Procedural", StringComparison.Ordinal) ||
                        typeName.StartsWith("FAR", StringComparison.Ordinal))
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

            // Prefix guards for modded robotics / FAR / KSPWheel / ProceduralParts
            if (typeName.StartsWith("ModuleRobotic", StringComparison.Ordinal) ||
                typeName.StartsWith("KSPWheel", StringComparison.Ordinal) ||
                typeName.StartsWith("Procedural", StringComparison.Ordinal) ||
                typeName.StartsWith("FAR", StringComparison.Ordinal))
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

            CaptureVisualDiffRecursive(prefabModel, liveModel, string.Empty, dst);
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

        private static void CaptureVisualDiffRecursive(Transform pref, Transform live, string idxPath, ConfigNode dst)
        {
            int count = Mathf.Min(pref.childCount, live.childCount);
            for (int i = 0; i < count; i++)
            {
                Transform pc = pref.GetChild(i);
                Transform lc = live.GetChild(i);
                if (pc == null || lc == null) continue;
                if (lc.name.StartsWith("BPNP_", StringComparison.Ordinal) || lc.name.StartsWith("Waterfall_FX_", StringComparison.Ordinal))
                    continue;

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

                    // Capture mainTexture swap (e.g. B9PartSwitch texture switcher / ModulePartVariants)
                    Material pm = pr.sharedMaterial;
                    Material lm = lr.sharedMaterial;
                    if (lm != null && pm != null && lm.HasProperty("_MainTex") && pm.HasProperty("_MainTex"))
                    {
                        Texture pt = pm.GetTexture("_MainTex");
                        Texture lt = lm.GetTexture("_MainTex");
                        if (lt != null && lt != pt && !string.IsNullOrEmpty(lt.name))
                            dst.AddValue("texIdx", childIdx + "|" + lt.name);
                    }
                }

                if (pc.childCount > 0 && lc.childCount > 0)
                    CaptureVisualDiffRecursive(pc, lc, childIdx, dst);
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

            // 3. Apply texture overrides by index path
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
        }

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
                    UnityEngine.Object.Destroy(toDestroy[i]);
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

            for (int i = 0; i < _antennas.Length; i++)
            {
                if (_antennas[i].Ant != null)
                    _antennas[i].BasePower = _antennas[i].Ant.antennaPower;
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
