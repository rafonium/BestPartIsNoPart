using System;
using System.Collections.Generic;
using UnityEngine;

namespace BestPartIsNoPart
{
    /// <summary>
    /// General Same-Parent Symmetry & Sibling Leaf-Part Merge PartModule for BestPartIsNoPart.
    /// Safely consolidates identical leaf parts attached to the same parent & stage (RCS on curved capsules,
    /// radial engines & Sepratrons per booster, lights, batteries, radial tanks, RTGs, static radiators/antennas,
    /// radial reaction wheels, structural greebles) into 1 part with auto-centered CoM, TweakScale compensation,
    /// parent-symmetry broadcast (e.g. 4 boosters x 2 Sepratrons -> 4 parts), lossless VAB Unmerge,
    /// and 0.000 ms Flight CPU overhead for non-constrained parts.
    /// </summary>
    public sealed class ModuleBPNPSymmetryMerge : PartModule, IPartMassModifier, IPartCostModifier, IModuleInfo, IBPNPInteropTarget
    {
        private const string GroupId = "BPNP_SymMerge";
        private const string GroupTitle = "Symmetry Merge";
        private const string SlotPrefix = "BPNP_SM_";
        private const string MergeDataNodeName = "BPNP_MERGE_DATA";
        private const string SlotNodeName = "SLOT";
        private const int MaxMergedSlots = 32;

        private struct MergedSlotRecord
        {
            public Vector3 LocalPos;
            public Quaternion LocalRot;
            public ConfigNode OrigPartSnapshot; // Saved for lossless VAB Unmerge
        }

        #region Persistent Fields

        [KSPField(isPersistant = true)]
        public int mergedCount = 1;

        [KSPField(isPersistant = true)]
        public bool mergedFromSymmetry = false;

        [KSPField(isPersistant = true)]
        public int appliedResourceFactor = 1;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Optimize Colliders",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_Toggle(disabledText = "Off", enabledText = "On", scene = UI_Scene.Editor, affectSymCounterparts = UI_Scene.None)]
        public bool optimizeColliders = true;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Bake Meshes (Flight)",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_Toggle(disabledText = "Off", enabledText = "On", scene = UI_Scene.Editor, affectSymCounterparts = UI_Scene.None)]
        public bool bakeStaticMeshes = true;

        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "Max Active Lights",
            guiFormat = "F0",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        [UI_FloatRange(minValue = 1f, maxValue = 8f, stepIncrement = 1f, scene = UI_Scene.Editor, affectSymCounterparts = UI_Scene.None)]
        public float maxActiveLights = 4f;

        [KSPField(isPersistant = false, guiActive = false, guiActiveEditor = false, guiName = "Merged Parts",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public string mergeStatusDisplay = string.Empty;

        #endregion

        #region Runtime State

        private readonly List<MergedSlotRecord> _slots = new List<MergedSlotRecord>(8);
        private readonly BPNPPassiveScaler _passiveScaler = new BPNPPassiveScaler();
        private readonly BPNPDepthMaskPool _depthMaskPool = new BPNPDepthMaskPool();
        private ClusterAdapterState _engineAdapters;
        private Transform[] _slotRoots;
        private bool[] _slotActiveAllOn;
        private Vector3 _baseCoMOffset;
        private bool _baseCoMCaptured;
        private bool _hasEngines;
        private bool _hasRcs;
        private bool _hasLights;
        private bool _started;
        private bool _pawEventHooked;
        private BPNPStaticMeshBaker.BakeHandle _bakeHandle;

        public bool IsMerged => mergedCount > 1 && _slots.Count > 0;
        public int MergedCount => mergedCount;
        internal bool HasEngines => _hasEngines;
        internal bool HasRcs => _hasRcs;
        internal int BakedDrawCallsSaved => _bakeHandle != null ? _bakeHandle.SavedDrawCalls : 0;

        #endregion

        #region KSP Serialization (OnLoad / OnSave)

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            _slots.Clear();

            ConfigNode data = node.GetNode(MergeDataNodeName);
            if (data == null) return;

            ConfigNode[] slotNodes = data.GetNodes(SlotNodeName);
            for (int i = 0; i < slotNodes.Length; i++)
            {
                ConfigNode sn = slotNodes[i];
                var rec = new MergedSlotRecord
                {
                    LocalPos = sn.HasValue("pos") ? KSPUtil.ParseVector3(sn.GetValue("pos")) : Vector3.zero,
                    LocalRot = sn.HasValue("rot") ? KSPUtil.ParseQuaternion(sn.GetValue("rot")) : Quaternion.identity,
                    OrigPartSnapshot = sn.GetNode("ORIG_PART")?.CreateCopy()
                };
                _slots.Add(rec);
            }

            if (_slots.Count > 0)
                mergedCount = _slots.Count + 1;
            else
                mergedCount = 1;
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (_slots.Count == 0) return;

            ConfigNode data = node.AddNode(MergeDataNodeName);
            for (int i = 0; i < _slots.Count; i++)
            {
                MergedSlotRecord rec = _slots[i];
                ConfigNode sn = data.AddNode(SlotNodeName);
                sn.AddValue("pos", KSPUtil.WriteVector(rec.LocalPos));
                sn.AddValue("rot", KSPUtil.WriteQuaternion(rec.LocalRot));
                if (rec.OrigPartSnapshot != null)
                    sn.AddNode(rec.OrigPartSnapshot.CreateCopy());
            }
        }

        #endregion

        #region KSP Lifecycle

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            enabled = false;

            if (!HighLogic.LoadedSceneIsEditor && !HighLogic.LoadedSceneIsFlight) return;

            SoftInterop.EnsureInitialized();
            CaptureBaseCoM();

            _hasEngines = part.GetComponent<ModuleEngines>() != null;
            _hasRcs = part.GetComponent<ModuleRCS>() != null;
            _hasLights = part.GetComponent<ModuleLight>() != null;

            _passiveScaler.CaptureBaselines(part, appliedResourceFactor);

            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            bool hasExistingWrapper = modelRoot != null && modelRoot.Find(SlotPrefix + "0") != null;

            if (_hasEngines)
            {
                _engineAdapters = new ClusterAdapterState();
                _engineAdapters.CaptureBaselines(part, alreadyWrappedFromClone: hasExistingWrapper);
            }

            ConfigureUIControls();

            if (HighLogic.LoadedSceneIsEditor && !_pawEventHooked)
            {
                GameEvents.onPartActionUIShown.Add(OnPawShown);
                _pawEventHooked = true;
            }

            if (IsMerged || hasExistingWrapper)
            {
                RebuildMergedVisualsAndStats(state, recalculateDragCubes: false, reinitWaterfall: false, explicitResourceAmounts: null);
            }
            else
            {
                RefreshPawState(refreshWindow: false);
            }

            _started = true;
        }

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            if (!HighLogic.LoadedSceneIsEditor && !HighLogic.LoadedSceneIsFlight) return;

