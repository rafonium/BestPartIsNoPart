using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// Tier 1 &amp; Tier 2 dynamic absorbed-subsystem extensions for ModuleBPNPWeld:
    ///   - Lifting-body fuselages &amp; coplanar static wings (linear deflectionLiftCoeff + lift-weighted CoLOffset + OPTAeroProfile sync)
    ///   - Static Lights (grouped dynamic ModuleLight with 4-light GPU cap &amp; shared lens/flare materials)
    ///   - Fixed / Static Radiators (Stock ModuleActiveRadiator &amp; SystemHeat ModuleSystemHeatRadiator)
    ///   - NearFutureElectrical Decaying RTGs (ModuleRadioisotopeGenerator grouped by HalfLife)
    ///   - Static Science Sensors (unique-experimentID ModuleScienceExperiment)
    ///   - Static Non-Deployable Antennas (ModuleDataTransmitter)
    ///   - Ore Tanks (ModuleFuelJettison)
    /// Zero hard third-party DLL dependencies and 0.000 ms extra Flight Update overhead.
    /// </summary>
    public sealed partial class ModuleBPNPWeld
    {
        private const string AbsorbedShRadModuleId = "bpnp_sh_rad";
        private const string AbsorbedLightPrefix = "BPNP_LT_G";
        private const string AbsorbedLightModPrefix = "bpnp_lt_g";

        internal sealed class LightSlotBinding
        {
            public int WeldSlotIndex;
            public string OrigLightName = string.Empty;
            public string OrigLensMeshName = string.Empty;
            public string OrigFlareName = string.Empty;
        }

        internal sealed class LightGroupRecord
        {
            public int GroupId;
            public string SpecSignature = string.Empty;
            public string LightTransformName = "BPNP_LT_G0";
            public string ModuleId = "bpnp_lt_g0";
            public KSPActionGroup ActionGroupMask = KSPActionGroup.Light;
            public ConfigNode LightModuleConfig;
            public readonly List<LightSlotBinding> Bindings = new List<LightSlotBinding>(4);
        }

        internal sealed class NfeRtgGroupRecord
        {
            public string ResourceName = "ElectricCharge";
            public float BasePower;
            public float HalfLife = 8.35f;
            public bool EasyMode;
            public float EasyModeCutoff = 0.05f;
        }

        #region Persistent Extended Subsystem Fields

        [KSPField(isPersistant = true)]
        public float addedLiftCoeff = 0f;

        [KSPField(isPersistant = true)]
        public Vector3 weldedCoLOffset = Vector3.zero;

        [KSPField(isPersistant = true)]
        public bool hasWeldedCoL = false;

        [KSPField(isPersistant = true)]
        public bool absorbedHasFuelJettison = false;

        [KSPField(isPersistant = true)]
        public string absorbedJettisonResource = string.Empty;

        [KSPField(isPersistant = true)]
        public double addedStockRadTransfer = 0.0;

        [KSPField(isPersistant = true)]
        public double addedStockRadEcRate = 0.0;

        [KSPField(isPersistant = true)]
        public float addedShRadConvArea = 0f;

        #endregion

        #region Runtime Extended Subsystem State

        private readonly List<LightGroupRecord> _lightGroups = new List<LightGroupRecord>(2);
        private readonly List<NfeRtgGroupRecord> _nfeRtgGroups = new List<NfeRtgGroupRecord>(2);
        private readonly List<ConfigNode> _absorbedScienceConfigs = new List<ConfigNode>(4);
        private readonly List<ConfigNode> _absorbedAntennaConfigs = new List<ConfigNode>(2);
        private ConfigNode _absorbedRadConfig;
        private string _absorbedRadTypeName = string.Empty;
        private ConfigNode _addedShRadCurveNode;

        private readonly List<ModuleLight> _spawnedLights = new List<ModuleLight>(2);
        private readonly List<PartModule> _spawnedNfeRtgs = new List<PartModule>(2);
        private readonly List<ModuleScienceExperiment> _spawnedScience = new List<ModuleScienceExperiment>(4);
        private readonly List<ModuleDataTransmitter> _spawnedAntennas = new List<ModuleDataTransmitter>(2);
        private PartModule _spawnedRadModule;
        private ModuleFuelJettison _spawnedFuelJettison;

        // Baselines for native Anchor modules modified during weld (restored losslessly on Unweld)
        private bool _baseLiftCaptured;
        private float _baseLiftCoeff;
        private Vector3 _baseCoLOffset;
        private float _baseOptOrigLiftCoeff = -1f;
        private Vector3 _baseOptOrigCoL;

        private bool _baseRadCaptured;
        private double _baseStockRadTransfer;
        private double[] _baseStockRadEcRates;
        private float _baseShRadConvArea;
        private Keyframe[] _baseShRadCurveKeys;

        internal bool HasAbsorbedLift => addedLiftCoeff > 1e-4f;
        internal bool HasAbsorbedLights => _lightGroups.Count > 0;
        internal bool HasAbsorbedRadiators => _absorbedRadConfig != null || addedStockRadTransfer > 1e-3 || addedShRadConvArea > 1e-4f || _addedShRadCurveNode != null;
        internal bool HasAbsorbedNfeRtg => _nfeRtgGroups.Count > 0;
        internal bool HasAbsorbedScience => _absorbedScienceConfigs.Count > 0;
        internal bool HasAbsorbedAntennas => _absorbedAntennaConfigs.Count > 0;

        #endregion

        #region Serialization & Copy

        private void ClearExtendedSubsystemData()
        {
            _lightGroups.Clear();
            _nfeRtgGroups.Clear();
            _absorbedScienceConfigs.Clear();
            _absorbedAntennaConfigs.Clear();
            _absorbedRadConfig = null;
            _absorbedRadTypeName = string.Empty;
            _addedShRadCurveNode = null;
        }

        private void LoadExtendedSubsystems(ConfigNode data)
        {
            ClearExtendedSubsystemData();
            if (data == null) return;

            ConfigNode[] lgNodes = data.GetNodes("LIGHT_GROUP");
            for (int i = 0; i < lgNodes.Length; i++)
            {
                ConfigNode ln = lgNodes[i];
                int gid = ParseInt(ln, "id", i);
                KSPActionGroup agMask = KSPActionGroup.Light;
                if (ln.HasValue("agMask") && int.TryParse(ln.GetValue("agMask"), out int rawMask))
                    agMask = (KSPActionGroup)rawMask;

                var grp = new LightGroupRecord
                {
                    GroupId = gid,
                    SpecSignature = ln.GetValue("sig") ?? string.Empty,
                    LightTransformName = ln.GetValue("tfName") ?? (AbsorbedLightPrefix + gid),
                    ModuleId = ln.GetValue("modId") ?? (AbsorbedLightModPrefix + gid),
                    ActionGroupMask = agMask,
                    LightModuleConfig = ln.GetNode("LT_CFG")?.CreateCopy()
                };
                ConfigNode[] binds = ln.GetNodes("BIND");
                for (int b = 0; b < binds.Length; b++)
                {
                    grp.Bindings.Add(new LightSlotBinding
                    {
                        WeldSlotIndex = ParseInt(binds[b], "slot", -1),
                        OrigLightName = binds[b].GetValue("origLt") ?? string.Empty,
                        OrigLensMeshName = binds[b].GetValue("origLens") ?? string.Empty,
                        OrigFlareName = binds[b].GetValue("origFlare") ?? string.Empty
                    });
                }
                if (grp.LightModuleConfig != null && grp.Bindings.Count > 0)
                    _lightGroups.Add(grp);
            }

            ConfigNode[] rtgNodes = data.GetNodes("NFE_RTG");
            for (int i = 0; i < rtgNodes.Length; i++)
            {
                ConfigNode rn = rtgNodes[i];
                float bp = ParseFloat(rn, "bp", 0f);
                if (bp <= 1e-5f) continue;
                _nfeRtgGroups.Add(new NfeRtgGroupRecord
                {
                    ResourceName = rn.GetValue("res") ?? "ElectricCharge",
                    BasePower = bp,
                    HalfLife = ParseFloat(rn, "hl", 8.35f),
                    EasyMode = ParseBool(rn, "easy", false),
                    EasyModeCutoff = ParseFloat(rn, "cut", 0.05f)
                });
            }

            ConfigNode radNode = data.GetNode("ABSORBED_RAD");
            if (radNode != null)
            {
                _absorbedRadConfig = radNode.CreateCopy();
                _absorbedRadConfig.name = "MODULE";
                _absorbedRadTypeName = _absorbedRadConfig.GetValue("name") ?? string.Empty;
            }

            ConfigNode shCurveNode = data.GetNode("ADDED_SH_RAD_CURVE");
            if (shCurveNode != null)
                _addedShRadCurveNode = shCurveNode.CreateCopy();

            ConfigNode[] sciNodes = data.GetNodes("ABSORBED_SCI");
            for (int i = 0; i < sciNodes.Length; i++)
            {
                ConfigNode sn = sciNodes[i].CreateCopy();
                sn.name = "MODULE";
                if (!sn.HasValue("name")) sn.AddValue("name", "ModuleScienceExperiment");
                _absorbedScienceConfigs.Add(sn);
            }

            ConfigNode[] antNodes = data.GetNodes("ABSORBED_ANT");
            for (int i = 0; i < antNodes.Length; i++)
            {
                ConfigNode an = antNodes[i].CreateCopy();
                an.name = "MODULE";
                if (!an.HasValue("name")) an.AddValue("name", "ModuleDataTransmitter");
                _absorbedAntennaConfigs.Add(an);
            }
        }

        private void SaveExtendedSubsystems(ConfigNode data)
        {
            if (data == null) return;
            SyncLiveExtendedModulesToRecords();

            for (int i = 0; i < _lightGroups.Count; i++)
            {
                LightGroupRecord g = _lightGroups[i];
                ConfigNode ln = data.AddNode("LIGHT_GROUP");
                ln.AddValue("id", g.GroupId);
                if (!string.IsNullOrEmpty(g.SpecSignature)) ln.AddValue("sig", g.SpecSignature);
                ln.AddValue("tfName", g.LightTransformName);
                ln.AddValue("modId", g.ModuleId);
                ln.AddValue("agMask", (int)g.ActionGroupMask);
                if (g.LightModuleConfig != null)
                {
                    ConfigNode cfg = g.LightModuleConfig.CreateCopy();
                    cfg.name = "LT_CFG";
                    ln.AddNode(cfg);
                }
                for (int b = 0; b < g.Bindings.Count; b++)
                {
                    ConfigNode bn = ln.AddNode("BIND");
                    bn.AddValue("slot", g.Bindings[b].WeldSlotIndex);
                    if (!string.IsNullOrEmpty(g.Bindings[b].OrigLightName)) bn.AddValue("origLt", g.Bindings[b].OrigLightName);
                    if (!string.IsNullOrEmpty(g.Bindings[b].OrigLensMeshName)) bn.AddValue("origLens", g.Bindings[b].OrigLensMeshName);
                    if (!string.IsNullOrEmpty(g.Bindings[b].OrigFlareName)) bn.AddValue("origFlare", g.Bindings[b].OrigFlareName);
                }
            }

            var inv = CultureInfo.InvariantCulture;
            for (int i = 0; i < _nfeRtgGroups.Count; i++)
            {
                NfeRtgGroupRecord r = _nfeRtgGroups[i];
                ConfigNode rn = data.AddNode("NFE_RTG");
                rn.AddValue("res", r.ResourceName);
                rn.AddValue("bp", r.BasePower.ToString("R", inv));
                rn.AddValue("hl", r.HalfLife.ToString("R", inv));
                if (r.EasyMode) rn.AddValue("easy", true);
                rn.AddValue("cut", r.EasyModeCutoff.ToString("R", inv));
            }

            if (_absorbedRadConfig != null && !string.IsNullOrEmpty(_absorbedRadTypeName))
            {
                ConfigNode rc = _absorbedRadConfig.CreateCopy();
                rc.name = "ABSORBED_RAD";
                data.AddNode(rc);
            }

            if (_addedShRadCurveNode != null)
            {
                ConfigNode sc = _addedShRadCurveNode.CreateCopy();
                sc.name = "ADDED_SH_RAD_CURVE";
                data.AddNode(sc);
            }

            for (int i = 0; i < _absorbedScienceConfigs.Count; i++)
            {
                ConfigNode sc = _absorbedScienceConfigs[i].CreateCopy();
                sc.name = "ABSORBED_SCI";
                data.AddNode(sc);
            }

            for (int i = 0; i < _absorbedAntennaConfigs.Count; i++)
            {
                ConfigNode ac = _absorbedAntennaConfigs[i].CreateCopy();
                ac.name = "ABSORBED_ANT";
                data.AddNode(ac);
            }
        }

        private void CopyExtendedSubsystemsTo(ModuleBPNPWeld copy)
        {
            copy.addedLiftCoeff = addedLiftCoeff;
            copy.weldedCoLOffset = weldedCoLOffset;
            copy.hasWeldedCoL = hasWeldedCoL;
            copy.absorbedHasFuelJettison = absorbedHasFuelJettison;
            copy.absorbedJettisonResource = absorbedJettisonResource;
            copy.addedStockRadTransfer = addedStockRadTransfer;
            copy.addedStockRadEcRate = addedStockRadEcRate;
            copy.addedShRadConvArea = addedShRadConvArea;

            copy._baseLiftCaptured = _baseLiftCaptured;
            copy._baseLiftCoeff = _baseLiftCoeff;
            copy._baseCoLOffset = _baseCoLOffset;
            copy._baseOptOrigLiftCoeff = _baseOptOrigLiftCoeff;
            copy._baseOptOrigCoL = _baseOptOrigCoL;
            copy._baseRadCaptured = _baseRadCaptured;
            copy._baseStockRadTransfer = _baseStockRadTransfer;
            copy._baseStockRadEcRates = _baseStockRadEcRates != null ? (double[])_baseStockRadEcRates.Clone() : null;
            copy._baseShRadConvArea = _baseShRadConvArea;
            copy._baseShRadCurveKeys = _baseShRadCurveKeys != null ? (Keyframe[])_baseShRadCurveKeys.Clone() : null;

            copy._lightGroups.Clear();
            for (int i = 0; i < _lightGroups.Count; i++)
            {
                LightGroupRecord g = _lightGroups[i];
                var gc = new LightGroupRecord
                {
                    GroupId = g.GroupId,
                    SpecSignature = g.SpecSignature,
                    LightTransformName = g.LightTransformName,
                    ModuleId = g.ModuleId,
                    ActionGroupMask = g.ActionGroupMask,
                    LightModuleConfig = g.LightModuleConfig?.CreateCopy()
                };
                for (int b = 0; b < g.Bindings.Count; b++)
                {
                    gc.Bindings.Add(new LightSlotBinding
                    {
                        WeldSlotIndex = g.Bindings[b].WeldSlotIndex,
                        OrigLightName = g.Bindings[b].OrigLightName,
                        OrigLensMeshName = g.Bindings[b].OrigLensMeshName,
                        OrigFlareName = g.Bindings[b].OrigFlareName
                    });
                }
                copy._lightGroups.Add(gc);
            }

            copy._nfeRtgGroups.Clear();
            for (int i = 0; i < _nfeRtgGroups.Count; i++)
            {
                NfeRtgGroupRecord r = _nfeRtgGroups[i];
                copy._nfeRtgGroups.Add(new NfeRtgGroupRecord
                {
                    ResourceName = r.ResourceName,
                    BasePower = r.BasePower,
                    HalfLife = r.HalfLife,
                    EasyMode = r.EasyMode,
                    EasyModeCutoff = r.EasyModeCutoff
                });
            }

            copy._absorbedRadConfig = _absorbedRadConfig?.CreateCopy();
            copy._absorbedRadTypeName = _absorbedRadTypeName ?? string.Empty;
            copy._addedShRadCurveNode = _addedShRadCurveNode?.CreateCopy();

            copy._absorbedScienceConfigs.Clear();
            for (int i = 0; i < _absorbedScienceConfigs.Count; i++)
                copy._absorbedScienceConfigs.Add(_absorbedScienceConfigs[i].CreateCopy());

            copy._absorbedAntennaConfigs.Clear();
            for (int i = 0; i < _absorbedAntennaConfigs.Count; i++)
                copy._absorbedAntennaConfigs.Add(_absorbedAntennaConfigs[i].CreateCopy());

            copy._spawnedLights.Clear();
            copy._spawnedNfeRtgs.Clear();
            copy._spawnedScience.Clear();
            copy._spawnedAntennas.Clear();
            copy._spawnedRadModule = null;
            copy._spawnedFuelJettison = null;
        }

        #endregion

        #region Baseline Capture & Extraction During ExecuteWeld

        private void CaptureExtendedBaselines()
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();
            Part prefab = part.partInfo != null ? part.partInfo.partPrefab : null;

            if (!_baseLiftCaptured)
            {
                _baseLiftCaptured = true;
                _baseCoLOffset = prefab != null ? prefab.CoLOffset : part.CoLOffset;
                ModuleLiftingSurface prefLs = prefab != null ? prefab.FindModuleImplementing<ModuleLiftingSurface>() : null;
                ModuleLiftingSurface liveLs = part.FindModuleImplementing<ModuleLiftingSurface>();
                _baseLiftCoeff = prefLs != null ? prefLs.deflectionLiftCoeff : (liveLs != null ? liveLs.deflectionLiftCoeff : 0f);

                PartModule optMod = FindOptAeroProfileModule(part);
                PartModule prefOptMod = prefab != null ? FindOptAeroProfileModule(prefab) : null;
                PartModule srcOpt = prefOptMod ?? optMod;
                if (srcOpt != null && SoftInterop.OptOrigLiftCoeff != null)
                {
                    if (SoftInterop.OptOrigLiftCoeff.GetValue(srcOpt) is float ol && ol >= 0f)
                        _baseOptOrigLiftCoeff = ol;
                    float ox = (SoftInterop.OptOrigCoLX?.GetValue(srcOpt) is float x) ? x : 0f;
                    float oy = (SoftInterop.OptOrigCoLY?.GetValue(srcOpt) is float y) ? y : 0f;
                    float oz = (SoftInterop.OptOrigCoLZ?.GetValue(srcOpt) is float z) ? z : 0f;
                    _baseOptOrigCoL = new Vector3(ox, oy, oz);
                }
            }

            if (!_baseRadCaptured)
            {
                _baseRadCaptured = true;
                PartModule nativeShRad = FindNativeSystemHeatRadiator(prefab) ?? FindNativeSystemHeatRadiator(part);
                if (nativeShRad != null)
                {
                    if (SoftInterop.ShRadConvectiveArea != null && SoftInterop.ShRadConvectiveArea.GetValue(nativeShRad) is float ca)
                        _baseShRadConvArea = ca;
                    if (SoftInterop.ShRadTempCurve != null && SoftInterop.ShRadTempCurve.GetValue(nativeShRad) is FloatCurve fc && fc.Curve != null)
                        _baseShRadCurveKeys = fc.Curve.keys;
                }
                else
                {
                    ModuleActiveRadiator prefRad = prefab != null ? prefab.FindModuleImplementing<ModuleActiveRadiator>() : null;
                    ModuleActiveRadiator liveRad = part.FindModuleImplementing<ModuleActiveRadiator>();
                    ModuleActiveRadiator srcRad = prefRad ?? liveRad;
                    if (srcRad != null && !IsSystemHeatRadiatorModule(srcRad))
                    {
                        _baseStockRadTransfer = srcRad.maxEnergyTransfer;
                        if (srcRad.resHandler != null && srcRad.resHandler.inputResources != null)
                        {
                            int n = srcRad.resHandler.inputResources.Count;
                            _baseStockRadEcRates = new double[n];
                            for (int i = 0; i < n; i++)
                                _baseStockRadEcRates[i] = srcRad.resHandler.inputResources[i].rate;
                        }
                    }
                }
            }
        }

        private void CaptureExtendedSubsystemsFromBatch(List<Part> absorbedBfs)
        {
            ClearExtendedSubsystemData();
            addedLiftCoeff = 0f;
            weldedCoLOffset = _baseCoLOffset;
            hasWeldedCoL = false;
            absorbedHasFuelJettison = false;
            absorbedJettisonResource = string.Empty;
            addedStockRadTransfer = 0.0;
            addedStockRadEcRate = 0.0;
            addedShRadConvArea = 0f;

            if (part == null || absorbedBfs == null || absorbedBfs.Count == 0) return;
            SoftInterop.EnsureInitialized();

            // 1. Lifting-body / Static Wing lift & lift-weighted CoL aggregation
            ModuleLiftingSurface anchorLs = part.FindModuleImplementing<ModuleLiftingSurface>();
            PartModule anchorOpt = FindOptAeroProfileModule(part);
            bool useOptBaseline = anchorOpt != null && _baseOptOrigLiftCoeff >= 0f;
            float anchorLift = anchorLs != null ? (useOptBaseline ? _baseOptOrigLiftCoeff : _baseLiftCoeff) : 0f;
            Vector3 anchorCoL = useOptBaseline ? _baseOptOrigCoL : _baseCoLOffset;
            float liftSum = anchorLift;
            Vector3 weightedCoLSum = anchorCoL * anchorLift;
            float addedLift = 0f;

            // 2. Radiator aggregation trackers
            bool anchorHasNativeShRad = FindNativeSystemHeatRadiator(part) != null;
            bool anchorHasNativeStockRad = !anchorHasNativeShRad && FindNativeStockRadiator(part) != null;
            bool anchorHasNativeSh = SoftInterop.TryGetSystemHeatInfo(
                part, out _, out _, out string anchorShId, out _, out _, out _, out _, out PartModule anchorShMod) &&
                anchorShMod != null && !string.Equals(anchorShId, AbsorbedShModuleId, StringComparison.Ordinal);

            float sumShRadConvArea = 0f;
            var shRadCurves = new List<FloatCurve>(4);
            ConfigNode baseShRadCfg = null;
            double sumShRadEc = 0.0;

            double sumStockRadTransfer = 0.0;
            double sumStockRadEc = 0.0;
            bool anyCoreRad = false;
            bool allParentOnlyRad = true;

            bool anchorHasFuelJettison = part.FindModuleImplementing<ModuleFuelJettison>() != null;

            for (int i = 0; i < absorbedBfs.Count; i++)
            {
                Part p = absorbedBfs[i];
                if (p == null || p.Modules == null) continue;

                // 1a. Lifting Surface
                ModuleLiftingSurface pls = p.FindModuleImplementing<ModuleLiftingSurface>();
                if (pls != null && anchorLs != null)
                {
                    float pLift = pls.deflectionLiftCoeff;
                    PartModule pOpt = FindOptAeroProfileModule(p);
                    if (useOptBaseline && pOpt != null && SoftInterop.OptOrigLiftCoeff != null &&
                        SoftInterop.OptOrigLiftCoeff.GetValue(pOpt) is float pol && pol >= 0f)
                    {
                        pLift = pol;
                    }
                    if (pLift > 0f)
                    {
                        Vector3 pCoLLocal = part.transform.InverseTransformPoint(p.transform.TransformPoint(p.CoLOffset));
                        addedLift += pLift;
                        liftSum += pLift;
                        weightedCoLSum += pCoLLocal * pLift;
                    }
                }

                // 2a. Static Lights
                if (BPNPPartSafety.IsAbsorbableStaticLightPart(p, out _))
                    ExtractLightSpecsForPart(p, i);

                // 3a. NFE Decaying RTGs
                if (SoftInterop.TryGetNfeRtgInfo(p, out float bp, out float hl, out bool easy, out float cut, out string rtgRes, out _))
                    AccumulateNfeRtg(rtgRes, bp, hl, easy, cut);

                // 4a. Fixed / Static Radiators
                if (BPNPPartSafety.IsAbsorbableStaticRadiatorPart(p, out _))
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule pm = p.Modules[m];
                        if (pm == null) continue;
                        if (IsSystemHeatRadiatorModule(pm))
                        {
                            if (SoftInterop.ShRadConvectiveArea != null && SoftInterop.ShRadConvectiveArea.GetValue(pm) is float ca)
                                sumShRadConvArea += Mathf.Max(0f, ca);
                            if (SoftInterop.ShRadTempCurve != null && SoftInterop.ShRadTempCurve.GetValue(pm) is FloatCurve fc && fc.Curve != null)
                                shRadCurves.Add(fc);
                            if (pm is ModuleActiveRadiator ar && ar.resHandler != null && ar.resHandler.inputResources != null)
                            {
                                for (int r = 0; r < ar.resHandler.inputResources.Count; r++)
                                {
                                    ModuleResource mr = ar.resHandler.inputResources[r];
                                    if (mr != null && string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                                        sumShRadEc += Math.Max(0.0, mr.rate);
                                }
                            }
                            if (baseShRadCfg == null)
                                baseShRadCfg = SoftInterop.FindSourceModuleConfig(p, "ModuleSystemHeatRadiator");
                        }
                        else if (pm is ModuleActiveRadiator ar)
                        {
                            sumStockRadTransfer += Math.Max(0.0, ar.maxEnergyTransfer);
                            if (ar.isCoreRadiator) anyCoreRad = true;
                            if (!ar.parentCoolingOnly) allParentOnlyRad = false;
                            if (ar.resHandler != null && ar.resHandler.inputResources != null)
                            {
                                for (int r = 0; r < ar.resHandler.inputResources.Count; r++)
                                {
                                    ModuleResource mr = ar.resHandler.inputResources[r];
                                    if (mr != null && string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                                        sumStockRadEc += Math.Max(0.0, mr.rate);
                                }
                            }
                        }
                    }
                }

                // 5a. Static Science Sensors (unique experimentID already validated)
                if (BPNPPartSafety.IsAbsorbableStaticSciencePart(p, out _))
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        if (!(p.Modules[m] is ModuleScienceExperiment exp) || string.IsNullOrEmpty(exp.experimentID)) continue;
                        ConfigNode srcCfg = SoftInterop.FindSourceModuleConfig(p, "ModuleScienceExperiment", "experimentID", exp.experimentID);
                        if (srcCfg != null)
                        {
                            ConfigNode copy = srcCfg.CreateCopy();
                            copy.name = "MODULE";
                            copy.SetValue("name", "ModuleScienceExperiment", createIfNotFound: true);
                            copy.RemoveValues("fxModules");
                            _absorbedScienceConfigs.Add(copy);
                        }
                    }
                }

                // 6a. Static Non-Deployable Antennas
                if (BPNPPartSafety.IsAbsorbableStaticAntennaPart(p, out _))
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        if (!(p.Modules[m] is ModuleDataTransmitter ant)) continue;
                        ConfigNode srcCfg = SoftInterop.FindSourceModuleConfig(p, "ModuleDataTransmitter");
                        if (srcCfg != null)
                        {
                            ConfigNode copy = srcCfg.CreateCopy();
                            copy.name = "MODULE";
                            copy.SetValue("name", "ModuleDataTransmitter", createIfNotFound: true);
                            copy.RemoveValues("DeployFxModules");
                            copy.RemoveValues("ProgressFxModules");
                            _absorbedAntennaConfigs.Add(copy);
                        }
                    }
                }

                // 7a. Ore Tank ModuleFuelJettison
                if (!anchorHasFuelJettison && !absorbedHasFuelJettison)
                {
                    ModuleFuelJettison fj = p.FindModuleImplementing<ModuleFuelJettison>();
                    if (fj != null)
                    {
                        absorbedHasFuelJettison = true;
                        absorbedJettisonResource = fj.ResourceName ?? string.Empty;
                    }
                }
            }

            if (addedLift > 1e-4f && anchorLs != null)
            {
                addedLiftCoeff = addedLift;
                weldedCoLOffset = liftSum > 1e-5f ? (weightedCoLSum / liftSum) : anchorCoL;
                hasWeldedCoL = true;
            }

            // Finalize absorbed Fixed Radiator config / native delta
            var inv = CultureInfo.InvariantCulture;
            if (shRadCurves.Count > 0 || sumShRadConvArea > 1e-4f)
            {
                FloatCurve summedCurve = SumFloatCurves(shRadCurves);
                if (anchorHasNativeShRad)
                {
                    addedShRadConvArea = sumShRadConvArea;
                    if (summedCurve != null)
                    {
                        _addedShRadCurveNode = new ConfigNode("ADDED_SH_RAD_CURVE");
                        summedCurve.Save(_addedShRadCurveNode);
                    }
                }
                else
                {
                    ConfigNode cfg = baseShRadCfg != null ? baseShRadCfg.CreateCopy() : new ConfigNode("MODULE");
                    cfg.name = "MODULE";
                    cfg.SetValue("name", "ModuleSystemHeatRadiator", createIfNotFound: true);
                    cfg.SetValue("moduleID", AbsorbedShRadModuleId, createIfNotFound: true);
                    cfg.SetValue("systemHeatModuleID", anchorHasNativeSh ? anchorShId : AbsorbedShModuleId, createIfNotFound: true);
                    cfg.SetValue("scalarModuleID", string.Empty, createIfNotFound: true); // No color animator on foreign host
                    cfg.SetValue("convectiveArea", sumShRadConvArea.ToString("R", inv), createIfNotFound: true);
                    cfg.RemoveNodes("temperatureCurve");
                    if (summedCurve != null)
                    {
                        ConfigNode tc = cfg.AddNode("temperatureCurve");
                        summedCurve.Save(tc);
                    }
                    cfg.RemoveNodes("RESOURCE");
                    if (sumShRadEc > 1e-6)
                    {
                        ConfigNode rc = cfg.AddNode("RESOURCE");
                        rc.AddValue("name", "ElectricCharge");
                        rc.AddValue("rate", sumShRadEc.ToString("R", inv));
                    }
                    _absorbedRadConfig = cfg;
                    _absorbedRadTypeName = "ModuleSystemHeatRadiator";
                }
            }
            else if (sumStockRadTransfer > 1e-3)
            {
                if (anchorHasNativeStockRad)
                {
                    addedStockRadTransfer = sumStockRadTransfer;
                    addedStockRadEcRate = sumStockRadEc;
                }
                else
                {
                    var cfg = new ConfigNode("MODULE");
                    cfg.AddValue("name", "ModuleActiveRadiator");
                    cfg.AddValue("maxEnergyTransfer", sumStockRadTransfer.ToString("R", inv));
                    cfg.AddValue("isCoreRadiator", anyCoreRad);
                    cfg.AddValue("parentCoolingOnly", allParentOnlyRad);
                    if (sumStockRadEc > 1e-6)
                    {
                        ConfigNode rc = cfg.AddNode("RESOURCE");
                        rc.AddValue("name", "ElectricCharge");
                        rc.AddValue("rate", sumStockRadEc.ToString("R", inv));
                    }
                    _absorbedRadConfig = cfg;
                    _absorbedRadTypeName = "ModuleActiveRadiator";
                }
            }
        }

        private void ExtractLightSpecsForPart(Part srcPart, int weldSlotIdx)
        {
            if (srcPart == null || srcPart.Modules == null) return;
            var inv = CultureInfo.InvariantCulture;

            for (int m = 0; m < srcPart.Modules.Count; m++)
            {
                if (!(srcPart.Modules[m] is ModuleLight ml)) continue;

                string origLt = ml.lightName ?? string.Empty;
                string origLens = ml.lightMeshRendererName ?? string.Empty;
                string origFlare = ml.flareRendererName ?? string.Empty;
                KSPActionGroup agMask = KSPActionGroup.Light;
                BaseAction toggleAct = ml.Actions != null ? ml.Actions["ToggleLightAction"] : null;
                if (toggleAct != null) agMask = toggleAct.actionGroup;

                string sig = string.Format(inv, "{0:F2}|{1:F2}|{2:F2}|{3}|{4}|{5:F2}|{6}|{7}|{8}",
                    ml.lightR, ml.lightG, ml.lightB,
                    ml.castLight ? 1 : 0, ml.canBlink ? 1 : 0, ml.blinkRate,
                    ml.isOn ? 1 : 0, ml.useResources ? 1 : 0, ml.resourceName ?? "ElectricCharge");

                LightGroupRecord target = null;
                for (int g = 0; g < _lightGroups.Count; g++)
                {
                    if (string.Equals(_lightGroups[g].SpecSignature, sig, StringComparison.Ordinal))
                    {
                        target = _lightGroups[g];
                        break;
                    }
                }

                if (target != null)
                {
                    target.ActionGroupMask |= agMask;
                    float curRate = ParseFloat(target.LightModuleConfig, "resourceAmount", 0f);
                    target.LightModuleConfig.SetValue("resourceAmount", (curRate + ml.resourceAmount).ToString("R", inv), createIfNotFound: true);
                    target.Bindings.Add(new LightSlotBinding
                    {
                        WeldSlotIndex = weldSlotIdx,
                        OrigLightName = origLt,
                        OrigLensMeshName = origLens,
                        OrigFlareName = origFlare
                    });
                    continue;
                }

                int gid = _lightGroups.Count;
                string nsTf = AbsorbedLightPrefix + gid;
                string modId = AbsorbedLightModPrefix + gid;
                var cfg = new ConfigNode("MODULE");
                cfg.AddValue("name", "ModuleLight");
                cfg.AddValue("moduleID", modId);
                cfg.AddValue("lightName", nsTf);
                cfg.AddValue("isOn", ml.isOn);
                cfg.AddValue("useResources", ml.useResources);
                cfg.AddValue("resourceName", ml.resourceName ?? "ElectricCharge");
                cfg.AddValue("resourceAmount", ml.resourceAmount.ToString("R", inv));
                cfg.AddValue("useAnimationDim", false);
                cfg.AddValue("useAutoDim", ml.useAutoDim);
                cfg.AddValue("lightBrightenSpeed", ml.lightBrightenSpeed.ToString("R", inv));
                cfg.AddValue("lightDimSpeed", ml.lightDimSpeed.ToString("R", inv));
                cfg.AddValue("lightR", ml.lightR.ToString("R", inv));
                cfg.AddValue("lightG", ml.lightG.ToString("R", inv));
                cfg.AddValue("lightB", ml.lightB.ToString("R", inv));
                cfg.AddValue("castLight", ml.castLight);
                cfg.AddValue("canBlink", ml.canBlink);
                cfg.AddValue("isBlinking", ml.isBlinking);
                cfg.AddValue("blinkRate", ml.blinkRate.ToString("R", inv));
                cfg.AddValue("disableColorPicker", ml.disableColorPicker);

                var grp = new LightGroupRecord
                {
                    GroupId = gid,
                    SpecSignature = sig,
                    LightTransformName = nsTf,
                    ModuleId = modId,
                    ActionGroupMask = agMask,
                    LightModuleConfig = cfg
                };
                grp.Bindings.Add(new LightSlotBinding
                {
                    WeldSlotIndex = weldSlotIdx,
                    OrigLightName = origLt,
                    OrigLensMeshName = origLens,
                    OrigFlareName = origFlare
                });
                _lightGroups.Add(grp);
            }
        }

        private void AccumulateNfeRtg(string res, float basePower, float halfLife, bool easyMode, float cutoff)
        {
            for (int i = 0; i < _nfeRtgGroups.Count; i++)
            {
                NfeRtgGroupRecord g = _nfeRtgGroups[i];
                if (string.Equals(g.ResourceName, res, StringComparison.Ordinal) &&
                    Mathf.Abs(g.HalfLife - halfLife) < 0.01f &&
                    g.EasyMode == easyMode &&
                    Mathf.Abs(g.EasyModeCutoff - cutoff) < 0.005f)
                {
                    g.BasePower += basePower;
                    return;
                }
            }
            _nfeRtgGroups.Add(new NfeRtgGroupRecord
            {
                ResourceName = string.IsNullOrEmpty(res) ? "ElectricCharge" : res,
                BasePower = basePower,
                HalfLife = halfLife,
                EasyMode = easyMode,
                EasyModeCutoff = cutoff
            });
        }

        #endregion

        #region Runtime Attach, Geometry Binding, Lift/Rad Application & Cleanup

        private void ApplyExtendedSlotBindings(int slotIdx, Transform slotTf)
        {
            if (slotTf == null || _lightGroups.Count == 0) return;

            for (int g = 0; g < _lightGroups.Count; g++)
            {
                LightGroupRecord grp = _lightGroups[g];
                for (int b = 0; b < grp.Bindings.Count; b++)
                {
                    if (grp.Bindings[b].WeldSlotIndex != slotIdx) continue;
                    string origName = grp.Bindings[b].OrigLightName;
                    Light[] lts = slotTf.GetComponentsInChildren<Light>(true);
                    for (int k = 0; k < lts.Length; k++)
                    {
                        if (lts[k] == null) continue;
                        if (string.IsNullOrEmpty(origName) || string.Equals(lts[k].gameObject.name, origName, StringComparison.Ordinal))
                            lts[k].gameObject.name = grp.LightTransformName;
                    }
                }
            }
        }

        private void EnsureExtendedModulesAttached(bool startImmediatelyInEditor)
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            // 1. Dynamic ModuleLight groups
            if (_lightGroups.Count > 0)
            {
                _spawnedLights.Clear();
                ModuleLight[] existing = part.GetComponents<ModuleLight>();
                for (int i = 0; i < _lightGroups.Count; i++)
                {
                    LightGroupRecord grp = _lightGroups[i];
                    if (grp.LightModuleConfig == null) continue;
                    ModuleLight found = null;
                    for (int e = 0; e < existing.Length; e++)
                    {
                        if (existing[e] != null && string.Equals(existing[e].lightName, grp.LightTransformName, StringComparison.Ordinal))
                        {
                            found = existing[e];
                            break;
                        }
                    }
                    if (found == null)
                    {
                        ConfigNode cfg = grp.LightModuleConfig.CreateCopy();
                        cfg.name = "MODULE";
                        cfg.SetValue("name", "ModuleLight", createIfNotFound: true);
                        cfg.SetValue("lightName", grp.LightTransformName, createIfNotFound: true);
                        try
                        {
                            found = part.AddModule(cfg, forceAwake: true) as ModuleLight;
                            if (found != null)
                            {
                                if (found.lights == null) found.lights = new List<Light>();
                                if (found.brightnessLevels == null) found.brightnessLevels = new List<float>();
                                BaseAction ta = found.Actions != null ? found.Actions["ToggleLightAction"] : null;
                                if (ta != null) ta.actionGroup = grp.ActionGroupMask;
                                if (startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                                {
                                    found.OnStart(StartState.Editor);
                                    found.OnStartFinished(StartState.Editor);
                                }
                            }
                        }
                        catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed ModuleLight attach warning: " + ex.Message); }
                    }
                    if (found != null) _spawnedLights.Add(found);
                }
            }

            // 2. Dynamic NFE ModuleRadioisotopeGenerator
            if (_nfeRtgGroups.Count > 0 && SoftInterop.NfeRtgType != null)
            {
                _spawnedNfeRtgs.Clear();
                var inv = CultureInfo.InvariantCulture;
                var existing = new List<PartModule>(2);
                if (part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                        if (part.Modules[i] != null && SoftInterop.NfeRtgType.IsAssignableFrom(part.Modules[i].GetType()))
                            existing.Add(part.Modules[i]);
                }

                for (int i = 0; i < _nfeRtgGroups.Count; i++)
                {
                    NfeRtgGroupRecord grp = _nfeRtgGroups[i];
                    if (i < existing.Count)
                    {
                        _spawnedNfeRtgs.Add(existing[i]);
                        continue;
                    }
                    var cfg = new ConfigNode("MODULE");
                    cfg.AddValue("name", "ModuleRadioisotopeGenerator");
                    cfg.AddValue("BasePower", grp.BasePower.ToString("R", inv));
                    cfg.AddValue("HalfLife", grp.HalfLife.ToString("R", inv));
                    cfg.AddValue("EasyMode", grp.EasyMode);
                    cfg.AddValue("EasyModeCutoff", grp.EasyModeCutoff.ToString("R", inv));
                    cfg.AddValue("GeneratedResource", grp.ResourceName);
                    try
                    {
                        PartModule added = part.AddModule(cfg, forceAwake: true);
                        if (added != null)
                        {
                            if (startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                                SoftInterop.NfeRtgStart?.Invoke(added, null);
                            _spawnedNfeRtgs.Add(added);
                        }
                    }
                    catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed NFE RTG attach warning: " + ex.Message); }
                }
            }

            // 3. Dynamic Fixed Radiator (Stock or SystemHeat)
            if (_absorbedRadConfig != null && !string.IsNullOrEmpty(_absorbedRadTypeName))
            {
                bool isShRad = string.Equals(_absorbedRadTypeName, "ModuleSystemHeatRadiator", StringComparison.Ordinal);
                PartModule foundRad = _spawnedRadModule;
                if (foundRad == null && part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        PartModule pm = part.Modules[i];
                        if (pm == null) continue;
                        if (isShRad && IsOwnedShRadiatorModule(pm)) { foundRad = pm; break; }
                        if (!isShRad && pm is ModuleActiveRadiator && !IsSystemHeatRadiatorModule(pm) && FindNativeStockRadiator(part.partInfo?.partPrefab) == null)
                        {
                            foundRad = pm;
                            break;
                        }
                    }
                }
                if (foundRad == null && (!isShRad || SoftInterop.SystemHeatRadiatorType != null))
                {
                    ConfigNode cfg = _absorbedRadConfig.CreateCopy();
                    cfg.name = "MODULE";
                    try
                    {
                        foundRad = part.AddModule(cfg, forceAwake: true);
                        if (foundRad != null && startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                        {
                            if (isShRad) SoftInterop.ShRadStart?.Invoke(foundRad, null);
                            else foundRad.OnStart(StartState.Editor);
                        }
                    }
                    catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed Radiator attach warning: " + ex.Message); }
                }
                _spawnedRadModule = foundRad;
            }

            // 4. Dynamic Unique Science Sensors
            if (_absorbedScienceConfigs.Count > 0)
            {
                _spawnedScience.Clear();
                ModuleScienceExperiment[] existing = part.GetComponents<ModuleScienceExperiment>();
                for (int i = 0; i < _absorbedScienceConfigs.Count; i++)
                {
                    string expId = _absorbedScienceConfigs[i].GetValue("experimentID");
                    if (string.IsNullOrEmpty(expId)) continue;
                    ModuleScienceExperiment found = null;
                    for (int e = 0; e < existing.Length; e++)
                    {
                        if (existing[e] != null && string.Equals(existing[e].experimentID, expId, StringComparison.Ordinal))
                        {
                            found = existing[e];
                            break;
                        }
                    }
                    if (found == null)
                    {
                        ConfigNode cfg = _absorbedScienceConfigs[i].CreateCopy();
                        cfg.name = "MODULE";
                        try
                        {
                            found = part.AddModule(cfg, forceAwake: true) as ModuleScienceExperiment;
                            if (found != null && startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                                found.OnStart(StartState.Editor);
                        }
                        catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed Science attach warning: " + ex.Message); }
                    }
                    if (found != null) _spawnedScience.Add(found);
                }
            }

            // 5. Dynamic Static Antennas
            if (_absorbedAntennaConfigs.Count > 0)
            {
                _spawnedAntennas.Clear();
                int nativeCount = part.partInfo?.partPrefab != null
                    ? part.partInfo.partPrefab.GetComponents<ModuleDataTransmitter>().Length
                    : 0;
                ModuleDataTransmitter[] existing = part.GetComponents<ModuleDataTransmitter>();
                int curExtra = Math.Max(0, existing.Length - nativeCount);
                for (int i = 0; i < curExtra && i < _absorbedAntennaConfigs.Count; i++)
                    _spawnedAntennas.Add(existing[nativeCount + i]);

                for (int i = curExtra; i < _absorbedAntennaConfigs.Count; i++)
                {
                    ConfigNode cfg = _absorbedAntennaConfigs[i].CreateCopy();
                    cfg.name = "MODULE";
                    try
                    {
                        var added = part.AddModule(cfg, forceAwake: true) as ModuleDataTransmitter;
                        if (added != null)
                        {
                            if (startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                                added.OnStart(StartState.Editor);
                            _spawnedAntennas.Add(added);
                        }
                    }
                    catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed Antenna attach warning: " + ex.Message); }
                }
            }

            // 6. Dynamic Ore Tank ModuleFuelJettison
            if (absorbedHasFuelJettison && part.FindModuleImplementing<ModuleFuelJettison>() == null)
            {
                var cfg = new ConfigNode("MODULE");
                cfg.AddValue("name", "ModuleFuelJettison");
                if (!string.IsNullOrEmpty(absorbedJettisonResource))
                    cfg.AddValue("ResourceName", absorbedJettisonResource);
                try
                {
                    _spawnedFuelJettison = part.AddModule(cfg, forceAwake: true) as ModuleFuelJettison;
                    if (_spawnedFuelJettison != null && startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                        _spawnedFuelJettison.OnStart(StartState.Editor);
                }
                catch (Exception ex) { Debug.LogWarning("[BestPartIsNoPart] Absorbed FuelJettison attach warning: " + ex.Message); }
            }
        }

        private void ApplyExtendedLiftAndRadiatorBonuses()
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            // 1. Lifting surface deflectionLiftCoeff + lift-weighted CoLOffset (+ OPTAeroProfile sync)
            if (_baseLiftCaptured)
            {
                ModuleLiftingSurface ls = part.FindModuleImplementing<ModuleLiftingSurface>();
                PartModule opt = FindOptAeroProfileModule(part);
                if (ls != null)
                {
                    if (opt != null && _baseOptOrigLiftCoeff >= 0f && SoftInterop.OptOrigLiftCoeff != null)
                    {
                        float targetOrig = _baseOptOrigLiftCoeff + (IsWelded ? addedLiftCoeff : 0f);
                        Vector3 targetCoL = (IsWelded && hasWeldedCoL) ? weldedCoLOffset : _baseOptOrigCoL;
                        SoftInterop.OptOrigLiftCoeff.SetValue(opt, targetOrig);
                        SoftInterop.OptOrigCoLX?.SetValue(opt, targetCoL.x);
                        SoftInterop.OptOrigCoLY?.SetValue(opt, targetCoL.y);
                        SoftInterop.OptOrigCoLZ?.SetValue(opt, targetCoL.z);
                        try { SoftInterop.OptApplyProfile?.Invoke(opt, new object[] { false }); } catch { }
                    }
                    else
                    {
                        ls.deflectionLiftCoeff = _baseLiftCoeff + (IsWelded ? addedLiftCoeff : 0f);
                        if (IsWelded && hasWeldedCoL) part.CoLOffset = weldedCoLOffset;
                        else if (!IsWelded) part.CoLOffset = _baseCoLOffset;
                    }
                }
            }

            // 2. Native Anchor Radiator bonus (when Anchor already carried a radiator)
            if (_baseRadCaptured)
            {
                PartModule nativeShRad = FindNativeSystemHeatRadiator(part);
                if (nativeShRad != null && _baseShRadCurveKeys != null)
                {
                    float targetConv = _baseShRadConvArea + (IsWelded ? addedShRadConvArea : 0f);
                    SoftInterop.ShRadConvectiveArea?.SetValue(nativeShRad, targetConv);
                    var baseFc = new FloatCurve();
                    for (int k = 0; k < _baseShRadCurveKeys.Length; k++)
                    {
                        Keyframe kf = _baseShRadCurveKeys[k];
                        baseFc.Add(kf.time, kf.value, kf.inTangent, kf.outTangent);
                    }
                    if (IsWelded && _addedShRadCurveNode != null)
                    {
                        var addFc = new FloatCurve();
                        addFc.Load(_addedShRadCurveNode);
                        FloatCurve combined = SumFloatCurves(new List<FloatCurve> { baseFc, addFc });
                        if (combined != null) SoftInterop.ShRadTempCurve?.SetValue(nativeShRad, combined);
                    }
                    else
                    {
                        SoftInterop.ShRadTempCurve?.SetValue(nativeShRad, baseFc);
                    }
                }
                else
                {
                    ModuleActiveRadiator nativeStockRad = FindNativeStockRadiator(part);
                    if (nativeStockRad != null && _baseStockRadTransfer > 0.0)
                    {
                        nativeStockRad.maxEnergyTransfer = _baseStockRadTransfer + (IsWelded ? addedStockRadTransfer : 0.0);
                        if (nativeStockRad.resHandler != null && nativeStockRad.resHandler.inputResources != null && _baseStockRadEcRates != null)
                        {
                            for (int r = 0; r < nativeStockRad.resHandler.inputResources.Count && r < _baseStockRadEcRates.Length; r++)
                            {
                                ModuleResource mr = nativeStockRad.resHandler.inputResources[r];
                                if (mr != null && string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                                    mr.rate = _baseStockRadEcRates[r] + (IsWelded ? addedStockRadEcRate : 0.0);
                            }
                        }
                    }
                }
            }
        }

        private void RefreshAbsorbedLightModules()
        {
            if (part == null || _lightGroups.Count == 0 || _spawnedLights.Count == 0) return;
            SoftInterop.EnsureInitialized();

            for (int g = 0; g < _lightGroups.Count; g++)
            {
                LightGroupRecord grp = _lightGroups[g];
                ModuleLight ml = null;
                for (int i = 0; i < _spawnedLights.Count; i++)
                {
                    if (_spawnedLights[i] != null && string.Equals(_spawnedLights[i].lightName, grp.LightTransformName, StringComparison.Ordinal))
                    {
                        ml = _spawnedLights[i];
                        break;
                    }
                }
                if (ml == null) continue;

                // Bind group's Light components (capped at 4 active realtime lights for GPU performance!)
                List<Light> found = part.FindModelComponents<Light>(grp.LightTransformName);
                int foundCount = found != null ? found.Count : 0;
                if (ml.lights == null) ml.lights = new List<Light>(foundCount); else ml.lights.Clear();
                if (ml.brightnessLevels == null) ml.brightnessLevels = new List<float>(foundCount); else ml.brightnessLevels.Clear();

                const int cap = 4;
                for (int k = 0; k < foundCount; k++)
                {
                    Light l = found[k];
                    if (l == null) continue;
                    bool allowRt = foundCount <= cap || ((k * cap) / foundCount != ((k - 1) * cap) / foundCount) || k == 0;
                    if (allowRt)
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

                // Bind shared emissive lens & flare materials across all slots in this light group
                MeshRenderer primaryLens = null;
                Renderer primaryFlare = null;
                for (int b = 0; b < grp.Bindings.Count; b++)
                {
                    int sIdx = grp.Bindings[b].WeldSlotIndex;
                    if (sIdx < 0 || sIdx >= _slotRoots.Count || _slotRoots[sIdx] == null) continue;
                    Transform slot = _slotRoots[sIdx];

                    if (!string.IsNullOrEmpty(grp.Bindings[b].OrigLensMeshName))
                    {
                        Transform lt = ClusterGeometryBuilder.FindChildRecursive(slot, grp.Bindings[b].OrigLensMeshName);
                        var mr = lt != null ? lt.GetComponent<MeshRenderer>() : null;
                        if (mr != null)
                        {
                            if (primaryLens == null)
                            {
                                primaryLens = mr;
                                SoftInterop.LightMeshRendererField?.SetValue(ml, primaryLens);
                            }
                            else
                            {
                                mr.sharedMaterial = primaryLens.material;
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(grp.Bindings[b].OrigFlareName))
                    {
                        Transform ft = ClusterGeometryBuilder.FindChildRecursive(slot, grp.Bindings[b].OrigFlareName);
                        var fr = ft != null ? ft.GetComponent<Renderer>() : null;
                        if (fr != null)
                        {
                            if (primaryFlare == null)
                            {
                                primaryFlare = fr;
                                SoftInterop.LightFlareRendererField?.SetValue(ml, primaryFlare);
                            }
                            else
                            {
                                fr.sharedMaterial = primaryFlare.material;
                            }
                        }
                    }
                }

                try { ml.SetLightState(ml.isOn, false); } catch { }
            }
        }

        private HashSet<Renderer> CollectAbsorbedDynamicLightRenderers()
        {
            if (_lightGroups.Count == 0 || _slotRoots.Count == 0) return null;
            HashSet<Renderer> excluded = null;
            for (int g = 0; g < _lightGroups.Count; g++)
            {
                LightGroupRecord grp = _lightGroups[g];
                for (int b = 0; b < grp.Bindings.Count; b++)
                {
                    int sIdx = grp.Bindings[b].WeldSlotIndex;
                    if (sIdx < 0 || sIdx >= _slotRoots.Count || _slotRoots[sIdx] == null) continue;
                    Transform slot = _slotRoots[sIdx];
                    if (!string.IsNullOrEmpty(grp.Bindings[b].OrigLensMeshName))
                    {
                        Transform lt = ClusterGeometryBuilder.FindChildRecursive(slot, grp.Bindings[b].OrigLensMeshName);
                        var r = lt != null ? lt.GetComponent<Renderer>() : null;
                        if (r != null) { if (excluded == null) excluded = new HashSet<Renderer>(); excluded.Add(r); }
                    }
                    if (!string.IsNullOrEmpty(grp.Bindings[b].OrigFlareName))
                    {
                        Transform ft = ClusterGeometryBuilder.FindChildRecursive(slot, grp.Bindings[b].OrigFlareName);
                        var r = ft != null ? ft.GetComponent<Renderer>() : null;
                        if (r != null) { if (excluded == null) excluded = new HashSet<Renderer>(); excluded.Add(r); }
                    }
                }
            }
            return excluded;
        }

        private void SyncLiveExtendedModulesToRecords()
        {
            if (part == null || _lightGroups.Count == 0) return;
            var inv = CultureInfo.InvariantCulture;
            ModuleLight[] allLights = part.GetComponents<ModuleLight>();
            for (int i = 0; i < _lightGroups.Count; i++)
            {
                LightGroupRecord grp = _lightGroups[i];
                if (grp.LightModuleConfig == null) continue;
                for (int k = 0; k < allLights.Length; k++)
                {
                    ModuleLight ml = allLights[k];
                    if (ml == null || !string.Equals(ml.lightName, grp.LightTransformName, StringComparison.Ordinal)) continue;
                    grp.LightModuleConfig.SetValue("isOn", ml.isOn.ToString(), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("lightR", ml.lightR.ToString("R", inv), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("lightG", ml.lightG.ToString("R", inv), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("lightB", ml.lightB.ToString("R", inv), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("isBlinking", ml.isBlinking.ToString(), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("blinkRate", ml.blinkRate.ToString("R", inv), createIfNotFound: true);
                    grp.LightModuleConfig.SetValue("castLight", ml.castLight.ToString(), createIfNotFound: true);
                    BaseAction ta = ml.Actions != null ? ml.Actions["ToggleLightAction"] : null;
                    if (ta != null) grp.ActionGroupMask = ta.actionGroup;
                    break;
                }
            }
        }

        private void RemoveSpawnedExtendedModules()
        {
            if (part == null)
            {
                _spawnedLights.Clear();
                _spawnedNfeRtgs.Clear();
                _spawnedScience.Clear();
                _spawnedAntennas.Clear();
                _spawnedRadModule = null;
                _spawnedFuelJettison = null;
                return;
            }

            // Lights
            ModuleLight[] allLights = part.GetComponents<ModuleLight>();
            for (int i = 0; i < allLights.Length; i++)
            {
                ModuleLight ml = allLights[i];
                if (ml == null) continue;
                if (_spawnedLights.Contains(ml) || (!string.IsNullOrEmpty(ml.lightName) && ml.lightName.StartsWith(AbsorbedLightPrefix, StringComparison.Ordinal)))
                    SafeRemoveModule(ml);
            }
            _spawnedLights.Clear();

            // NFE RTGs
            for (int i = 0; i < _spawnedNfeRtgs.Count; i++)
                SafeRemoveModule(_spawnedNfeRtgs[i]);
            _spawnedNfeRtgs.Clear();

            // Fixed Radiator
            if (_spawnedRadModule != null)
            {
                SafeRemoveModule(_spawnedRadModule);
                _spawnedRadModule = null;
            }
            else if (part.Modules != null)
            {
                for (int i = part.Modules.Count - 1; i >= 0; i--)
                {
                    if (IsOwnedShRadiatorModule(part.Modules[i]))
                        SafeRemoveModule(part.Modules[i]);
                }
            }

            // Science Sensors
            for (int i = 0; i < _spawnedScience.Count; i++)
                SafeRemoveModule(_spawnedScience[i]);
            _spawnedScience.Clear();

            // Static Antennas
            for (int i = 0; i < _spawnedAntennas.Count; i++)
                SafeRemoveModule(_spawnedAntennas[i]);
            _spawnedAntennas.Clear();

            // Fuel Jettison
            if (_spawnedFuelJettison != null)
            {
                SafeRemoveModule(_spawnedFuelJettison);
                _spawnedFuelJettison = null;
            }
        }

        private void SafeRemoveModule(PartModule pm)
        {
            if (pm == null || part == null) return;
            try { part.RemoveModule(pm); }
            catch { UnityEngine.Object.Destroy(pm); }
        }

        private void AppendExtendedStatusSegments(List<string> segs)
        {
            if (HasAbsorbedLift) segs.Add($"Lift +{addedLiftCoeff:F2}");
            if (HasAbsorbedLights) segs.Add($"Lights ({_lightGroups.Count} grp)");
            if (HasAbsorbedRadiators) segs.Add("Radiator");
            if (HasAbsorbedNfeRtg)
            {
                float sumP = 0f;
                for (int i = 0; i < _nfeRtgGroups.Count; i++) sumP += _nfeRtgGroups[i].BasePower;
                segs.Add($"RTG +{sumP:F1} EC/s");
            }
            if (HasAbsorbedScience) segs.Add($"Sci ({_absorbedScienceConfigs.Count})");
            if (HasAbsorbedAntennas) segs.Add($"Ant ({_absorbedAntennaConfigs.Count})");
        }

        #endregion

        #region Small Reflection & Curve Utilities

        private static PartModule FindOptAeroProfileModule(Part p)
        {
            if (p == null || p.Modules == null || SoftInterop.OptAeroProfileType == null) return null;
            for (int i = 0; i < p.Modules.Count; i++)
                if (p.Modules[i] != null && SoftInterop.OptAeroProfileType.IsAssignableFrom(p.Modules[i].GetType()))
                    return p.Modules[i];
            return null;
        }

        private static bool IsSystemHeatRadiatorModule(PartModule pm)
        {
            if (pm == null) return false;
            if (SoftInterop.SystemHeatRadiatorType != null && SoftInterop.SystemHeatRadiatorType.IsAssignableFrom(pm.GetType()))
                return true;
            return string.Equals(pm.GetType().Name, "ModuleSystemHeatRadiator", StringComparison.Ordinal);
        }

        private static bool IsOwnedShRadiatorModule(PartModule pm)
        {
            if (!IsSystemHeatRadiatorModule(pm) || SoftInterop.ShRadModuleId == null) return false;
            return string.Equals(SoftInterop.ShRadModuleId.GetValue(pm) as string, AbsorbedShRadModuleId, StringComparison.Ordinal);
        }

        private static PartModule FindNativeSystemHeatRadiator(Part p)
        {
            if (p == null || p.Modules == null) return null;
            for (int i = 0; i < p.Modules.Count; i++)
            {
                PartModule pm = p.Modules[i];
                if (IsSystemHeatRadiatorModule(pm) && !IsOwnedShRadiatorModule(pm))
                    return pm;
            }
            return null;
        }

        private static ModuleActiveRadiator FindNativeStockRadiator(Part p)
        {
            if (p == null || p.Modules == null) return null;
            for (int i = 0; i < p.Modules.Count; i++)
            {
                if (p.Modules[i] is ModuleActiveRadiator ar && !IsSystemHeatRadiatorModule(ar))
                    return ar;
            }
            return null;
        }

        private static FloatCurve SumFloatCurves(List<FloatCurve> curves)
        {
            if (curves == null || curves.Count == 0) return null;
            if (curves.Count == 1)
            {
                var single = new FloatCurve();
                if (curves[0].Curve != null)
                {
                    Keyframe[] ks = curves[0].Curve.keys;
                    for (int i = 0; i < ks.Length; i++) single.Add(ks[i].time, ks[i].value, ks[i].inTangent, ks[i].outTangent);
                }
                return single;
            }

            // Collect union of all distinct knot X coordinates and evaluate pointwise sum
            var xs = new List<float>(16);
            for (int c = 0; c < curves.Count; c++)
            {
                if (curves[c]?.Curve == null) continue;
                Keyframe[] ks = curves[c].Curve.keys;
                for (int k = 0; k < ks.Length; k++)
                {
                    float t = ks[k].time;
                    bool dup = false;
                    for (int j = 0; j < xs.Count; j++)
                        if (Mathf.Abs(xs[j] - t) < 0.01f) { dup = true; break; }
                    if (!dup) xs.Add(t);
                }
            }
            xs.Sort();

            var result = new FloatCurve();
            for (int i = 0; i < xs.Count; i++)
            {
                float x = xs[i];
                float ySum = 0f;
                for (int c = 0; c < curves.Count; c++)
                    if (curves[c] != null) ySum += curves[c].Evaluate(x);
                result.Add(x, ySum);
            }
            return result;
        }

        #endregion
    }
}
