using System;
using System.Collections.Generic;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// Runtime Dynamic Multi-Select Part Weld PartModule for BestPartIsNoPart.
    /// Consolidates arbitrary connected structural parts, fuel tanks, and batteries into 1 Anchor Part
    /// without restarting KSP or generating static .cfg files:
    ///   - Exact dry mass, wet/dry cost, mass-weighted CoMOffset, and merged PartResources
    ///   - Preserves external child parts (stack + surface) and open external AttachNodes across .craft & Flight
    ///   - Preserves TweakScale, ModulePartVariants, and B9PartSwitch visual state on absorbed parts
    ///   - 100% reversible VAB Unweld restoring every original part, resource, and attachment
    ///   - Zero per-frame CPU cost in Flight (enabled = false, 0.000 ms, 0 B GC)
    /// </summary>
    public sealed partial class ModuleBPNPWeld : PartModule, IPartMassModifier, IPartCostModifier, IModuleInfo, ITorqueProvider, IBPNPInteropTarget
    {
        public const string SyntheticNodePrefix = "bpnp_weld_";
        private const string GroupId = "BPNP_Weld";
        private const string GroupTitle = "Part Weld";
        private const string SlotPrefix = "BPNP_WELD_";
        private const string WeldDataNodeName = "BPNP_WELD_DATA";
        private const string AbsorbedShModuleId = "bpnp_sh_tank";
        private const string AbsorbedCryoModuleId = "bpnp_sh_cryo";

        internal sealed class WeldedPartRecord
        {
            public string PartName;
            public Vector3 LocalPos;
            public Quaternion LocalRot;
            public Vector3 ModelScale = Vector3.one;
            public float DryMass;
            public float FullCost;
            public float TotalMassAtWeld;
            public Vector3 CoMLocal;
            public int ParentWeldIndex = -1; // -1 = Anchor Part, >= 0 = index in _weldedParts
            public string ParentNodeId = string.Empty;
            public string SelfNodeId = string.Empty;
            public bool IsAbsorbedRcs;
            public bool IsPhysicsless;
            public float SourceTweakScale = 1f;
            public string DepthMaskTransform = string.Empty;
            public string DepthMaskBodyTransform = string.Empty;
            public string DepthMaskShader = "DepthMask";
            public int DepthMaskMeshQueue = 1000;
            public int DepthMaskQueue = 1999;
            public bool HasTpsOverlay;
            public bool TpsActive;
            public string TpsBindMap = string.Empty;
            public string TpsTuckProfile = string.Empty;
            public bool TpsMirrorFlipped;
            public Vector3 TpsVentralAxis = Vector3.forward;
            public ConfigNode VisualDiff;
            public ConfigNode OrigPartSnapshot;
        }

        internal sealed class RcsSlotBinding
        {
            public int WeldSlotIndex;
            public string OrigThrusterTransformName = "RCSthruster";
            public string OrigFxTransformName = string.Empty;
        }

        internal sealed class RcsGroupRecord
        {
            public int GroupId;
            public string SpecSignature = string.Empty;
            public string ModuleTypeName = "ModuleRCSFX";
            public string ThrusterTransformName = "BPNP_RCS_G0";
            public string FxTransformName = string.Empty;
            public string RunningEffectName = "bpnp_rcs_fx_0";
            public KSPActionGroup ActionGroupMask = KSPActionGroup.None;
            public ConfigNode RcsModuleConfig;
            public ConfigNode EffectNode;
            public ConfigNode WaterfallConfig;
            public readonly List<RcsSlotBinding> Bindings = new List<RcsSlotBinding>(4);
        }

        internal sealed class SyntheticNodeRecord
        {
            public string Id;
            public Vector3 Position;
            public Vector3 Orientation;
            public int Size;
            public float Radius;
            public AttachNodeMethod AttachMethod;
            public bool ResourceXFeed;
            public int OwnerWeldIndex;
            public string OrigNodeId;
        }

        internal sealed class BaseResourceRecord
        {
            public string Name;
            public double Amount;
            public double MaxAmount;
            public bool FlowState;
            public bool IsTweakable;
            public bool HideFlow;
            public bool IsVisible;
            public PartResource.FlowMode FlowMode;
        }

        internal sealed class SurfaceChildBindRecord
        {
            public uint ChildPersistentId;
            public int OwnerWeldIndex;
        }

        #region Persistent Fields

        [KSPField(isPersistant = true)]
        public bool isWelded = false;

        [KSPField(isPersistant = true)]
        public int weldedPartCount = 1;

        [KSPField(isPersistant = true)]
        public float addedDryMass = 0f;

        [KSPField(isPersistant = true)]
        public float addedFullCost = 0f;

        [KSPField(isPersistant = true)]
        public Vector3 weldedCoMOffset = Vector3.zero;

        // Absorbed functional passive modules (Reaction Wheels & always-on RTG Generators)
        [KSPField(isPersistant = true)]
        public float absorbedRwPitch = 0f;

        [KSPField(isPersistant = true)]
        public float absorbedRwYaw = 0f;

        [KSPField(isPersistant = true)]
        public float absorbedRwRoll = 0f;

        [KSPField(isPersistant = true)]
        public float absorbedRwEcRate = 0f;

        [KSPField(isPersistant = true)]
        public float absorbedRwResponseSpeed = 30f;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Welded Torque",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_Toggle(disabledText = "Off", enabledText = "Active", scene = UI_Scene.All, affectSymCounterparts = UI_Scene.None)]
        public bool absorbedRwEnabled = true;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Welded Torque Limit",
            guiUnits = "%", guiFormat = "F0",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_FloatRange(minValue = 0f, maxValue = 100f, stepIncrement = 5f, scene = UI_Scene.All, affectSymCounterparts = UI_Scene.None)]
        public float absorbedRwAuthorityPct = 100f;

        [KSPField(isPersistant = true)]
        public float absorbedGenEcRate = 0f;

        [KSPField(isPersistant = true)]
        public float addedSystemHeatVolume = 0f;

        [KSPField(isPersistant = false, guiActive = false, guiActiveEditor = false, guiName = "Welded Systems",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public string weldedFuncDisplay = string.Empty;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Optimize Colliders",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_Toggle(disabledText = "Off", enabledText = "On", scene = UI_Scene.Editor, affectSymCounterparts = UI_Scene.None)]
        public bool optimizeColliders = true;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Bake Meshes (Flight)",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_Toggle(disabledText = "Off", enabledText = "On", scene = UI_Scene.Editor, affectSymCounterparts = UI_Scene.None)]
        public bool bakeStaticMeshes = true;

        [KSPField(isPersistant = false, guiActive = false, guiActiveEditor = false, guiName = "Welded Assembly",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public string weldStatusDisplay = string.Empty;

        [KSPField(isPersistant = false, guiActive = false, guiActiveEditor = false, guiName = "Variants / Scale",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public string variantLockDisplay = "Locked (Unweld to edit)";

        #endregion

        #region Runtime State

        private struct LockedFieldState
        {
            public BaseField Field;
            public bool OrigEditor;
            public bool OrigFlight;
        }

        private struct LockedEventState
        {
            public BaseEvent Event;
            public bool OrigEditor;
            public bool OrigFlight;
        }

        private readonly List<WeldedPartRecord> _weldedParts = new List<WeldedPartRecord>(8);
        private readonly List<SyntheticNodeRecord> _syntheticNodes = new List<SyntheticNodeRecord>(8);
        private readonly List<BaseResourceRecord> _baseResources = new List<BaseResourceRecord>(4);
        private readonly List<SurfaceChildBindRecord> _extSurfaceBinds = new List<SurfaceChildBindRecord>(8);
        private readonly List<RcsGroupRecord> _rcsGroups = new List<RcsGroupRecord>(2);
        private readonly List<Transform> _slotRoots = new List<Transform>(8);

        private readonly List<ModuleRCS> _spawnedRcsModules = new List<ModuleRCS>(2);
        private readonly List<PartModule> _spawnedWaterfallComponents = new List<PartModule>(2);
        private readonly HashSet<string> _loadedRcsEffectNames = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Material> _ownedDepthMaskMaterials = new List<Material>(8);
        private readonly Dictionary<long, Material> _depthMaskBodyMatCache = new Dictionary<long, Material>(4);
        private Material _sharedDepthMaskMat;

        // Dynamically absorbed SystemHeat & CryoTank modules (when Anchor lacks native ones, e.g. Command/Probe Cores)
        private ConfigNode _absorbedSystemHeatConfig;
        private ConfigNode _absorbedCryoConfig;
        private string _absorbedCryoTypeName = string.Empty;
        private PartModule _spawnedSystemHeatModule;
        private PartModule _spawnedCryoModule;

        private readonly List<LockedFieldState> _lockedFields = new List<LockedFieldState>(6);
        private readonly List<LockedEventState> _lockedEvents = new List<LockedEventState>(4);
        private List<BaseResourceRecord> _preExternalResources;
        private int _externalResourceGuardDepth;
        private bool _pawEventHooked;

        private Vector3 _baseCoMOffset;
        private bool _baseCoMCaptured;
        private float _baseSystemHeatVolume;
        private bool _baseShVolCaptured;
        private bool _started;
        private bool _slotsPrunedInFlight;
        private int _slotDetachDepth;
        private Transform _slotDetachModelRoot;
        private BPNPStaticMeshBaker.BakeHandle _bakeHandle;
        private int _ecResId = -1;
        private Vector3 _rwInputVec;

        public bool IsWelded => isWelded && _weldedParts.Count > 0;
        public int WeldedPartCount => weldedPartCount;
        internal int BakedDrawCallsSaved => _bakeHandle != null ? _bakeHandle.SavedDrawCalls : 0;
        internal bool HasAbsorbedRw => absorbedRwPitch > 1e-4f || absorbedRwYaw > 1e-4f || absorbedRwRoll > 1e-4f;
        internal bool HasAbsorbedGen => absorbedGenEcRate > 1e-5f;
        internal bool HasAbsorbedRcs => _rcsGroups.Count > 0;
        internal bool HasAbsorbedSystemHeat => _absorbedSystemHeatConfig != null;
        internal bool HasAbsorbedCryoTank => _absorbedCryoConfig != null && !string.IsNullOrEmpty(_absorbedCryoTypeName);
        internal ConfigNode AbsorbedCryoConfigForInterop => _absorbedCryoConfig;
        internal int AbsorbedRcsGroupCount => _rcsGroups.Count;
        internal int AbsorbedRcsPartCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < _weldedParts.Count; i++)
                    if (_weldedParts[i].IsAbsorbedRcs) c++;
                return c;
            }
        }

        [KSPAction("Weld: Toggle Absorbed Torque")]
        public void ToggleAbsorbedTorqueAction(KSPActionParam param)
        {
            if (!IsWelded || !HasAbsorbedRw) return;
            if (param.type == KSPActionType.Activate) absorbedRwEnabled = true;
            else if (param.type == KSPActionType.Deactivate) absorbedRwEnabled = false;
            else absorbedRwEnabled = !absorbedRwEnabled;
            UpdateFixedUpdateEnabled();
            UpdatePawVisibility(refreshWindow: false);
        }

        #endregion

        #region Serialization (OnLoad / OnSave)

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            _weldedParts.Clear();
            _syntheticNodes.Clear();
            _baseResources.Clear();
            _extSurfaceBinds.Clear();
            _rcsGroups.Clear();
            _absorbedSystemHeatConfig = null;
            _absorbedCryoConfig = null;
            _absorbedCryoTypeName = string.Empty;
            ClearExtendedSubsystemData();

            ConfigNode data = node.GetNode(WeldDataNodeName);
            if (data == null)
            {
                isWelded = false;
                weldedPartCount = 1;
                return;
            }

            ConfigNode[] wpNodes = data.GetNodes("WELD_PART");
            for (int i = 0; i < wpNodes.Length; i++)
            {
                ConfigNode wn = wpNodes[i];
                var rec = new WeldedPartRecord
                {
                    PartName = wn.GetValue("partName") ?? string.Empty,
                    LocalPos = wn.HasValue("pos") ? KSPUtil.ParseVector3(wn.GetValue("pos")) : Vector3.zero,
                    LocalRot = wn.HasValue("rot") ? KSPUtil.ParseQuaternion(wn.GetValue("rot")) : Quaternion.identity,
                    ModelScale = wn.HasValue("mScale") ? KSPUtil.ParseVector3(wn.GetValue("mScale")) : Vector3.one,
                    DryMass = ParseFloat(wn, "dryMass", 0f),
                    FullCost = ParseFloat(wn, "fullCost", 0f),
                    TotalMassAtWeld = ParseFloat(wn, "totMass", 0f),
                    CoMLocal = wn.HasValue("com") ? KSPUtil.ParseVector3(wn.GetValue("com")) : Vector3.zero,
                    ParentWeldIndex = ParseInt(wn, "pIdx", -1),
                    ParentNodeId = wn.GetValue("pNode") ?? string.Empty,
                    SelfNodeId = wn.GetValue("sNode") ?? string.Empty,
                    IsAbsorbedRcs = ParseBool(wn, "isRcs", false),
                    IsPhysicsless = ParseBool(wn, "physless", false),
                    SourceTweakScale = ParseFloat(wn, "tsScale", 1f),
                    DepthMaskTransform = wn.GetValue("dmMask") ?? string.Empty,
                    DepthMaskBodyTransform = wn.GetValue("dmBody") ?? string.Empty,
                    DepthMaskShader = wn.GetValue("dmShader") ?? "DepthMask",
                    DepthMaskMeshQueue = ParseInt(wn, "dmMeshQ", 1000),
                    DepthMaskQueue = ParseInt(wn, "dmMaskQ", 1999),
                    HasTpsOverlay = ParseBool(wn, "tpsHas", false),
                    TpsActive = ParseBool(wn, "tpsOn", false),
                    TpsBindMap = wn.GetValue("tpsBind") ?? string.Empty,
                    TpsTuckProfile = wn.GetValue("tpsTuck") ?? string.Empty,
                    TpsMirrorFlipped = ParseBool(wn, "tpsFlip", false),
                    TpsVentralAxis = wn.HasValue("tpsAxis") ? KSPUtil.ParseVector3(wn.GetValue("tpsAxis")) : Vector3.forward,
                    VisualDiff = wn.GetNode("VIS")?.CreateCopy(),
                    OrigPartSnapshot = wn.GetNode("ORIG_PART")?.CreateCopy()
                };
                _weldedParts.Add(rec);
            }

            ConfigNode[] rgNodes = data.GetNodes("RCS_GROUP");
            for (int i = 0; i < rgNodes.Length; i++)
            {
                ConfigNode rn = rgNodes[i];
                int gid = ParseInt(rn, "id", i);
                KSPActionGroup agMask = KSPActionGroup.None;
                if (rn.HasValue("agMask") && int.TryParse(rn.GetValue("agMask"), out int rawMask))
                    agMask = (KSPActionGroup)rawMask;

                var grp = new RcsGroupRecord
                {
                    GroupId = gid,
                    SpecSignature = rn.GetValue("sig") ?? string.Empty,
                    ModuleTypeName = rn.GetValue("modType") ?? "ModuleRCSFX",
                    ThrusterTransformName = rn.GetValue("tfName") ?? ("BPNP_RCS_G" + gid),
                    FxTransformName = rn.GetValue("fxTfName") ?? string.Empty,
                    RunningEffectName = rn.GetValue("fxName") ?? ("bpnp_rcs_fx_" + gid),
                    ActionGroupMask = agMask,
                    RcsModuleConfig = rn.GetNode("RCS_CFG")?.CreateCopy(),
                    EffectNode = rn.GetNode("RCS_FX")?.CreateCopy(),
                    WaterfallConfig = rn.GetNode("RCS_WF")?.CreateCopy()
                };

                ConfigNode[] bindNodes = rn.GetNodes("BIND");
                for (int b = 0; b < bindNodes.Length; b++)
                {
                    ConfigNode bn = bindNodes[b];
                    grp.Bindings.Add(new RcsSlotBinding
                    {
                        WeldSlotIndex = ParseInt(bn, "slot", -1),
                        OrigThrusterTransformName = bn.GetValue("origTf") ?? "RCSthruster",
                        OrigFxTransformName = bn.GetValue("origFxTf") ?? string.Empty
                    });
                }

                if (grp.RcsModuleConfig != null && grp.Bindings.Count > 0)
                    _rcsGroups.Add(grp);
            }

            ConfigNode[] snNodes = data.GetNodes("SYN_NODE");
            for (int i = 0; i < snNodes.Length; i++)
            {
                ConfigNode sn = snNodes[i];
                AttachNodeMethod method = AttachNodeMethod.FIXED_JOINT;
                if (sn.HasValue("method")) Enum.TryParse(sn.GetValue("method"), out method);
                bool xfeed = true;
                if (sn.HasValue("xfeed")) bool.TryParse(sn.GetValue("xfeed"), out xfeed);

                var rec = new SyntheticNodeRecord
                {
                    Id = sn.GetValue("id") ?? string.Empty,
                    Position = sn.HasValue("pos") ? KSPUtil.ParseVector3(sn.GetValue("pos")) : Vector3.zero,
                    Orientation = sn.HasValue("ori") ? KSPUtil.ParseVector3(sn.GetValue("ori")) : Vector3.up,
                    Size = ParseInt(sn, "size", 1),
                    Radius = ParseFloat(sn, "rad", 0.4f),
                    AttachMethod = method,
                    ResourceXFeed = xfeed,
                    OwnerWeldIndex = ParseInt(sn, "owner", 0),
                    OrigNodeId = sn.GetValue("origId") ?? string.Empty
                };
                if (!string.IsNullOrEmpty(rec.Id))
                    _syntheticNodes.Add(rec);
            }

            ConfigNode[] brNodes = data.GetNodes("BASE_RES");
            for (int i = 0; i < brNodes.Length; i++)
            {
                ConfigNode bn = brNodes[i];
                PartResource.FlowMode fm = PartResource.FlowMode.Both;
                if (bn.HasValue("fm")) Enum.TryParse(bn.GetValue("fm"), out fm);
                _baseResources.Add(new BaseResourceRecord
                {
                    Name = bn.GetValue("name") ?? string.Empty,
                    Amount = ParseDouble(bn, "amt", 0.0),
                    MaxAmount = ParseDouble(bn, "max", 0.0),
                    FlowState = ParseBool(bn, "fs", true),
                    IsTweakable = ParseBool(bn, "tw", true),
                    HideFlow = ParseBool(bn, "hf", false),
                    IsVisible = ParseBool(bn, "vis", true),
                    FlowMode = fm
                });
            }

            ConfigNode[] sbNodes = data.GetNodes("EXT_SRF");
            for (int i = 0; i < sbNodes.Length; i++)
            {
                ConfigNode sb = sbNodes[i];
                if (sb.HasValue("cid") && uint.TryParse(sb.GetValue("cid"), out uint cid))
                {
                    _extSurfaceBinds.Add(new SurfaceChildBindRecord
                    {
                        ChildPersistentId = cid,
                        OwnerWeldIndex = ParseInt(sb, "owner", 0)
                    });
                }
            }

            ConfigNode shNode = data.GetNode("ABSORBED_SH");
            if (shNode != null)
            {
                _absorbedSystemHeatConfig = shNode.CreateCopy();
                _absorbedSystemHeatConfig.name = "MODULE";
                if (!_absorbedSystemHeatConfig.HasValue("name"))
                    _absorbedSystemHeatConfig.AddValue("name", "ModuleSystemHeat");
            }

            ConfigNode cryoNode = data.GetNode("ABSORBED_CRYO");
            if (cryoNode != null)
            {
                _absorbedCryoConfig = cryoNode.CreateCopy();
                _absorbedCryoConfig.name = "MODULE";
                _absorbedCryoTypeName = _absorbedCryoConfig.GetValue("name") ?? string.Empty;
            }

            LoadExtendedSubsystems(data);

            isWelded = _weldedParts.Count > 0;
            weldedPartCount = _weldedParts.Count + 1;

            // Restore synthetic AttachNodes and absorbed dynamic modules immediately during OnLoad so
            // ProtoPartSnapshot & ShipConstruct link attach nodes AND initialize SystemHeat/Cryo/RCS/Extended modules cleanly!
            if (isWelded && part != null)
            {
                EnsureSyntheticAttachNodesPresent();
                if (_rcsGroups.Count > 0 && (HighLogic.LoadedSceneIsEditor || HighLogic.LoadedSceneIsFlight))
                    EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: false);
                if ((HasAbsorbedSystemHeat || HasAbsorbedCryoTank) && (HighLogic.LoadedSceneIsEditor || HighLogic.LoadedSceneIsFlight))
                    EnsureAbsorbedThermalModulesAttached(startImmediatelyInEditor: false);
                if (HighLogic.LoadedSceneIsEditor || HighLogic.LoadedSceneIsFlight)
                    EnsureExtendedModulesAttached(startImmediatelyInEditor: false);
            }
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (!IsWelded) return;

            SyncLiveRcsModulesToGroups();
            SyncLiveThermalModulesToRecords();

            ConfigNode data = node.AddNode(WeldDataNodeName);

            for (int i = 0; i < _weldedParts.Count; i++)
            {
                WeldedPartRecord r = _weldedParts[i];
                ConfigNode wn = data.AddNode("WELD_PART");
                wn.AddValue("partName", r.PartName);
                wn.AddValue("pos", KSPUtil.WriteVector(r.LocalPos));
                wn.AddValue("rot", KSPUtil.WriteQuaternion(r.LocalRot));
                wn.AddValue("mScale", KSPUtil.WriteVector(r.ModelScale));
                wn.AddValue("dryMass", r.DryMass);
                wn.AddValue("fullCost", r.FullCost);
                wn.AddValue("totMass", r.TotalMassAtWeld);
                wn.AddValue("com", KSPUtil.WriteVector(r.CoMLocal));
                wn.AddValue("pIdx", r.ParentWeldIndex);
                if (!string.IsNullOrEmpty(r.ParentNodeId)) wn.AddValue("pNode", r.ParentNodeId);
                if (!string.IsNullOrEmpty(r.SelfNodeId)) wn.AddValue("sNode", r.SelfNodeId);
                if (r.IsAbsorbedRcs) wn.AddValue("isRcs", true);
                if (r.IsPhysicsless) wn.AddValue("physless", true);
                if (Mathf.Abs(r.SourceTweakScale - 1f) > 0.001f) wn.AddValue("tsScale", r.SourceTweakScale);
                if (!string.IsNullOrEmpty(r.DepthMaskTransform))
                {
                    wn.AddValue("dmMask", r.DepthMaskTransform);
                    if (!string.IsNullOrEmpty(r.DepthMaskBodyTransform)) wn.AddValue("dmBody", r.DepthMaskBodyTransform);
                    if (!string.IsNullOrEmpty(r.DepthMaskShader) && r.DepthMaskShader != "DepthMask") wn.AddValue("dmShader", r.DepthMaskShader);
                    if (r.DepthMaskMeshQueue != 1000) wn.AddValue("dmMeshQ", r.DepthMaskMeshQueue);
                    if (r.DepthMaskQueue != 1999) wn.AddValue("dmMaskQ", r.DepthMaskQueue);
                }
                if (r.HasTpsOverlay)
                {
                    wn.AddValue("tpsHas", true);
                    wn.AddValue("tpsOn", r.TpsActive);
                    if (!string.IsNullOrEmpty(r.TpsBindMap)) wn.AddValue("tpsBind", r.TpsBindMap);
                    if (!string.IsNullOrEmpty(r.TpsTuckProfile)) wn.AddValue("tpsTuck", r.TpsTuckProfile);
                    if (r.TpsMirrorFlipped)
                    {
                        wn.AddValue("tpsFlip", true);
                        wn.AddValue("tpsAxis", KSPUtil.WriteVector(r.TpsVentralAxis));
                    }
                }
                if (r.VisualDiff != null) wn.AddNode(r.VisualDiff.CreateCopy());
                if (r.OrigPartSnapshot != null) wn.AddNode(r.OrigPartSnapshot.CreateCopy());
            }

            for (int i = 0; i < _rcsGroups.Count; i++)
            {
                RcsGroupRecord g = _rcsGroups[i];
                ConfigNode rn = data.AddNode("RCS_GROUP");
                rn.AddValue("id", g.GroupId);
                if (!string.IsNullOrEmpty(g.SpecSignature)) rn.AddValue("sig", g.SpecSignature);
                rn.AddValue("modType", g.ModuleTypeName);
                rn.AddValue("tfName", g.ThrusterTransformName);
                if (!string.IsNullOrEmpty(g.FxTransformName)) rn.AddValue("fxTfName", g.FxTransformName);
                rn.AddValue("fxName", g.RunningEffectName);
                if (g.ActionGroupMask != KSPActionGroup.None) rn.AddValue("agMask", (int)g.ActionGroupMask);
                if (g.RcsModuleConfig != null)
                {
                    ConfigNode cfgCopy = g.RcsModuleConfig.CreateCopy();
                    cfgCopy.name = "RCS_CFG";
                    rn.AddNode(cfgCopy);
                }
                if (g.EffectNode != null)
                {
                    ConfigNode fxCopy = g.EffectNode.CreateCopy();
                    fxCopy.name = "RCS_FX";
                    rn.AddNode(fxCopy);
                }
                if (g.WaterfallConfig != null)
                {
                    ConfigNode wfCopy = g.WaterfallConfig.CreateCopy();
                    wfCopy.name = "RCS_WF";
                    rn.AddNode(wfCopy);
                }
                for (int b = 0; b < g.Bindings.Count; b++)
                {
                    ConfigNode bn = rn.AddNode("BIND");
                    bn.AddValue("slot", g.Bindings[b].WeldSlotIndex);
                    bn.AddValue("origTf", g.Bindings[b].OrigThrusterTransformName);
                    if (!string.IsNullOrEmpty(g.Bindings[b].OrigFxTransformName))
                        bn.AddValue("origFxTf", g.Bindings[b].OrigFxTransformName);
                }
            }

            if (_absorbedSystemHeatConfig != null)
            {
                ConfigNode shCopy = _absorbedSystemHeatConfig.CreateCopy();
                shCopy.name = "ABSORBED_SH";
                data.AddNode(shCopy);
            }

            if (_absorbedCryoConfig != null && !string.IsNullOrEmpty(_absorbedCryoTypeName))
            {
                ConfigNode cryoCopy = _absorbedCryoConfig.CreateCopy();
                cryoCopy.name = "ABSORBED_CRYO";
                data.AddNode(cryoCopy);
            }

            for (int i = 0; i < _syntheticNodes.Count; i++)
            {
                SyntheticNodeRecord sn = _syntheticNodes[i];
                ConfigNode n = data.AddNode("SYN_NODE");
                n.AddValue("id", sn.Id);
                n.AddValue("pos", KSPUtil.WriteVector(sn.Position));
                n.AddValue("ori", KSPUtil.WriteVector(sn.Orientation));
                n.AddValue("size", sn.Size);
                n.AddValue("rad", sn.Radius);
                n.AddValue("method", sn.AttachMethod.ToString());
                n.AddValue("xfeed", sn.ResourceXFeed);
                n.AddValue("owner", sn.OwnerWeldIndex);
                n.AddValue("origId", sn.OrigNodeId);
            }

            for (int i = 0; i < _baseResources.Count; i++)
            {
                BaseResourceRecord br = _baseResources[i];
                ConfigNode bn = data.AddNode("BASE_RES");
                bn.AddValue("name", br.Name);
                bn.AddValue("amt", br.Amount);
                bn.AddValue("max", br.MaxAmount);
                bn.AddValue("fs", br.FlowState);
                bn.AddValue("tw", br.IsTweakable);
                bn.AddValue("hf", br.HideFlow);
                bn.AddValue("vis", br.IsVisible);
                bn.AddValue("fm", br.FlowMode.ToString());
            }

            for (int i = 0; i < _extSurfaceBinds.Count; i++)
            {
                ConfigNode sb = data.AddNode("EXT_SRF");
                sb.AddValue("cid", _extSurfaceBinds[i].ChildPersistentId);
                sb.AddValue("owner", _extSurfaceBinds[i].OwnerWeldIndex);
            }

            SaveExtendedSubsystems(data);
        }

        #endregion

        #region KSP Lifecycle

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            // Zero per-frame CPU cost in Flight and Editor!
            enabled = false;

            if (!HighLogic.LoadedSceneIsEditor && !HighLogic.LoadedSceneIsFlight) return;

            SoftInterop.EnsureInitialized();
            ResolveEcResourceId();
            CaptureBaseCoM();
            CaptureBaseSystemHeatVolume();
            CaptureExtendedBaselines();
            ConfigureUIControls();

            if (!_pawEventHooked)
            {
                GameEvents.onPartActionUIShown.Add(OnPawShown);
                _pawEventHooked = true;
            }

            if (IsWelded)
            {
                EnsureSyntheticAttachNodesPresent();
                RebuildWeldedGeometry(recalculateDragCubes: false);
                if (_rcsGroups.Count > 0)
                {
                    EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: false);
                    EnsureAbsorbedRcsEffectsLoaded();
                }
                if (HasAbsorbedSystemHeat || HasAbsorbedCryoTank)
                    EnsureAbsorbedThermalModulesAttached(startImmediatelyInEditor: false);
                EnsureExtendedModulesAttached(startImmediatelyInEditor: false);
                ApplySystemHeatVolumeBonus();
                ApplyExtendedLiftAndRadiatorBonuses();
                part.CoMOffset = weldedCoMOffset;
                ApplyWeldedVariantLock(true);
            }

            UpdatePawVisibility(refreshWindow: false);
            _started = true;
        }

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            enabled = false;
            if (!HighLogic.LoadedSceneIsEditor && !HighLogic.LoadedSceneIsFlight) return;

            if (IsWelded)
            {
                // Re-apply TweakScale compensation and variant lock after B9PartSwitch/TweakScale finish OnStart
                RepositionWeldedSlots();
                ReapplyAllWeldedVisualDiffs();
                if (_rcsGroups.Count > 0)
                {
                    EnsureAbsorbedRcsEffectsLoaded();
                    RefreshSpawnedRcsModules(reinitWaterfall: false);
                    if (HighLogic.LoadedSceneIsFlight)
                        SpawnAbsorbedWaterfallModulesInFlight();
                }
                RefreshAbsorbedLightModules();
                ApplyExtendedLiftAndRadiatorBonuses();
                part.CoMOffset = weldedCoMOffset;
                ApplyWeldedVariantLock(true);

                // Phase 1: Flight-only static mesh baking (1-shot, zero VAB complexity, 100% Deferred-compatible)
                if (HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && weldedPartCount >= 3)
                    TryBakeStaticMeshesInFlight();

                BPNPTransformUtils.RefreshPartHighlighters(part);
                if (HighLogic.LoadedSceneIsEditor)
                    ClusterAdapterState.NotifyTweakScaleMassCost(part);
            }

            UpdateFixedUpdateEnabled();
            UpdatePawVisibility(refreshWindow: false);
        }

        private void ResolveEcResourceId()
        {
            if (_ecResId != -1 || PartResourceLibrary.Instance == null) return;
            PartResourceDefinition def = PartResourceLibrary.Instance.GetDefinition("ElectricCharge");
            if (def != null) _ecResId = def.id;
        }

        private void UpdateFixedUpdateEnabled()
        {
            enabled = HighLogic.LoadedSceneIsFlight && IsWelded && (HasAbsorbedGen || (HasAbsorbedRw && absorbedRwEnabled));
        }

        /// <summary>
        /// Zero-GC Flight FixedUpdate that ONLY runs when this welded assembly absorbed Reaction Wheel(s)
        /// and/or always-on RTG Generator(s). Stays completely disabled (0.000 ms) for pure structural/tank welds!
        /// </summary>
        private void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || !IsWelded || part == null || !part.started)
            {
                enabled = false;
                return;
            }

            float dt = TimeWarp.fixedDeltaTime;
            if (dt <= 0f) return;

            if (HasAbsorbedGen && _ecResId != -1)
                part.RequestResource(_ecResId, -(double)absorbedGenEcRate * dt, ResourceFlowMode.ALL_VESSEL);

            if (HasAbsorbedRw && absorbedRwEnabled && vessel != null && !part.packed)
            {
                float auth = Mathf.Clamp01(absorbedRwAuthorityPct * 0.01f);
                float p = vessel.ctrlState.pitch;
                float r = vessel.ctrlState.roll;
                float y = vessel.ctrlState.yaw;

                Vector3 target;
                target.x = p * absorbedRwPitch * auth;
                target.y = r * absorbedRwRoll * auth;
                target.z = y * absorbedRwYaw * auth;

                float speed = absorbedRwResponseSpeed > 1f ? absorbedRwResponseSpeed : 30f;
                _rwInputVec = Vector3.Lerp(_rwInputVec, target, Mathf.Clamp01(speed * dt));

                float inputSum = (Mathf.Abs(p) + Mathf.Abs(r) + Mathf.Abs(y)) * auth;
                if (inputSum > 1e-5f)
                {
                    bool operational = true;
                    if (absorbedRwEcRate > 1e-6f && _ecResId != -1)
                    {
                        double ecNeed = (double)absorbedRwEcRate * inputSum * dt;
                        double ecGot = part.RequestResource(_ecResId, ecNeed, ResourceFlowMode.ALL_VESSEL);
                        operational = ecGot >= ecNeed * 0.9;
                    }

                    if (operational)
                        part.AddTorque(vessel.ReferenceTransform.rotation * -_rwInputVec);
                    else
                        _rwInputVec = Vector3.zero;
                }
                else if (_rwInputVec.sqrMagnitude > 1e-6f)
                {
                    _rwInputVec = Vector3.zero;
                }
            }
        }

        public void GetPotentialTorque(out Vector3 pos, out Vector3 neg)
        {
            if (!HighLogic.LoadedSceneIsFlight || !IsWelded || !HasAbsorbedRw || !absorbedRwEnabled)
            {
                pos = Vector3.zero;
                neg = Vector3.zero;
                return;
            }
            float auth = Mathf.Clamp01(absorbedRwAuthorityPct * 0.01f);
            pos.x = neg.x = absorbedRwPitch * auth;
            pos.y = neg.y = absorbedRwRoll * auth;
            pos.z = neg.z = absorbedRwYaw * auth;
        }

        private void OnDestroy()
        {
            if (_bakeHandle != null)
            {
                _bakeHandle.RestoreAndDispose(destroyGameObjects: false);
                _bakeHandle = null;
            }
            DisposeOwnedDepthMaskMaterials();
            ClearSpawnedWaterfallComponents();
            if (_pawEventHooked)
            {
                GameEvents.onPartActionUIShown.Remove(OnPawShown);
                _pawEventHooked = false;
            }
        }

        public override void OnWasCopied(PartModule copyPartModule, bool asSymCounterpart)
        {
            base.OnWasCopied(copyPartModule, asSymCounterpart);
            if (copyPartModule is ModuleBPNPWeld copy)
            {
                copy._baseCoMOffset = _baseCoMOffset;
                copy._baseCoMCaptured = _baseCoMCaptured;
                copy.bakeStaticMeshes = bakeStaticMeshes;
                copy.absorbedRwPitch = absorbedRwPitch;
                copy.absorbedRwYaw = absorbedRwYaw;
                copy.absorbedRwRoll = absorbedRwRoll;
                copy.absorbedRwEcRate = absorbedRwEcRate;
                copy.absorbedRwResponseSpeed = absorbedRwResponseSpeed;
                copy.absorbedRwEnabled = absorbedRwEnabled;
                copy.absorbedRwAuthorityPct = absorbedRwAuthorityPct;
                copy.absorbedGenEcRate = absorbedGenEcRate;
                copy.addedSystemHeatVolume = addedSystemHeatVolume;
                copy._baseSystemHeatVolume = _baseSystemHeatVolume;
                copy._baseShVolCaptured = _baseShVolCaptured;
                copy._weldedParts.Clear();
                for (int i = 0; i < _weldedParts.Count; i++)
                {
                    WeldedPartRecord r = _weldedParts[i];
                    copy._weldedParts.Add(new WeldedPartRecord
                    {
                        PartName = r.PartName,
                        LocalPos = r.LocalPos,
                        LocalRot = r.LocalRot,
                        ModelScale = r.ModelScale,
                        DryMass = r.DryMass,
                        FullCost = r.FullCost,
                        TotalMassAtWeld = r.TotalMassAtWeld,
                        CoMLocal = r.CoMLocal,
                        ParentWeldIndex = r.ParentWeldIndex,
                        ParentNodeId = r.ParentNodeId,
                        SelfNodeId = r.SelfNodeId,
                        IsAbsorbedRcs = r.IsAbsorbedRcs,
                        IsPhysicsless = r.IsPhysicsless,
                        SourceTweakScale = r.SourceTweakScale,
                        DepthMaskTransform = r.DepthMaskTransform,
                        DepthMaskBodyTransform = r.DepthMaskBodyTransform,
                        DepthMaskShader = r.DepthMaskShader,
                        DepthMaskMeshQueue = r.DepthMaskMeshQueue,
                        DepthMaskQueue = r.DepthMaskQueue,
                        HasTpsOverlay = r.HasTpsOverlay,
                        TpsActive = r.TpsActive,
                        TpsBindMap = r.TpsBindMap,
                        TpsTuckProfile = r.TpsTuckProfile,
                        TpsMirrorFlipped = r.TpsMirrorFlipped,
                        TpsVentralAxis = r.TpsVentralAxis,
                        VisualDiff = r.VisualDiff?.CreateCopy(),
                        OrigPartSnapshot = r.OrigPartSnapshot?.CreateCopy()
                    });
                }
                // Strip inherited BPNP_WELD_* slots from the copy BEFORE copy.OnStart() runs so Anchor modules
                // (e.g. ModuleMk3ShuttleTPS, B9PartSwitch, TweakScale) inspect only the pure Anchor modelRoot;
                // copy.ModuleBPNPWeld.OnStart() will rebuild every slot cleanly right afterward!
                CopyExtendedSubsystemsTo(copy);
                copy.ClearWeldedGeometry();
                copy._rcsGroups.Clear();
                for (int i = 0; i < _rcsGroups.Count; i++)
                {
                    RcsGroupRecord g = _rcsGroups[i];
                    var gc = new RcsGroupRecord
                    {
                        GroupId = g.GroupId,
                        SpecSignature = g.SpecSignature,
                        ModuleTypeName = g.ModuleTypeName,
                        ThrusterTransformName = g.ThrusterTransformName,
                        FxTransformName = g.FxTransformName,
                        RunningEffectName = g.RunningEffectName,
                        ActionGroupMask = g.ActionGroupMask,
                        RcsModuleConfig = g.RcsModuleConfig?.CreateCopy(),
                        EffectNode = g.EffectNode?.CreateCopy(),
                        WaterfallConfig = g.WaterfallConfig?.CreateCopy()
                    };
                    for (int b = 0; b < g.Bindings.Count; b++)
                    {
                        gc.Bindings.Add(new RcsSlotBinding
                        {
                            WeldSlotIndex = g.Bindings[b].WeldSlotIndex,
                            OrigThrusterTransformName = g.Bindings[b].OrigThrusterTransformName,
                            OrigFxTransformName = g.Bindings[b].OrigFxTransformName
                        });
                    }
                    copy._rcsGroups.Add(gc);
                }
                copy._absorbedSystemHeatConfig = _absorbedSystemHeatConfig?.CreateCopy();
                copy._absorbedCryoConfig = _absorbedCryoConfig?.CreateCopy();
                copy._absorbedCryoTypeName = _absorbedCryoTypeName ?? string.Empty;
                copy._spawnedSystemHeatModule = null;
                copy._spawnedCryoModule = null;
                if (copy.HasAbsorbedSystemHeat || copy.HasAbsorbedCryoTank)
                    copy.RebindAbsorbedThermalModulesAfterCopy();
                copy._syntheticNodes.Clear();
                for (int i = 0; i < _syntheticNodes.Count; i++)
                {
                    SyntheticNodeRecord s = _syntheticNodes[i];
                    copy._syntheticNodes.Add(new SyntheticNodeRecord
                    {
                        Id = s.Id,
                        Position = s.Position,
                        Orientation = s.Orientation,
                        Size = s.Size,
                        Radius = s.Radius,
                        AttachMethod = s.AttachMethod,
                        ResourceXFeed = s.ResourceXFeed,
                        OwnerWeldIndex = s.OwnerWeldIndex,
                        OrigNodeId = s.OrigNodeId
                    });
                }
                copy._baseResources.Clear();
                copy._baseResources.AddRange(_baseResources);
                copy._extSurfaceBinds.Clear();
            }
        }

        #endregion

        #region IPartMassModifier, IPartCostModifier, IModuleInfo, IBPNPInteropTarget

        public float GetModuleMass(float defaultMass, ModifierStagingSituation sit) => isWelded ? addedDryMass : 0f;
        public ModifierChangeWhen GetModuleMassChangeWhen() => ModifierChangeWhen.CONSTANTLY;

        public float GetModuleCost(float defaultCost, ModifierStagingSituation sit) => isWelded ? addedFullCost : 0f;
        public ModifierChangeWhen GetModuleCostChangeWhen() => ModifierChangeWhen.CONSTANTLY;

        public string GetModuleTitle() => "Part Weld";
        public override string GetInfo() => string.Empty; // Hidden in part catalog tooltip to avoid clutter
        public Callback<Rect> GetDrawModulePanelCallback() => null;
        public string GetPrimaryField() => string.Empty;

        public void OnBeforeExternalModuleChange()
        {
            if (!IsWelded || part == null || part.Resources == null) return;
            // Snapshot exact merged PartResources BEFORE B9PartSwitch.UpdateOnStart or TweakScale
            // can reset Anchor tank capacity back to a single tank on .craft load / Flight launch!
            if (_externalResourceGuardDepth == 0)
            {
                _preExternalResources = new List<BaseResourceRecord>(part.Resources.Count);
                for (int i = 0; i < part.Resources.Count; i++)
                {
                    PartResource pr = part.Resources[i];
                    if (pr == null) continue;
                    _preExternalResources.Add(new BaseResourceRecord
                    {
                        Name = pr.resourceName,
                        Amount = pr.amount,
                        MaxAmount = pr.maxAmount,
                        FlowState = pr.flowState,
                        IsTweakable = pr.isTweakable,
                        HideFlow = pr.hideFlow,
                        IsVisible = pr.isVisible,
                        FlowMode = pr.flowMode
                    });
                }
            }
            _externalResourceGuardDepth++;
        }

        private void RestoreProtectedWeldedResources()
        {
            if (_externalResourceGuardDepth > 0) _externalResourceGuardDepth--;
            if (_externalResourceGuardDepth > 0) return;
            if (!IsWelded || _preExternalResources == null || part == null || part.Resources == null)
            {
                _preExternalResources = null;
                return;
            }

            for (int i = 0; i < _preExternalResources.Count; i++)
            {
                BaseResourceRecord saved = _preExternalResources[i];
                PartResource existing = part.Resources[saved.Name];
                if (existing != null)
                {
                    existing.maxAmount = saved.MaxAmount;
                    existing.amount = Math.Min(saved.MaxAmount, saved.Amount);
                }
                else
                {
                    part.Resources.Add(saved.Name, saved.Amount, saved.MaxAmount,
                        saved.FlowState, saved.IsTweakable, saved.HideFlow, saved.IsVisible, saved.FlowMode);
                }
            }
            _preExternalResources = null;
        }

        public void OnAfterTweakScaleChanged()
        {
            RestoreProtectedWeldedResources();
            if (!_started || !IsWelded) return;
            bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
            if (wasBaked) ClearBakedMeshes();
            RepositionWeldedSlots();
            if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && weldedPartCount >= 3)
            {
                TryBakeStaticMeshesInFlight();
                BPNPTransformUtils.RefreshPartHighlighters(part);
            }
        }

        public void OnAfterB9SubtypeChanged()
        {
            RestoreProtectedWeldedResources();
            if (!IsWelded) return;
            bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
            if (wasBaked) ClearBakedMeshes();
            if (_started) ReapplyAllWeldedVisualDiffs();
            part.CoMOffset = weldedCoMOffset;
            ApplyWeldedVariantLock(true);
            if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && weldedPartCount >= 3)
            {
                TryBakeStaticMeshesInFlight();
                BPNPTransformUtils.RefreshPartHighlighters(part);
            }
        }

        public void OnAfterPartVariantRefreshed()
        {
            if (!_started || !IsWelded) return;
            bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
            if (wasBaked) ClearBakedMeshes();
            ReapplyAllWeldedVisualDiffs();
            part.CoMOffset = weldedCoMOffset;
            if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && weldedPartCount >= 3)
            {
                TryBakeStaticMeshesInFlight();
                BPNPTransformUtils.RefreshPartHighlighters(part);
            }
        }

        /// <summary>
        /// Temporarily parks foreign BPNP_WELD_* slots directly on part.transform (outside part/model)
        /// while Anchor's ModuleB9PartSwitch or ModulePartVariants inspects or updates modelRoot,
        /// preventing shared transform names (e.g. Strip_Hull/Strip_TPS) or shared textures on the Anchor
        /// from ever mutating locked absorbed parts. Re-entrant and zero-allocation.
        /// </summary>
        internal void BeginIsolateWeldedSlotsFromAnchorModel()
        {
            if (!IsWelded || _slotRoots.Count == 0 || part == null) return;
            if (_slotDetachDepth == 0)
            {
                Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
                _slotDetachModelRoot = modelRoot;
                if (modelRoot != null)
                {
                    Transform partTf = part.transform;
                    for (int i = 0; i < _slotRoots.Count; i++)
                    {
                        Transform tf = _slotRoots[i];
                        if (tf != null && tf.parent == modelRoot)
                            tf.SetParent(partTf, worldPositionStays: false);
                    }
                }
            }
            _slotDetachDepth++;
        }

        internal void EndIsolateWeldedSlotsFromAnchorModel()
        {
            if (_slotDetachDepth <= 0) return;
            _slotDetachDepth--;
            if (_slotDetachDepth > 0) return;

            Transform modelRoot = _slotDetachModelRoot ?? (part != null ? ClusterGeometryBuilder.FindModelRoot(part) : null);
            _slotDetachModelRoot = null;
            if (modelRoot == null) return;

            for (int i = 0; i < _slotRoots.Count; i++)
            {
                Transform tf = _slotRoots[i];
                if (tf != null && tf.parent != modelRoot)
                    tf.SetParent(modelRoot, worldPositionStays: false);
            }
        }

        private void TryBakeStaticMeshesInFlight()
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || !IsWelded) return;
            ClearBakedMeshes();
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            // On Crewed, Probe, CargoBay, CargoContainer, Procedural/Fairing, or RCS-Host-Only Anchors,
            // bake ONLY the absorbed BPNP_WELD_* slots so anchor IVA/hatches/doors/wings/procedural meshes stay untouched.
            bool isSpecialAnchor = part.CrewCapacity > 0 ||
                                   part.FindModuleImplementing<ModuleCommand>() != null ||
                                   BPNPPartSafety.HasCargoBayAnchorModule(part) ||
                                   BPNPPartSafety.HasInventoryContainerAnchorModule(part) ||
                                   BPNPPartSafety.IsRcsHostOnlyAnchorPart(part, allowAlreadyWelded: true) ||
                                   BPNPPartSafety.IsProceduralOrFairingHost(part);
            List<Transform> scope = isSpecialAnchor ? _slotRoots : null;
            HashSet<Renderer> lightExclusions = CollectAbsorbedDynamicLightRenderers();
            _bakeHandle = BPNPStaticMeshBaker.BakeWeldedMeshes(part, modelRoot, extraExcludedRenderers: lightExclusions, onlyUnderRoots: scope);
        }

        private void ClearBakedMeshes()
        {
            if (_bakeHandle != null)
            {
                _bakeHandle.RestoreAndDispose(destroyGameObjects: true);
                _bakeHandle = null;
            }
        }

        public void OnAfterWaterfallInitialized() { }

        private void ReapplyAllWeldedVisualDiffs()
        {
            int count = Mathf.Min(_slotRoots.Count, _weldedParts.Count);
            for (int i = 0; i < count; i++)
            {
                Transform tf = _slotRoots[i];
                WeldedPartRecord rec = _weldedParts[i];
                if (tf == null) continue;
                // Never replay prefab-index VisualDiffs after Flight pruning destroyed inactive subtrees
                // (child indices shift once inactive siblings are pruned, which would disable active meshes!).
                if (!_slotsPrunedInFlight && rec.VisualDiff != null)
                {
                    AvailablePart ap = PartLoader.getPartInfoByName(rec.PartName);
                    BPNPTransformUtils.ApplyVisualDiff(part, ap, tf, rec.VisualDiff);
                }
                if (rec.HasTpsOverlay)
                    BPNPTransformUtils.ApplyTpsOverlayToSlot(tf, rec.TpsActive, rec.TpsBindMap, rec.TpsTuckProfile, rec.TpsMirrorFlipped, rec.TpsVentralAxis);
                ApplyDepthMaskToSlot(tf, rec);
                ApplyRcsTransformNamesForSlot(i, tf);
                ApplyExtendedSlotBindings(i, tf);
            }
        }

        #endregion

        #region PAW Unweld Event

        [KSPEvent(guiActive = false, guiActiveEditor = false, guiName = "Unweld Assembly",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public void UnweldEvent()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            if (!IsWelded) return;

            EditorLogic.fetch.SetBackup();

            // Unweld self + any symmetry counterparts that are also welded
            var targets = new List<ModuleBPNPWeld> { this };
            if (part.symmetryCounterparts != null)
            {
                for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                {
                    Part cp = part.symmetryCounterparts[i];
                    if (cp == null || cp == part) continue;
                    var w = cp.FindModuleImplementing<ModuleBPNPWeld>();
                    if (w != null && w.IsWelded && !targets.Contains(w))
                        targets.Add(w);
                }
            }

            int restoredTotal = 0;
            for (int i = 0; i < targets.Count; i++)
                restoredTotal += targets[i].ExecuteUnweld(EditorLogic.fetch.ship);

            GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
            ScreenMessages.PostScreenMessage($"[BPNP] Unwelded {restoredTotal} part{(restoredTotal == 1 ? "" : "s")}.", 3f, ScreenMessageStyle.UPPER_CENTER);
        }

        #endregion

        #region Core Weld & Unweld Execution (Called by BPNPWeldEditorAddon & UnweldEvent)

        /// <summary>
        /// Welds a validated BFS-ordered list of absorbed parts into this Anchor Part.
        /// Caller must ensure Anchor is NOT in absorbedParts, all parts are eligible, and they form
        /// a single connected subtree rooted at this.part.
        /// Supports structural/tank/battery/RW/RTG parts AND standalone RCS blocks (including InternalRCS).
        /// </summary>
        internal bool ExecuteWeld(List<Part> absorbedBfs, ShipConstruct ship, out string error) =>
            ExecuteWeld(absorbedBfs, ship, isPreLaunch: false, out error);

        internal bool ExecuteWeld(List<Part> absorbedBfs, ShipConstruct ship, bool isPreLaunch, out string error)
        {
            error = null;
            if (part == null || absorbedBfs == null || absorbedBfs.Count == 0 || ship == null)
            {
                error = "No parts to weld.";
                return false;
            }
            if (IsWelded)
            {
                error = "Anchor is already welded (Unweld first).";
                return false;
            }

            bool allAbsorbedAreRcs = true;
            for (int i = 0; i < absorbedBfs.Count; i++)
            {
                if (!BPNPPartSafety.IsWeldAbsorbablePart(absorbedBfs[i], out string absErr))
                {
                    error = "Cannot absorb " + (absorbedBfs[i]?.partInfo?.title ?? "part") + ": " + (absErr ?? "not eligible");
                    return false;
                }
                bool isRcsPart = BPNPPartSafety.IsAbsorbableRcsPart(absorbedBfs[i], out _);
                if (!isRcsPart)
                    allAbsorbedAreRcs = false;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreCryoAndSystemHeatCompatibleForWeldBatch(part, absorbedBfs, out string cryoErr))
            {
                error = cryoErr ?? "Cryo/SystemHeat incompatibility.";
                return false;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreTpsStatesCompatibleForWeldBatch(part, absorbedBfs, out string tpsErr))
            {
                error = tpsErr ?? "Thermal Protection state mismatch.";
                return false;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(part, absorbedBfs, out string liftErr))
            {
                error = liftErr ?? "Lifting surface incompatibility.";
                return false;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreScienceExperimentsCompatibleForWeldBatch(part, absorbedBfs, out string sciErr))
            {
                error = sciErr ?? "Duplicate science experiment.";
                return false;
            }

            if (allAbsorbedAreRcs)
            {
                if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(part, out string hostErr, allowAlreadyWelded: false))
                {
                    error = hostErr ?? "Anchor part cannot host absorbed RCS.";
                    return false;
                }
            }
            else if (!BPNPPartSafety.IsWeldAnchorEligiblePart(part, out string anchorErr))
            {
                error = anchorErr ?? "Anchor part is not weld-eligible.";
                return false;
            }

            CaptureBaseCoM();
            CaptureBaseSystemHeatVolume();
            CaptureExtendedBaselines();

            var absorbedSet = new HashSet<Part>(absorbedBfs);
            var indexMap = new Dictionary<Part, int>(absorbedBfs.Count);
            for (int i = 0; i < absorbedBfs.Count; i++)
                indexMap[absorbedBfs[i]] = i;

            // Precompute Fore/Mid/Aft RCS zone tags across all RCS parts in this weld batch
            Dictionary<Part, string> rcsZoneTags = ComputeRcsZoneTagsForBatch(absorbedBfs, ship, includeExistingSlots: false);

            // 1. Snapshot Anchor's base resources before merging
            _baseResources.Clear();
            if (part.Resources != null)
            {
                for (int r = 0; r < part.Resources.Count; r++)
                {
                    PartResource pr = part.Resources[r];
                    _baseResources.Add(new BaseResourceRecord
                    {
                        Name = pr.resourceName,
                        Amount = pr.amount,
                        MaxAmount = pr.maxAmount,
                        FlowState = pr.flowState,
                        IsTweakable = pr.isTweakable,
                        HideFlow = pr.hideFlow,
                        IsVisible = pr.isVisible,
                        FlowMode = pr.flowMode
                    });
                }
            }

            // 2. Capture all absorbed part specs, mass, cost, CoM, visual diffs, RCS/DepthMask, SystemHeat/Cryo, and ORIG_PART snapshots
            _weldedParts.Clear();
            _syntheticNodes.Clear();
            _extSurfaceBinds.Clear();
            _rcsGroups.Clear();
            _absorbedSystemHeatConfig = null;
            _absorbedCryoConfig = null;
            _absorbedCryoTypeName = string.Empty;

            CaptureAbsorbedThermalConfigs(absorbedBfs, out float nativeAddedShVol);
            CaptureExtendedSubsystemsFromBatch(absorbedBfs);

            Quaternion invAnchorRot = Quaternion.Inverse(part.transform.rotation);
            float anchorDryMass = GetPartDryMass(part);
            float anchorTotalMass = anchorDryMass + part.GetResourceMass();
            double totalMassSum = anchorTotalMass;
            Vector3 weightedCoMSum = _baseCoMOffset * anchorTotalMass;

            float sumAddedDry = 0f;
            float sumAddedCost = 0f;
            float sumRwPitch = 0f, sumRwYaw = 0f, sumRwRoll = 0f, sumRwEc = 0f, maxRwSpeed = 30f;
            float sumGenEc = 0f;
            bool allPhysicslessOrRcs = true;

            // Track external child reparenting work so we mutate hierarchy cleanly after snapshots!
            var externalStackReparents = new List<Tuple<Part, AttachNode, AttachNode>>(); // (child, newSynNodeOnAnchor, childOppNode)
            var externalSurfaceReparents = new List<Tuple<Part, int>>(); // (child, ownerWeldIdx)

            for (int i = 0; i < absorbedBfs.Count; i++)
            {
                Part p = absorbedBfs[i];
                Vector3 localPos = part.transform.InverseTransformPoint(p.transform.position);
                Quaternion localRot = invAnchorRot * p.transform.rotation;
                Transform pModel = ClusterGeometryBuilder.FindModelRoot(p);
                Vector3 pModelScale = BPNPTransformUtils.GetSafeModelScale(pModel);

                float pDry = GetPartDryMass(p);
                float pFullCost = GetPartFullCost(p);
                float pTotMass = pDry + p.GetResourceMass();
                Vector3 pCoMLocal = part.transform.InverseTransformPoint(p.transform.TransformPoint(p.CoMOffset));

                int parentWeldIdx = -1;
                if (p.parent != null && p.parent != part && indexMap.TryGetValue(p.parent, out int pIdx))
                    parentWeldIdx = pIdx;

                string pNodeId = string.Empty;
                string sNodeId = string.Empty;
                if (p.attachMode == AttachModes.STACK && p.parent != null)
                {
                    AttachNode pn = p.parent.FindAttachNodeByPart(p);
                    AttachNode sn = p.FindAttachNodeByPart(p.parent);
                    if (pn != null) pNodeId = pn.id;
                    if (sn != null) sNodeId = sn.id;
                }

                var visNode = new ConfigNode("VIS");
                if (isPreLaunch && !p.started)
                    BPNPTransformUtils.CaptureVisualDiffForPreLaunch(p, visNode);
                else
                    BPNPTransformUtils.CaptureVisualDiff(p, visNode);

                ConfigNode origSnap = isPreLaunch ? null : BPNPTransformUtils.CapturePartSnapshot(p, "ORIG_PART");

                bool isRcs = BPNPPartSafety.IsAbsorbableRcsPart(p, out _);
                bool isPhysless = p.physicalSignificance == Part.PhysicalSignificance.NONE;
                if (!isRcs && !isPhysless) allPhysicslessOrRcs = false;

                string dmMask = string.Empty, dmBody = string.Empty, dmShader = "DepthMask";
                int dmMeshQ = 1000, dmMaskQ = 1999;
                SoftInterop.TryReadDepthMaskConfig(p, out dmMask, out dmBody, out dmShader, out dmMeshQ, out dmMaskQ);

                bool hasMk3Tps = SoftInterop.TryGetTpsOverlayInfo(p, out bool tpsAct, out bool isMk3Tps,
                    out string tpsBind, out string tpsTuck, out bool tpsFlip, out Vector3 tpsAxis) && isMk3Tps;

                float tsScale = BPNPTransformUtils.GetTweakScaleFactor(p);

                _weldedParts.Add(new WeldedPartRecord
                {
                    PartName = p.partInfo.name,
                    LocalPos = localPos,
                    LocalRot = localRot,
                    ModelScale = pModelScale,
                    DryMass = pDry,
                    FullCost = pFullCost,
                    TotalMassAtWeld = pTotMass,
                    CoMLocal = pCoMLocal,
                    ParentWeldIndex = parentWeldIdx,
                    ParentNodeId = pNodeId,
                    SelfNodeId = sNodeId,
                    IsAbsorbedRcs = isRcs,
                    IsPhysicsless = isPhysless,
                    SourceTweakScale = tsScale,
                    DepthMaskTransform = dmMask,
                    DepthMaskBodyTransform = dmBody,
                    DepthMaskShader = dmShader,
                    DepthMaskMeshQueue = dmMeshQ,
                    DepthMaskQueue = dmMaskQ,
                    HasTpsOverlay = hasMk3Tps,
                    TpsActive = tpsAct,
                    TpsBindMap = tpsBind,
                    TpsTuckProfile = tpsTuck,
                    TpsMirrorFlipped = tpsFlip,
                    TpsVentralAxis = tpsAxis,
                    VisualDiff = visNode,
                    OrigPartSnapshot = origSnap
                });

                if (isRcs)
                {
                    string zTag = (rcsZoneTags != null && rcsZoneTags.TryGetValue(p, out string z)) ? z : string.Empty;
                    ExtractRcsSpecsForPart(p, i, tsScale, zTag);
                }

                sumAddedDry += pDry;
                sumAddedCost += pFullCost;
                totalMassSum += pTotMass;
                weightedCoMSum += pCoMLocal * pTotMass;

                // 2b. Absorb linear passive functional modules (Reaction Wheels & always-on RTG Generators)
                if (p.Modules != null)
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule pm = p.Modules[m];
                        if (pm is ModuleReactionWheel rw)
                        {
                            sumRwPitch += Mathf.Max(0f, rw.PitchTorque);
                            sumRwYaw += Mathf.Max(0f, rw.YawTorque);
                            sumRwRoll += Mathf.Max(0f, rw.RollTorque);
                            if (rw.torqueResponseSpeed > maxRwSpeed) maxRwSpeed = rw.torqueResponseSpeed;
                            if (rw.resHandler != null && rw.resHandler.inputResources != null)
                            {
                                for (int r = 0; r < rw.resHandler.inputResources.Count; r++)
                                {
                                    ModuleResource mr = rw.resHandler.inputResources[r];
                                    if (mr != null && string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                                        sumRwEc += (float)Math.Max(0.0, mr.rate);
                                }
                            }
                        }
                        else if (pm is ModuleGenerator gen && BPNPPartSafety.IsSafeAbsorbableGenerator(gen, out float ecRate))
                        {
                            sumGenEc += ecRate;
                        }
                    }
                }

                // 3. Collect external stack & open stack AttachNodes on p
                for (int n = 0; n < p.attachNodes.Count; n++)
                {
                    AttachNode an = p.attachNodes[n];
                    if (an == null || an.nodeType == AttachNode.NodeType.Surface) continue;

                    // Skip internal nodes connected to anchor or another absorbed part
                    if (an.attachedPart != null && (an.attachedPart == part || absorbedSet.Contains(an.attachedPart)))
                        continue;

                    string synId = SyntheticNodePrefix + i + "_" + an.id;
                    Vector3 synPos = part.transform.InverseTransformPoint(p.transform.TransformPoint(an.position));
                    Vector3 synOri = part.transform.InverseTransformDirection(p.transform.TransformDirection(an.orientation)).normalized;

                    var synRec = new SyntheticNodeRecord
                    {
                        Id = synId,
                        Position = synPos,
                        Orientation = synOri,
                        Size = an.size,
                        Radius = an.radius,
                        AttachMethod = an.attachMethod,
                        ResourceXFeed = an.ResourceXFeed,
                        OwnerWeldIndex = i,
                        OrigNodeId = an.id
                    };
                    _syntheticNodes.Add(synRec);

                    AttachNode synNode = CreateOrUpdateSyntheticAttachNode(synRec);

                    // If an external child is stack-attached to this node, queue reparenting to Anchor!
                    if (an.attachedPart != null && an.attachedPart.parent == p)
                    {
                        Part extChild = an.attachedPart;
                        AttachNode opp = an.FindOpposingNode();
                        externalStackReparents.Add(new Tuple<Part, AttachNode, AttachNode>(extChild, synNode, opp));
                    }
                }

                // 4. Collect external surface-attached children on p
                if (p.children != null)
                {
                    for (int c = 0; c < p.children.Count; c++)
                    {
                        Part child = p.children[c];
                        if (child == null || absorbedSet.Contains(child)) continue;
                        if (child.attachMode == AttachModes.SRF_ATTACH)
                            externalSurfaceReparents.Add(new Tuple<Part, int>(child, i));
                    }
                }

                // 5. Merge resources from p into Anchor
                if (p.Resources != null)
                {
                    for (int r = 0; r < p.Resources.Count; r++)
                    {
                        PartResource pr = p.Resources[r];
                        if (pr == null) continue;
                        PartResource existing = part.Resources[pr.resourceName];
                        if (existing != null)
                        {
                            existing.maxAmount += pr.maxAmount;
                            existing.amount += pr.amount;
                        }
                        else
                        {
                            part.Resources.Add(pr.resourceName, pr.amount, pr.maxAmount,
                                pr.flowState, pr.isTweakable, pr.hideFlow, pr.isVisible, pr.flowMode);
                        }
                    }
                }
            }

            // 6. Execute external child reparenting BEFORE destroying absorbed parts!
            Part shipRoot = isPreLaunch ? (ship.Parts.Count > 0 ? ship.Parts[0] : null) : EditorLogic.RootPart;
            for (int k = 0; k < externalStackReparents.Count; k++)
            {
                Part child = externalStackReparents[k].Item1;
                AttachNode synNode = externalStackReparents[k].Item2;
                AttachNode oppNode = externalStackReparents[k].Item3;
                if (child == null) continue;

                Part oldParent = child.parent;
                if (oldParent != null)
                {
                    AttachNode oldPn = oldParent.FindAttachNodeByPart(child);
                    if (oldPn != null) oldPn.attachedPart = null;
                    oldParent.removeChild(child);
                }

                child.transform.SetParent(part.transform, true);
                child.parent = part;
                part.addChild(child);
                synNode.attachedPart = child;
                if (oppNode != null) oppNode.attachedPart = part;
                child.attPos = Vector3.zero;
                child.attPos0 = child.transform.localPosition;
                child.attRotation = Quaternion.identity;
                child.attRotation0 = child.transform.localRotation;
                if (shipRoot != null) child.UpdateOrgPosAndRot(shipRoot);
            }

            for (int k = 0; k < externalSurfaceReparents.Count; k++)
            {
                Part child = externalSurfaceReparents[k].Item1;
                int ownerIdx = externalSurfaceReparents[k].Item2;
                if (child == null) continue;

                Part oldParent = child.parent;
                if (oldParent != null) oldParent.removeChild(child);

                child.transform.SetParent(part.transform, true);
                child.parent = part;
                part.addChild(child);
                if (child.srfAttachNode != null)
                    child.srfAttachNode.attachedPart = part;
                child.attPos = Vector3.zero;
                child.attPos0 = child.transform.localPosition;
                child.attRotation = Quaternion.identity;
                child.attRotation0 = child.transform.localRotation;
                if (shipRoot != null) child.UpdateOrgPosAndRot(shipRoot);

                _extSurfaceBinds.Add(new SurfaceChildBindRecord
                {
                    ChildPersistentId = child.persistentId,
                    OwnerWeldIndex = ownerIdx
                });
            }

            // 7. Destroy absorbed parts in reverse BFS order (leaves first so hierarchy stays spotless)
            for (int i = absorbedBfs.Count - 1; i >= 0; i--)
                BPNPTransformUtils.RemoveDetachedLeafPart(absorbedBfs[i], ship);

            // 8. Finalize Anchor state, mass, cost, SystemHeat volume, mass-weighted CoM, geometry, RCS modules, and DragCubes
            isWelded = true;
            weldedPartCount = _weldedParts.Count + 1;
            addedDryMass = sumAddedDry;
            addedFullCost = sumAddedCost;
            absorbedRwPitch = sumRwPitch;
            absorbedRwYaw = sumRwYaw;
            absorbedRwRoll = sumRwRoll;
            absorbedRwEcRate = sumRwEc;
            absorbedRwResponseSpeed = maxRwSpeed;
            absorbedRwEnabled = true;
            absorbedRwAuthorityPct = 100f;
            absorbedGenEcRate = sumGenEc;
            addedSystemHeatVolume = nativeAddedShVol;
            _rwInputVec = Vector3.zero;
            weldedCoMOffset = totalMassSum > 1e-6 ? (weightedCoMSum / (float)totalMassSum) : _baseCoMOffset;
            part.CoMOffset = weldedCoMOffset;
            ApplySystemHeatVolumeBonus();

            if (isPreLaunch)
            {
                if (_rcsGroups.Count > 0)
                    EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: false);
                if (HasAbsorbedSystemHeat || HasAbsorbedCryoTank)
                    EnsureAbsorbedThermalModulesAttached(startImmediatelyInEditor: false);
                EnsureExtendedModulesAttached(startImmediatelyInEditor: false);
                ApplyExtendedLiftAndRadiatorBonuses();
            }
            else
            {
                bool skipDragCubeUpdate = allPhysicslessOrRcs ||
                                          BPNPPartSafety.IsProceduralOrFairingHost(part) ||
                                          part.FindModuleImplementing<ModuleCargoBay>() != null;
                RebuildWeldedGeometry(recalculateDragCubes: !skipDragCubeUpdate);
                if (_rcsGroups.Count > 0)
                {
                    EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: HighLogic.LoadedSceneIsEditor);
                    EnsureAbsorbedRcsEffectsLoaded();
                    RefreshSpawnedRcsModules(reinitWaterfall: false);
                }
                if (HasAbsorbedSystemHeat || HasAbsorbedCryoTank)
                    EnsureAbsorbedThermalModulesAttached(startImmediatelyInEditor: HighLogic.LoadedSceneIsEditor);
                EnsureExtendedModulesAttached(startImmediatelyInEditor: HighLogic.LoadedSceneIsEditor);
                RefreshAbsorbedLightModules();
                ApplyExtendedLiftAndRadiatorBonuses();
                ApplyWeldedVariantLock(true);
                UpdateFixedUpdateEnabled();

                if (HighLogic.LoadedSceneIsEditor)
                    ClusterAdapterState.NotifyTweakScaleMassCost(part);

                UpdatePawVisibility(refreshWindow: true);
            }

            return true;
        }

        /// <summary>
        /// Absorbs standalone leaf RCS parts directly into this Anchor Part — works whether this Anchor
        /// is currently unwelded OR already welded (e.g. a welded tank assembly receiving InternalRCS during
        /// Pre-Launch Auto-Bake or Editor 1-Click Absorb RCS).
        /// When isPreLaunch == true, skips immediate Editor geometry/module OnStart since AssembleForLaunch -> Part.Start()
        /// will build geometry, DepthMask, ModuleRCSFX, Effects, and Waterfall cleanly in one single pass!
        /// </summary>
        internal bool AppendAbsorbedRcsParts(List<Part> rcsParts, ShipConstruct ship, bool isPreLaunch, out string error)
        {
            error = null;
            if (part == null || rcsParts == null || rcsParts.Count == 0 || ship == null)
            {
                error = "No RCS parts to absorb.";
                return false;
            }
            if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(part, out string hostErr, allowAlreadyWelded: true))
            {
                error = hostErr ?? "Host part cannot absorb RCS.";
                return false;
            }

            for (int i = 0; i < rcsParts.Count; i++)
            {
                Part rp = rcsParts[i];
                if (rp == null || rp == part || (rp.children != null && rp.children.Count > 0))
                {
                    error = "Absorbed RCS part must be a leaf child.";
                    return false;
                }
                if (!BPNPPartSafety.IsAbsorbableRcsPart(rp, out string rcsErr))
                {
                    error = rcsErr ?? "Part is not absorbable RCS.";
                    return false;
                }
            }

            CaptureBaseCoM();

            // If starting fresh from unwelded state, snapshot base resources first
            bool wasAlreadyWelded = IsWelded;
            if (!wasAlreadyWelded)
            {
                _baseResources.Clear();
                if (part.Resources != null)
                {
                    for (int r = 0; r < part.Resources.Count; r++)
                    {
                        PartResource pr = part.Resources[r];
                        _baseResources.Add(new BaseResourceRecord
                        {
                            Name = pr.resourceName,
                            Amount = pr.amount,
                            MaxAmount = pr.maxAmount,
                            FlowState = pr.flowState,
                            IsTweakable = pr.isTweakable,
                            HideFlow = pr.hideFlow,
                            IsVisible = pr.isVisible,
                            FlowMode = pr.flowMode
                        });
                    }
                }
                _weldedParts.Clear();
                _syntheticNodes.Clear();
                _extSurfaceBinds.Clear();
                _rcsGroups.Clear();
            }

            Quaternion invAnchorRot = Quaternion.Inverse(part.transform.rotation);
            float curHostDryMass = GetPartDryMass(part);
            float curHostTotalMass = curHostDryMass + part.GetResourceMass();
            Vector3 curHostCoM = wasAlreadyWelded ? weldedCoMOffset : _baseCoMOffset;
            double totalMassSum = curHostTotalMass;
            Vector3 weightedCoMSum = curHostCoM * curHostTotalMass;

            float deltaDry = 0f;
            float deltaCost = 0f;

            // Precompute Fore/Mid/Aft RCS zone split tags (enables independent nose/tail balancing in MechJeb2 & BPNP!)
            Dictionary<Part, string> rcsZoneTags = ComputeRcsZoneTagsForBatch(rcsParts, ship, includeExistingSlots: wasAlreadyWelded);

            for (int i = 0; i < rcsParts.Count; i++)
            {
                Part p = rcsParts[i];
                int slotIdx = _weldedParts.Count;

                Vector3 localPos = part.transform.InverseTransformPoint(p.transform.position);
                Quaternion localRot = invAnchorRot * p.transform.rotation;
                Transform pModel = ClusterGeometryBuilder.FindModelRoot(p);
                Vector3 pModelScale = BPNPTransformUtils.GetSafeModelScale(pModel);

                float pDry = GetPartDryMass(p);
                float pFullCost = GetPartFullCost(p);
                float pTotMass = pDry + p.GetResourceMass();
                Vector3 pCoMLocal = part.transform.InverseTransformPoint(p.transform.TransformPoint(p.CoMOffset));

                var visNode = new ConfigNode("VIS");
                if (isPreLaunch && !p.started)
                    BPNPTransformUtils.CaptureVisualDiffForPreLaunch(p, visNode);
                else
                    BPNPTransformUtils.CaptureVisualDiff(p, visNode);

                ConfigNode origSnap = isPreLaunch ? null : BPNPTransformUtils.CapturePartSnapshot(p, "ORIG_PART");

                string dmMask = string.Empty, dmBody = string.Empty, dmShader = "DepthMask";
                int dmMeshQ = 1000, dmMaskQ = 1999;
                SoftInterop.TryReadDepthMaskConfig(p, out dmMask, out dmBody, out dmShader, out dmMeshQ, out dmMaskQ);

                bool hasMk3Tps = SoftInterop.TryGetTpsOverlayInfo(p, out bool tpsAct, out bool isMk3Tps,
                    out string tpsBind, out string tpsTuck, out bool tpsFlip, out Vector3 tpsAxis) && isMk3Tps;

                float tsScale = BPNPTransformUtils.GetTweakScaleFactor(p);

                _weldedParts.Add(new WeldedPartRecord
                {
                    PartName = p.partInfo.name,
                    LocalPos = localPos,
                    LocalRot = localRot,
                    ModelScale = pModelScale,
                    DryMass = pDry,
                    FullCost = pFullCost,
                    TotalMassAtWeld = pTotMass,
                    CoMLocal = pCoMLocal,
                    ParentWeldIndex = -1,
                    ParentNodeId = string.Empty,
                    SelfNodeId = string.Empty,
                    IsAbsorbedRcs = true,
                    IsPhysicsless = p.physicalSignificance == Part.PhysicalSignificance.NONE,
                    SourceTweakScale = tsScale,
                    DepthMaskTransform = dmMask,
                    DepthMaskBodyTransform = dmBody,
                    DepthMaskShader = dmShader,
                    DepthMaskMeshQueue = dmMeshQ,
                    DepthMaskQueue = dmMaskQ,
                    HasTpsOverlay = hasMk3Tps,
                    TpsActive = tpsAct,
                    TpsBindMap = tpsBind,
                    TpsTuckProfile = tpsTuck,
                    TpsMirrorFlipped = tpsFlip,
                    TpsVentralAxis = tpsAxis,
                    VisualDiff = visNode,
                    OrigPartSnapshot = origSnap
                });

                string zTag = (rcsZoneTags != null && rcsZoneTags.TryGetValue(p, out string z)) ? z : string.Empty;
                ExtractRcsSpecsForPart(p, slotIdx, tsScale, zTag);

                deltaDry += pDry;
                deltaCost += pFullCost;
                totalMassSum += pTotMass;
                weightedCoMSum += pCoMLocal * pTotMass;

                // Absorb any optional RW/RTG or internal buffer resources on the RCS part
                if (p.Modules != null)
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule pm = p.Modules[m];
                        if (pm is ModuleReactionWheel rw)
                        {
                            absorbedRwPitch += Mathf.Max(0f, rw.PitchTorque);
                            absorbedRwYaw += Mathf.Max(0f, rw.YawTorque);
                            absorbedRwRoll += Mathf.Max(0f, rw.RollTorque);
                            if (rw.torqueResponseSpeed > absorbedRwResponseSpeed) absorbedRwResponseSpeed = rw.torqueResponseSpeed;
                            if (rw.resHandler != null && rw.resHandler.inputResources != null)
                            {
                                for (int r = 0; r < rw.resHandler.inputResources.Count; r++)
                                {
                                    ModuleResource mr = rw.resHandler.inputResources[r];
                                    if (mr != null && string.Equals(mr.name, "ElectricCharge", StringComparison.Ordinal))
                                        absorbedRwEcRate += (float)Math.Max(0.0, mr.rate);
                                }
                            }
                        }
                        else if (pm is ModuleGenerator gen && BPNPPartSafety.IsSafeAbsorbableGenerator(gen, out float ecRate))
                        {
                            absorbedGenEcRate += ecRate;
                        }
                    }
                }

                if (p.Resources != null)
                {
                    for (int r = 0; r < p.Resources.Count; r++)
                    {
                        PartResource pr = p.Resources[r];
                        if (pr == null) continue;
                        PartResource existing = part.Resources[pr.resourceName];
                        if (existing != null)
                        {
                            existing.maxAmount += pr.maxAmount;
                            existing.amount += pr.amount;
                        }
                        else
                        {
                            part.Resources.Add(pr.resourceName, pr.amount, pr.maxAmount,
                                pr.flowState, pr.isTweakable, pr.hideFlow, pr.isVisible, pr.flowMode);
                        }
                    }
                }
            }

            // Remove absorbed leaf RCS parts cleanly from ship
            for (int i = rcsParts.Count - 1; i >= 0; i--)
                BPNPTransformUtils.RemoveDetachedLeafPart(rcsParts[i], ship);

            isWelded = true;
            weldedPartCount = _weldedParts.Count + 1;
            addedDryMass = wasAlreadyWelded ? (addedDryMass + deltaDry) : deltaDry;
            addedFullCost = wasAlreadyWelded ? (addedFullCost + deltaCost) : deltaCost;
            weldedCoMOffset = totalMassSum > 1e-6 ? (weightedCoMSum / (float)totalMassSum) : _baseCoMOffset;
            part.CoMOffset = weldedCoMOffset;

            if (isPreLaunch)
            {
                // Attach ModuleRCSFX now so AssembleForLaunch -> Part.Start() runs ModuleBPNPWeld.OnStart() FIRST
                // (creating geometry/DepthMask/BPNP_RCS_G* transforms/Effects) and then ModuleRCSFX.OnStart() natively!
                EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: false);
            }
            else
            {
                RebuildWeldedGeometry(recalculateDragCubes: false);
                EnsureAbsorbedRcsModulesAttached(startImmediatelyInEditor: HighLogic.LoadedSceneIsEditor);
                EnsureAbsorbedRcsEffectsLoaded();
                RefreshSpawnedRcsModules(reinitWaterfall: false);
                ApplyWeldedVariantLock(true);
                UpdateFixedUpdateEnabled();
                if (HighLogic.LoadedSceneIsEditor)
                    ClusterAdapterState.NotifyTweakScaleMassCost(part);
                UpdatePawVisibility(refreshWindow: true);
            }

            return true;
        }

        internal int ExecuteUnweld(ShipConstruct ship)
        {
            if (!IsWelded || part == null || ship == null) return 0;

            // Snapshot any external children currently attached to our synthetic stack nodes OR tracked surface binds
            var stackRebinds = new List<Tuple<Part, int, string, AttachNode>>(); // (child, ownerIdx, origNodeId, childOppNode)
            for (int i = 0; i < _syntheticNodes.Count; i++)
            {
                SyntheticNodeRecord sn = _syntheticNodes[i];
                AttachNode an = part.FindAttachNode(sn.Id);
                if (an != null && an.attachedPart != null && an.attachedPart.parent == part)
                {
                    Part extChild = an.attachedPart;
                    AttachNode opp = an.FindOpposingNode();
                    stackRebinds.Add(new Tuple<Part, int, string, AttachNode>(extChild, sn.OwnerWeldIndex, sn.OrigNodeId, opp));
                }
            }

            var surfBindLookup = new Dictionary<uint, int>(_extSurfaceBinds.Count);
            for (int i = 0; i < _extSurfaceBinds.Count; i++)
                surfBindLookup[_extSurfaceBinds[i].ChildPersistentId] = _extSurfaceBinds[i].OwnerWeldIndex;

            var surfRebinds = new List<Tuple<Part, int>>();
            if (part.children != null)
            {
                for (int c = 0; c < part.children.Count; c++)
                {
                    Part child = part.children[c];
                    if (child == null || child.attachMode != AttachModes.SRF_ATTACH) continue;
                    if (surfBindLookup.TryGetValue(child.persistentId, out int ownerIdx))
                        surfRebinds.Add(new Tuple<Part, int>(child, ownerIdx));
                }
            }

            // Copy weld records before clearing
            var records = new List<WeldedPartRecord>(_weldedParts);
            var baseResCopy = new List<BaseResourceRecord>(_baseResources);
            var synNodeIds = new List<string>(_syntheticNodes.Count);
            for (int i = 0; i < _syntheticNodes.Count; i++) synNodeIds.Add(_syntheticNodes[i].Id);

            // Clear welded meshes, absorbed RCS/Waterfall/Thermal/Extended modules, stale RCS effects, and synthetic nodes on Anchor
            RemoveSpawnedRcsModules();
            ClearLoadedAbsorbedRcsEffects();
            ClearSpawnedWaterfallComponents();
            RemoveSpawnedThermalModules();
            RemoveSpawnedExtendedModules();
            ClearWeldedGeometry();
            for (int i = 0; i < synNodeIds.Count; i++)
            {
                AttachNode an = part.FindAttachNode(synNodeIds[i]);
                if (an != null)
                {
                    if (an.icon != null) UnityEngine.Object.Destroy(an.icon);
                    part.attachNodes.Remove(an);
                }
            }

            // Restore Anchor's pre-weld resources cleanly
            RestoreAnchorBaseResources(baseResCopy);

            _weldedParts.Clear();
            _syntheticNodes.Clear();
            _baseResources.Clear();
            _extSurfaceBinds.Clear();
            _rcsGroups.Clear();
            _absorbedSystemHeatConfig = null;
            _absorbedCryoConfig = null;
            _absorbedCryoTypeName = string.Empty;
            isWelded = false;
            weldedPartCount = 1;
            addedDryMass = 0f;
            addedFullCost = 0f;
            absorbedRwPitch = 0f;
            absorbedRwYaw = 0f;
            absorbedRwRoll = 0f;
            absorbedRwEcRate = 0f;
            absorbedRwResponseSpeed = 30f;
            absorbedRwEnabled = true;
            absorbedRwAuthorityPct = 100f;
            absorbedGenEcRate = 0f;
            addedSystemHeatVolume = 0f;
            addedLiftCoeff = 0f;
            hasWeldedCoL = false;
            weldedCoLOffset = _baseCoLOffset;
            absorbedHasFuelJettison = false;
            absorbedJettisonResource = string.Empty;
            addedStockRadTransfer = 0.0;
            addedStockRadEcRate = 0.0;
            addedShRadConvArea = 0f;
            ClearExtendedSubsystemData();
            ApplySystemHeatVolumeBonus();
            ApplyExtendedLiftAndRadiatorBonuses();
            _rwInputVec = Vector3.zero;
            enabled = false;
            weldedCoMOffset = _baseCoMOffset;
            part.CoMOffset = _baseCoMOffset;

            // Respawn absorbed parts in BFS order (parents always exist before children!)
            var spawned = new Part[records.Count];
            int restoredCount = 0;

            for (int i = 0; i < records.Count; i++)
            {
                WeldedPartRecord rec = records[i];
                if (rec.OrigPartSnapshot == null) continue;

                Part targetParent = (rec.ParentWeldIndex >= 0 && rec.ParentWeldIndex < i && spawned[rec.ParentWeldIndex] != null)
                    ? spawned[rec.ParentWeldIndex]
                    : part;

                Vector3 worldPos = part.transform.TransformPoint(rec.LocalPos);
                Quaternion worldRot = part.transform.rotation * rec.LocalRot;
                Part sp = BPNPTransformUtils.SpawnPartFromSnapshot(rec.OrigPartSnapshot, worldPos, worldRot, targetParent, ship);
                if (sp == null) continue;

                // Restore stack AttachNode link between targetParent and sp
                if (sp.attachMode == AttachModes.STACK && targetParent != null &&
                    !string.IsNullOrEmpty(rec.ParentNodeId) && !string.IsNullOrEmpty(rec.SelfNodeId))
                {
                    AttachNode pn = targetParent.FindAttachNode(rec.ParentNodeId);
                    AttachNode sn = sp.FindAttachNode(rec.SelfNodeId);
                    if (pn != null && sn != null)
                    {
                        pn.attachedPart = sp;
                        sn.attachedPart = targetParent;
                    }
                }

                spawned[i] = sp;
                restoredCount++;
            }

            // Re-attach external stack children back onto their original spawned parts!
            for (int k = 0; k < stackRebinds.Count; k++)
            {
                Part extChild = stackRebinds[k].Item1;
                int ownerIdx = stackRebinds[k].Item2;
                string origNodeId = stackRebinds[k].Item3;
                AttachNode oppNode = stackRebinds[k].Item4;
                if (extChild == null || ownerIdx < 0 || ownerIdx >= spawned.Length || spawned[ownerIdx] == null) continue;

                Part newOwner = spawned[ownerIdx];
                part.removeChild(extChild);
                extChild.transform.SetParent(newOwner.transform, true);
                extChild.parent = newOwner;
                newOwner.addChild(extChild);

                AttachNode origNode = newOwner.FindAttachNode(origNodeId);
                if (origNode != null) origNode.attachedPart = extChild;
                if (oppNode != null) oppNode.attachedPart = newOwner;

                extChild.attPos = Vector3.zero;
                extChild.attPos0 = extChild.transform.localPosition;
                extChild.attRotation = Quaternion.identity;
                extChild.attRotation0 = extChild.transform.localRotation;
                if (EditorLogic.RootPart != null) extChild.UpdateOrgPosAndRot(EditorLogic.RootPart);
            }

            // Re-attach external surface children back onto their original spawned parts!
            for (int k = 0; k < surfRebinds.Count; k++)
            {
                Part extChild = surfRebinds[k].Item1;
                int ownerIdx = surfRebinds[k].Item2;
                if (extChild == null || ownerIdx < 0 || ownerIdx >= spawned.Length || spawned[ownerIdx] == null) continue;

                Part newOwner = spawned[ownerIdx];
                part.removeChild(extChild);
                extChild.transform.SetParent(newOwner.transform, true);
                extChild.parent = newOwner;
                newOwner.addChild(extChild);
                if (extChild.srfAttachNode != null) extChild.srfAttachNode.attachedPart = newOwner;

                extChild.attPos = Vector3.zero;
                extChild.attPos0 = extChild.transform.localPosition;
                extChild.attRotation = Quaternion.identity;
                extChild.attRotation0 = extChild.transform.localRotation;
                if (EditorLogic.RootPart != null) extChild.UpdateOrgPosAndRot(EditorLogic.RootPart);
            }

            bool allWerePhysicslessOrRcs = true;
            for (int i = 0; i < records.Count; i++)
            {
                if (!records[i].IsAbsorbedRcs && !records[i].IsPhysicsless)
                {
                    allWerePhysicslessOrRcs = false;
                    break;
                }
            }

            if (!allWerePhysicslessOrRcs &&
                !BPNPPartSafety.IsProceduralOrFairingHost(part) &&
                part.FindModuleImplementing<ModuleCargoBay>() == null &&
                part.DragCubes != null)
                part.DragCubes.ForceUpdate(true, true, false);

            ApplyWeldedVariantLock(false);
            BPNPTransformUtils.RefreshPartHighlighters(part);

            if (HighLogic.LoadedSceneIsEditor)
                ClusterAdapterState.NotifyTweakScaleMassCost(part);

            UpdatePawVisibility(refreshWindow: true);
            return restoredCount;
        }

        #endregion

        #region Geometry, Synthetic Nodes & Resource Helpers

        private void CaptureBaseCoM()
        {
            if (_baseCoMCaptured || part == null) return;
            Part prefab = part.partInfo != null ? part.partInfo.partPrefab : null;
            _baseCoMOffset = prefab != null ? prefab.CoMOffset : part.CoMOffset;
            _baseCoMCaptured = true;
        }

        private void CaptureBaseSystemHeatVolume()
        {
            if (_baseShVolCaptured || part == null) return;
            Part prefab = part.partInfo != null ? part.partInfo.partPrefab : null;
            if (prefab != null && SoftInterop.TryGetSystemHeatInfo(prefab, out _, out float prefVol, out string prefMid, out _, out _, out _, out _, out _) &&
                !string.Equals(prefMid, AbsorbedShModuleId, StringComparison.Ordinal))
            {
                _baseSystemHeatVolume = prefVol;
            }
            else if (SoftInterop.TryGetSystemHeatInfo(part, out _, out float liveVol, out string liveMid, out _, out _, out _, out _, out _) &&
                     !string.Equals(liveMid, AbsorbedShModuleId, StringComparison.Ordinal))
            {
                _baseSystemHeatVolume = liveVol;
            }
            _baseShVolCaptured = true;
        }

        private void ApplySystemHeatVolumeBonus()
        {
            if (part == null || !_baseShVolCaptured || _baseSystemHeatVolume <= 0f) return;
            if (SoftInterop.TryGetSystemHeatInfo(part, out _, out _, out string mid, out _, out _, out _, out _, out PartModule shMod) &&
                shMod != null && SoftInterop.ShVolume != null &&
                !string.Equals(mid, AbsorbedShModuleId, StringComparison.Ordinal))
            {
                float targetVol = _baseSystemHeatVolume + (IsWelded ? Mathf.Max(0f, addedSystemHeatVolume) : 0f);
                if (targetVol > 0f)
                    SoftInterop.ShVolume.SetValue(shMod, targetVol);
            }
        }

        private void EnsureSyntheticAttachNodesPresent()
        {
            for (int i = 0; i < _syntheticNodes.Count; i++)
                CreateOrUpdateSyntheticAttachNode(_syntheticNodes[i]);
        }

        private AttachNode CreateOrUpdateSyntheticAttachNode(SyntheticNodeRecord rec)
        {
            AttachNode existing = part.FindAttachNode(rec.Id);
            if (existing == null)
            {
                existing = new AttachNode
                {
                    id = rec.Id,
                    owner = part,
                    nodeType = AttachNode.NodeType.Stack
                };
                part.attachNodes.Add(existing);
            }

            existing.position = rec.Position;
            existing.originalPosition = rec.Position;
            existing.orientation = rec.Orientation;
            existing.originalOrientation = rec.Orientation;
            existing.size = rec.Size;
            existing.radius = rec.Radius;
            existing.attachMethod = rec.AttachMethod;
            existing.ResourceXFeed = rec.ResourceXFeed;
            existing.owner = part;
            return existing;
        }

        private void RebuildWeldedGeometry(bool recalculateDragCubes)
        {
            ClearWeldedGeometry();
            if (!IsWelded) return;

            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            for (int i = 0; i < _weldedParts.Count; i++)
            {
                WeldedPartRecord rec = _weldedParts[i];
                AvailablePart ap = PartLoader.getPartInfoByName(rec.PartName);
                if (ap == null) continue;

                Transform slotTf = BPNPTransformUtils.CloneForeignPartPrefab(ap, modelRoot, SlotPrefix + i);
                if (slotTf == null) continue;

                if (rec.VisualDiff != null)
                    BPNPTransformUtils.ApplyVisualDiff(part, ap, slotTf, rec.VisualDiff);

                if (rec.HasTpsOverlay)
                    BPNPTransformUtils.ApplyTpsOverlayToSlot(slotTf, rec.TpsActive, rec.TpsBindMap, rec.TpsTuckProfile, rec.TpsMirrorFlipped, rec.TpsVentralAxis);

                ApplyDepthMaskToSlot(slotTf, rec);
                ApplyRcsTransformNamesForSlot(i, slotTf);
                ApplyExtendedSlotBindings(i, slotTf);

                // Flight-only scene-graph trimmer: destroy unused inactive variant GameObject subtrees
                // (e.g. InternalRCS's 5 inactive angle sub-hierarchies) strictly inside locked absorbed slots!
                if (HighLogic.LoadedSceneIsFlight)
                {
                    if (BPNPTransformUtils.PruneInactiveVariantSubtreesInFlight(slotTf) > 0)
                        _slotsPrunedInFlight = true;
                }

                _slotRoots.Add(slotTf);
            }

            RepositionWeldedSlots();
            ApplyWeldColliderLod();

            if (recalculateDragCubes && part.DragCubes != null)
                part.DragCubes.ForceUpdate(true, true, false);

            BPNPTransformUtils.RefreshPartHighlighters(part);
        }

        private void RepositionWeldedSlots()
        {
            if (_slotRoots.Count == 0 || part == null) return;
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            int count = Mathf.Min(_slotRoots.Count, _weldedParts.Count);
            for (int i = 0; i < count; i++)
            {
                Transform tf = _slotRoots[i];
                if (tf == null) continue;
                WeldedPartRecord rec = _weldedParts[i];

                tf.localPosition = BPNPTransformUtils.PartLocalToModelLocalPos(part.transform, modelRoot, rec.LocalPos);
                tf.localRotation = BPNPTransformUtils.PartLocalToModelLocalRot(modelRoot, rec.LocalRot);
                tf.localScale = BPNPTransformUtils.CompensateScale(rec.ModelScale, modelRoot);
            }
        }

        private void ClearWeldedGeometry()
        {
            _slotRoots.Clear();
            _slotsPrunedInFlight = false;
            _slotDetachDepth = 0;
            _slotDetachModelRoot = null;
            DisposeOwnedDepthMaskMaterials();
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);

            var toDestroy = new List<GameObject>();
            if (modelRoot != null)
            {
                for (int i = 0; i < modelRoot.childCount; i++)
                {
                    Transform c = modelRoot.GetChild(i);
                    if (c != null && c.name.StartsWith(SlotPrefix, StringComparison.Ordinal))
                        toDestroy.Add(c.gameObject);
                }
            }
            if (part != null && part.transform != null)
            {
                for (int i = 0; i < part.transform.childCount; i++)
                {
                    Transform c = part.transform.GetChild(i);
                    if (c != null && c.name.StartsWith(SlotPrefix, StringComparison.Ordinal))
                        toDestroy.Add(c.gameObject);
                }
            }
            for (int i = 0; i < toDestroy.Count; i++)
                UnityEngine.Object.DestroyImmediate(toDestroy[i]);
        }

        #region Absorbed RCS Grouping, DepthMask, Effects & Waterfall Helpers

        private int GetNextRcsGroupId()
        {
            int maxId = -1;
            for (int i = 0; i < _rcsGroups.Count; i++)
                if (_rcsGroups[i].GroupId > maxId) maxId = _rcsGroups[i].GroupId;
            return maxId + 1;
        }

        private Dictionary<Part, string> ComputeRcsZoneTagsForBatch(List<Part> batch, ShipConstruct ship, bool includeExistingSlots)
        {
            if (batch == null || batch.Count == 0 || ship == null || ship.Parts == null || ship.Parts.Count == 0)
                return null;

            BPNPPerformanceSettings settings = BPNPPerformanceSettings.Current;
            if (settings != null && !settings.enableForeAftRcsZoneSplit)
                return null;

            Part root = ship.Parts[0];
            if (root == null) return null;
            Vector3 axisWorld = root.transform.up;
            if (axisWorld.sqrMagnitude < 1e-6f) axisWorld = Vector3.up;
            axisWorld.Normalize();

            // Compute fast mass-weighted vessel CoM in world space
            Vector3 comSum = Vector3.zero;
            double massSum = 0.0;
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part sp = ship.Parts[i];
                if (sp == null) continue;
                float m = GetPartDryMass(sp) + sp.GetResourceMass();
                if (m <= 1e-5f) m = 0.001f;
                comSum += sp.transform.TransformPoint(sp.CoMOffset) * m;
                massSum += m;
            }
            Vector3 shipCoM = massSum > 1e-6 ? (comSum / (float)massSum) : root.transform.position;

            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            int rcsCount = 0;

            for (int i = 0; i < batch.Count; i++)
            {
                Part p = batch[i];
                if (p == null || !BPNPPartSafety.IsAbsorbableRcsPart(p, out _)) continue;
                float z = Vector3.Dot(p.transform.position - shipCoM, axisWorld);
                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
                rcsCount++;
            }

            if (includeExistingSlots && part != null)
            {
                for (int i = 0; i < _weldedParts.Count; i++)
                {
                    if (!_weldedParts[i].IsAbsorbedRcs) continue;
                    Vector3 wp = part.transform.TransformPoint(_weldedParts[i].LocalPos);
                    float z = Vector3.Dot(wp - shipCoM, axisWorld);
                    if (z < minZ) minZ = z;
                    if (z > maxZ) maxZ = z;
                    rcsCount++;
                }
            }

            if (rcsCount < 2) return null;

            // Split Fore/Mid/Aft ONLY when nozzles on this host span > 2.5 m axially OR straddle opposite sides of CoM!
            bool shouldSplit = (maxZ - minZ) > 2.5f || (minZ < -0.6f && maxZ > 0.6f);
            if (!shouldSplit) return null;

            var result = new Dictionary<Part, string>(rcsCount);
            for (int i = 0; i < batch.Count; i++)
            {
                Part p = batch[i];
                if (p == null || !BPNPPartSafety.IsAbsorbableRcsPart(p, out _)) continue;
                float z = Vector3.Dot(p.transform.position - shipCoM, axisWorld);
                string tag = z > 0.6f ? "ZF" : (z < -0.6f ? "ZA" : "ZM");
                result[p] = tag;
            }
            return result;
        }

        private void ExtractRcsSpecsForPart(Part srcPart, int weldSlotIdx, float tsFactor, string zoneTag)
        {
            if (srcPart == null || srcPart.Modules == null) return;

            for (int m = 0; m < srcPart.Modules.Count; m++)
            {
                if (!(srcPart.Modules[m] is ModuleRCS srcRcs)) continue;

                string origTf = string.IsNullOrEmpty(srcRcs.thrusterTransformName) ? "RCSthruster" : srcRcs.thrusterTransformName;
                bool isRcsFx = srcRcs is ModuleRCSFX;
                string origRunFx = isRcsFx ? ((ModuleRCSFX)srcRcs).runningEffectName : string.Empty;

                ConfigNode srcFxNode = FindSourceEffectNode(srcPart, origRunFx);
                ConfigNode srcWfNode = FindSourceWaterfallNodeForRcs(srcPart, origTf);
                string origFxTf = FindDistinctWaterfallFxTransform(srcPart, srcWfNode, origTf);

                ConfigNode rawRcsCfg = BuildRcsConfigNode(srcRcs, out string baseSpecSig, out KSPActionGroup agMask);
                string fxSig = BuildFxAndWaterfallSignature(srcFxNode, srcWfNode, tsFactor);
                string fullSig = string.IsNullOrEmpty(zoneTag)
                    ? (baseSpecSig + "|" + fxSig)
                    : (baseSpecSig + "|" + fxSig + "|" + zoneTag);

                // Try merging into an existing identical RCS group (deduplicates N nozzles into 1 ModuleRCSFX!)
                RcsGroupRecord target = null;
                for (int g = 0; g < _rcsGroups.Count; g++)
                {
                    if (string.Equals(_rcsGroups[g].SpecSignature, fullSig, StringComparison.Ordinal))
                    {
                        target = _rcsGroups[g];
                        break;
                    }
                }

                if (target != null)
                {
                    target.ActionGroupMask |= agMask;
                    target.Bindings.Add(new RcsSlotBinding
                    {
                        WeldSlotIndex = weldSlotIdx,
                        OrigThrusterTransformName = origTf,
                        OrigFxTransformName = origFxTf
                    });
                    continue;
                }

                int gid = GetNextRcsGroupId();
                string nsTf = "BPNP_RCS_G" + gid;
                string nsFxTf = string.IsNullOrEmpty(origFxTf) ? string.Empty : ("BPNP_RCS_FX_G" + gid);
                string nsFx = "bpnp_rcs_fx_" + gid;
                string modType = isRcsFx ? "ModuleRCSFX" : "ModuleRCS";

                rawRcsCfg.SetValue("name", modType, createIfNotFound: true);
                rawRcsCfg.SetValue("stagingEnabled", "False", createIfNotFound: true);
                rawRcsCfg.SetValue("thrusterTransformName", nsTf, createIfNotFound: true);
                if (isRcsFx)
                    rawRcsCfg.SetValue("runningEffectName", nsFx, createIfNotFound: true);

                ConfigNode patchedFx = null;
                if (srcFxNode != null)
                {
                    patchedFx = srcFxNode.CreateCopy();
                    patchedFx.name = nsFx;
                    PatchTransformNamesRecursive(patchedFx, origTf, nsTf);
                }

                ConfigNode patchedWf = null;
                if (srcWfNode != null)
                    patchedWf = BuildPatchedWaterfallConfig(srcWfNode, gid, origTf, nsTf, origFxTf, nsFxTf, tsFactor);

                var grp = new RcsGroupRecord
                {
                    GroupId = gid,
                    SpecSignature = fullSig,
                    ModuleTypeName = modType,
                    ThrusterTransformName = nsTf,
                    FxTransformName = nsFxTf,
                    RunningEffectName = nsFx,
                    ActionGroupMask = agMask,
                    RcsModuleConfig = rawRcsCfg,
                    EffectNode = patchedFx,
                    WaterfallConfig = patchedWf
                };
                grp.Bindings.Add(new RcsSlotBinding
                {
                    WeldSlotIndex = weldSlotIdx,
                    OrigThrusterTransformName = origTf,
                    OrigFxTransformName = origFxTf
                });
                _rcsGroups.Add(grp);
            }
        }

        private static string FindDistinctWaterfallFxTransform(Part srcPart, ConfigNode srcWfNode, string origTf)
        {
            if (srcPart == null || srcWfNode == null) return string.Empty;
            ConfigNode[] tmpls = srcWfNode.GetNodes("TEMPLATE");
            for (int i = 0; i < tmpls.Length; i++)
            {
                string parentTf = tmpls[i].GetValue("overrideParentTransform");
                if (string.IsNullOrEmpty(parentTf) || string.Equals(parentTf, origTf, StringComparison.Ordinal))
                    continue;
                if (srcPart.FindModelTransform(parentTf) != null)
                    return parentTf;
            }
            return string.Empty;
        }

        private static ConfigNode BuildRcsConfigNode(ModuleRCS rcs, out string specSig, out KSPActionGroup actionMask)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var cfg = new ConfigNode("MODULE");
            cfg.AddValue("thrusterPower", rcs.thrusterPower.ToString("R", inv));
            cfg.AddValue("resourceName", rcs.resourceName ?? "MonoPropellant");
            cfg.AddValue("resourceFlowMode", rcs.resourceFlowMode ?? "STAGE_PRIORITY_FLOW");
            cfg.AddValue("useZaxis", rcs.useZaxis);
            cfg.AddValue("useLever", rcs.useLever);
            cfg.AddValue("requiresFuel", rcs.requiresFuel);
            cfg.AddValue("shieldedCanThrust", rcs.shieldedCanThrust);
            cfg.AddValue("fullThrust", rcs.fullThrust);
            cfg.AddValue("fullThrustMin", rcs.fullThrustMin.ToString("R", inv));
            cfg.AddValue("EPSILON", rcs.EPSILON.ToString("R", inv));
            cfg.AddValue("precisionFactor", rcs.precisionFactor.ToString("R", inv));
            cfg.AddValue("useThrustCurve", rcs.useThrustCurve);
            cfg.AddValue("rcsEnabled", rcs.rcsEnabled);
            cfg.AddValue("thrustPercentage", rcs.thrustPercentage.ToString("R", inv));
            cfg.AddValue("enableYaw", rcs.enableYaw);
            cfg.AddValue("enablePitch", rcs.enablePitch);
            cfg.AddValue("enableRoll", rcs.enableRoll);
            cfg.AddValue("enableX", rcs.enableX);
            cfg.AddValue("enableY", rcs.enableY);
            cfg.AddValue("enableZ", rcs.enableZ);
            cfg.AddValue("useThrottle", rcs.useThrottle);
            cfg.AddValue("showToggles", rcs.showToggles);
            if (!string.IsNullOrEmpty(rcs.fxPrefabName)) cfg.AddValue("fxPrefabName", rcs.fxPrefabName);
            if (!string.IsNullOrEmpty(rcs.fxPrefix)) cfg.AddValue("fxPrefix", rcs.fxPrefix);
            cfg.AddValue("fxOffset", KSPUtil.WriteVector(rcs.fxOffset));
            cfg.AddValue("fxOffsetRot", KSPUtil.WriteVector(rcs.fxOffsetRot));

            var sb = new System.Text.StringBuilder(160);
            sb.Append(rcs is ModuleRCSFX ? "FX|" : "LG|");
            sb.Append(rcs.thrusterPower.ToString("F4", inv)).Append('|');
            sb.Append(rcs.useZaxis ? '1' : '0');
            sb.Append(rcs.useLever ? '1' : '0');
            sb.Append(rcs.requiresFuel ? '1' : '0');
            sb.Append(rcs.shieldedCanThrust ? '1' : '0');
            sb.Append(rcs.fullThrust ? '1' : '0');
            sb.Append(rcs.rcsEnabled ? '1' : '0');
            sb.Append(rcs.enableYaw ? '1' : '0');
            sb.Append(rcs.enablePitch ? '1' : '0');
            sb.Append(rcs.enableRoll ? '1' : '0');
            sb.Append(rcs.enableX ? '1' : '0');
            sb.Append(rcs.enableY ? '1' : '0');
            sb.Append(rcs.enableZ ? '1' : '0');
            sb.Append(rcs.useThrottle ? '1' : '0').Append('|');
            sb.Append(rcs.thrustPercentage.ToString("F1", inv)).Append('|');

            if (rcs.atmosphereCurve != null)
            {
                ConfigNode acNode = cfg.AddNode("atmosphereCurve");
                rcs.atmosphereCurve.Save(acNode);
                if (rcs.atmosphereCurve.Curve != null)
                {
                    Keyframe[] keys = rcs.atmosphereCurve.Curve.keys;
                    for (int i = 0; i < keys.Length; i++)
                    {
                        sb.Append(keys[i].time.ToString("F2", inv)).Append(':')
                          .Append(keys[i].value.ToString("F1", inv)).Append(',');
                    }
                }
            }
            sb.Append('|');

            if (rcs.useThrustCurve && rcs.thrustCurve != null)
            {
                ConfigNode tcNode = cfg.AddNode("thrustCurve");
                rcs.thrustCurve.Save(tcNode);
                sb.Append("TC|");
            }

            if (rcs.propellants != null && rcs.propellants.Count > 0)
            {
                for (int i = 0; i < rcs.propellants.Count; i++)
                {
                    Propellant pr = rcs.propellants[i];
                    if (pr == null || string.IsNullOrEmpty(pr.name)) continue;
                    ConfigNode pn = cfg.AddNode("PROPELLANT");
                    pn.AddValue("name", pr.name);
                    pn.AddValue("ratio", pr.ratio.ToString("R", inv));
                    pn.AddValue("resourceFlowMode", pr.GetFlowMode().ToString());
                    pn.AddValue("DrawGauge", pr.drawStackGauge);
                    pn.AddValue("ignoreForIsp", pr.ignoreForIsp);

                    sb.Append(pr.name).Append(':').Append(pr.ratio.ToString("F4", inv)).Append(':')
                      .Append(pr.GetFlowMode()).Append(';');
                }
            }
            else
            {
                ConfigNode pn = cfg.AddNode("PROPELLANT");
                pn.AddValue("name", rcs.resourceName ?? "MonoPropellant");
                pn.AddValue("ratio", "1.0");
                pn.AddValue("resourceFlowMode", rcs.resourceFlowMode ?? "STAGE_PRIORITY_FLOW");
                sb.Append(rcs.resourceName ?? "MonoPropellant").Append(":1;");
            }

            actionMask = KSPActionGroup.None;
            BaseAction toggleAct = rcs.Actions != null ? rcs.Actions["ToggleAction"] : null;
            if (toggleAct != null) actionMask = toggleAct.actionGroup;

            specSig = sb.ToString();
            return cfg;
        }

        private static ConfigNode FindSourceEffectNode(Part srcPart, string runningEffectName)
        {
            if (srcPart == null || srcPart.partInfo == null || string.IsNullOrEmpty(runningEffectName)) return null;
            ConfigNode partCfg = srcPart.partInfo.partConfig;
            if (partCfg == null) return null;
            ConfigNode effectsRoot = partCfg.GetNode("EFFECTS");
            return effectsRoot != null ? effectsRoot.GetNode(runningEffectName) : null;
        }

        private static ConfigNode FindSourceWaterfallNodeForRcs(Part srcPart, string origThrusterTf)
        {
            if (srcPart == null || srcPart.partInfo == null) return null;
            SoftInterop.EnsureInitialized();
            if (SoftInterop.WaterfallModuleType == null) return null;

            // 1. Prefer live srcPart ModuleWaterfallFX.config (captures B9PartSwitch subtype overrides),
            //    then fall back to prefab ModuleWaterfallFX.config (exact post-MM controllers & templates!)
            ConfigNode fallback = null;
            if (SoftInterop.WfConfig != null)
            {
                for (int i = 0; i < srcPart.Modules.Count; i++)
                {
                    PartModule pm = srcPart.Modules[i];
                    if (pm == null || !SoftInterop.WaterfallModuleType.IsAssignableFrom(pm.GetType())) continue;
                    ConfigNode cfg = SoftInterop.WfConfig.GetValue(pm) as ConfigNode;
                    if (cfg == null) continue;
                    if (WaterfallNodeMatchesRcs(cfg, origThrusterTf, out bool exact))
                    {
                        if (exact) return cfg;
                        if (fallback == null) fallback = cfg;
                    }
                }
            }

            Part prefab = srcPart.partInfo.partPrefab;
            if (fallback == null && prefab != null && SoftInterop.WfConfig != null)
            {
                for (int i = 0; i < prefab.Modules.Count; i++)
                {
                    PartModule pm = prefab.Modules[i];
                    if (pm == null || !SoftInterop.WaterfallModuleType.IsAssignableFrom(pm.GetType())) continue;
                    ConfigNode cfg = SoftInterop.WfConfig.GetValue(pm) as ConfigNode;
                    if (cfg == null) continue;
                    if (WaterfallNodeMatchesRcs(cfg, origThrusterTf, out bool exact))
                    {
                        if (exact) return cfg;
                        if (fallback == null) fallback = cfg;
                    }
                }
            }

            // 2. Fallback to partConfig MODULE nodes
            if (fallback == null && srcPart.partInfo.partConfig != null)
            {
                ConfigNode[] mods = srcPart.partInfo.partConfig.GetNodes("MODULE");
                for (int i = 0; i < mods.Length; i++)
                {
                    if (!string.Equals(mods[i].GetValue("name"), "ModuleWaterfallFX", StringComparison.Ordinal)) continue;
                    if (WaterfallNodeMatchesRcs(mods[i], origThrusterTf, out bool exact))
                    {
                        if (exact) return mods[i];
                        if (fallback == null) fallback = mods[i];
                    }
                }
            }

            return fallback;
        }

        private static bool WaterfallNodeMatchesRcs(ConfigNode wfNode, string origThrusterTf, out bool exactMatch)
        {
            exactMatch = false;
            if (wfNode == null) return false;
            ConfigNode[] ctrls = wfNode.GetNodes("CONTROLLER");
            for (int i = 0; i < ctrls.Length; i++)
            {
                string linked = ctrls[i].GetValue("linkedTo");
                if (!string.Equals(linked, "rcs", StringComparison.OrdinalIgnoreCase)) continue;
                string tf = ctrls[i].GetValue("thrusterTransformName");
                if (string.IsNullOrEmpty(tf))
                    return true;
                if (string.Equals(tf, origThrusterTf, StringComparison.Ordinal))
                {
                    exactMatch = true;
                    return true;
                }
            }
            return false;
        }

        private static string BuildFxAndWaterfallSignature(ConfigNode fxNode, ConfigNode wfNode, float tsFactor)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder(64);
            sb.Append("S").Append(tsFactor.ToString("F3", inv)).Append('|');
            if (fxNode != null)
            {
                for (int i = 0; i < fxNode.nodes.Count; i++)
                {
                    ConfigNode sub = fxNode.nodes[i];
                    sb.Append(sub.name).Append(':');
                    string clip = sub.GetValue("clip") ?? sub.GetValue("modelName") ?? string.Empty;
                    sb.Append(clip).Append(',');
                }
            }
            sb.Append('|');
            if (wfNode != null)
            {
                ConfigNode[] tmpls = wfNode.GetNodes("TEMPLATE");
                for (int i = 0; i < tmpls.Length; i++)
                {
                    sb.Append(tmpls[i].GetValue("templateName") ?? string.Empty).Append('@')
                      .Append(tmpls[i].GetValue("scale") ?? string.Empty).Append('@')
                      .Append(tmpls[i].GetValue("position") ?? string.Empty).Append(',');
                }
                ConfigNode[] effs = wfNode.GetNodes("EFFECT");
                for (int i = 0; i < effs.Length; i++)
                    sb.Append("E:").Append(effs[i].GetValue("name") ?? string.Empty).Append(',');
            }
            return sb.ToString();
        }

        private static void PatchTransformNamesRecursive(ConfigNode node, string origTf, string newTf)
        {
            if (node == null) return;
            for (int i = 0; i < node.values.Count; i++)
            {
                ConfigNode.Value v = node.values[i];
                if (string.Equals(v.name, "transformName", StringComparison.Ordinal) &&
                    (string.IsNullOrEmpty(origTf) || string.Equals(v.value, origTf, StringComparison.Ordinal)))
                {
                    v.value = newTf;
                }
            }
            for (int i = 0; i < node.nodes.Count; i++)
                PatchTransformNamesRecursive(node.nodes[i], origTf, newTf);
        }

        private static ConfigNode BuildPatchedWaterfallConfig(
            ConfigNode srcWf,
            int groupId,
            string origTf,
            string newTf,
            string origFxTf,
            string newFxTf,
            float tsFactor)
        {
            ConfigNode copy = srcWf.CreateCopy();
            copy.name = "MODULE";
            copy.SetValue("name", "ModuleWaterfallFX", createIfNotFound: true);
            copy.SetValue("moduleID", "BPNP_WF_G" + groupId, createIfNotFound: true);

            // Bind every RCS controller strictly to this group's namespaced ModuleRCSFX transform!
            ConfigNode[] ctrls = copy.GetNodes("CONTROLLER");
            for (int i = 0; i < ctrls.Length; i++)
            {
                string linked = ctrls[i].GetValue("linkedTo");
                if (string.Equals(linked, "rcs", StringComparison.OrdinalIgnoreCase))
                    ctrls[i].SetValue("thrusterTransformName", newTf, createIfNotFound: true);
            }

            bool hasDistinctFxTf = !string.IsNullOrEmpty(origFxTf) && !string.IsNullOrEmpty(newFxTf);
            bool scalePlume = Mathf.Abs(tsFactor - 1f) > 0.005f;
            ConfigNode[] tmpls = copy.GetNodes("TEMPLATE");
            for (int i = 0; i < tmpls.Length; i++)
            {
                ConfigNode tn = tmpls[i];
                string curParent = tn.GetValue("overrideParentTransform");
                string targetParent = (hasDistinctFxTf && string.Equals(curParent, origFxTf, StringComparison.Ordinal))
                    ? newFxTf
                    : newTf;
                tn.SetValue("overrideParentTransform", targetParent, createIfNotFound: true);
                if (scalePlume)
                {
                    if (tn.HasValue("position"))
                        tn.SetValue("position", KSPUtil.WriteVector(KSPUtil.ParseVector3(tn.GetValue("position")) * tsFactor));
                    if (tn.HasValue("scale"))
                        tn.SetValue("scale", KSPUtil.WriteVector(KSPUtil.ParseVector3(tn.GetValue("scale")) * tsFactor));
                }
            }

            ConfigNode[] effs = copy.GetNodes("EFFECT");
            for (int i = 0; i < effs.Length; i++)
            {
                ConfigNode en = effs[i];
                string pName = en.GetValue("parentName");
                if (hasDistinctFxTf && string.Equals(pName, origFxTf, StringComparison.Ordinal))
                    en.SetValue("parentName", newFxTf, createIfNotFound: true);
                else if (string.IsNullOrEmpty(pName) || string.Equals(pName, origTf, StringComparison.Ordinal))
                    en.SetValue("parentName", newTf, createIfNotFound: true);
            }

            return copy;
        }

        /// <summary>
        /// Idempotently attaches (or re-binds after Alt+Click copy) a real KSP ModuleRCS/ModuleRCSFX
        /// for each absorbed RCS group on part.Modules so KSP, MechJeb2, Delta-V, PAW, Action Groups,
        /// and ProtoPartSnapshot.Load all treat it 100% natively!
        /// </summary>
        private void EnsureAbsorbedRcsModulesAttached(bool startImmediatelyInEditor)
        {
            if (part == null || _rcsGroups.Count == 0) return;

            _spawnedRcsModules.Clear();
            var existingRcs = part.GetComponents<ModuleRCS>();

            for (int i = 0; i < _rcsGroups.Count; i++)
            {
                RcsGroupRecord grp = _rcsGroups[i];
                if (grp.RcsModuleConfig == null) continue;

                // Check if already attached (idempotent for OnWasCopied / repeated calls / append)
                ModuleRCS found = null;
                for (int e = 0; e < existingRcs.Length; e++)
                {
                    if (existingRcs[e] != null &&
                        string.Equals(existingRcs[e].thrusterTransformName, grp.ThrusterTransformName, StringComparison.Ordinal))
                    {
                        found = existingRcs[e];
                        break;
                    }
                }

                if (found == null)
                {
                    ConfigNode modCfg = grp.RcsModuleConfig.CreateCopy();
                    modCfg.name = "MODULE";
                    modCfg.SetValue("name", grp.ModuleTypeName, createIfNotFound: true);
                    modCfg.SetValue("stagingEnabled", "False", createIfNotFound: true);
                    modCfg.SetValue("thrusterTransformName", grp.ThrusterTransformName, createIfNotFound: true);
                    if (grp.ModuleTypeName == "ModuleRCSFX")
                        modCfg.SetValue("runningEffectName", grp.RunningEffectName, createIfNotFound: true);

                    PartModule added = part.AddModule(modCfg, forceAwake: true);
                    found = added as ModuleRCS;
                    if (found != null)
                    {
                        // CRITICAL: ModuleRCS.thrustForces is NOT initialized by OnAwake() (Unity only populates it
                        // to float[0] when deserializing from a prefab). Without this, ModuleRCS.FindThrusters() throws
                        // NullReferenceException on `if (thrustForces.Length != count)` and FixedUpdate never fires!
                        if (found.thrustForces == null) found.thrustForces = Array.Empty<float>();
                        if (found.thrusterTransforms == null) found.thrusterTransforms = new List<Transform>();
                        if (found.thrusterFX == null) found.thrusterFX = new List<FXGroup>();

                        found.stagingEnabled = false;
                        if (grp.ActionGroupMask != KSPActionGroup.None)
                        {
                            BaseAction ta = found.Actions != null ? found.Actions["ToggleAction"] : null;
                            if (ta != null) ta.actionGroup |= grp.ActionGroupMask;
                        }
                        if (startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                        {
                            try
                            {
                                found.OnStart(StartState.Editor);
                                found.OnStartFinished(StartState.Editor);
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning("[BestPartIsNoPart] Absorbed RCS Editor start warning: " + ex.Message);
                            }
                        }
                    }
                }

                if (found != null)
                {
                    if (found.thrustForces == null) found.thrustForces = Array.Empty<float>();
                    if (found.thrusterTransforms == null) found.thrusterTransforms = new List<Transform>();
                    if (found.thrusterFX == null) found.thrusterFX = new List<FXGroup>();
                    _spawnedRcsModules.Add(found);
                }
            }
        }

        private void RemoveSpawnedRcsModules()
        {
            if (part == null)
            {
                _spawnedRcsModules.Clear();
                return;
            }

            // Collect both tracked modules AND any leftover BPNP_RCS_G* ModuleRCS on this part
            var toRemove = new List<ModuleRCS>(_spawnedRcsModules.Count);
            var allRcs = part.GetComponents<ModuleRCS>();
            for (int i = 0; i < allRcs.Length; i++)
            {
                ModuleRCS r = allRcs[i];
                if (r == null) continue;
                if (_spawnedRcsModules.Contains(r) ||
                    (!string.IsNullOrEmpty(r.thrusterTransformName) &&
                     r.thrusterTransformName.StartsWith("BPNP_RCS_G", StringComparison.Ordinal)))
                {
                    toRemove.Add(r);
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                ModuleRCS r = toRemove[i];
                try { r.DeactivateFX(); } catch { }
                try { part.RemoveModule(r); }
                catch { UnityEngine.Object.Destroy(r); }
            }

            _spawnedRcsModules.Clear();
        }

        private void SyncLiveRcsModulesToGroups()
        {
            if (_rcsGroups.Count == 0 || part == null) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var allRcs = part.GetComponents<ModuleRCS>();

            for (int i = 0; i < _rcsGroups.Count; i++)
            {
                RcsGroupRecord grp = _rcsGroups[i];
                if (grp.RcsModuleConfig == null) continue;

                ModuleRCS live = null;
                for (int r = 0; r < allRcs.Length; r++)
                {
                    if (allRcs[r] != null &&
                        string.Equals(allRcs[r].thrusterTransformName, grp.ThrusterTransformName, StringComparison.Ordinal))
                    {
                        live = allRcs[r];
                        break;
                    }
                }
                if (live == null) continue;

                grp.RcsModuleConfig.SetValue("rcsEnabled", live.rcsEnabled.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("thrustPercentage", live.thrustPercentage.ToString("R", inv), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enableYaw", live.enableYaw.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enablePitch", live.enablePitch.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enableRoll", live.enableRoll.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enableX", live.enableX.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enableY", live.enableY.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("enableZ", live.enableZ.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("useThrottle", live.useThrottle.ToString(), createIfNotFound: true);
                grp.RcsModuleConfig.SetValue("fullThrust", live.fullThrust.ToString(), createIfNotFound: true);

                BaseAction ta = live.Actions != null ? live.Actions["ToggleAction"] : null;
                if (ta != null) grp.ActionGroupMask = ta.actionGroup;
            }
        }

        private void ApplyRcsTransformNamesForSlot(int slotIdx, Transform slotTf)
        {
            if (slotTf == null || _rcsGroups.Count == 0) return;

            for (int g = 0; g < _rcsGroups.Count; g++)
            {
                RcsGroupRecord grp = _rcsGroups[g];
                for (int b = 0; b < grp.Bindings.Count; b++)
                {
                    if (grp.Bindings[b].WeldSlotIndex != slotIdx) continue;
                    string origName = grp.Bindings[b].OrigThrusterTransformName;
                    if (string.IsNullOrEmpty(origName)) continue;

                    // Rename ONLY active-variant transforms to grp.ThrusterTransformName; rename inactive-variant
                    // copies (e.g. InternalRCS's 5 unused angle GameObjects) so ModuleRCS.FixedUpdate skips them!
                    RenameRcsTransformsRecursive(slotTf, slotTf, origName, grp.ThrusterTransformName);

                    string origFxName = grp.Bindings[b].OrigFxTransformName;
                    if (!string.IsNullOrEmpty(origFxName) && !string.IsNullOrEmpty(grp.FxTransformName))
                        RenameRcsTransformsRecursive(slotTf, slotTf, origFxName, grp.FxTransformName);
                }
            }
        }

        private static void RenameRcsTransformsRecursive(Transform cur, Transform slotRoot, string origName, string activeNewName)
        {
            if (cur == null) return;
            if (cur != slotRoot && string.Equals(cur.name, origName, StringComparison.Ordinal))
            {
                cur.name = BPNPTransformUtils.IsTransformActiveWithinRoot(cur, slotRoot)
                    ? activeNewName
                    : "_bpnp_inactive_rcs";
            }
            for (int i = 0; i < cur.childCount; i++)
                RenameRcsTransformsRecursive(cur.GetChild(i), slotRoot, origName, activeNewName);
        }

        private void EnsureAbsorbedRcsEffectsLoaded()
        {
            if (part == null || _rcsGroups.Count == 0) return;

            var fxWrapper = new ConfigNode("EFFECTS");
            bool anyNew = false;

            for (int i = 0; i < _rcsGroups.Count; i++)
            {
                RcsGroupRecord grp = _rcsGroups[i];
                if (grp.EffectNode == null || string.IsNullOrEmpty(grp.RunningEffectName)) continue;
                if (!_loadedRcsEffectNames.Add(grp.RunningEffectName)) continue;

                ConfigNode copy = grp.EffectNode.CreateCopy();
                copy.name = grp.RunningEffectName;
                fxWrapper.AddNode(copy);
                anyNew = true;
            }

            if (anyNew)
            {
                try
                {
                    part.LoadEffects(fxWrapper);
                    part.InitializeEffects();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[BestPartIsNoPart] Absorbed RCS LoadEffects warning: " + ex.Message);
                }
            }
        }

        private void ClearLoadedAbsorbedRcsEffects()
        {
            _loadedRcsEffectNames.Clear();
            if (part == null || part.Effects == null) return;
            SoftInterop.EnsureInitialized();
            if (SoftInterop.EffectListDict == null) return;

            try
            {
                var dict = SoftInterop.EffectListDict.GetValue(part.Effects) as Dictionary<string, List<EffectBehaviour>>;
                if (dict == null || dict.Count == 0) return;

                var staleKeys = new List<string>(4);
                foreach (var kv in dict)
                {
                    if (kv.Key != null && kv.Key.StartsWith("bpnp_rcs_fx_", StringComparison.Ordinal))
                        staleKeys.Add(kv.Key);
                }

                for (int i = 0; i < staleKeys.Count; i++)
                {
                    string key = staleKeys[i];
                    if (dict.TryGetValue(key, out List<EffectBehaviour> fxList) && fxList != null)
                    {
                        for (int k = 0; k < fxList.Count; k++)
                        {
                            if (fxList[k] != null) UnityEngine.Object.Destroy(fxList[k]);
                        }
                    }
                    dict.Remove(key);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[BestPartIsNoPart] ClearLoadedAbsorbedRcsEffects warning: " + ex.Message);
            }
        }

        private void RefreshSpawnedRcsModules(bool reinitWaterfall)
        {
            if (part == null || _rcsGroups.Count == 0) return;
            BPNPTransformUtils.RefreshRcsModules(part, reinitWaterfallIfFlight: reinitWaterfall);
        }

        private void SpawnAbsorbedWaterfallModulesInFlight()
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || _rcsGroups.Count == 0) return;
            SoftInterop.EnsureInitialized();
            if (SoftInterop.WaterfallModuleType == null || SoftInterop.WfConfig == null) return;

            ClearSpawnedWaterfallComponents();

            for (int i = 0; i < _rcsGroups.Count; i++)
            {
                RcsGroupRecord grp = _rcsGroups[i];
                if (grp.WaterfallConfig == null) continue;

                try
                {
                    // Attach as Unity Component (outside part.Modules) so ProtoPartSnapshot NEVER serializes
                    // a foreign ModuleWaterfallFX that would NRE in Waterfall.FetchConfigFromPrefab() on quickload,
                    // while Unity's Start()/LateUpdate(), MoarPlumes, and WaterfallTaaFix all discover it natively!
                    var wfComp = part.gameObject.AddComponent(SoftInterop.WaterfallModuleType) as PartModule;
                    if (wfComp == null) continue;

                    wfComp.part = part;
                    if (SoftInterop.WfModuleId != null)
                        SoftInterop.WfModuleId.SetValue(wfComp, "BPNP_WF_G" + grp.GroupId);
                    SoftInterop.WfConfig.SetValue(wfComp, grp.WaterfallConfig.CreateCopy());
                    _spawnedWaterfallComponents.Add(wfComp);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[BestPartIsNoPart] Absorbed Waterfall RCS init warning: " + ex.Message);
                }
            }
        }

        private void ClearSpawnedWaterfallComponents()
        {
            for (int i = 0; i < _spawnedWaterfallComponents.Count; i++)
            {
                PartModule wf = _spawnedWaterfallComponents[i];
                if (wf != null) UnityEngine.Object.Destroy(wf);
            }
            _spawnedWaterfallComponents.Clear();
        }

        private void ApplyDepthMaskToSlot(Transform slotTf, WeldedPartRecord rec)
        {
            if (slotTf == null || rec == null || string.IsNullOrEmpty(rec.DepthMaskTransform)) return;

            Shader depthShader = Shader.Find(string.IsNullOrEmpty(rec.DepthMaskShader) ? "DepthMask" : rec.DepthMaskShader)
                                 ?? Shader.Find("DepthMask");
            if (depthShader == null) return;

            if (_sharedDepthMaskMat == null)
            {
                _sharedDepthMaskMat = new Material(depthShader)
                {
                    name = "BPNP_SharedDepthMask",
                    renderQueue = rec.DepthMaskQueue
                };
                _ownedDepthMaskMaterials.Add(_sharedDepthMaskMat);
            }

            // 1. Collect all mask transforms inside this absorbed slot
            var maskSet = new HashSet<Transform>();
            CollectNamedTransformsRecursive(slotTf, rec.DepthMaskTransform, maskSet);
            if (maskSet.Count == 0) return;

            // 2. Lower renderQueue on this absorbed slot's recessed body renderers ONLY (Anchor stays at 2000!)
            Transform bodyRoot = string.IsNullOrEmpty(rec.DepthMaskBodyTransform)
                ? slotTf
                : (ClusterGeometryBuilder.FindChildRecursive(slotTf, rec.DepthMaskBodyTransform) ?? slotTf);

            var rends = bodyRoot.GetComponentsInChildren<Renderer>(includeInactive: true);
            for (int i = 0; i < rends.Length; i++)
            {
                Renderer r = rends[i];
                if (r == null || maskSet.Contains(r.transform)) continue;

                Material[] mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;
                bool anyChanged = false;
                for (int m = 0; m < mats.Length; m++)
                {
                    Material srcMat = mats[m];
                    if (srcMat == null) continue;
                    int rq = srcMat.renderQueue;
                    if (rq > rec.DepthMaskQueue)
                    {
                        int targetQ = rec.DepthMaskMeshQueue + (rq - 2000) / 2;
                        mats[m] = GetOrCreateQueuedBodyMaterial(srcMat, targetQ);
                        anyChanged = true;
                    }
                }
                if (anyChanged) r.sharedMaterials = mats;
            }

            // 3. Assign shared DepthMask cutout material to every mask renderer in this slot
            foreach (Transform maskTf in maskSet)
            {
                Renderer mr = maskTf != null ? maskTf.GetComponent<Renderer>() : null;
                if (mr == null) continue;
                mr.sharedMaterial = _sharedDepthMaskMat;
            }
        }

        private Material GetOrCreateQueuedBodyMaterial(Material baseMat, int targetQueue)
        {
            long key = ((long)baseMat.GetInstanceID() << 32) | (uint)targetQueue;
            if (_depthMaskBodyMatCache.TryGetValue(key, out Material cached) && cached != null)
                return cached;

            var clone = new Material(baseMat)
            {
                name = baseMat.name + "_BPNP_Q" + targetQueue,
                renderQueue = targetQueue
            };
            _depthMaskBodyMatCache[key] = clone;
            _ownedDepthMaskMaterials.Add(clone);
            return clone;
        }

        private void DisposeOwnedDepthMaskMaterials()
        {
            for (int i = 0; i < _ownedDepthMaskMaterials.Count; i++)
            {
                Material m = _ownedDepthMaskMaterials[i];
                if (m != null) UnityEngine.Object.Destroy(m);
            }
            _ownedDepthMaskMaterials.Clear();
            _depthMaskBodyMatCache.Clear();
            _sharedDepthMaskMat = null;
        }

        private static void CollectNamedTransformsRecursive(Transform root, string targetName, HashSet<Transform> results)
        {
            if (root == null) return;
            if (string.Equals(root.name, targetName, StringComparison.Ordinal))
                results.Add(root);
            for (int i = 0; i < root.childCount; i++)
                CollectNamedTransformsRecursive(root.GetChild(i), targetName, results);
        }

        #endregion

        #region Absorbed SystemHeat & CryoTank Helpers

        /// <summary>
        /// Captures SystemHeat and CryoTank configurations from absorbed parts BEFORE they are destroyed.
        /// - If the Anchor already has a native ModuleSystemHeat, accumulates volume into nativeAddedShVol.
        /// - If the Anchor lacks ModuleSystemHeat (e.g. Command Pod, Probe Core, Structural Adapter), builds
        ///   a clean dynamic ModuleSystemHeat ConfigNode summing all absorbed loop volumes.
        /// - If the Anchor lacks ModuleSystemHeatCryoTank / ModuleCryoTank while absorbed tank(s) have one,
        ///   extracts the authoritative MODULE ConfigNode (with all unique BOILOFFCONFIG subnodes &amp; live
        ///   CoolingEnabled state) so SystemHeat &amp; CryoTank PAW + simulation remain 100% functional on Anchor!
        /// </summary>
        private void CaptureAbsorbedThermalConfigs(List<Part> absorbedBfs, out float nativeAddedShVol)
        {
            nativeAddedShVol = 0f;
            _absorbedSystemHeatConfig = null;
            _absorbedCryoConfig = null;
            _absorbedCryoTypeName = string.Empty;

            if (part == null || absorbedBfs == null || absorbedBfs.Count == 0) return;
            SoftInterop.EnsureInitialized();

            bool anchorHasNativeSh = SoftInterop.TryGetSystemHeatInfo(
                part, out _, out _, out string anchorShId, out _, out _, out _, out _, out PartModule anchorShMod) &&
                anchorShMod != null && !string.Equals(anchorShId, AbsorbedShModuleId, StringComparison.Ordinal);

            bool anchorHasNativeCryo = SoftInterop.TryGetCryoInfo(
                part, out _, out _, out _, out PartModule anchorCryoMod) &&
                anchorCryoMod != null && !IsOwnedCryoModule(anchorCryoMod);

            float totalAbsShVol = 0f;
            int absShCount = 0;
            int shLoopId = 0;
            string shCoolant = "default";
            string shIcon = "Icon_Gears";
            bool shAllIgnoreTemp = true;
            int shPriority = 1;

            bool sawShCryo = false;
            bool sawSimpleCryo = false;
            bool cryoCoolingEnabled = true;
            bool cryoCoolingAllowed = true;
            bool cryoBoiloffOccuring = false;
            double cryoLastUpdateTime = 0.0;
            ConfigNode baseCryoCfg = null;
            var seenFuelNames = new HashSet<string>(StringComparer.Ordinal);
            var mergedBoiloffNodes = new List<ConfigNode>(4);

            for (int i = 0; i < absorbedBfs.Count; i++)
            {
                Part p = absorbedBfs[i];
                if (p == null) continue;

                if (SoftInterop.TryGetSystemHeatInfo(
                        p, out int pLoop, out float pVol, out _, out string pCoolant,
                        out string pIcon, out bool pIgnTemp, out int pPrio, out _))
                {
                    if (absShCount == 0)
                    {
                        shLoopId = pLoop;
                        shCoolant = string.IsNullOrEmpty(pCoolant) ? "default" : pCoolant;
                        shIcon = string.IsNullOrEmpty(pIcon) ? "Icon_Gears" : pIcon;
                        shPriority = pPrio;
                    }
                    if (!pIgnTemp) shAllIgnoreTemp = false;
                    totalAbsShVol += Mathf.Max(0f, pVol);
                    absShCount++;
                }

                if (!anchorHasNativeCryo &&
                    SoftInterop.TryGetCryoInfo(p, out bool pSimple, out bool pShCryo, out bool pCool, out PartModule pCryoMod) &&
                    pCryoMod != null)
                {
                    string typeName = pShCryo ? "ModuleSystemHeatCryoTank" : (pSimple ? "ModuleCryoTank" : string.Empty);
                    if (string.IsNullOrEmpty(typeName)) continue;

                    string srcModId = null;
                    if (pShCryo)
                    {
                        if (SoftInterop.ShCryoModuleId != null) srcModId = SoftInterop.ShCryoModuleId.GetValue(pCryoMod) as string;
                        if (!sawShCryo)
                        {
                            sawShCryo = true;
                            cryoCoolingEnabled = pCool;
                            if (SoftInterop.ShCryoCoolingAllowed != null && SoftInterop.ShCryoCoolingAllowed.GetValue(pCryoMod) is bool ca)
                                cryoCoolingAllowed = ca;
                            if (SoftInterop.ShCryoBoiloffOccuring != null && SoftInterop.ShCryoBoiloffOccuring.GetValue(pCryoMod) is bool bo)
                                cryoBoiloffOccuring = bo;
                            if (SoftInterop.ShCryoLastUpdateTime != null && SoftInterop.ShCryoLastUpdateTime.GetValue(pCryoMod) is double lut)
                                cryoLastUpdateTime = lut;
                        }
                    }
                    else
                    {
                        if (SoftInterop.CryoModuleId != null) srcModId = SoftInterop.CryoModuleId.GetValue(pCryoMod) as string;
                        if (!sawSimpleCryo)
                        {
                            sawSimpleCryo = true;
                            cryoCoolingEnabled = pCool;
                            if (SoftInterop.CryoCoolingAllowed != null && SoftInterop.CryoCoolingAllowed.GetValue(pCryoMod) is bool ca)
                                cryoCoolingAllowed = ca;
                            if (SoftInterop.CryoBoiloffOccuring != null && SoftInterop.CryoBoiloffOccuring.GetValue(pCryoMod) is bool bo)
                                cryoBoiloffOccuring = bo;
                            if (SoftInterop.CryoLastUpdateTime != null && SoftInterop.CryoLastUpdateTime.GetValue(pCryoMod) is double lut)
                                cryoLastUpdateTime = lut;
                        }
                    }

                    ConfigNode srcCfg = SoftInterop.FindSourceCryoModuleConfig(p, typeName, srcModId);
                    if (srcCfg != null)
                    {
                        if (baseCryoCfg == null)
                            baseCryoCfg = srcCfg.CreateCopy();

                        ConfigNode[] bNodes = srcCfg.GetNodes("BOILOFFCONFIG");
                        for (int b = 0; b < bNodes.Length; b++)
                        {
                            string fn = bNodes[b].GetValue("FuelName");
                            if (!string.IsNullOrEmpty(fn) && seenFuelNames.Add(fn))
                                mergedBoiloffNodes.Add(bNodes[b].CreateCopy());
                        }
                    }
                }
            }

            if (absShCount > 0)
            {
                if (anchorHasNativeSh)
                {
                    nativeAddedShVol = totalAbsShVol;
                }
                else
                {
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    var shCfg = new ConfigNode("MODULE");
                    shCfg.AddValue("name", "ModuleSystemHeat");
                    shCfg.AddValue("moduleID", AbsorbedShModuleId);
                    shCfg.AddValue("volume", Mathf.Max(0.1f, totalAbsShVol).ToString("R", inv));
                    shCfg.AddValue("currentLoopID", shLoopId.ToString(inv));
                    shCfg.AddValue("coolantName", shCoolant);
                    shCfg.AddValue("iconName", sawShCryo ? "Icon_Snow" : shIcon);
                    shCfg.AddValue("ignoreTemperature", (shAllIgnoreTemp && !sawShCryo).ToString());
                    shCfg.AddValue("priority", shPriority.ToString(inv));
                    _absorbedSystemHeatConfig = shCfg;
                }
            }

            if (!anchorHasNativeCryo && baseCryoCfg != null && (sawShCryo || sawSimpleCryo))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string cryoType = sawShCryo ? "ModuleSystemHeatCryoTank" : "ModuleCryoTank";

                baseCryoCfg.name = "MODULE";
                baseCryoCfg.SetValue("name", cryoType, createIfNotFound: true);
                baseCryoCfg.SetValue("moduleID", AbsorbedCryoModuleId, createIfNotFound: true);
                baseCryoCfg.SetValue("CoolingEnabled", cryoCoolingEnabled.ToString(), createIfNotFound: true);
                baseCryoCfg.SetValue("CoolingAllowed", cryoCoolingAllowed.ToString(), createIfNotFound: true);
                baseCryoCfg.SetValue("BoiloffOccuring", cryoBoiloffOccuring.ToString(), createIfNotFound: true);
                if (cryoLastUpdateTime > 0.0)
                    baseCryoCfg.SetValue("LastUpdateTime", cryoLastUpdateTime.ToString("R", inv), createIfNotFound: true);

                if (sawShCryo)
                {
                    string targetShId = anchorHasNativeSh ? anchorShId : AbsorbedShModuleId;
                    baseCryoCfg.SetValue("systemHeatModuleID", targetShId, createIfNotFound: true);
                }

                // Replace BOILOFFCONFIG list with the unified deduplicated set across all absorbed cryo tanks
                baseCryoCfg.RemoveNodes("BOILOFFCONFIG");
                for (int b = 0; b < mergedBoiloffNodes.Count; b++)
                    baseCryoCfg.AddNode(mergedBoiloffNodes[b]);

                _absorbedCryoConfig = baseCryoCfg;
                _absorbedCryoTypeName = cryoType;
            }
        }

        private bool IsOwnedSystemHeatModule(PartModule pm)
        {
            if (pm == null || SoftInterop.SystemHeatType == null || SoftInterop.ShModuleId == null) return false;
            if (!SoftInterop.SystemHeatType.IsAssignableFrom(pm.GetType())) return false;
            return string.Equals(SoftInterop.ShModuleId.GetValue(pm) as string, AbsorbedShModuleId, StringComparison.Ordinal);
        }

        private bool IsOwnedCryoModule(PartModule pm)
        {
            if (pm == null) return false;
            Type t = pm.GetType();
            if (SoftInterop.ShCryoTankType != null && SoftInterop.ShCryoTankType.IsAssignableFrom(t) && SoftInterop.ShCryoModuleId != null)
                return string.Equals(SoftInterop.ShCryoModuleId.GetValue(pm) as string, AbsorbedCryoModuleId, StringComparison.Ordinal);
            if (SoftInterop.CryoTankType != null && SoftInterop.CryoTankType.IsAssignableFrom(t) && SoftInterop.CryoModuleId != null)
                return string.Equals(SoftInterop.CryoModuleId.GetValue(pm) as string, AbsorbedCryoModuleId, StringComparison.Ordinal);
            return false;
        }

        /// <summary>
        /// Idempotently attaches dynamically absorbed ModuleSystemHeat and/or ModuleSystemHeatCryoTank / ModuleCryoTank
        /// onto this Anchor Part so SystemHeat loop PAW controls, CryoTank cooling PAW controls, SystemHeatOverlay,
        /// and Flight boiloff/thermal simulation all operate 100% natively!
        /// </summary>
        private void EnsureAbsorbedThermalModulesAttached(bool startImmediatelyInEditor)
        {
            if (part == null || (!HasAbsorbedSystemHeat && !HasAbsorbedCryoTank)) return;
            SoftInterop.EnsureInitialized();

            // 1. Attach ModuleSystemHeat FIRST so ModuleSystemHeatCryoTank.Start() resolves heatModule immediately
            if (HasAbsorbedSystemHeat && SoftInterop.SystemHeatType != null)
            {
                PartModule foundSh = null;
                if (part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        if (IsOwnedSystemHeatModule(part.Modules[i]))
                        {
                            foundSh = part.Modules[i];
                            break;
                        }
                    }
                }

                if (foundSh == null)
                {
                    ConfigNode cfg = _absorbedSystemHeatConfig.CreateCopy();
                    cfg.name = "MODULE";
                    cfg.SetValue("name", "ModuleSystemHeat", createIfNotFound: true);
                    cfg.SetValue("moduleID", AbsorbedShModuleId, createIfNotFound: true);
                    try
                    {
                        foundSh = part.AddModule(cfg, forceAwake: true);
                        if (foundSh != null && startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor && SoftInterop.ShStart != null)
                            SoftInterop.ShStart.Invoke(foundSh, null);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[BestPartIsNoPart] Absorbed ModuleSystemHeat attach warning: " + ex.Message);
                    }
                }
                _spawnedSystemHeatModule = foundSh;
            }

            // 2. Attach ModuleSystemHeatCryoTank or SimpleBoiloff.ModuleCryoTank SECOND (with BOILOFFCONFIG already populated!)
            if (HasAbsorbedCryoTank)
            {
                bool isShCryo = string.Equals(_absorbedCryoTypeName, "ModuleSystemHeatCryoTank", StringComparison.Ordinal);
                Type targetType = isShCryo ? SoftInterop.ShCryoTankType : SoftInterop.CryoTankType;
                if (targetType != null)
                {
                    PartModule foundCryo = null;
                    if (part.Modules != null)
                    {
                        for (int i = 0; i < part.Modules.Count; i++)
                        {
                            if (IsOwnedCryoModule(part.Modules[i]))
                            {
                                foundCryo = part.Modules[i];
                                break;
                            }
                        }
                    }

                    if (foundCryo == null)
                    {
                        ConfigNode cfg = _absorbedCryoConfig.CreateCopy();
                        cfg.name = "MODULE";
                        cfg.SetValue("name", _absorbedCryoTypeName, createIfNotFound: true);
                        cfg.SetValue("moduleID", AbsorbedCryoModuleId, createIfNotFound: true);
                        try
                        {
                            foundCryo = part.AddModule(cfg, forceAwake: true);
                            if (foundCryo != null && startImmediatelyInEditor && HighLogic.LoadedSceneIsEditor)
                            {
                                System.Reflection.MethodInfo startMethod = isShCryo ? SoftInterop.ShCryoStart : SoftInterop.CryoStart;
                                startMethod?.Invoke(foundCryo, null);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning("[BestPartIsNoPart] Absorbed CryoTank attach warning: " + ex.Message);
                        }
                    }
                    _spawnedCryoModule = foundCryo;
                }
            }
        }

        /// <summary>
        /// After Alt+Click / symmetry duplication in VAB, Unity's Instantiate clones PartModules without preserving
        /// private non-serialized BoiloffFuel lists. Rebuild our owned thermal modules cleanly on the copy so
        /// BoiloffFuel binds to copy.part and ReloadDatabaseNodes() never queries Anchor's prefab!
        /// </summary>
        private void RebindAbsorbedThermalModulesAfterCopy()
        {
            if (part == null) return;
            RemoveSpawnedThermalModules();
            if (HighLogic.LoadedSceneIsEditor || HighLogic.LoadedSceneIsFlight)
                EnsureAbsorbedThermalModulesAttached(startImmediatelyInEditor: HighLogic.LoadedSceneIsEditor);
        }

        private void RemoveSpawnedThermalModules()
        {
            if (part == null)
            {
                _spawnedSystemHeatModule = null;
                _spawnedCryoModule = null;
                return;
            }

            SoftInterop.EnsureInitialized();
            var toRemove = new List<PartModule>(2);
            if (part.Modules != null)
            {
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    PartModule pm = part.Modules[i];
                    if (pm == null) continue;
                    if (pm == _spawnedCryoModule || pm == _spawnedSystemHeatModule ||
                        IsOwnedCryoModule(pm) || IsOwnedSystemHeatModule(pm))
                    {
                        if (!toRemove.Contains(pm)) toRemove.Add(pm);
                    }
                }
            }

            // Remove CryoTank before SystemHeat so CryoTank never dereferences a destroyed heatModule
            for (int i = 0; i < toRemove.Count; i++)
            {
                PartModule pm = toRemove[i];
                if (!IsOwnedCryoModule(pm) && pm != _spawnedCryoModule) continue;
                try { part.RemoveModule(pm); }
                catch { UnityEngine.Object.Destroy(pm); }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                PartModule pm = toRemove[i];
                if (IsOwnedCryoModule(pm) || pm == _spawnedCryoModule) continue;
                try { part.RemoveModule(pm); }
                catch { UnityEngine.Object.Destroy(pm); }
            }

            _spawnedSystemHeatModule = null;
            _spawnedCryoModule = null;
        }

        private void SyncLiveThermalModulesToRecords()
        {
            if (part == null || (!HasAbsorbedSystemHeat && !HasAbsorbedCryoTank)) return;
            SoftInterop.EnsureInitialized();
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            if (_absorbedSystemHeatConfig != null)
            {
                PartModule liveSh = _spawnedSystemHeatModule;
                if (liveSh == null && part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        if (IsOwnedSystemHeatModule(part.Modules[i]))
                        {
                            liveSh = part.Modules[i];
                            break;
                        }
                    }
                }
                if (liveSh != null)
                {
                    if (SoftInterop.ShCurrentLoopId != null && SoftInterop.ShCurrentLoopId.GetValue(liveSh) is int lid)
                        _absorbedSystemHeatConfig.SetValue("currentLoopID", lid.ToString(inv), createIfNotFound: true);
                    if (SoftInterop.ShVolume != null && SoftInterop.ShVolume.GetValue(liveSh) is float vol && vol > 0f)
                        _absorbedSystemHeatConfig.SetValue("volume", vol.ToString("R", inv), createIfNotFound: true);
                }
            }

            if (_absorbedCryoConfig != null && !string.IsNullOrEmpty(_absorbedCryoTypeName))
            {
                PartModule liveCryo = _spawnedCryoModule;
                if (liveCryo == null && part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        if (IsOwnedCryoModule(part.Modules[i]))
                        {
                            liveCryo = part.Modules[i];
                            break;
                        }
                    }
                }
                if (liveCryo != null)
                {
                    bool isShCryo = string.Equals(_absorbedCryoTypeName, "ModuleSystemHeatCryoTank", StringComparison.Ordinal);
                    System.Reflection.FieldInfo fCoolEn = isShCryo ? SoftInterop.ShCryoCoolingEnabled : SoftInterop.CryoCoolingEnabled;
                    System.Reflection.FieldInfo fCoolAl = isShCryo ? SoftInterop.ShCryoCoolingAllowed : SoftInterop.CryoCoolingAllowed;
                    System.Reflection.FieldInfo fBoil = isShCryo ? SoftInterop.ShCryoBoiloffOccuring : SoftInterop.CryoBoiloffOccuring;

                    if (fCoolEn != null && fCoolEn.GetValue(liveCryo) is bool ce)
                        _absorbedCryoConfig.SetValue("CoolingEnabled", ce.ToString(), createIfNotFound: true);
                    if (fCoolAl != null && fCoolAl.GetValue(liveCryo) is bool ca)
                        _absorbedCryoConfig.SetValue("CoolingAllowed", ca.ToString(), createIfNotFound: true);
                    if (fBoil != null && fBoil.GetValue(liveCryo) is bool bo)
                        _absorbedCryoConfig.SetValue("BoiloffOccuring", bo.ToString(), createIfNotFound: true);
                    if (HighLogic.LoadedSceneIsFlight)
                        _absorbedCryoConfig.SetValue("LastUpdateTime", Planetarium.GetUniversalTime().ToString("R", inv), createIfNotFound: true);
                }
            }
        }

        #endregion

        private void ApplyWeldColliderLod()
        {
            if (_slotRoots.Count == 0) return;
            // Anchor's own colliders always remain active; optimize interior welded slot colliders when > 10 slots
            if (!optimizeColliders || _slotRoots.Count <= 10)
            {
                for (int i = 0; i < _slotRoots.Count; i++)
                    BPNPTransformUtils.SetSubtreeColliders(_slotRoots[i], true);
                return;
            }

            // Keep every slot that owns an open/attached external synthetic node, plus evenly spaced coverage up to 10 slots
            var keep = new bool[_slotRoots.Count];
            for (int i = 0; i < _syntheticNodes.Count; i++)
            {
                int idx = _syntheticNodes[i].OwnerWeldIndex;
                if (idx >= 0 && idx < keep.Length) keep[idx] = true;
            }
            int step = Mathf.Max(1, _slotRoots.Count / 8);
            for (int i = 0; i < _slotRoots.Count; i += step)
                keep[i] = true;

            for (int i = 0; i < _slotRoots.Count; i++)
                BPNPTransformUtils.SetSubtreeColliders(_slotRoots[i], keep[i]);
        }

        private void RestoreAnchorBaseResources(List<BaseResourceRecord> baseRes)
        {
            if (part == null || part.Resources == null) return;

            var keepMap = new Dictionary<string, BaseResourceRecord>(baseRes.Count, StringComparer.Ordinal);
            for (int i = 0; i < baseRes.Count; i++)
                keepMap[baseRes[i].Name] = baseRes[i];

            var toRemove = new List<string>();
            for (int i = 0; i < part.Resources.Count; i++)
            {
                PartResource pr = part.Resources[i];
                if (keepMap.TryGetValue(pr.resourceName, out BaseResourceRecord orig))
                {
                    pr.maxAmount = orig.MaxAmount;
                    pr.amount = Math.Min(orig.MaxAmount, orig.Amount);
                }
                else
                {
                    toRemove.Add(pr.resourceName);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
                part.Resources.Remove(toRemove[i]);
        }

        private static float GetPartDryMass(Part p)
        {
            if (p == null) return 0f;
            float baseM = p.partInfo != null && p.partInfo.partPrefab != null ? p.partInfo.partPrefab.mass : p.mass;
            return Mathf.Max(0f, baseM + p.GetModuleMass(baseM));
        }

        private static float GetPartFullCost(Part p)
        {
            if (p == null || p.partInfo == null) return 0f;
            float baseC = p.partInfo.cost;
            return baseC + p.GetModuleCosts(baseC);
        }

        #endregion

        #region PAW Visibility & Parsing

        private void ConfigureUIControls()
        {
            BaseField colFld = Fields[nameof(optimizeColliders)];
            if (colFld?.uiControlEditor != null)
            {
                colFld.uiControlEditor.onFieldChanged = (f, old) => ApplyWeldColliderLod();
            }

            BaseField bakeFld = Fields[nameof(bakeStaticMeshes)];
            if (bakeFld?.uiControlEditor != null)
            {
                bakeFld.uiControlEditor.onFieldChanged = (f, old) =>
                {
                    if (part?.symmetryCounterparts == null) return;
                    for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                    {
                        var other = part.symmetryCounterparts[i]?.FindModuleImplementing<ModuleBPNPWeld>();
                        if (other != null) other.bakeStaticMeshes = bakeStaticMeshes;
                    }
                };
            }

            BaseField rwEnFld = Fields[nameof(absorbedRwEnabled)];
            if (rwEnFld != null)
            {
                Callback<BaseField, object> onRwToggle = (f, old) =>
                {
                    UpdateFixedUpdateEnabled();
                    UpdatePawVisibility(refreshWindow: true);
                    if (HighLogic.LoadedSceneIsEditor && part?.symmetryCounterparts != null)
                    {
                        for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                        {
                            var other = part.symmetryCounterparts[i]?.FindModuleImplementing<ModuleBPNPWeld>();
                            if (other != null) other.absorbedRwEnabled = absorbedRwEnabled;
                        }
                    }
                };
                if (rwEnFld.uiControlEditor != null) rwEnFld.uiControlEditor.onFieldChanged = onRwToggle;
                if (rwEnFld.uiControlFlight != null) rwEnFld.uiControlFlight.onFieldChanged = onRwToggle;
            }

            BaseField rwAuthFld = Fields[nameof(absorbedRwAuthorityPct)];
            if (rwAuthFld != null)
            {
                Callback<BaseField, object> onRwAuth = (f, old) =>
                {
                    if (HighLogic.LoadedSceneIsEditor && part?.symmetryCounterparts != null)
                    {
                        for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                        {
                            var other = part.symmetryCounterparts[i]?.FindModuleImplementing<ModuleBPNPWeld>();
                            if (other != null) other.absorbedRwAuthorityPct = absorbedRwAuthorityPct;
                        }
                    }
                };
                if (rwAuthFld.uiControlEditor != null) rwAuthFld.uiControlEditor.onFieldChanged = onRwAuth;
                if (rwAuthFld.uiControlFlight != null) rwAuthFld.uiControlFlight.onFieldChanged = onRwAuth;
            }
        }

        private void OnPawShown(UIPartActionWindow window, Part targetPart)
        {
            if (targetPart != part || !IsWelded) return;
            ApplyWeldedVariantLock(true);
            UpdatePawVisibility(refreshWindow: false);
        }

        /// <summary>
        /// Option A Auto-Lock: cleanly hides ModuleB9PartSwitch, ModulePartVariants, and TweakScale PAW controls
        /// on the Anchor Part while welded so switching fuel types or scaling cannot corrupt merged tank volumes/mass,
        /// and restores every saved control losslessly upon Unweld. Zero per-frame CPU cost.
        /// </summary>
        private void ApplyWeldedVariantLock(bool locked)
        {
            if (part == null) return;
            SoftInterop.EnsureInitialized();

            if (locked)
            {
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    PartModule pm = part.Modules[m];
                    if (pm == null) continue;
                    Type t = pm.GetType();

                    bool isLockedSwitcher =
                        pm is ModulePartVariants ||
                        (SoftInterop.B9PartSwitchType != null && SoftInterop.B9PartSwitchType.IsAssignableFrom(t)) ||
                        (SoftInterop.TweakScaleType != null && SoftInterop.TweakScaleType.IsAssignableFrom(t)) ||
                        (SoftInterop.Mk3TpsType != null && SoftInterop.Mk3TpsType.IsAssignableFrom(t)) ||
                        (SoftInterop.OptAeroProfileType != null && SoftInterop.OptAeroProfileType.IsAssignableFrom(t)) ||
                        (SoftInterop.ProceduralPartType != null && SoftInterop.ProceduralPartType.IsAssignableFrom(t)) ||
                        string.Equals(t.Namespace, "ProceduralParts", StringComparison.Ordinal);

                    if (!isLockedSwitcher) continue;

                    if (pm.Fields != null)
                    {
                        for (int f = 0; f < pm.Fields.Count; f++)
                        {
                            BaseField bf = pm.Fields[f];
                            if (bf == null) continue;
                            if (!bf.guiActiveEditor && !bf.guiActive) continue;

                            if (!ContainsLockedField(bf))
                            {
                                _lockedFields.Add(new LockedFieldState
                                {
                                    Field = bf,
                                    OrigEditor = bf.guiActiveEditor,
                                    OrigFlight = bf.guiActive
                                });
                            }
                            bf.guiActiveEditor = false;
                            bf.guiActive = false;
                        }
                    }

                    if (pm.Events != null)
                    {
                        for (int e = 0; e < pm.Events.Count; e++)
                        {
                            BaseEvent be = pm.Events[e];
                            if (be == null) continue;
                            if (!be.guiActiveEditor && !be.guiActive) continue;

                            if (!ContainsLockedEvent(be))
                            {
                                _lockedEvents.Add(new LockedEventState
                                {
                                    Event = be,
                                    OrigEditor = be.guiActiveEditor,
                                    OrigFlight = be.guiActive
                                });
                            }
                            be.guiActiveEditor = false;
                            be.guiActive = false;
                        }
                    }
                }
            }
            else
            {
                for (int i = 0; i < _lockedFields.Count; i++)
                {
                    LockedFieldState s = _lockedFields[i];
                    if (s.Field != null)
                    {
                        s.Field.guiActiveEditor = s.OrigEditor;
                        s.Field.guiActive = s.OrigFlight;
                    }
                }
                _lockedFields.Clear();

                for (int i = 0; i < _lockedEvents.Count; i++)
                {
                    LockedEventState s = _lockedEvents[i];
                    if (s.Event != null)
                    {
                        s.Event.guiActiveEditor = s.OrigEditor;
                        s.Event.guiActive = s.OrigFlight;
                    }
                }
                _lockedEvents.Clear();
            }
        }

        private bool ContainsLockedField(BaseField bf)
        {
            for (int i = 0; i < _lockedFields.Count; i++)
                if (_lockedFields[i].Field == bf) return true;
            return false;
        }

        private bool ContainsLockedEvent(BaseEvent be)
        {
            for (int i = 0; i < _lockedEvents.Count; i++)
                if (_lockedEvents[i].Event == be) return true;
            return false;
        }

        private void UpdatePawVisibility(bool refreshWindow)
        {
            bool active = IsWelded;
            if (!active)
                weldStatusDisplay = string.Empty;
            else if (HighLogic.LoadedSceneIsFlight && _bakeHandle != null && _bakeHandle.IsBaked)
                weldStatusDisplay = $"{weldedPartCount} parts (-{weldedPartCount - 1}) | {_bakeHandle.SourceRendererCount}->{_bakeHandle.BakedDrawCallCount} draws";
            else
                weldStatusDisplay = $"{weldedPartCount} parts (-{weldedPartCount - 1})";

            BaseField stFld = Fields[nameof(weldStatusDisplay)];
            if (stFld != null) { stFld.guiActive = active; stFld.guiActiveEditor = active; }

            bool hasRw = active && HasAbsorbedRw;
            bool hasGen = active && HasAbsorbedGen;
            bool hasRcs = active && HasAbsorbedRcs;
            bool hasSh = active && HasAbsorbedSystemHeat;
            bool hasCryo = active && HasAbsorbedCryoTank;
            bool hasExt = active && (HasAbsorbedLift || HasAbsorbedLights || HasAbsorbedRadiators || HasAbsorbedNfeRtg || HasAbsorbedScience || HasAbsorbedAntennas);
            if (hasRw || hasGen || hasRcs || hasSh || hasCryo || hasExt)
            {
                var funcSegs = new List<string>(8);
                if (hasRcs)
                    funcSegs.Add($"RCS ({AbsorbedRcsPartCount}x -> {_rcsGroups.Count} mod{(_rcsGroups.Count == 1 ? "" : "s")})");
                if (hasSh && hasCryo)
                    funcSegs.Add("SystemHeat Cryo");
                else if (hasSh)
                    funcSegs.Add("SystemHeat");
                else if (hasCryo)
                    funcSegs.Add("CryoTank");
                if (hasRw)
                    funcSegs.Add($"RW {absorbedRwPitch:F1}/{absorbedRwYaw:F1}/{absorbedRwRoll:F1} kNm");
                if (hasGen)
                    funcSegs.Add($"RTG +{absorbedGenEcRate:F2} EC/s");
                AppendExtendedStatusSegments(funcSegs);
                weldedFuncDisplay = string.Join(" | ", funcSegs.ToArray());
            }
            else
            {
                weldedFuncDisplay = string.Empty;
            }

            BaseField funcFld = Fields[nameof(weldedFuncDisplay)];
            if (funcFld != null) { funcFld.guiActive = hasRw || hasGen || hasRcs || hasSh || hasCryo || hasExt; funcFld.guiActiveEditor = hasRw || hasGen || hasRcs || hasSh || hasCryo || hasExt; }

            BaseField rwEnFld = Fields[nameof(absorbedRwEnabled)];
            if (rwEnFld != null) { rwEnFld.guiActive = hasRw; rwEnFld.guiActiveEditor = hasRw; }

            BaseField rwAuthFld = Fields[nameof(absorbedRwAuthorityPct)];
            if (rwAuthFld != null) { rwAuthFld.guiActive = hasRw && absorbedRwEnabled; rwAuthFld.guiActiveEditor = hasRw && absorbedRwEnabled; }

            BaseField lockFld = Fields[nameof(variantLockDisplay)];
            if (lockFld != null)
            {
                bool hasLocked = active && (_lockedFields.Count > 0 || _lockedEvents.Count > 0);
                lockFld.guiActiveEditor = hasLocked;
                lockFld.guiActive = false;
            }

            BaseField colFld = Fields[nameof(optimizeColliders)];
            if (colFld != null) colFld.guiActiveEditor = active && _weldedParts.Count > 10;

            BaseField bakeFld = Fields[nameof(bakeStaticMeshes)];
            if (bakeFld != null) bakeFld.guiActiveEditor = active && weldedPartCount >= 3;

            BaseEvent unwEvt = Events[nameof(UnweldEvent)];
            if (unwEvt != null)
            {
                unwEvt.guiActiveEditor = active;
                if (active) unwEvt.guiName = $"Unweld Assembly ({weldedPartCount} parts)";
            }

            if (refreshWindow && part != null)
                MonoUtilities.RefreshPartContextWindow(part);
        }

        private static int ParseInt(ConfigNode n, string key, int def) =>
            n.HasValue(key) && int.TryParse(n.GetValue(key), out int v) ? v : def;

        private static float ParseFloat(ConfigNode n, string key, float def) =>
            n.HasValue(key) && float.TryParse(n.GetValue(key), out float v) ? v : def;

        private static double ParseDouble(ConfigNode n, string key, double def) =>
            n.HasValue(key) && double.TryParse(n.GetValue(key), out double v) ? v : def;

        private static bool ParseBool(ConfigNode n, string key, bool def) =>
            n.HasValue(key) && bool.TryParse(n.GetValue(key), out bool v) ? v : def;

        #endregion
    }
}