            if (IsMerged && _slotRoots != null && _slotRoots.Length > 1)
            {
                ClusterGeometryBuilder.SyncAllClonesFromSlotZero(_slotRoots);
                BPNPTransformUtils.SyncTpsOverlaysToIdenticalClones(part, _slotRoots);
                PositionMergedSlotsAndCoM();

                if (_hasRcs)
                {
                    if (HighLogic.LoadedSceneIsFlight)
                        BPNPTransformUtils.PruneInactiveRcsTransformsInFlight(part, _slotRoots);
                    BPNPTransformUtils.RefreshRcsModules(part, reinitWaterfallIfFlight: HighLogic.LoadedSceneIsFlight);
                }

                if (_hasLights)
                    BPNPTransformUtils.RefreshLightModules(part, _slotRoots, Mathf.RoundToInt(maxActiveLights));

                if (_hasEngines && _engineAdapters != null)
                {
                    _engineAdapters.RebuildPerCloneAnimatorsAndConstraints(part, _slotRoots);
                    _engineAdapters.BindColorChangers(part, _slotRoots, null, _slotActiveAllOn);
                    _engineAdapters.BindWaterfallEffects(part, _slotRoots, _slotActiveAllOn, optimizeLights: mergedCount > 4);
                    _engineAdapters.ApplyActiveScaling(_slotActiveAllOn, mergedCount, mergedCount);
                }

                _passiveScaler.ApplyScaling(part, mergedCount, ref appliedResourceFactor);

                // Pool DepthMask materials across cloned slots AFTER ReStock ModuleRestockDepthMask.OnStart()!
                _depthMaskPool.PoolDepthMaskAcrossSlots(part, _slotRoots);

                // Flight static mesh baking for passive parts, RCS blocks, and spotlight housings (skips engines & dynamic light lenses)
                if (HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && !_hasEngines && mergedCount >= 2)
                    TryBakeStaticMeshesInFlight();

                BPNPTransformUtils.RefreshPartHighlighters(part);

                if (HighLogic.LoadedSceneIsEditor)
                    ClusterAdapterState.NotifyTweakScaleMassCost(part);

                UpdateMonoBehaviourEnabledState();
            }
            else
            {
                enabled = false;
            }

            RefreshPawState(refreshWindow: false);
        }

        private void LateUpdate()
        {
            if (!_started || !IsMerged || !_hasEngines || _engineAdapters == null)
            {
                enabled = false;
                return;
            }
            _engineAdapters.TickConstraintsAndMirrors(part.transform, _slotActiveAllOn);
        }

        private void OnDestroy()
        {
            if (_bakeHandle != null)
            {
                _bakeHandle.RestoreAndDispose(destroyGameObjects: false);
                _bakeHandle = null;
            }
            _depthMaskPool.Dispose();
            if (_pawEventHooked)
            {
                GameEvents.onPartActionUIShown.Remove(OnPawShown);
                _pawEventHooked = false;
            }
            _engineAdapters?.RestoreSuppressedConstraintModules();
        }

        public override void OnWasCopied(PartModule copyPartModule, bool asSymCounterpart)
        {
            base.OnWasCopied(copyPartModule, asSymCounterpart);
            if (copyPartModule is ModuleBPNPSymmetryMerge copy && copy.part != null)
            {
                copy._baseCoMOffset = _baseCoMOffset;
                copy._baseCoMCaptured = _baseCoMCaptured;
                copy.appliedResourceFactor = appliedResourceFactor;
                copy.bakeStaticMeshes = bakeStaticMeshes;
                copy._slots.Clear();
                for (int i = 0; i < _slots.Count; i++)
                {
                    MergedSlotRecord r = _slots[i];
                    copy._slots.Add(new MergedSlotRecord
                    {
                        LocalPos = r.LocalPos,
                        LocalRot = r.LocalRot,
                        OrigPartSnapshot = r.OrigPartSnapshot?.CreateCopy()
                    });
                }
                if (_hasEngines && _engineAdapters != null)
                {
                    copy._engineAdapters = new ClusterAdapterState();
                    copy._engineAdapters.CopyBaselinesFrom(_engineAdapters, copy.part);
                }
            }
        }

