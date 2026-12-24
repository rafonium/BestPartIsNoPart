using System;
using System.Collections.Generic;
using CompoundParts;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BestPartIsNoPart
{
    /// <summary>
    /// VAB/SPH Multi-Select Part Weld Tool, 1-Click Craft Optimizer &amp; Live Savings HUD for BestPartIsNoPart.
    /// Runs ONLY in EditorAny (0 bytes &amp; 0.000 ms in Flight!).
    /// Features:
    ///   - Procedural ApplicationLauncher icon, Alt+W shortcut, click-through-safe IMGUI HUD
    ///   - Always-visible Live Savings Banner (Parts Saved breakdown + Est. Flight Draw Calls Saved)
    ///   - Tab 1 (Part Weld): raycast picking, Crewed Anchor-Only support (keeps IVA/hatches/seats intact!),
    ///     + Connected Safe flood-fill, symmetric-branch auto-weld, and lossless Undo-safe Weld / Unweld
    ///   - Tab 2 (Craft Optimizer): 1-click Merge All Safe Leaf Groups, Struts -&gt; Rigid Autostrut,
    ///     Largest Weld Chain selector, RCS Array symmetry audit, and single-Undo Optimize All Safe
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    internal sealed class BPNPWeldEditorAddon : MonoBehaviour
    {
        private const string PickLockId = "BPNP_WeldPickLock";
        private const string HudLockId = "BPNP_WeldHudLock";
        private const int WindowId = 8473291;

        private enum HudTab
        {
            Weld = 0,
            Optimizer = 1
        }

        private enum OptimizerHighlightKind
        {
            None = 0,
            Mergeable = 1,
            Struts = 2,
            RcsSymmetry = 3
        }

        private static readonly Color ColorAnchor = new Color(0.15f, 0.88f, 1.0f, 1f);
        private static readonly Color ColorSelected = new Color(0.20f, 0.96f, 0.35f, 1f);
        private static readonly Color ColorHoverValid = new Color(1.0f, 0.90f, 0.20f, 1f);
        private static readonly Color ColorHoverCrewedAnchor = new Color(0.35f, 0.95f, 1.0f, 1f);
        private static readonly Color ColorHoverWelded = new Color(0.95f, 0.45f, 1.0f, 1f);
        private static readonly Color ColorHoverInvalid = new Color(1.0f, 0.25f, 0.25f, 1f);
        private static readonly Color ColorOptHighlight = new Color(1.0f, 0.78f, 0.15f, 1f);

        private ApplicationLauncherButton _toolbarBtn;
        private Texture2D _iconTex;

        private bool _windowOpen;
        private HudTab _activeTab = HudTab.Weld;
        private bool _pickMode = true;
        private bool _autoIncludeSameParentSymmetry = true;
        private bool _optIncludeStruts = true;
        private bool _pickLockActive;
        private bool _hudLockActive;

        private Rect _windowRect = new Rect(300f, 110f, 336f, 320f);

        // --- Weld Selection State ---
        private readonly List<Part> _selectedList = new List<Part>(32);
        private readonly HashSet<Part> _selectedSet = new HashSet<Part>();
        private readonly HashSet<Part> _highlightedParts = new HashSet<Part>();
        private Part _hoveredPart;
        private string _hoverReason = string.Empty;
        private bool _hoverEligible;
        private bool _hoverIsCrewedAnchor;
        private ModuleBPNPWeld _unweldTarget;

        // Cached weld validation state (recomputed ONLY when selection changes -> 0 per-frame GC!)
        private Part _anchorPart;
        private bool _anchorIsCrewed;
        private List<Part> _absorbedBfs = new List<Part>(32);
        private bool _selectionValid;
        private string _validationMsg = "Click structural/tank parts (or a Crewed Hab as Anchor).";
        private float _cachedDryMass;
        private float _cachedTotalMass;
        private int _cachedSymBranches = 1;

        // --- Cached Craft Stats & Optimizer Audit (recomputed ONLY on ship change / window open) ---
        private int _statCurrentParts;
        private int _statSavedCluster;
        private int _statSavedRcs;
        private int _statSavedDeployable;
        private int _statSavedSymMerge;
        private int _statSavedWeld;
        private int _statTotalSaved;
        private int _statEstDrawCallsSaved;
        private string _statBreakdownLine = string.Empty;

        private readonly List<Part> _optMergeHighlightParts = new List<Part>(32);
        private int _optMergeGroupCount;
        private int _optMergeSaveableParts;

        private readonly List<CompoundPart> _optStruts = new List<CompoundPart>(16);
        private readonly List<List<Part>> _optWeldChains = new List<List<Part>>(8);
        private int _optWeldPotentialSaved;

        private readonly List<Part> _optRcsSymParts = new List<Part>(16);
        private int _optRcsGroupCount;
        private int _optRcsPotentialSaved;

        private OptimizerHighlightKind _optHighlightMode = OptimizerHighlightKind.None;

        // Reusable raycast buffer (zero per-frame allocations)
        private readonly RaycastHit[] _rayHits = new RaycastHit[32];

        private GUIStyle _headerStyle;
        private GUIStyle _bannerStyle;
        private GUIStyle _statusOkStyle;
        private GUIStyle _statusWarnStyle;
        private GUIStyle _smallLabelStyle;
        private GUIStyle _tabActiveStyle;
        private bool _stylesInit;

        #region Lifecycle & Toolbar

        private void Awake()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnAppLauncherDestroyed);
            GameEvents.onEditorLoad.Add(OnEditorReset);
            GameEvents.onEditorRestart.Add(OnEditorRestart);
            GameEvents.onEditorShipModified.Add(OnShipModified);

            if (ApplicationLauncher.Ready)
                OnAppLauncherReady();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnAppLauncherDestroyed);
            GameEvents.onEditorLoad.Remove(OnEditorReset);
            GameEvents.onEditorRestart.Remove(OnEditorRestart);
            GameEvents.onEditorShipModified.Remove(OnShipModified);

            ClearAllHighlights();
            ReleaseAllLocks();
            RemoveToolbarButton();

            if (_iconTex != null)
            {
                Destroy(_iconTex);
                _iconTex = null;
            }
        }

        private void OnAppLauncherReady()
        {
            if (_toolbarBtn != null || ApplicationLauncher.Instance == null) return;
            if (_iconTex == null) _iconTex = CreateProceduralToolbarIcon();

            _toolbarBtn = ApplicationLauncher.Instance.AddModApplication(
                OnToolbarOn,
                OnToolbarOff,
                null,
                null,
                null,
                null,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                _iconTex);
        }

        private void OnAppLauncherDestroyed() => RemoveToolbarButton();

        private void RemoveToolbarButton()
        {
            if (_toolbarBtn != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(_toolbarBtn);
            _toolbarBtn = null;
        }

        private void OnToolbarOn()
        {
            _windowOpen = true;
            _pickMode = true;
            RevalidateSelection();
            RefreshCraftStatsAndAudit();
        }

        private void OnToolbarOff() => CloseTool();

        private void CloseTool()
        {
            _windowOpen = false;
            _optHighlightMode = OptimizerHighlightKind.None;
            ClearAllHighlights();
            ReleaseAllLocks();
            if (_toolbarBtn != null)
                _toolbarBtn.SetFalse(false);
        }

        private void OnEditorReset(ShipConstruct sc, CraftBrowserDialog.LoadType loadType)
        {
            _optHighlightMode = OptimizerHighlightKind.None;
            ClearAllHighlights();
            if (_windowOpen) RefreshCraftStatsAndAudit();
        }

        private void OnEditorRestart()
        {
            _optHighlightMode = OptimizerHighlightKind.None;
            ClearAllHighlights();
            if (_windowOpen) RefreshCraftStatsAndAudit();
        }

        private void OnShipModified(ShipConstruct sc)
        {
            if (!_windowOpen) return;

            if (_selectedList.Count > 0)
            {
                bool changed = false;
                for (int i = _selectedList.Count - 1; i >= 0; i--)
                {
                    Part p = _selectedList[i];
                    if (p == null || sc == null || !sc.Contains(p))
                    {
                        _selectedSet.Remove(p);
                        _selectedList.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed)
                {
                    RevalidateSelection();
                    RefreshAllHighlights();
                }
            }

            RefreshCraftStatsAndAudit();
            if (_activeTab == HudTab.Optimizer && _optHighlightMode != OptimizerHighlightKind.None)
                ApplyOptimizerHighlights();
        }

        #endregion

        #region Update (Hotkey, Input Locks & Raycast Picking)

        private void Update()
        {
            // Alt+W shortcut toggles the Weld & Optimizer HUD in VAB/SPH
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.W))
            {
                if (_windowOpen)
                    CloseTool();
                else
                {
                    _windowOpen = true;
                    _pickMode = true;
                    if (_toolbarBtn != null) _toolbarBtn.SetTrue(false);
                    RevalidateSelection();
                    RefreshCraftStatsAndAudit();
                }
            }

            if (!_windowOpen)
            {
                if (_pickLockActive || _hudLockActive) ReleaseAllLocks();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (_selectedList.Count > 0 || _unweldTarget != null || _optHighlightMode != OptimizerHighlightKind.None)
                {
                    _optHighlightMode = OptimizerHighlightKind.None;
                    ClearAllHighlights();
                }
                else
                {
                    CloseTool();
                }
                return;
            }

            Vector2 guiMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            bool mouseOverHud = _windowRect.Contains(guiMouse);

            UpdateInputLocks(mouseOverHud);

            bool pointerOverKspUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            bool canPick = _activeTab == HudTab.Weld && _pickMode && !mouseOverHud && !pointerOverKspUi && EditorLogic.SelectedPart == null;
            if (!canPick)
            {
                SetHoveredPart(null);
                return;
            }

            Part hitPart = RaycastShipPart();
            SetHoveredPart(hitPart);

            if (hitPart != null && Input.GetMouseButtonDown(0))
                HandlePartClicked(hitPart);
        }

        private void UpdateInputLocks(bool mouseOverHud)
        {
            bool wantHudLock = _windowOpen && mouseOverHud;
            if (wantHudLock && !_hudLockActive)
            {
                InputLockManager.SetControlLock(ControlTypes.EDITOR_LOCK, HudLockId);
                _hudLockActive = true;
            }
            else if (!wantHudLock && _hudLockActive)
            {
                InputLockManager.RemoveControlLock(HudLockId);
                _hudLockActive = false;
            }

            bool wantPickLock = _windowOpen && _activeTab == HudTab.Weld && _pickMode && EditorLogic.SelectedPart == null;
            if (wantPickLock && !_pickLockActive)
            {
                InputLockManager.SetControlLock(
                    ControlTypes.EDITOR_PAD_PICK_PLACE | ControlTypes.EDITOR_PAD_PICK_COPY | ControlTypes.EDITOR_GIZMO_TOOLS,
                    PickLockId);
                _pickLockActive = true;
            }
            else if (!wantPickLock && _pickLockActive)
            {
                InputLockManager.RemoveControlLock(PickLockId);
                _pickLockActive = false;
            }
        }

        private void ReleaseAllLocks()
        {
            if (_pickLockActive)
            {
                InputLockManager.RemoveControlLock(PickLockId);
                _pickLockActive = false;
            }
            if (_hudLockActive)
            {
                InputLockManager.RemoveControlLock(HudLockId);
                _hudLockActive = false;
            }
        }

        private Part RaycastShipPart()
        {
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return null;
            var shipParts = EditorLogic.fetch.ship.Parts;
            if (shipParts == null || shipParts.Count == 0) return null;

            Camera cam = EditorLogic.fetch.editorCamera != null
                ? EditorLogic.fetch.editorCamera
                : CameraManager.GetCurrentCamera();
            if (cam == null) cam = Camera.main;

            if (cam != null)
            {
                Ray ray = cam.ScreenPointToRay(Input.mousePosition);
                int mask = Part.layerMask.value;
                if (mask == 0) mask = LayerUtil.DefaultEquivalent;

                int hitCount = Physics.RaycastNonAlloc(ray, _rayHits, 1000f, mask, QueryTriggerInteraction.Ignore);
                Part best = null;
                float bestDist = float.MaxValue;

                for (int i = 0; i < hitCount; i++)
                {
                    RaycastHit h = _rayHits[i];
                    if (h.collider == null || h.distance >= bestDist) continue;
                    Part p = FlightGlobals.GetPartUpwardsCached(h.collider.gameObject);
                    if (p == null) p = h.collider.GetComponentInParent<Part>();
                    if (p == null || !shipParts.Contains(p)) continue;

                    bestDist = h.distance;
                    best = p;
                }

                if (best != null) return best;
            }

            Part hovered = Mouse.HoveredPart;
            if (hovered != null && shipParts.Contains(hovered))
                return hovered;

            return null;
        }

        private void SetHoveredPart(Part p)
        {
            if (p == _hoveredPart) return;

            Part prev = _hoveredPart;
            _hoveredPart = p;

            if (prev != null)
                ApplyPartHighlight(prev);

            if (p == null)
            {
                _hoverEligible = false;
                _hoverIsCrewedAnchor = false;
                _hoverReason = string.Empty;
                return;
            }

            var w = p.FindModuleImplementing<ModuleBPNPWeld>();
            if (w != null && w.IsWelded)
            {
                _hoverEligible = false;
                _hoverIsCrewedAnchor = false;
                _hoverReason = $"Already welded ({w.WeldedPartCount} parts) — click to Unweld";
            }
            else if (BPNPPartSafety.IsWeldAbsorbablePart(p, out string absReason))
            {
                _hoverIsCrewedAnchor = false;
                if (w == null)
                {
                    _hoverEligible = false;
                    _hoverReason = "Part lacks ModuleBPNPWeld";
                }
                else
                {
                    _hoverEligible = true;
                    _hoverReason = string.Empty;
                }
            }
            else if (BPNPPartSafety.IsCrewedAnchorOnly(p))
            {
                if (w == null)
                {
                    _hoverEligible = false;
                    _hoverIsCrewedAnchor = false;
                    _hoverReason = "Crewed part lacks ModuleBPNPWeld";
                }
                else
                {
                    _hoverEligible = true;
                    _hoverIsCrewedAnchor = true;
                    _hoverReason = string.Empty;
                }
            }
            else
            {
                _hoverEligible = false;
                _hoverIsCrewedAnchor = false;
                _hoverReason = absReason;
            }

            ApplyPartHighlight(p);
        }

        private void HandlePartClicked(Part clicked)
        {
            if (clicked == null) return;

            var weldMod = clicked.FindModuleImplementing<ModuleBPNPWeld>();
            if (weldMod != null && weldMod.IsWelded)
            {
                _unweldTarget = weldMod;
                return;
            }

            bool isCrewedAnchor = BPNPPartSafety.IsCrewedAnchorOnly(clicked);
            if (!BPNPPartSafety.IsWeldAnchorEligiblePart(clicked, out string reason) || weldMod == null)
            {
                ScreenMessages.PostScreenMessage("[BPNP Weld] Cannot select: " + (reason ?? "Part not weldable"), 2.5f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            _unweldTarget = null;
            bool removing = _selectedSet.Contains(clicked);

            if (removing)
            {
                RemoveSelected(clicked);
                if (!isCrewedAnchor && _autoIncludeSameParentSymmetry && clicked.symmetryCounterparts != null)
                {
                    for (int i = 0; i < clicked.symmetryCounterparts.Count; i++)
                    {
                        Part cp = clicked.symmetryCounterparts[i];
                        if (cp != null && cp.parent == clicked.parent)
                            RemoveSelected(cp);
                    }
                }
            }
            else
            {
                AddSelected(clicked);
                if (!isCrewedAnchor && _autoIncludeSameParentSymmetry && clicked.symmetryCounterparts != null)
                {
                    for (int i = 0; i < clicked.symmetryCounterparts.Count; i++)
                    {
                        Part cp = clicked.symmetryCounterparts[i];
                        if (cp != null && cp.parent == clicked.parent &&
                            BPNPPartSafety.IsWeldAbsorbablePart(cp, out _) &&
                            cp.FindModuleImplementing<ModuleBPNPWeld>() != null)
                        {
                            AddSelected(cp);
                        }
                    }
                }
            }

            RevalidateSelection();
            RefreshAllHighlights();
        }

        private void AddSelected(Part p)
        {
            if (p == null || !_selectedSet.Add(p)) return;
            _selectedList.Add(p);
        }

        private void RemoveSelected(Part p)
        {
            if (p == null || !_selectedSet.Remove(p)) return;
            _selectedList.Remove(p);
            ResetPartHighlight(p);
        }

        #endregion

        #region Flood-Fill, Validation & Symmetric-Branch Weld Execution

        private void SelectConnectedSafeNeighbors()
        {
            if (_selectedList.Count == 0) return;

            var queue = new Queue<Part>(_selectedList);
            int added = 0;

            while (queue.Count > 0 && _selectedList.Count < 120)
            {
                Part cur = queue.Dequeue();
                if (cur == null) continue;

                // Never climb upward past a Crewed Anchor-Only root (it must stay the root Anchor!)
                if (!BPNPPartSafety.IsCrewedAnchorOnly(cur) &&
                    cur.parent != null && !_selectedSet.Contains(cur.parent) && IsFloodFillCandidate(cur.parent))
                {
                    AddSelected(cur.parent);
                    queue.Enqueue(cur.parent);
                    added++;
                }

                // Always expand downward into safe passive uncrewed children
                if (cur.children != null)
                {
                    for (int i = 0; i < cur.children.Count; i++)
                    {
                        Part ch = cur.children[i];
                        if (ch == null || _selectedSet.Contains(ch)) continue;
                        if (IsFloodFillCandidate(ch))
                        {
                            AddSelected(ch);
                            queue.Enqueue(ch);
                            added++;
                        }
                    }
                }
            }

            if (added > 0)
            {
                RevalidateSelection();
                RefreshAllHighlights();
            }
        }

        private static bool IsFloodFillCandidate(Part p)
        {
            return p != null &&
                   BPNPPartSafety.IsWeldAbsorbablePart(p, out _) &&
                   p.FindModuleImplementing<ModuleBPNPWeld>() != null;
        }

        private void RevalidateSelection()
        {
            _anchorPart = null;
            _anchorIsCrewed = false;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;

            if (_selectedList.Count == 0)
            {
                _validationMsg = "Click structural/tank parts (or a Crewed Hab as Anchor).";
                return;
            }

            if (_selectedList.Count < 2)
            {
                _anchorPart = _selectedList[0];
                _anchorIsCrewed = BPNPPartSafety.IsCrewedAnchorOnly(_anchorPart);
                ComputeMassPreview();
                _validationMsg = _anchorIsCrewed
                    ? "Crewed Anchor selected! Click '+ Connected Safe' or passive neighbors."
                    : "Select at least 2 connected parts.";
                return;
            }

            // Find all roots of the induced subgraph (parts whose parent is NOT in _selectedSet)
            int rootCount = 0;
            Part uniqueRoot = null;
            for (int i = 0; i < _selectedList.Count; i++)
            {
                Part p = _selectedList[i];
                if (p == null) continue;
                if (p.parent == null || !_selectedSet.Contains(p.parent))
                {
                    rootCount++;
                    uniqueRoot = p;
                }
            }

            if (rootCount != 1 || uniqueRoot == null)
            {
                _validationMsg = $"Disconnected selection ({rootCount} separate groups).";
                ComputeMassPreview();
                return;
            }

            _anchorPart = uniqueRoot;
            _anchorIsCrewed = BPNPPartSafety.IsCrewedAnchorOnly(uniqueRoot);

            if (!BPNPPartSafety.IsWeldAnchorEligiblePart(uniqueRoot, out string rootErr) ||
                uniqueRoot.FindModuleImplementing<ModuleBPNPWeld>() == null)
            {
                _validationMsg = "Invalid Anchor: " + (rootErr ?? "lacks ModuleBPNPWeld");
                ComputeMassPreview();
                return;
            }

            // Build BFS order starting from uniqueRoot
            var queue = new Queue<Part>();
            queue.Enqueue(uniqueRoot);

            while (queue.Count > 0)
            {
                Part cur = queue.Dequeue();
                if (cur.children == null) continue;
                for (int i = 0; i < cur.children.Count; i++)
                {
                    Part ch = cur.children[i];
                    if (ch != null && _selectedSet.Contains(ch))
                    {
                        _absorbedBfs.Add(ch);
                        queue.Enqueue(ch);
                    }
                }
            }

            if (_absorbedBfs.Count + 1 != _selectedList.Count)
            {
                _validationMsg = "Selection is not a single connected tree.";
                ComputeMassPreview();
                return;
            }

            // Enforce Crewed Anchor-Only invariant: every absorbed part MUST be uncrewed passive!
            for (int i = 0; i < _absorbedBfs.Count; i++)
            {
                Part ap = _absorbedBfs[i];
                if (!BPNPPartSafety.IsWeldAbsorbablePart(ap, out string absErr))
                {
                    _validationMsg = ap.CrewCapacity > 0
                        ? $"Crewed part '{ap.partInfo.title}' can only be Anchor (root), not absorbed."
                        : $"Cannot absorb '{ap.partInfo.title}': {absErr}";
                    ComputeMassPreview();
                    return;
                }
            }

            // Symmetry consistency check
            if (_anchorPart.symmetryCounterparts != null && _anchorPart.symmetryCounterparts.Count > 0)
            {
                var branches = TryBuildSymmetricBranches(_anchorPart, _absorbedBfs);
                if (branches != null)
                {
                    _cachedSymBranches = branches.Count;
                }
                else
                {
                    _validationMsg = "Partial symmetry mismatch: select whole symmetric group or strip symmetry.";
                    ComputeMassPreview();
                    return;
                }
            }
            else
            {
                for (int i = 0; i < _absorbedBfs.Count; i++)
                {
                    Part ap = _absorbedBfs[i];
                    if (ap.symmetryCounterparts == null) continue;
                    for (int c = 0; c < ap.symmetryCounterparts.Count; c++)
                    {
                        Part cp = ap.symmetryCounterparts[c];
                        if (cp != null && !_selectedSet.Contains(cp))
                        {
                            _validationMsg = $"Include all symmetry counterparts of {ap.partInfo.title}.";
                            ComputeMassPreview();
                            return;
                        }
                    }
                }
            }

            ComputeMassPreview();
            _selectionValid = true;
            int totalSaved = _absorbedBfs.Count * _cachedSymBranches;
            string crewNote = _anchorIsCrewed ? " [Crewed Anchor: IVA & hatches kept]" : string.Empty;
            _validationMsg = _cachedSymBranches > 1
                ? $"Ready! {_cachedSymBranches}x symmetric branches (-{totalSaved} parts){crewNote}"
                : $"Ready! {_selectedList.Count} -> 1 part (-{_absorbedBfs.Count} parts & joints){crewNote}";
        }

        private void ComputeMassPreview()
        {
            float dry = 0f, tot = 0f;
            for (int i = 0; i < _selectedList.Count; i++)
            {
                Part p = _selectedList[i];
                if (p == null) continue;
                float bm = p.partInfo != null && p.partInfo.partPrefab != null ? p.partInfo.partPrefab.mass : p.mass;
                float dm = Mathf.Max(0f, bm + p.GetModuleMass(bm));
                dry += dm;
                tot += dm + p.GetResourceMass();
            }
            _cachedDryMass = dry;
            _cachedTotalMass = tot;
        }

        private List<Tuple<Part, List<Part>>> TryBuildSymmetricBranches(Part primaryAnchor, List<Part> primaryAbsorbed)
        {
            var anchors = new List<Part> { primaryAnchor };
            for (int i = 0; i < primaryAnchor.symmetryCounterparts.Count; i++)
            {
                Part cp = primaryAnchor.symmetryCounterparts[i];
                if (cp != null && cp != primaryAnchor && !_selectedSet.Contains(cp) && !anchors.Contains(cp))
                    anchors.Add(cp);
            }

            var result = new List<Tuple<Part, List<Part>>>(anchors.Count)
            {
                new Tuple<Part, List<Part>>(primaryAnchor, new List<Part>(primaryAbsorbed))
            };

            for (int b = 1; b < anchors.Count; b++)
            {
                Part branchAnchor = anchors[b];
                if (branchAnchor.FindModuleImplementing<ModuleBPNPWeld>() == null ||
                    !BPNPPartSafety.IsWeldAnchorEligiblePart(branchAnchor, out _))
                    return null;

                var branchParts = new List<Part>(primaryAbsorbed.Count);
                var branchSet = new HashSet<Part> { branchAnchor };

                for (int i = 0; i < primaryAbsorbed.Count; i++)
                {
                    Part src = primaryAbsorbed[i];
                    Part match = null;
                    if (src.symmetryCounterparts != null)
                    {
                        for (int c = 0; c < src.symmetryCounterparts.Count; c++)
                        {
                            Part cand = src.symmetryCounterparts[c];
                            if (cand != null && cand.parent != null && branchSet.Contains(cand.parent) &&
                                cand.partInfo.name == src.partInfo.name &&
                                BPNPPartSafety.IsWeldAbsorbablePart(cand, out _))
                            {
                                match = cand;
                                break;
                            }
                        }
                    }

                    if (match == null) return null;
                    branchParts.Add(match);
                    branchSet.Add(match);
                }

                result.Add(new Tuple<Part, List<Part>>(branchAnchor, branchParts));
            }

            return result;
        }

        private void ExecuteSelectedWeld()
        {
            if (!_selectionValid || _anchorPart == null || _absorbedBfs.Count == 0) return;
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;

            ShipConstruct ship = EditorLogic.fetch.ship;
            List<Tuple<Part, List<Part>>> branches;
            if (_anchorPart.symmetryCounterparts != null && _anchorPart.symmetryCounterparts.Count > 0)
            {
                branches = TryBuildSymmetricBranches(_anchorPart, _absorbedBfs);
                if (branches == null) return;
            }
            else
            {
                branches = new List<Tuple<Part, List<Part>>>
                {
                    new Tuple<Part, List<Part>>(_anchorPart, new List<Part>(_absorbedBfs))
                };
            }

            ClearAllHighlights();
            EditorLogic.fetch.SetBackup();

            int totalAbsorbed = 0;
            for (int b = 0; b < branches.Count; b++)
            {
                Part anchor = branches[b].Item1;
                List<Part> absorbed = branches[b].Item2;
                var weldMod = anchor.FindModuleImplementing<ModuleBPNPWeld>();
                if (weldMod == null) continue;

                if (weldMod.ExecuteWeld(absorbed, ship, out string err))
                    totalAbsorbed += absorbed.Count;
                else
                    Debug.LogWarning("[BestPartIsNoPart] Weld branch failed: " + err);
            }

            GameEvents.onEditorShipModified.Fire(ship);
            RefreshCraftStatsAndAudit();
            if (totalAbsorbed > 0)
            {
                ScreenMessages.PostScreenMessage(
                    $"[BPNP] Welded assembly! Eliminated {totalAbsorbed} part{(totalAbsorbed == 1 ? "" : "s")} & physics joint{(totalAbsorbed == 1 ? "" : "s")}.",
                    3.5f,
                    ScreenMessageStyle.UPPER_CENTER);
            }
        }

        #endregion

        #region Live Craft Stats & 1-Click Craft Optimizer

        private void RefreshCraftStatsAndAudit()
        {
            _statCurrentParts = 0;
            _statSavedCluster = 0;
            _statSavedRcs = 0;
            _statSavedDeployable = 0;
            _statSavedSymMerge = 0;
            _statSavedWeld = 0;
            _statTotalSaved = 0;
            _statEstDrawCallsSaved = 0;
            _statBreakdownLine = string.Empty;

            _optMergeHighlightParts.Clear();
            _optMergeGroupCount = 0;
            _optMergeSaveableParts = 0;
            _optStruts.Clear();
            _optWeldChains.Clear();
            _optWeldPotentialSaved = 0;
            _optRcsSymParts.Clear();
            _optRcsGroupCount = 0;
            _optRcsPotentialSaved = 0;

            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null || ship.Parts == null || ship.Parts.Count == 0) return;

            List<Part> parts = ship.Parts;
            _statCurrentParts = parts.Count;

            var visitedMerge = new HashSet<Part>();
            var visitedRcs = new HashSet<Part>();
            var passiveWeldable = new HashSet<Part>();

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null) continue;

                // 1. Live BPNP Savings Counters
                PartModuleList mods = p.Modules;
                if (mods != null)
                {
                    for (int m = 0; m < mods.Count; m++)
                    {
                        PartModule pm = mods[m];
                        if (pm == null) continue;

                        if (pm is ModuleBPNPEngineCluster ec && ec.TotalEngineCount > 1)
                        {
                            _statSavedCluster += ec.TotalEngineCount - 1;
                        }
                        else if (pm is ModuleBPNPRcsArray rcs && rcs.TotalBlockCount > 1)
                        {
                            int s = rcs.TotalBlockCount - 1;
                            _statSavedRcs += s;
                            if (rcs.bakeStaticMeshes) _statEstDrawCallsSaved += s;
                        }
                        else if (pm is ModuleBPNPDeployableArray dep && dep.TotalPanelCount > 1)
                        {
                            _statSavedDeployable += dep.TotalPanelCount - 1;
                        }
                        else if (pm is ModuleBPNPSymmetryMerge sm && sm.IsMerged)
                        {
                            int s = sm.MergedCount - 1;
                            _statSavedSymMerge += s;
                            if (sm.bakeStaticMeshes && !sm.HasEngines) _statEstDrawCallsSaved += s;
                        }
                        else if (pm is ModuleBPNPWeld w && w.IsWelded)
                        {
                            int s = w.WeldedPartCount - 1;
                            _statSavedWeld += s;
                            if (w.bakeStaticMeshes && w.WeldedPartCount >= 3)
                                _statEstDrawCallsSaved += Mathf.Max(1, w.WeldedPartCount - (p.CrewCapacity > 0 ? 2 : 1));
                        }
                    }
                }

                // 2. Optimizer Audit: Struts (CModuleStrut only — NEVER fuelLine!)
                if (p is CompoundPart cp && p.FindModuleImplementing<CModuleStrut>() != null)
                    _optStruts.Add(cp);

                // 3. Optimizer Audit: Safe Leaf Merge Groups
                if (!visitedMerge.Contains(p))
                {
                    var sm = p.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                    if (sm != null && !sm.IsMerged)
                    {
                        List<Part> cands = sm.GetEligibleCandidatesForOptimizer(symmetryOnly: false);
                        if (cands.Count > 0)
                        {
                            _optMergeGroupCount++;
                            _optMergeSaveableParts += cands.Count;
                            visitedMerge.Add(p);
                            _optMergeHighlightParts.Add(p);
                            for (int c = 0; c < cands.Count; c++)
                            {
                                visitedMerge.Add(cands[c]);
                                _optMergeHighlightParts.Add(cands[c]);
                            }
                        }
                    }
                }

                // 4. Optimizer Audit: Unmerged Radial RCS Symmetry Groups
                if (!visitedRcs.Contains(p) && p.parent != null && p.symmetryCounterparts != null && p.symmetryCounterparts.Count > 0)
                {
                    var rcs = p.FindModuleImplementing<ModuleBPNPRcsArray>();
                    var sm = p.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                    if (rcs != null && rcs.TotalBlockCount <= 1 && (sm == null || !sm.IsMerged))
                    {
                        int sameParentCount = 0;
                        for (int c = 0; c < p.symmetryCounterparts.Count; c++)
                        {
                            Part other = p.symmetryCounterparts[c];
                            if (other != null && other.parent == p.parent && !visitedRcs.Contains(other))
                                sameParentCount++;
                        }
                        if (sameParentCount > 0)
                        {
                            _optRcsGroupCount++;
                            _optRcsPotentialSaved += sameParentCount;
                            visitedRcs.Add(p);
                            _optRcsSymParts.Add(p);
                            for (int c = 0; c < p.symmetryCounterparts.Count; c++)
                            {
                                Part other = p.symmetryCounterparts[c];
                                if (other != null && other.parent == p.parent && visitedRcs.Add(other))
                                    _optRcsSymParts.Add(other);
                            }
                        }
                    }
                }

                // 5. Optimizer Audit: Passive Weldable Pool
                if (IsFloodFillCandidate(p))
                    passiveWeldable.Add(p);
            }

            // Build breakdown string once
            _statTotalSaved = _statSavedCluster + _statSavedRcs + _statSavedDeployable + _statSavedSymMerge + _statSavedWeld;
            if (_statTotalSaved > 0)
            {
                var segs = new List<string>(5);
                if (_statSavedCluster > 0) segs.Add($"Cluster -{_statSavedCluster}");
                if (_statSavedRcs > 0) segs.Add($"RCS -{_statSavedRcs}");
                if (_statSavedDeployable > 0) segs.Add($"Array -{_statSavedDeployable}");
                if (_statSavedSymMerge > 0) segs.Add($"Merge -{_statSavedSymMerge}");
                if (_statSavedWeld > 0) segs.Add($"Weld -{_statSavedWeld}");
                _statBreakdownLine = string.Join(" | ", segs.ToArray());
            }

            // Discover connected weldable chains (>= 3 parts, optionally anchored to a Crewed Hab parent!)
            BuildWeldableChainsAudit(passiveWeldable);
        }

        private void BuildWeldableChainsAudit(HashSet<Part> passiveWeldable)
        {
            if (passiveWeldable.Count < 2) return;

            var visited = new HashSet<Part>();
            var usedCrewedAnchors = new HashSet<Part>();
            var queue = new Queue<Part>();

            foreach (Part start in passiveWeldable)
            {
                if (start == null || visited.Contains(start)) continue;

                var comp = new List<Part>(8);
                visited.Add(start);
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    Part cur = queue.Dequeue();
                    comp.Add(cur);

                    if (cur.parent != null && passiveWeldable.Contains(cur.parent) && visited.Add(cur.parent))
                        queue.Enqueue(cur.parent);

                    if (cur.children != null)
                    {
                        for (int i = 0; i < cur.children.Count; i++)
                        {
                            Part ch = cur.children[i];
                            if (ch != null && passiveWeldable.Contains(ch) && visited.Add(ch))
                                queue.Enqueue(ch);
                        }
                    }
                }

                // Find root of passive component
                Part compRoot = null;
                for (int i = 0; i < comp.Count; i++)
                {
                    Part p = comp[i];
                    if (p.parent == null || !passiveWeldable.Contains(p.parent))
                    {
                        compRoot = p;
                        break;
                    }
                }

                // If attached directly to an eligible Crewed Anchor-Only part, include that Crewed Anchor as root!
                if (compRoot != null && compRoot.parent != null &&
                    !usedCrewedAnchors.Contains(compRoot.parent) &&
                    BPNPPartSafety.IsCrewedAnchorOnly(compRoot.parent) &&
                    compRoot.parent.FindModuleImplementing<ModuleBPNPWeld>() != null)
                {
                    usedCrewedAnchors.Add(compRoot.parent);
                    comp.Insert(0, compRoot.parent);
                }

                if (comp.Count >= 3)
                {
                    _optWeldChains.Add(comp);
                    _optWeldPotentialSaved += comp.Count - 1;
                }
            }

            // Sort descending by chain size so _optWeldChains[0] is always the biggest win
            _optWeldChains.Sort((a, b) => b.Count.CompareTo(a.Count));
        }

        private int RunMergeAllSafeLeafGroups(ShipConstruct ship, bool createUndoBackup)
        {
            if (ship == null || ship.Parts == null) return 0;

            // Snapshot candidate primaries first; execute only on still-live, still-unmerged primaries
            var primaries = new List<ModuleBPNPSymmetryMerge>(16);
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null) continue;
                var sm = p.FindModuleImplementing<ModuleBPNPSymmetryMerge>();
                if (sm != null && !sm.IsMerged && sm.GetEligibleCandidatesForOptimizer(symmetryOnly: false).Count > 0)
                    primaries.Add(sm);
            }
            if (primaries.Count == 0) return 0;

            ClearAllHighlights();
            if (createUndoBackup && EditorLogic.fetch != null)
                EditorLogic.fetch.SetBackup();

            int totalSaved = 0;
            for (int i = 0; i < primaries.Count; i++)
            {
                ModuleBPNPSymmetryMerge sm = primaries[i];
                if (sm == null || sm.part == null || sm.IsMerged || !ship.Contains(sm.part)) continue;
                totalSaved += sm.ExecuteMergeFromOptimizer(symmetryOnly: false);
            }

            return totalSaved;
        }

        private int RunConvertStrutsToAutostrut(ShipConstruct ship, bool createUndoBackup)
        {
            if (ship == null || ship.Parts == null) return 0;

            var struts = new List<CompoundPart>(16);
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p is CompoundPart cp && p.FindModuleImplementing<CModuleStrut>() != null)
                    struts.Add(cp);
            }
            if (struts.Count == 0) return 0;

            ClearAllHighlights();
            if (createUndoBackup && EditorLogic.fetch != null)
                EditorLogic.fetch.SetBackup();

            int removed = 0;
            for (int i = 0; i < struts.Count; i++)
            {
                CompoundPart strut = struts[i];
                if (strut == null || !ship.Contains(strut)) continue;

                ApplySafeRigidAutostrut(strut.parent);
                ApplySafeRigidAutostrut(strut.target);

                strut.target = null;
                BPNPTransformUtils.RemoveDetachedLeafPart(strut, ship);
                removed++;
            }

            return removed;
        }

        private static void ApplySafeRigidAutostrut(Part p)
        {
            if (p == null) return;
            // Never force rigid/autostrut on wheels or robotics joints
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
            if (p.autoStrutMode == Part.AutoStrutMode.Off && p != EditorLogic.RootPart)
            {
                p.autoStrutMode = (p.parent != null && p.parent.parent != null)
                    ? Part.AutoStrutMode.Grandparent
                    : Part.AutoStrutMode.Heaviest;
            }
        }

        private void RunOptimizeAllSafe()
        {
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            ShipConstruct ship = EditorLogic.fetch.ship;

            bool hasMerge = _optMergeSaveableParts > 0;
            bool hasStruts = _optIncludeStruts && _optStruts.Count > 0;
            if (!hasMerge && !hasStruts) return;

            ClearAllHighlights();
            _optHighlightMode = OptimizerHighlightKind.None;

            // Single Undo snapshot covers the entire 1-click optimization!
            EditorLogic.fetch.SetBackup();

            int merged = hasMerge ? RunMergeAllSafeLeafGroups(ship, createUndoBackup: false) : 0;
            int struts = hasStruts ? RunConvertStrutsToAutostrut(ship, createUndoBackup: false) : 0;
            int total = merged + struts;

            if (total > 0)
            {
                GameEvents.onEditorShipModified.Fire(ship);
                RefreshCraftStatsAndAudit();
                ScreenMessages.PostScreenMessage(
                    $"[BPNP Optimizer] Eliminated {total} part{(total == 1 ? "" : "s")} (Merged: -{merged}, Struts->Autostrut: -{struts}). Ctrl+Z to undo.",
                    4.0f,
                    ScreenMessageStyle.UPPER_CENTER);
            }
        }

        private void SelectLargestWeldChain()
        {
            if (_optWeldChains.Count == 0) return;
            List<Part> chain = new List<Part>(_optWeldChains[0]);

            _optHighlightMode = OptimizerHighlightKind.None;
            ClearAllHighlights();
            _activeTab = HudTab.Weld;
            _pickMode = true;

            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            for (int i = 0; i < chain.Count; i++)
            {
                Part p = chain[i];
                if (p != null && (ship == null || ship.Contains(p)))
                    AddSelected(p);
            }

            RevalidateSelection();
            RefreshAllHighlights();
        }

        #endregion

        #region Highlights

        private void ToggleOptimizerHighlight(OptimizerHighlightKind kind)
        {
            _optHighlightMode = (_optHighlightMode == kind) ? OptimizerHighlightKind.None : kind;
            ApplyOptimizerHighlights();
        }

        private void ApplyOptimizerHighlights()
        {
            // Clear prior highlights without wiping Weld selection
            foreach (Part p in _highlightedParts)
            {
                if (p != null) p.SetHighlightDefault();
            }
            _highlightedParts.Clear();

            if (_activeTab != HudTab.Optimizer || _optHighlightMode == OptimizerHighlightKind.None)
                return;

            switch (_optHighlightMode)
            {
                case OptimizerHighlightKind.Mergeable:
                    HighlightList(_optMergeHighlightParts, ColorOptHighlight);
                    break;
                case OptimizerHighlightKind.Struts:
                    for (int i = 0; i < _optStruts.Count; i++)
                        HighlightSingle(_optStruts[i], ColorOptHighlight);
                    break;
                case OptimizerHighlightKind.RcsSymmetry:
                    HighlightList(_optRcsSymParts, ColorAnchor);
                    break;
            }
        }

        private void HighlightList(List<Part> list, Color col)
        {
            for (int i = 0; i < list.Count; i++)
                HighlightSingle(list[i], col);
        }

        private void HighlightSingle(Part p, Color col)
        {
            if (p == null) return;
            p.SetHighlightType(Part.HighlightType.AlwaysOn);
            p.SetHighlight(true, false);
            p.SetHighlightColor(col);
            _highlightedParts.Add(p);
        }

        private void RefreshAllHighlights()
        {
            foreach (Part p in _highlightedParts)
            {
                if (p != null) ApplyPartHighlight(p);
            }
            for (int i = 0; i < _selectedList.Count; i++)
            {
                if (_selectedList[i] != null) ApplyPartHighlight(_selectedList[i]);
            }
            if (_hoveredPart != null)
                ApplyPartHighlight(_hoveredPart);
        }

        private void ApplyPartHighlight(Part p)
        {
            if (p == null) return;

            if (_selectedSet.Contains(p))
            {
                Color c = (p == _anchorPart) ? ColorAnchor : ColorSelected;
                HighlightSingle(p, c);
                return;
            }

            if (p == _hoveredPart)
            {
                Color c;
                var w = p.FindModuleImplementing<ModuleBPNPWeld>();
                if (w != null && w.IsWelded) c = ColorHoverWelded;
                else if (_hoverEligible) c = _hoverIsCrewedAnchor ? ColorHoverCrewedAnchor : ColorHoverValid;
                else c = ColorHoverInvalid;

                HighlightSingle(p, c);
                return;
            }

            ResetPartHighlight(p);
        }

        private void ResetPartHighlight(Part p)
        {
            if (p == null) return;
            p.SetHighlightDefault();
            _highlightedParts.Remove(p);
        }

        private void ClearAllHighlights()
        {
            foreach (Part p in _highlightedParts)
            {
                if (p != null) p.SetHighlightDefault();
            }
            _highlightedParts.Clear();
            _selectedList.Clear();
            _selectedSet.Clear();
            _hoveredPart = null;
            _unweldTarget = null;
            _anchorPart = null;
            _anchorIsCrewed = false;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _validationMsg = "Click structural/tank parts (or a Crewed Hab as Anchor).";
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;
        }

        #endregion

        #region Compact IMGUI HUD (Live Stats Banner + Weld Tab + Optimizer Tab)

        private void OnGUI()
        {
            if (!_windowOpen) return;

            EnsureStyles();
            GUI.skin = HighLogic.Skin;
            _windowRect = GUILayout.Window(WindowId, _windowRect, DrawWindow, "BestPartIsNoPart — Weld & Optimizer", GUILayout.Width(336f));

            _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width - _windowRect.width));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height - _windowRect.height));
        }

        private void EnsureStyles()
        {
            if (_stylesInit) return;
            _stylesInit = true;

            _headerStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.75f, 0.94f, 1f) }
            };
            _bannerStyle = new GUIStyle(HighLogic.Skin.box)
            {
                padding = new RectOffset(8, 8, 6, 6)
            };
            _statusOkStyle = new GUIStyle(HighLogic.Skin.label)
            {
                wordWrap = true,
                normal = { textColor = new Color(0.45f, 1f, 0.55f) }
            };
            _statusWarnStyle = new GUIStyle(HighLogic.Skin.label)
            {
                wordWrap = true,
                normal = { textColor = new Color(1f, 0.78f, 0.35f) }
            };
            _smallLabelStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontSize = 11,
                wordWrap = true,
                normal = { textColor = new Color(0.86f, 0.87f, 0.90f) }
            };
            _tabActiveStyle = new GUIStyle(HighLogic.Skin.button)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.45f, 1f, 0.70f) }
            };
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginVertical();

            // --- Always-visible Live Craft Stats Banner ---
            GUILayout.BeginVertical(_bannerStyle);
            int origEst = _statCurrentParts + _statTotalSaved;
            GUILayout.Label(
                _statTotalSaved > 0
                    ? $"Parts: {_statCurrentParts}  |  Saved: -{_statTotalSaved}  (from {origEst})"
                    : $"Parts: {_statCurrentParts}  |  Saved: 0 parts",
                _statTotalSaved > 0 ? _statusOkStyle : _headerStyle);

            if (_statTotalSaved > 0 && !string.IsNullOrEmpty(_statBreakdownLine))
                GUILayout.Label(_statBreakdownLine, _smallLabelStyle);

            if (_statEstDrawCallsSaved > 0)
                GUILayout.Label($"Est. Flight Draw Calls Saved: ~{_statEstDrawCallsSaved} (Mesh Baking)", _smallLabelStyle);
            GUILayout.EndVertical();

            GUILayout.Space(4f);

            // --- Tab Bar + Close ---
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Part Weld", _activeTab == HudTab.Weld ? _tabActiveStyle : GUI.skin.button))
            {
                if (_activeTab != HudTab.Weld)
                {
                    _activeTab = HudTab.Weld;
                    _optHighlightMode = OptimizerHighlightKind.None;
                    RefreshAllHighlights();
                }
            }
            int optBadge = _optMergeSaveableParts + _optStruts.Count;
            string optTitle = optBadge > 0 ? $"Optimizer (-{optBadge})" : "Optimizer";
            if (GUILayout.Button(optTitle, _activeTab == HudTab.Optimizer ? _tabActiveStyle : GUI.skin.button))
            {
                if (_activeTab != HudTab.Optimizer)
                {
                    _activeTab = HudTab.Optimizer;
                    SetHoveredPart(null);
                    RefreshCraftStatsAndAudit();
                    ApplyOptimizerHighlights();
                }
            }
            if (GUILayout.Button("X", GUILayout.Width(28f)))
            {
                CloseTool();
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
                return;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);

            if (_activeTab == HudTab.Weld)
                DrawWeldTab();
            else
                DrawOptimizerTab();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }

        private void DrawWeldTab()
        {
            GUILayout.BeginHorizontal();
            bool newPick = GUILayout.Toggle(_pickMode, _pickMode ? "Pick Mode: ON" : "Pick Mode: OFF", GUI.skin.button);
            if (newPick != _pickMode)
            {
                _pickMode = newPick;
                if (!_pickMode) SetHoveredPart(null);
            }
            GUILayout.EndHorizontal();

            _autoIncludeSameParentSymmetry = GUILayout.Toggle(_autoIncludeSameParentSymmetry, " Auto-include same-parent symmetry");

            GUILayout.Space(4f);

            GUILayout.Label($"Selected: {_selectedList.Count} part{(_selectedList.Count == 1 ? "" : "s")}", _headerStyle);
            if (_anchorPart != null && _anchorPart.partInfo != null)
            {
                string anchorTag = _anchorIsCrewed ? " [Crewed Anchor-Only]" : string.Empty;
                GUILayout.Label($"Anchor (Cyan): {_anchorPart.partInfo.title}{anchorTag}", _smallLabelStyle);
                GUILayout.Label($"Mass: {_cachedDryMass:F2} t dry / {_cachedTotalMass:F2} t wet", _smallLabelStyle);
            }

            GUILayout.Label(_validationMsg, _selectionValid ? _statusOkStyle : _statusWarnStyle);

            if (_hoveredPart != null && _hoveredPart.partInfo != null)
            {
                if (_hoverEligible)
                {
                    string hint = _hoverIsCrewedAnchor
                        ? "(Crewed Anchor-Only — click to select)"
                        : "(Click to toggle)";
                    GUILayout.Label($"Hover: {_hoveredPart.partInfo.title} {hint}", _statusOkStyle);
                }
                else if (!string.IsNullOrEmpty(_hoverReason))
                {
                    GUILayout.Label($"Hover: {_hoveredPart.partInfo.title} — {_hoverReason}", _statusWarnStyle);
                }
            }

            GUILayout.Space(6f);

            GUILayout.BeginHorizontal();
            GUI.enabled = _selectedList.Count > 0;
            if (GUILayout.Button("+ Connected Safe"))
                SelectConnectedSafeNeighbors();
            if (GUILayout.Button("Clear", GUILayout.Width(64f)))
                ClearAllHighlights();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUI.enabled = _selectionValid;
            string weldLabel = _selectionValid
                ? (_cachedSymBranches > 1
                    ? $"Weld {_selectedList.Count} -> 1 (x{_cachedSymBranches} branches)"
                    : $"Weld {_selectedList.Count} Parts -> 1 Part")
                : "Weld Selected";
            if (GUILayout.Button(weldLabel, GUILayout.Height(28f)))
                ExecuteSelectedWeld();
            GUI.enabled = true;

            if (_unweldTarget != null && _unweldTarget.IsWelded)
            {
                GUILayout.Space(6f);
                GUILayout.Label($"Welded target: {_unweldTarget.part.partInfo.title} ({_unweldTarget.WeldedPartCount} parts)", _headerStyle);
                if (GUILayout.Button($"Unweld Assembly ({_unweldTarget.WeldedPartCount} parts)"))
                {
                    ModuleBPNPWeld target = _unweldTarget;
                    _unweldTarget = null;
                    target.UnweldEvent();
                    RefreshCraftStatsAndAudit();
                }
            }

            GUILayout.Space(4f);
            GUILayout.Label("Alt+W: Toggle | Cyan=Anchor, Green=Selected\nAbsorbable: Tanks, Structural, Batteries | Crewed: Anchor-Only", _smallLabelStyle);
        }

        private void DrawOptimizerTab()
        {
            GUILayout.Label("1-Click Craft Audit (Full Ctrl+Z Undo)", _headerStyle);
            GUILayout.Space(2f);

            // 1. Mergeable Leaf Groups
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                _optMergeSaveableParts > 0
                    ? $"Leaf Merge: {_optMergeGroupCount} group{(_optMergeGroupCount == 1 ? "" : "s")} (-{_optMergeSaveableParts} parts)"
                    : "Leaf Merge: All safe groups merged",
                _optMergeSaveableParts > 0 ? _statusOkStyle : _smallLabelStyle);
            GUI.enabled = _optMergeSaveableParts > 0;
            if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.Mergeable ? "Hide" : "Show", GUILayout.Width(48f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.Mergeable);
            if (GUILayout.Button("Merge", GUILayout.Width(56f)))
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunMergeAllSafeLeafGroups(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage($"[BPNP Optimizer] Merged all safe leaf groups (-{saved} parts).", 3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // 2. Strut Connectors -> Rigid Autostrut
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                _optStruts.Count > 0
                    ? $"Struts: {_optStruts.Count} strut{(_optStruts.Count == 1 ? "" : "s")} -> Autostrut (-{_optStruts.Count})"
                    : "Struts: None detected",
                _optStruts.Count > 0 ? _statusWarnStyle : _smallLabelStyle);
            GUI.enabled = _optStruts.Count > 0;
            if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.Struts ? "Hide" : "Show", GUILayout.Width(48f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.Struts);
            if (GUILayout.Button("Convert", GUILayout.Width(56f)))
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunConvertStrutsToAutostrut(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage($"[BPNP Optimizer] Converted {saved} strut{(saved == 1 ? "" : "s")} to Rigid Autostrut.", 3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // 3. Weldable Chains (selects & previews in Weld tab)
            GUILayout.BeginHorizontal();
            int largestSave = _optWeldChains.Count > 0 ? (_optWeldChains[0].Count - 1) : 0;
            GUILayout.Label(
                _optWeldChains.Count > 0
                    ? $"Weld Chains: {_optWeldChains.Count} chain{(_optWeldChains.Count == 1 ? "" : "s")} (up to -{_optWeldPotentialSaved} parts)"
                    : "Weld Chains: No 3+ part chains found",
                _optWeldChains.Count > 0 ? _statusOkStyle : _smallLabelStyle);
            GUI.enabled = _optWeldChains.Count > 0;
            if (GUILayout.Button($"Pick (-{largestSave})", GUILayout.Width(76f)))
                SelectLargestWeldChain();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // 4. Radial RCS Symmetry Hint
            if (_optRcsGroupCount > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(
                    $"RCS Sym: {_optRcsGroupCount} group{(_optRcsGroupCount == 1 ? "" : "s")} (-{_optRcsPotentialSaved} via RCS Array/Merge)",
                    _smallLabelStyle);
                if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.RcsSymmetry ? "Hide" : "Show", GUILayout.Width(48f)))
                    ToggleOptimizerHighlight(OptimizerHighlightKind.RcsSymmetry);
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6f);

            // Master 1-Click Button
            _optIncludeStruts = GUILayout.Toggle(_optIncludeStruts, " Include Struts -> Rigid Autostrut in Optimize All");

            int allSafeSaved = _optMergeSaveableParts + (_optIncludeStruts ? _optStruts.Count : 0);
            GUI.enabled = allSafeSaved > 0;
            string masterLabel = allSafeSaved > 0
                ? $"Optimize All Safe (-{allSafeSaved} part{(allSafeSaved == 1 ? "" : "s")})"
                : "Craft Already Optimized!";
            if (GUILayout.Button(masterLabel, GUILayout.Height(28f)))
                RunOptimizeAllSafe();
            GUI.enabled = true;

            GUILayout.Space(4f);
            GUILayout.Label("Tip: 'Pick' previews the largest weld chain (incl. Crewed Hab Anchors) before welding.", _smallLabelStyle);
        }

        private static Texture2D CreateProceduralToolbarIcon()
        {
            const int size = 38;
            var tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
            var clear = new Color32(0, 0, 0, 0);
            var bg = new Color32(22, 34, 46, 225);
            var border = new Color32(85, 215, 255, 255);
            var solid = new Color32(235, 248, 255, 255);
            var spark = new Color32(90, 255, 165, 255);

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool inBox = x >= 2 && x <= size - 3 && y >= 2 && y <= size - 3;
                    bool isBorder = inBox && (x == 2 || x == size - 3 || y == 2 || y == size - 3);
                    if (!inBox)
                        pixels[y * size + x] = clear;
                    else if (isBorder)
                        pixels[y * size + x] = border;
                    else
                        pixels[y * size + x] = bg;
                }
            }

            DrawRect(pixels, size, 7, 10, 14, 27, solid);
            DrawRect(pixels, size, 23, 10, 30, 27, solid);
            DrawRect(pixels, size, 15, 15, 22, 22, spark);
            DrawRect(pixels, size, 17, 8, 20, 29, border);

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static void DrawRect(Color32[] px, int size, int x0, int y0, int x1, int y1, Color32 col)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    if (x >= 0 && x < size && y >= 0 && y < size)
                        px[y * size + x] = col;
                }
            }
        }

        #endregion
    }
}