        #endregion

        #region IPartMassModifier, IPartCostModifier, IModuleInfo

        public float GetModuleMass(float defaultMass, ModifierStagingSituation sit)
        {
            return mergedCount > 1 ? (mergedCount - 1) * defaultMass : 0f;
        }

        public ModifierChangeWhen GetModuleMassChangeWhen() => ModifierChangeWhen.CONSTANTLY;

        public float GetModuleCost(float defaultCost, ModifierStagingSituation sit)
        {
            return mergedCount > 1 ? (mergedCount - 1) * defaultCost : 0f;
        }

        public ModifierChangeWhen GetModuleCostChangeWhen() => ModifierChangeWhen.CONSTANTLY;

        public string GetModuleTitle() => "Symmetry Merge";

        public override string GetInfo()
        {
            return "Consolidates identical same-parent symmetry or sibling leaf parts into a single part with centered CoM and reversible VAB Unmerge.";
        }

        public Callback<Rect> GetDrawModulePanelCallback() => null;

        public string GetPrimaryField() => string.Empty;

        #endregion

        #region IBPNPInteropTarget

        public void OnBeforeExternalModuleChange()
        {
            if (!_started) return;
            _passiveScaler.BeginExternalChange(part, ref appliedResourceFactor);
            _engineAdapters?.BeginExternalChange();
        }

        public void OnAfterTweakScaleChanged()
        {
            if (!_started) return;
            if (_passiveScaler.EndExternalChangeAndRecapture(part))
                _passiveScaler.ApplyScaling(part, mergedCount, ref appliedResourceFactor);

            if (_hasEngines && _engineAdapters != null && _engineAdapters.EndExternalChangeAndCapture())
                _engineAdapters.ApplyActiveScaling(_slotActiveAllOn, mergedCount, mergedCount);

            if (IsMerged && _slotRoots != null)
            {
                bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
                if (wasBaked) ClearBakedMeshes();
                PositionMergedSlotsAndCoM();
                if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && !_hasEngines)
                {
                    TryBakeStaticMeshesInFlight();
                    BPNPTransformUtils.RefreshPartHighlighters(part);
                }
            }
        }

        public void OnAfterB9SubtypeChanged()
        {
            if (!_started) return;
            if (_passiveScaler.EndExternalChangeAndRecapture(part))
                _passiveScaler.ApplyScaling(part, mergedCount, ref appliedResourceFactor);

            if (_hasEngines && _engineAdapters != null && _engineAdapters.EndExternalChangeAndCapture())
                _engineAdapters.ApplyActiveScaling(_slotActiveAllOn, mergedCount, mergedCount);

            if (IsMerged && _slotRoots != null && _slotRoots.Length > 1)
            {
                bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
                if (wasBaked) ClearBakedMeshes();
                ClusterGeometryBuilder.SyncAllClonesFromSlotZero(_slotRoots);
                BPNPTransformUtils.SyncTpsOverlaysToIdenticalClones(part, _slotRoots);
                PositionMergedSlotsAndCoM();
                if (_hasRcs) BPNPTransformUtils.RefreshRcsModules(part, HighLogic.LoadedSceneIsFlight);
                if (_hasLights) BPNPTransformUtils.RefreshLightModules(part, _slotRoots, Mathf.RoundToInt(maxActiveLights));
                if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && !_hasEngines)
                {
                    TryBakeStaticMeshesInFlight();
                    BPNPTransformUtils.RefreshPartHighlighters(part);
                }
            }
            if (HighLogic.LoadedSceneIsEditor)
                ClusterAdapterState.NotifyTweakScaleMassCost(part);
        }

        public void OnAfterPartVariantRefreshed()
        {
            if (!_started || !IsMerged || _slotRoots == null || _slotRoots.Length <= 1) return;
            bool wasBaked = _bakeHandle != null && _bakeHandle.IsBaked;
            if (wasBaked) ClearBakedMeshes();
            ClusterGeometryBuilder.SyncAllClonesFromSlotZero(_slotRoots);
            _depthMaskPool.PoolDepthMaskAcrossSlots(part, _slotRoots);
            if (wasBaked && HighLogic.LoadedSceneIsFlight && bakeStaticMeshes && !_hasEngines)
            {
                TryBakeStaticMeshesInFlight();
                BPNPTransformUtils.RefreshPartHighlighters(part);
            }
        }

        private void TryBakeStaticMeshesInFlight()
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || !IsMerged || _hasEngines) return;
            ClearBakedMeshes();
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            HashSet<Renderer> excluded = _hasLights ? CollectDynamicLightRenderers() : null;
            _bakeHandle = BPNPStaticMeshBaker.BakeWeldedMeshes(part, modelRoot, excluded);
        }

        private void ClearBakedMeshes()
        {
            if (_bakeHandle != null)
            {
                _bakeHandle.RestoreAndDispose(destroyGameObjects: true);
                _bakeHandle = null;
            }
        }

        /// <summary>
        /// Excludes emissive lens &amp; flare renderers of ModuleLight so spotlight housings still bake into 1 draw call
        /// while lenses and flares continue toggling/dimming dynamically.
        /// </summary>
        private HashSet<Renderer> CollectDynamicLightRenderers()
        {
            if (part == null || _slotRoots == null) return null;
            SoftInterop.EnsureInitialized();
            var lightMods = part.GetComponents<ModuleLight>();
            if (lightMods == null || lightMods.Length == 0) return null;

            HashSet<Renderer> excluded = null;
            for (int i = 0; i < lightMods.Length; i++)
            {
                ModuleLight ml = lightMods[i];
                if (ml == null) continue;

                var primaryMesh = SoftInterop.LightMeshRendererField != null
                    ? SoftInterop.LightMeshRendererField.GetValue(ml) as MeshRenderer
                    : null;
                var primaryFlare = SoftInterop.LightFlareRendererField != null
                    ? SoftInterop.LightFlareRendererField.GetValue(ml) as Renderer
                    : null;

                if (primaryMesh != null)
                {
                    if (excluded == null) excluded = new HashSet<Renderer>();
                    excluded.Add(primaryMesh);
                    string lensName = primaryMesh.gameObject.name;
                    for (int s = 1; s < _slotRoots.Length; s++)
                    {
                        Transform ct = ClusterGeometryBuilder.FindChildRecursive(_slotRoots[s], lensName);
                        var cr = ct != null ? ct.GetComponent<Renderer>() : null;
                        if (cr != null) excluded.Add(cr);
                    }
                }

                if (primaryFlare != null)
                {
                    if (excluded == null) excluded = new HashSet<Renderer>();
                    excluded.Add(primaryFlare);
                    string flareName = primaryFlare.gameObject.name;
                    for (int s = 1; s < _slotRoots.Length; s++)
                    {
                        Transform ct = ClusterGeometryBuilder.FindChildRecursive(_slotRoots[s], flareName);
                        var cr = ct != null ? ct.GetComponent<Renderer>() : null;
                        if (cr != null) excluded.Add(cr);
                    }
                }
            }
            return excluded;
        }

        public void OnAfterWaterfallInitialized()
        {
            if (!_started || !IsMerged || !_hasEngines || _engineAdapters == null || _slotRoots == null) return;
            _engineAdapters.BindWaterfallEffects(part, _slotRoots, _slotActiveAllOn, optimizeLights: mergedCount > 4);
        }

        #endregion

        #region Editor PAW Events: Merge Symmetry / Merge Siblings / Unmerge

        [KSPEvent(guiActive = false, guiActiveEditor = false, guiName = "Merge Symmetry",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public void MergeSymmetryEvent()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            if (IsMerged) return;

            var candidates = CollectEligibleCandidates(symmetryOnly: true);
            if (candidates.Count == 0)
            {
                ScreenMessages.PostScreenMessage("[BPNP] No eligible same-parent symmetry counterparts to merge.", 3f, ScreenMessageStyle.UPPER_CENTER);
                RefreshPawState(refreshWindow: true);
                return;
            }

            EditorLogic.fetch.SetBackup();
            int savedParts = ExecuteMergeWithParentSymmetryBroadcast(symmetryOnly: true);
            if (savedParts > 0)
            {
                GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
                ScreenMessages.PostScreenMessage($"[BPNP] Merged symmetry parts (saved {savedParts} part{(savedParts == 1 ? "" : "s")}).", 3f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        [KSPEvent(guiActive = false, guiActiveEditor = false, guiName = "Merge All Siblings",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public void MergeSiblingsEvent()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            if (IsMerged) return;

            var candidates = CollectEligibleCandidates(symmetryOnly: false);
            if (candidates.Count == 0)
            {
                ScreenMessages.PostScreenMessage("[BPNP] No eligible same-parent sibling parts to merge.", 3f, ScreenMessageStyle.UPPER_CENTER);
                RefreshPawState(refreshWindow: true);
                return;
            }

            EditorLogic.fetch.SetBackup();
            int savedParts = ExecuteMergeWithParentSymmetryBroadcast(symmetryOnly: false);
            if (savedParts > 0)
            {
                GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
                ScreenMessages.PostScreenMessage($"[BPNP] Merged same-parent siblings (saved {savedParts} part{(savedParts == 1 ? "" : "s")}).", 3f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        [KSPEvent(guiActive = false, guiActiveEditor = false, guiName = "Unmerge Parts",
            groupName = GroupId, groupDisplayName = GroupTitle, groupStartCollapsed = false)]
        public void UnmergeEvent()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            if (!IsMerged) return;

            EditorLogic.fetch.SetBackup();

            // Collect self + any symmetry counterparts (e.g. merged Sepratron pairs across 4 symmetric boosters!)
            var targets = new List<ModuleBPNPSymmetryMerge> { this };
            if (part.symmetryCounterparts != null)
            {
                for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                {
                    Part cp = part.symmetryCounterparts[i];
                    if (cp == null || cp == part) continue;
                    var mod = cp.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                    if (mod != null && mod.IsMerged && !targets.Contains(mod))
                        targets.Add(mod);
                }
            }

            int restoredCount = 0;
            for (int i = 0; i < targets.Count; i++)
                restoredCount += targets[i].ExecuteUnmergeSingle(EditorLogic.fetch.ship);

            GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
            ScreenMessages.PostScreenMessage($"[BPNP] Unmerged {restoredCount} part{(restoredCount == 1 ? "" : "s")}.", 3f, ScreenMessageStyle.UPPER_CENTER);
        }

        #endregion

        #region Core Merge & Unmerge Algorithms

        internal int ExecuteMergeFromOptimizer(bool symmetryOnly)
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || EditorLogic.fetch.ship == null || IsMerged)
                return 0;
            return ExecuteMergeWithParentSymmetryBroadcast(symmetryOnly);
        }

        /// <summary>
        /// Transparent Pre-Launch leaf merge (runs right before ShipConstruction.AssembleForLaunch on unstarted parts).
        /// Skips immediate Editor geometry rebuild &amp; ORIG_PART snapshot since AssembleForLaunch -> OnStart/OnStartFinished
        /// builds all merged clones, colliders, scaling, lights, engines, and static mesh baking in one clean Flight pass!
        /// </summary>
        internal int ExecutePreLaunchMerge(ShipConstruct ship)
        {
            if (ship == null || part == null || part.parent == null || IsMerged) return 0;
            List<Part> candidates = CollectEligibleCandidates(symmetryOnly: false);
            if (candidates == null || candidates.Count == 0) return 0;

            _slots.Clear();
            Quaternion invSelfRot = Quaternion.Inverse(part.transform.rotation);

            for (int i = 0; i < candidates.Count; i++)
            {
                Part c = candidates[i];
                if (c == null) continue;

                Vector3 localPos = part.transform.InverseTransformPoint(c.transform.position);
                Quaternion localRot = invSelfRot * c.transform.rotation;

                // Aggregate resources into self BEFORE OnStart captures baselines with appliedResourceFactor = mergedCount
                if (part.Resources != null && c.Resources != null)
                {
                    for (int r = 0; r < c.Resources.Count; r++)
                    {
                        PartResource cr = c.Resources[r];
                        PartResource pr = part.Resources[cr.resourceName];
                        if (pr != null)
                        {
                            pr.maxAmount += cr.maxAmount;
                            pr.amount += cr.amount;
                        }
                    }
                }

                _slots.Add(new MergedSlotRecord
                {
                    LocalPos = localPos,
                    LocalRot = localRot,
                    OrigPartSnapshot = null
                });
            }

            for (int i = 0; i < candidates.Count; i++)
                BPNPTransformUtils.RemoveDetachedLeafPart(candidates[i], ship);

            mergedCount = _slots.Count + 1;
            mergedFromSymmetry = false;
            appliedResourceFactor = mergedCount;
            return candidates.Count;
        }

        internal List<Part> GetEligibleCandidatesForOptimizer(bool symmetryOnly) =>
            CollectEligibleCandidates(symmetryOnly);

        /// <summary>
        /// Executes the merge on this part AND automatically broadcasts the identical per-parent merge across
        /// any symmetry counterparts of part.parent (e.g., 4 radial boosters each holding 2 Sepratrons -> 4 merged parts!).
        /// </summary>
        private int ExecuteMergeWithParentSymmetryBroadcast(bool symmetryOnly)
        {
            ShipConstruct ship = EditorLogic.fetch.ship;
            int totalRemoved = 0;

            // Identify peer primaries across symmetric parents (e.g. Booster 1, 2, 3, 4)
            var peerPrimaries = new List<ModuleBPNPSymmetryMerge> { this };
            if (part.parent != null && part.symmetryCounterparts != null)
            {
                for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                {
                    Part cp = part.symmetryCounterparts[i];
                    if (cp == null || cp == part || cp.parent == null || cp.parent == part.parent) continue;
                    // Only broadcast to counterparts whose parent is a symmetry counterpart of our parent
                    if (part.parent.symmetryCounterparts != null && part.parent.symmetryCounterparts.Contains(cp.parent))
                    {
                        var mod = cp.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                        if (mod != null && !mod.IsMerged && !peerPrimaries.Contains(mod))
                            peerPrimaries.Add(mod);
                    }
                }
            }

            // Snapshot candidates per parent BEFORE mutating any part list
            var plans = new List<KeyValuePair<ModuleBPNPSymmetryMerge, List<Part>>>(peerPrimaries.Count);
            for (int i = 0; i < peerPrimaries.Count; i++)
            {
                ModuleBPNPSymmetryMerge primary = peerPrimaries[i];
                List<Part> cands = primary.CollectEligibleCandidates(symmetryOnly);
                if (cands.Count > 0)
                    plans.Add(new KeyValuePair<ModuleBPNPSymmetryMerge, List<Part>>(primary, cands));
            }

            for (int i = 0; i < plans.Count; i++)
            {
                ModuleBPNPSymmetryMerge primary = plans[i].Key;
                List<Part> cands = plans[i].Value;
                totalRemoved += primary.ExecuteMergeSingle(cands, symmetryOnly, ship);
            }

            return totalRemoved;
        }

        private List<Part> CollectEligibleCandidates(bool symmetryOnly)
        {
            var list = new List<Part>();
            if (part == null || part.parent == null || IsMerged) return list;
            if (part.children != null && part.children.Count > 0) return list;
            if (!BPNPPartSafety.IsSymmetryMergeEligiblePart(part, out _)) return list;

            IList<Part> pool = symmetryOnly ? part.symmetryCounterparts : part.parent.children;
            if (pool == null || pool.Count == 0) return list;

            for (int i = 0; i < pool.Count; i++)
            {
                Part other = pool[i];
                if (other == null || other == part) continue;
                if (other.parent != part.parent) continue;
                if (other.inverseStage != part.inverseStage) continue;
                if (other.children != null && other.children.Count > 0) continue;
                if (!BPNPPartSafety.IsSymmetryMergeEligiblePart(other, out _)) continue;
                if (!BPNPPartSafety.ArePartsConfigCompatible(part, other)) continue;

                var otherMod = other.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                if (otherMod != null && otherMod.IsMerged) continue;

                if (!list.Contains(other))
                    list.Add(other);

                if (list.Count >= MaxMergedSlots - 1) break;
            }

            return list;
        }

        private int ExecuteMergeSingle(List<Part> candidates, bool fromSymmetry, ShipConstruct ship)
        {
            if (candidates == null || candidates.Count == 0) return 0;

            // Sum exact current resource amounts across self + absorbed candidates
            Dictionary<string, double> exactAmounts = null;
            if (part.Resources != null && part.Resources.Count > 0)
            {
                exactAmounts = new Dictionary<string, double>(part.Resources.Count, StringComparer.Ordinal);
                for (int r = 0; r < part.Resources.Count; r++)
                    exactAmounts[part.Resources[r].resourceName] = part.Resources[r].amount;
            }

            _slots.Clear();
            Quaternion invSelfRot = Quaternion.Inverse(part.transform.rotation);

            for (int i = 0; i < candidates.Count; i++)
            {
                Part c = candidates[i];
                if (c == null) continue;

                Vector3 localPos = part.transform.InverseTransformPoint(c.transform.position);
                Quaternion localRot = invSelfRot * c.transform.rotation;
                ConfigNode snap = BPNPTransformUtils.CapturePartSnapshot(c, "ORIG_PART");

                if (exactAmounts != null && c.Resources != null)
                {
                    for (int r = 0; r < c.Resources.Count; r++)
                    {
                        PartResource cr = c.Resources[r];
                        if (exactAmounts.TryGetValue(cr.resourceName, out double cur))
                            exactAmounts[cr.resourceName] = cur + cr.amount;
                    }
                }

                _slots.Add(new MergedSlotRecord
                {
                    LocalPos = localPos,
                    LocalRot = localRot,
                    OrigPartSnapshot = snap
                });
            }

            // Delete absorbed leaf parts cleanly without disturbing peer primaries on other boosters
            for (int i = 0; i < candidates.Count; i++)
                BPNPTransformUtils.RemoveDetachedLeafPart(candidates[i], ship);

            mergedCount = _slots.Count + 1;
            mergedFromSymmetry = fromSymmetry;

            RebuildMergedVisualsAndStats(StartState.Editor, recalculateDragCubes: true, reinitWaterfall: false, explicitResourceAmounts: exactAmounts);

            // Notify sibling RcsArray module (if present) so it hides its ring UI cleanly
            var rcsArr = part.FindModuleImplementing<ModuleBPNPRcsArray>();
            if (rcsArr != null) rcsArr.UpdatePawVisibility(refreshWindow: false);

            RefreshPawState(refreshWindow: true);
            return candidates.Count;
        }

        private int ExecuteUnmergeSingle(ShipConstruct ship)
        {
            if (!IsMerged) return 0;

            // Compute current fill ratio per resource before unscaling so user's tweaked fuel levels propagate fairly
            var fillRatios = new Dictionary<string, double>(StringComparer.Ordinal);
            if (part.Resources != null)
            {
                for (int r = 0; r < part.Resources.Count; r++)
                {
                    PartResource pr = part.Resources[r];
                    fillRatios[pr.resourceName] = pr.maxAmount > 1e-9 ? (pr.amount / pr.maxAmount) : 1.0;
                }
            }

            // Copy records before clearing
            var recordsToSpawn = new List<MergedSlotRecord>(_slots);
            bool restoreSym = mergedFromSymmetry;

            _slots.Clear();
            mergedCount = 1;
            mergedFromSymmetry = false;

            RebuildMergedVisualsAndStats(StartState.Editor, recalculateDragCubes: true, reinitWaterfall: false, explicitResourceAmounts: null);

            // Spawn every previously absorbed part back at its exact world pose attached to part.parent!
            var spawnedParts = new List<Part>(recordsToSpawn.Count);
            for (int i = 0; i < recordsToSpawn.Count; i++)
            {
                MergedSlotRecord rec = recordsToSpawn[i];
                if (rec.OrigPartSnapshot == null) continue;

                Vector3 worldPos = part.transform.TransformPoint(rec.LocalPos);
                Quaternion worldRot = part.transform.rotation * rec.LocalRot;
                Part spawned = BPNPTransformUtils.SpawnPartFromSnapshot(rec.OrigPartSnapshot, worldPos, worldRot, part.parent, ship);
                if (spawned == null) continue;

                // Apply current fill ratio to restored part's resources
                if (spawned.Resources != null)
                {
                    for (int r = 0; r < spawned.Resources.Count; r++)
                    {
                        PartResource sr = spawned.Resources[r];
                        if (fillRatios.TryGetValue(sr.resourceName, out double ratio))
                            sr.amount = Math.Min(sr.maxAmount, Math.Max(0.0, ratio * sr.maxAmount));
                    }
                }
                spawnedParts.Add(spawned);
            }

            // Re-establish KSP symmetry links if originally merged via Merge Symmetry
            if (restoreSym && spawnedParts.Count > 0)
            {
                var group = new List<Part>(spawnedParts.Count + 1) { part };
                group.AddRange(spawnedParts);
                for (int i = 0; i < group.Count; i++)
                {
                    Part p = group[i];
                    if (p.symmetryCounterparts == null) p.symmetryCounterparts = new List<Part>();
                    for (int j = 0; j < group.Count; j++)
                    {
                        if (i == j) continue;
                        if (!p.symmetryCounterparts.Contains(group[j]))
                            p.symmetryCounterparts.Add(group[j]);
                    }
                }
            }

            var rcsArr = part.FindModuleImplementing<ModuleBPNPRcsArray>();
            if (rcsArr != null) rcsArr.UpdatePawVisibility(refreshWindow: false);

            RefreshPawState(refreshWindow: true);
            return spawnedParts.Count;
        }

        #endregion

        #region Visual Rebuild & Subsystem Scaling

        private void CaptureBaseCoM()
        {
            if (_baseCoMCaptured || part == null) return;
            Part prefab = part.partInfo != null ? part.partInfo.partPrefab : null;
            _baseCoMOffset = prefab != null ? prefab.CoMOffset : part.CoMOffset;
            _baseCoMCaptured = true;
        }

        private void RebuildMergedVisualsAndStats(
            StartState state,
            bool recalculateDragCubes,
            bool reinitWaterfall,
            Dictionary<string, double> explicitResourceAmounts)
        {
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            int n = Mathf.Max(1, mergedCount);
            if (_slotActiveAllOn == null || _slotActiveAllOn.Length != n)
            {
                _slotActiveAllOn = new bool[n];
                for (int i = 0; i < n; i++) _slotActiveAllOn[i] = true;
            }

            if (n <= 1)
            {
                BPNPTransformUtils.UnwrapSlots(modelRoot, SlotPrefix);
                _slotRoots = null;
                part.CoMOffset = _baseCoMOffset;

                if (_hasEngines && _engineAdapters != null)
                {
                    _engineAdapters.RestoreSuppressedConstraintModules();
                    _engineAdapters.Constraints = Array.Empty<FlatConstraint>();
                    _engineAdapters.ThrottleMirrors = Array.Empty<ThrottleAnimMirror>();
                    _engineAdapters.WaterfallBindings = Array.Empty<WaterfallSlotBinding>();
                    _engineAdapters.ColorChangers = Array.Empty<ColorChangerBinding>();
                    _engineAdapters.RebuildEngineTransformMappings(part, null);
                    _engineAdapters.ApplyActiveScaling(_slotActiveAllOn, 1, 1);
                    ClusterAdapterState.ReinitGimbals(part, state);
                    ClusterAdapterState.RefreshVisualModules(part, notifyB9: true);
                }
                if (_hasRcs)
                {
                    if (HighLogic.LoadedSceneIsFlight)
                        BPNPTransformUtils.PruneInactiveRcsTransformsInFlight(part, _slotRoots);
                    BPNPTransformUtils.RefreshRcsModules(part, reinitWaterfall);
                }
                if (_hasLights) BPNPTransformUtils.RefreshLightModules(part, null, 0);

                _passiveScaler.ApplyScaling(part, 1, ref appliedResourceFactor, explicitResourceAmounts);
            }
            else
            {
                _slotRoots = BPNPTransformUtils.RebuildIdenticalSlots(part, modelRoot, SlotPrefix, n);
                BPNPTransformUtils.SyncTpsOverlaysToIdenticalClones(part, _slotRoots);
                PositionMergedSlotsAndCoM();
                BPNPTransformUtils.ApplyUniformColliderLod(_slotRoots, optimizeColliders, 7);

                if (_hasEngines && _engineAdapters != null)
                {
                    _engineAdapters.RebuildEngineTransformMappings(part, _slotRoots);
                    _engineAdapters.ApplyActiveScaling(_slotActiveAllOn, n, n);
                    ClusterAdapterState.ReinitGimbals(part, state);
                    ClusterAdapterState.RefreshVisualModules(part, notifyB9: true);
                    _engineAdapters.RebuildPerCloneAnimatorsAndConstraints(part, _slotRoots);
                }
                if (_hasRcs)
                {
                    if (HighLogic.LoadedSceneIsFlight)
                        BPNPTransformUtils.PruneInactiveRcsTransformsInFlight(part, _slotRoots);
                    BPNPTransformUtils.RefreshRcsModules(part, reinitWaterfall);
                }
                if (_hasLights) BPNPTransformUtils.RefreshLightModules(part, _slotRoots, Mathf.RoundToInt(maxActiveLights));

                _passiveScaler.ApplyScaling(part, n, ref appliedResourceFactor, explicitResourceAmounts);
            }

            if (recalculateDragCubes && part.DragCubes != null)
                part.DragCubes.ForceUpdate(true, true, false);

            BPNPTransformUtils.RefreshPartHighlighters(part);

            if (HighLogic.LoadedSceneIsEditor)
                ClusterAdapterState.NotifyTweakScaleMassCost(part);

            UpdateMonoBehaviourEnabledState();
        }

        private void PositionMergedSlotsAndCoM()
        {
            if (_slotRoots == null || _slotRoots.Length <= 1 || part == null) return;
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(part);
            if (modelRoot == null) return;

            // Slot 0 stays at identity
            if (_slotRoots[0] != null)
            {
                _slotRoots[0].localPosition = Vector3.zero;
                _slotRoots[0].localRotation = Quaternion.identity;
                _slotRoots[0].localScale = Vector3.one;
            }

            Vector3 comSum = _baseCoMOffset;
            int count = 1;

            int extraCount = Mathf.Min(_slots.Count, _slotRoots.Length - 1);
            for (int i = 0; i < extraCount; i++)
            {
                MergedSlotRecord rec = _slots[i];
                Transform tf = _slotRoots[i + 1];
                if (tf != null)
                {
                    tf.localPosition = BPNPTransformUtils.PartLocalToModelLocalPos(part.transform, modelRoot, rec.LocalPos);
                    tf.localRotation = BPNPTransformUtils.PartLocalToModelLocalRot(modelRoot, rec.LocalRot);
                    tf.localScale = Vector3.one;
                }
                comSum += rec.LocalPos + rec.LocalRot * _baseCoMOffset;
                count++;
            }

            part.CoMOffset = comSum / count;
        }

        private void UpdateMonoBehaviourEnabledState()
        {
            enabled = IsMerged && _hasEngines && _engineAdapters != null && _engineAdapters.NeedsPerFrameUpdate;
        }

        #endregion

        #region Dynamic Zero-Clutter PAW Management

        private void ConfigureUIControls()
        {
            BaseField colFld = Fields[nameof(optimizeColliders)];
            if (colFld?.uiControlEditor != null)
            {
                colFld.uiControlEditor.onFieldChanged = (f, old) =>
                {
                    if (_slotRoots != null)
                        BPNPTransformUtils.ApplyUniformColliderLod(_slotRoots, optimizeColliders, 7);
                };
            }

            BaseField ltFld = Fields[nameof(maxActiveLights)];
            if (ltFld?.uiControlEditor != null)
            {
                ltFld.uiControlEditor.onFieldChanged = (f, old) =>
                {
                    if (_hasLights && _slotRoots != null)
                        BPNPTransformUtils.RefreshLightModules(part, _slotRoots, Mathf.RoundToInt(maxActiveLights));
                };
            }

            BaseField bakeFld = Fields[nameof(bakeStaticMeshes)];
            if (bakeFld?.uiControlEditor != null)
            {
                bakeFld.uiControlEditor.onFieldChanged = (f, old) =>
                {
                    if (part?.symmetryCounterparts == null) return;
                    for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                    {
                        var other = part.symmetryCounterparts[i]?.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                        if (other != null) other.bakeStaticMeshes = bakeStaticMeshes;
                    }
                };
            }
        }

        private void OnPawShown(UIPartActionWindow window, Part targetPart)
        {
            if (targetPart != part) return;
            RefreshPawState(refreshWindow: false);
        }

        internal void RefreshPawState(bool refreshWindow)
        {
            if (part == null) return;

            BaseEvent symEvt = Events[nameof(MergeSymmetryEvent)];
            BaseEvent sibEvt = Events[nameof(MergeSiblingsEvent)];
            BaseEvent unmEvt = Events[nameof(UnmergeEvent)];
            BaseField stFld = Fields[nameof(mergeStatusDisplay)];
            BaseField colFld = Fields[nameof(optimizeColliders)];
            BaseField bakeFld = Fields[nameof(bakeStaticMeshes)];
            BaseField ltFld = Fields[nameof(maxActiveLights)];

            if (IsMerged)
            {
                string modeStr = mergedFromSymmetry ? "Symmetry" : "Siblings";
                if (HighLogic.LoadedSceneIsFlight && _bakeHandle != null && _bakeHandle.IsBaked)
                    mergeStatusDisplay = $"{mergedCount}x ({modeStr}) | {_bakeHandle.SourceRendererCount}->{_bakeHandle.BakedDrawCallCount} draws";
                else
                    mergeStatusDisplay = $"{mergedCount}x ({modeStr})";
                if (stFld != null) { stFld.guiActive = true; stFld.guiActiveEditor = true; }
                if (symEvt != null) symEvt.guiActiveEditor = false;
                if (sibEvt != null) sibEvt.guiActiveEditor = false;
                if (unmEvt != null)
                {
                    unmEvt.guiActiveEditor = true;
                    unmEvt.guiName = $"Unmerge ({mergedCount}x)";
                }
                if (colFld != null) colFld.guiActiveEditor = mergedCount > 8;
                if (bakeFld != null) bakeFld.guiActiveEditor = !_hasEngines && mergedCount >= 2;
                if (ltFld != null) ltFld.guiActiveEditor = _hasLights && mergedCount > 4;
            }
            else
            {
                mergeStatusDisplay = string.Empty;
                if (stFld != null) { stFld.guiActive = false; stFld.guiActiveEditor = false; }
                if (unmEvt != null) unmEvt.guiActiveEditor = false;
                if (colFld != null) colFld.guiActiveEditor = false;
                if (bakeFld != null) bakeFld.guiActiveEditor = false;
                if (ltFld != null) ltFld.guiActiveEditor = false;

                if (HighLogic.LoadedSceneIsEditor)
                {
                    var symCands = CollectEligibleCandidates(symmetryOnly: true);
                    var sibCands = CollectEligibleCandidates(symmetryOnly: false);

                    bool showSym = symCands.Count > 0;
                    // Show "Merge All Siblings" whenever there are siblings beyond symmetry (or non-sym siblings like top+bottom Sepratrons!)
                    bool showSib = sibCands.Count > 0 && (!showSym || sibCands.Count > symCands.Count);

                    if (symEvt != null)
                    {
                        symEvt.guiActiveEditor = showSym;
                        if (showSym) symEvt.guiName = $"Merge Symmetry ({symCands.Count + 1}x)";
                    }
                    if (sibEvt != null)
                    {
                        sibEvt.guiActiveEditor = showSib;
                        if (showSib) sibEvt.guiName = $"Merge All Siblings ({sibCands.Count + 1}x)";
                    }
                }
                else
                {
                    if (symEvt != null) symEvt.guiActiveEditor = false;
                    if (sibEvt != null) sibEvt.guiActiveEditor = false;
                }
            }

            if (refreshWindow)
                MonoUtilities.RefreshPartContextWindow(part);
        }

        #endregion
    }
}
