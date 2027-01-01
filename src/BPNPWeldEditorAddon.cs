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
            Optimizer = 1,
            Cluster = 2,
            Rcs = 3
        }

        private enum OptimizerHighlightKind
        {
            None = 0,
            Mergeable = 1,
            Struts = 2,
            RcsSymmetry = 3,
            AutoCompactPreview = 4,
            AbsorbableRcs = 5
        }

        private enum PresetCategory
        {
            Basic = 0,
            Inline = 1,
            Grid = 2,
            Ring = 3,
            Heavy = 4,
            Custom = 5
        }

        private sealed class PlannedWeldIsland
        {
            public Part PrimaryAnchor;
            public List<Part> PrimaryAbsorbed;
            public List<Tuple<Part, List<Part>>> Branches;
            public int RootDepth;
            public int SavedParts;
            public string AnchorLabel;
        }

        private static readonly Color ColorAnchor = new Color(0.15f, 0.88f, 1.0f, 1f);
        private static readonly Color ColorSelected = new Color(0.20f, 0.96f, 0.35f, 1f);
        private static readonly Color ColorHoverValid = new Color(1.0f, 0.90f, 0.20f, 1f);
        private static readonly Color ColorHoverCrewedAnchor = new Color(0.35f, 0.95f, 1.0f, 1f);
        private static readonly Color ColorHoverWelded = new Color(0.95f, 0.45f, 1.0f, 1f);
        private static readonly Color ColorHoverInvalid = new Color(1.0f, 0.25f, 0.25f, 1f);
        private static readonly Color ColorOptHighlight = new Color(1.0f, 0.78f, 0.15f, 1f);
        private static readonly Color[] IslandPreviewPalette =
        {
            new Color(0.15f, 0.90f, 1.0f, 1f),
            new Color(0.25f, 0.96f, 0.40f, 1f),
            new Color(1.00f, 0.88f, 0.20f, 1f),
            new Color(1.00f, 0.56f, 0.18f, 1f),
            new Color(0.45f, 0.70f, 1.00f, 1f),
            new Color(0.65f, 1.00f, 0.30f, 1f)
        };

        private ApplicationLauncherButton _toolbarBtn;
        private Texture2D _iconTex;
        private Texture2D _whiteTex;

        private bool _windowOpen;
        private HudTab _activeTab = HudTab.Weld;
        private bool _pickMode = true;
        private bool _autoIncludeSameParentSymmetry = true;
        private bool _optIncludeStruts = true;
        private bool _optIncludeWelds = true;
        private bool _optIncludeRcsAbsorb = true;
        private bool _pickLockActive;
        private bool _hudLockActive;

        private Rect _windowRect = new Rect(290f, 100f, 366f, 360f);

        // --- Weld Selection State ---
        private readonly List<Part> _selectedList = new List<Part>(32);
        private readonly HashSet<Part> _selectedSet = new HashSet<Part>();
        private readonly HashSet<Part> _highlightedParts = new HashSet<Part>();
        private readonly List<Part> _highlightScratch = new List<Part>(32);
        private Part _hoveredPart;
        private string _hoverReason = string.Empty;
        private bool _hoverEligible;
        private bool _hoverIsSpecialAnchor;
        private string _hoverAnchorKind = string.Empty;
        private ModuleBPNPWeld _unweldTarget;

        // Cached weld validation state (recomputed ONLY when selection changes -> 0 per-frame GC!)
        private Part _anchorPart;
        private bool _anchorIsSpecial;
        private string _anchorKindTag = string.Empty;
        private List<Part> _absorbedBfs = new List<Part>(32);
        private bool _selectionValid;
        private string _validationMsg = "Click structural/tank/RW/RTG parts (or Crewed/Probe Anchor).";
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
        private int _statWeldedAssemblyCount;
        private int _statTotalSaved;
        private int _statEstDrawCallsSaved;
        private string _statBreakdownLine = string.Empty;

        private readonly List<Part> _optMergeHighlightParts = new List<Part>(32);
        private int _optMergeGroupCount;
        private int _optMergeSaveableParts;

        private readonly List<CompoundPart> _optStruts = new List<CompoundPart>(16);
        private readonly List<List<Part>> _optWeldChains = new List<List<Part>>(8);
        private int _optWeldPotentialSaved;
        private readonly List<PlannedWeldIsland> _autoCompactIslands = new List<PlannedWeldIsland>(8);
        private int _autoCompactWeldSaved;

        private readonly List<Part> _optRcsSymParts = new List<Part>(16);
        private int _optRcsGroupCount;
        private int _optRcsPotentialSaved;

        private readonly List<Part> _optAbsorbableRcsParts = new List<Part>(24);
        private int _optAbsorbableRcsHostCount;
        private int _optAutoBakeLaunchRcsCount;
        private int _optRcsMergeOverlapCount;

        // --- RCS Auto-Balancer State ---
        private RcsBalanceComMode _rcsBalComMode = RcsBalanceComMode.Mid;
        private bool _rcsBalOptimizeAxes = true;
        private bool _rcsBalZeroTorque = true;
        private RcsBalanceReport _rcsBalReport;

        private OptimizerHighlightKind _optHighlightMode = OptimizerHighlightKind.None;

        // --- Cluster Studio State ---
        private readonly List<ModuleBPNPEngineCluster> _studioEngines = new List<ModuleBPNPEngineCluster>(8);
        private int _studioEngineIdx;
        private PresetCategory _studioCategory = PresetCategory.Inline;
        private string _studioRingScope = "All";
        private float _studioCachedParentDiam = -1f;
        private Part _studioCachedParentPart;
        private Part _studioCachedEnginePart;

        // Reusable raycast buffer (zero per-frame allocations)
        private readonly RaycastHit[] _rayHits = new RaycastHit[32];

        private GUIStyle _headerStyle;
        private GUIStyle _bannerStyle;
        private GUIStyle _statusOkStyle;
        private GUIStyle _statusWarnStyle;
        private GUIStyle _statusErrStyle;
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
            if (_whiteTex != null)
            {
                Destroy(_whiteTex);
                _whiteTex = null;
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
            else if (_activeTab == HudTab.Cluster)
                HighlightStudioEngine();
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
                _hoverIsSpecialAnchor = false;
                _hoverAnchorKind = string.Empty;
                _hoverReason = string.Empty;
                return;
            }

            var w = p.FindModuleImplementing<ModuleBPNPWeld>();
            if (w != null && w.IsWelded)
            {
                _hoverEligible = false;
                _hoverIsSpecialAnchor = false;
                _hoverAnchorKind = string.Empty;
                _hoverReason = $"Already welded ({w.WeldedPartCount} parts) — click to Unweld";
            }
            else if (BPNPPartSafety.IsAbsorbableRcsPart(p, out _))
            {
                _hoverEligible = true;
                _hoverIsSpecialAnchor = false;
                _hoverAnchorKind = "Absorbable RCS";
                _hoverReason = string.Empty;
            }
            else if (BPNPPartSafety.IsWeldEligiblePart(p, out string absReason))
            {
                _hoverIsSpecialAnchor = false;
                _hoverAnchorKind = string.Empty;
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
            else if (BPNPPartSafety.IsAnchorOnlyPart(p))
            {
                string kind = p.CrewCapacity > 0 ? "Crewed" : "Probe";
                if (w == null)
                {
                    _hoverEligible = false;
                    _hoverIsSpecialAnchor = false;
                    _hoverAnchorKind = string.Empty;
                    _hoverReason = kind + " anchor lacks ModuleBPNPWeld";
                }
                else
                {
                    _hoverEligible = true;
                    _hoverIsSpecialAnchor = true;
                    _hoverAnchorKind = kind;
                    _hoverReason = string.Empty;
                }
            }
            else if (BPNPPartSafety.IsRcsHostOnlyAnchorPart(p))
            {
                _hoverEligible = true;
                _hoverIsSpecialAnchor = true;
                _hoverAnchorKind = "RCS Host-Only";
                _hoverReason = string.Empty;
            }
            else
            {
                _hoverEligible = false;
                _hoverIsSpecialAnchor = false;
                _hoverAnchorKind = string.Empty;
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

            bool isAbsorbableRcs = BPNPPartSafety.IsAbsorbableRcsPart(clicked, out _);
            bool isSpecialAnchor = BPNPPartSafety.IsAnchorOnlyPart(clicked) || BPNPPartSafety.IsRcsHostOnlyAnchorPart(clicked);
            bool canSelect = isAbsorbableRcs ||
                             (weldMod != null && BPNPPartSafety.IsRcsHostAnchorEligiblePart(clicked, out _, allowAlreadyWelded: false));
            if (!canSelect)
            {
                BPNPPartSafety.IsWeldAnchorEligiblePart(clicked, out string reason);
                ScreenMessages.PostScreenMessage("[BPNP Weld] Cannot select: " + (reason ?? "Part not weldable"), 2.5f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            _unweldTarget = null;
            bool removing = _selectedSet.Contains(clicked);

            if (removing)
            {
                RemoveSelected(clicked);
                if (!isSpecialAnchor && _autoIncludeSameParentSymmetry && clicked.symmetryCounterparts != null)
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
                if (!isSpecialAnchor && _autoIncludeSameParentSymmetry && clicked.symmetryCounterparts != null)
                {
                    for (int i = 0; i < clicked.symmetryCounterparts.Count; i++)
                    {
                        Part cp = clicked.symmetryCounterparts[i];
                        if (cp != null && cp.parent == clicked.parent &&
                            (BPNPPartSafety.IsAbsorbableRcsPart(cp, out _) ||
                             (BPNPPartSafety.IsWeldEligiblePart(cp, out _) && cp.FindModuleImplementing<ModuleBPNPWeld>() != null)))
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

            bool hasRcsHostOnlyRoot = false;
            for (int i = 0; i < _selectedList.Count; i++)
            {
                if (BPNPPartSafety.IsRcsHostOnlyAnchorPart(_selectedList[i]))
                {
                    hasRcsHostOnlyRoot = true;
                    break;
                }
            }

            var queue = new Queue<Part>(_selectedList);
            int added = 0;

            while (queue.Count > 0 && _selectedList.Count < 120)
            {
                Part cur = queue.Dequeue();
                if (cur == null) continue;

                bool curIsRcsHostOnly = BPNPPartSafety.IsRcsHostOnlyAnchorPart(cur);
                bool curIsAnchorOnly = BPNPPartSafety.IsAnchorOnlyPart(cur);

                // Never climb upward past a Crewed, Probe, or RCS-Host-Only root (it must stay the root Anchor!)
                if (!curIsAnchorOnly && !curIsRcsHostOnly && !hasRcsHostOnlyRoot &&
                    cur.parent != null && !_selectedSet.Contains(cur.parent) && IsFloodFillPassiveCandidate(cur.parent))
                {
                    AddSelected(cur.parent);
                    queue.Enqueue(cur.parent);
                    added++;
                }

                // Expand downward into safe children (RCS-Host-Only anchors absorb ONLY standalone RCS children!)
                if (cur.children != null)
                {
                    for (int i = 0; i < cur.children.Count; i++)
                    {
                        Part ch = cur.children[i];
                        if (ch == null || _selectedSet.Contains(ch)) continue;

                        if (curIsRcsHostOnly || hasRcsHostOnlyRoot)
                        {
                            if (BPNPPartSafety.IsAbsorbableRcsPart(ch, out _))
                            {
                                AddSelected(ch);
                                added++;
                            }
                        }
                        else if (IsFloodFillPassiveCandidate(ch))
                        {
                            AddSelected(ch);
                            queue.Enqueue(ch);
                            added++;
                        }
                        else if (BPNPPartSafety.IsAbsorbableRcsPart(ch, out _) && (ch.children == null || ch.children.Count == 0))
                        {
                            AddSelected(ch);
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

        private static bool IsFloodFillPassiveCandidate(Part p)
        {
            return p != null &&
                   BPNPPartSafety.IsWeldEligiblePart(p, out _) &&
                   p.FindModuleImplementing<ModuleBPNPWeld>() != null;
        }

        private static bool IsFloodFillCandidate(Part p) => IsFloodFillPassiveCandidate(p);

        private void RevalidateSelection()
        {
            _anchorPart = null;
            _anchorIsSpecial = false;
            _anchorKindTag = string.Empty;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;

            if (_selectedList.Count == 0)
            {
                _validationMsg = "Click structural/tank/RW/RTG/RCS parts (or Crewed/Probe/RCS Host Anchor).";
                return;
            }

            if (_selectedList.Count < 2)
            {
                _anchorPart = _selectedList[0];
                bool isRcsHost = BPNPPartSafety.IsRcsHostOnlyAnchorPart(_anchorPart);
                bool isCmdAnchor = BPNPPartSafety.IsAnchorOnlyPart(_anchorPart);
                _anchorIsSpecial = isCmdAnchor || isRcsHost;
                _anchorKindTag = isCmdAnchor
                    ? (_anchorPart.CrewCapacity > 0 ? "Crewed Anchor-Only" : "Probe Anchor-Only")
                    : (isRcsHost ? "RCS Host-Only" : string.Empty);
                ComputeMassPreview();
                if (BPNPPartSafety.IsAbsorbableRcsPart(_anchorPart, out _))
                    _validationMsg = "RCS part selected — also click its parent host part as Anchor.";
                else if (isRcsHost)
                    _validationMsg = "RCS Host-Only Anchor selected! Click '+ Connected Safe' or attached RCS.";
                else if (isCmdAnchor)
                    _validationMsg = $"{_anchorKindTag} selected! Click '+ Connected Safe' or attached passive/RCS parts.";
                else
                    _validationMsg = "Select at least 2 connected parts.";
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
            bool rootIsRcsHostOnly = BPNPPartSafety.IsRcsHostOnlyAnchorPart(uniqueRoot);
            bool rootIsCmdAnchor = BPNPPartSafety.IsAnchorOnlyPart(uniqueRoot);
            _anchorIsSpecial = rootIsCmdAnchor || rootIsRcsHostOnly;
            _anchorKindTag = rootIsCmdAnchor
                ? (uniqueRoot.CrewCapacity > 0 ? "Crewed Anchor-Only" : "Probe Anchor-Only")
                : (rootIsRcsHostOnly ? "RCS Host-Only" : string.Empty);

            if (BPNPPartSafety.IsAbsorbableRcsPart(uniqueRoot, out _))
            {
                _validationMsg = "RCS block cannot be the Anchor — select its parent host part too.";
                ComputeMassPreview();
                return;
            }

            if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(uniqueRoot, out string rootErr, allowAlreadyWelded: false) ||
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

            // Enforce Anchor invariants: every absorbed part must be absorbable; RCS-Host-Only absorbs ONLY RCS!
            bool allAbsorbedAreRcs = true;
            int absorbedRcsCount = 0;
            for (int i = 0; i < _absorbedBfs.Count; i++)
            {
                Part ap = _absorbedBfs[i];
                if (!BPNPPartSafety.IsWeldAbsorbablePart(ap, out string absErr))
                {
                    _validationMsg = (BPNPPartSafety.IsAnchorOnlyPart(ap) || BPNPPartSafety.IsRcsHostOnlyAnchorPart(ap))
                        ? $"'{ap.partInfo.title}' can only be Anchor (root), not absorbed."
                        : $"Cannot absorb '{ap.partInfo.title}': {absErr}";
                    ComputeMassPreview();
                    return;
                }
                if (BPNPPartSafety.IsAbsorbableRcsPart(ap, out _))
                {
                    absorbedRcsCount++;
                }
                else
                {
                    allAbsorbedAreRcs = false;
                }
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreCryoAndSystemHeatCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string cryoErr))
            {
                _validationMsg = cryoErr ?? "Cryo/SystemHeat incompatibility.";
                ComputeMassPreview();
                return;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreTpsStatesCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string tpsErr))
            {
                _validationMsg = tpsErr ?? "Thermal Protection state mismatch.";
                ComputeMassPreview();
                return;
            }

            if (rootIsRcsHostOnly && !allAbsorbedAreRcs)
            {
                _validationMsg = $"'{uniqueRoot.partInfo.title}' is RCS Host-Only (select only RCS children).";
                ComputeMassPreview();
                return;
            }

            // Symmetry consistency check
            if (_anchorPart.symmetryCounterparts != null && _anchorPart.symmetryCounterparts.Count > 0)
            {
                var branches = TryBuildSymmetricBranches(_anchorPart, _absorbedBfs, _selectedSet, allAbsorbedAreRcs);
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
            string anchorNote = string.Empty;
            if (rootIsCmdAnchor)
                anchorNote = _anchorPart.CrewCapacity > 0 ? " [Crewed Anchor]" : " [Probe Anchor]";
            else if (rootIsRcsHostOnly)
                anchorNote = " [RCS Host]";
            if (absorbedRcsCount > 0)
                anchorNote += $" [+{absorbedRcsCount} RCS]";

            _validationMsg = _cachedSymBranches > 1
                ? $"Ready! {_cachedSymBranches}x symmetric branches (-{totalSaved} parts){anchorNote}"
                : $"Ready! {_selectedList.Count} -> 1 part (-{_absorbedBfs.Count} parts){anchorNote}";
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

        private static List<Tuple<Part, List<Part>>> TryBuildSymmetricBranches(
            Part primaryAnchor,
            List<Part> primaryAbsorbed,
            HashSet<Part> primarySet,
            bool rcsOnlyBranches = false)
        {
            var anchors = new List<Part> { primaryAnchor };
            for (int i = 0; i < primaryAnchor.symmetryCounterparts.Count; i++)
            {
                Part cp = primaryAnchor.symmetryCounterparts[i];
                if (cp != null && cp != primaryAnchor && (primarySet == null || !primarySet.Contains(cp)) && !anchors.Contains(cp))
                    anchors.Add(cp);
            }

            var result = new List<Tuple<Part, List<Part>>>(anchors.Count)
            {
                new Tuple<Part, List<Part>>(primaryAnchor, new List<Part>(primaryAbsorbed))
            };

            for (int b = 1; b < anchors.Count; b++)
            {
                Part branchAnchor = anchors[b];
                bool anchorOk = rcsOnlyBranches
                    ? BPNPPartSafety.IsRcsHostAnchorEligiblePart(branchAnchor, out _, allowAlreadyWelded: false)
                    : BPNPPartSafety.IsWeldAnchorEligiblePart(branchAnchor, out _);
                if (branchAnchor.FindModuleImplementing<ModuleBPNPWeld>() == null || !anchorOk)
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

            bool allRcs = true;
            for (int i = 0; i < _absorbedBfs.Count; i++)
                if (!BPNPPartSafety.IsAbsorbableRcsPart(_absorbedBfs[i], out _)) { allRcs = false; break; }

            ShipConstruct ship = EditorLogic.fetch.ship;
            List<Tuple<Part, List<Part>>> branches;
            if (_anchorPart.symmetryCounterparts != null && _anchorPart.symmetryCounterparts.Count > 0)
            {
                branches = TryBuildSymmetricBranches(_anchorPart, _absorbedBfs, _selectedSet, allRcs);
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
            _statWeldedAssemblyCount = 0;
            _statTotalSaved = 0;
            _statEstDrawCallsSaved = 0;
            _statBreakdownLine = string.Empty;

            _optMergeHighlightParts.Clear();
            _optMergeGroupCount = 0;
            _optMergeSaveableParts = 0;
            _optStruts.Clear();
            _optWeldChains.Clear();
            _optWeldPotentialSaved = 0;
            _autoCompactIslands.Clear();
            _autoCompactWeldSaved = 0;
            _optRcsSymParts.Clear();
            _optRcsGroupCount = 0;
            _optRcsPotentialSaved = 0;
            _optAbsorbableRcsParts.Clear();
            _optAbsorbableRcsHostCount = 0;
            _optAutoBakeLaunchRcsCount = 0;
            _optRcsMergeOverlapCount = 0;

            RefreshStudioEngineList();

            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null || ship.Parts == null || ship.Parts.Count == 0) return;

            List<Part> parts = ship.Parts;
            _statCurrentParts = parts.Count;

            var visitedMerge = new HashSet<Part>();
            var visitedRcs = new HashSet<Part>();
            var passiveWeldable = new HashSet<Part>();
            var rcsHostsSeen = new HashSet<Part>();
            var mergeSavedPartsSet = new HashSet<Part>();
            BPNPPerformanceSettings perfSettings = BPNPPerformanceSettings.Current;
            bool launchInternalOnly = perfSettings != null && perfSettings.autoAbsorbInternalRcsOnly;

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
                            int s = ec.TotalEngineCount - 1;
                            _statSavedCluster += s;
                            if (ec.bakeStaticMeshes && ec.TotalEngineCount >= 4)
                                _statEstDrawCallsSaved += s;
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
                            _statWeldedAssemblyCount++;
                            if (w.bakeStaticMeshes && w.WeldedPartCount >= 3)
                                _statEstDrawCallsSaved += Mathf.Max(1, w.WeldedPartCount - (BPNPPartSafety.IsAnchorOnlyPart(p) ? 2 : 1));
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
                                mergeSavedPartsSet.Add(cands[c]);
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

                // 5. Optimizer Audit: Standalone Leaf RCS -> Host Absorption (including InternalRCS!)
                if (p.parent != null && (p.children == null || p.children.Count == 0) &&
                    BPNPPartSafety.IsAbsorbableRcsPart(p, out _) &&
                    BPNPPartSafety.IsRcsHostAnchorEligiblePart(p.parent, out _, allowAlreadyWelded: true) &&
                    p.parent.FindModuleImplementing<ModuleBPNPWeld>() != null)
                {
                    _optAbsorbableRcsParts.Add(p);
                    rcsHostsSeen.Add(p.parent);
                    if (!launchInternalOnly || BPNPPartSafety.IsInternalOrFlushRcsPart(p))
                        _optAutoBakeLaunchRcsCount++;
                }

                // 6. Optimizer Audit: Passive Weldable Pool
                if (IsFloodFillCandidate(p))
                    passiveWeldable.Add(p);
            }

            _optAbsorbableRcsHostCount = rcsHostsSeen.Count;
            for (int i = 0; i < _optAbsorbableRcsParts.Count; i++)
            {
                if (mergeSavedPartsSet.Contains(_optAbsorbableRcsParts[i]))
                    _optRcsMergeOverlapCount++;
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

            // Discover connected weldable chains & build Stage-Safe Auto-Compact Weld Islands
            BuildWeldableChainsAndAutoCompactPlan(passiveWeldable);

            // Refresh Editor RCS Balance report (zero-GC outside craft changes)
            _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(ship, _rcsBalComMode);
        }

        private void BuildWeldableChainsAndAutoCompactPlan(HashSet<Part> passiveWeldable)
        {
            if (passiveWeldable.Count < 1) return;

            var visited = new HashSet<Part>();
            var usedSpecialAnchors = new HashSet<Part>();
            var claimedForPlan = new HashSet<Part>();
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

                // Find unique root of passive component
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
                if (compRoot == null) continue;

                // If attached directly to an eligible Crewed or Probe Anchor-Only part, include that Anchor as root
                // (only if thermal/TPS compatible so a non-TPS probe core never strips Shuttle TPS from a TPS tank!).
                Part anchor = compRoot;
                if (compRoot.parent != null &&
                    !usedSpecialAnchors.Contains(compRoot.parent) &&
                    BPNPPartSafety.IsAnchorOnlyPart(compRoot.parent) &&
                    compRoot.parent.FindModuleImplementing<ModuleBPNPWeld>() != null &&
                    BPNPPartSafety.AreTpsStatesCompatibleForWeld(compRoot.parent, compRoot, out _))
                {
                    usedSpecialAnchors.Add(compRoot.parent);
                    anchor = compRoot.parent;
                    comp.Insert(0, anchor);
                }

                if (comp.Count >= 3)
                {
                    _optWeldChains.Add(comp);
                    _optWeldPotentialSaved += comp.Count - 1;
                }

                // Build Stage-Safe Auto-Compact Weld Island (>= 2 parts, symmetry-verified, non-overlapping)
                if (comp.Count < 2 || claimedForPlan.Contains(anchor)) continue;

                var compSet = new HashSet<Part>(comp);
                // Exclude any passive parts already claimed by Leaf Merge candidates if they are pure leaf radial duplicates?
                // Actually: Auto-Compact runs Leaf Merges FIRST, and any remaining non-merged connected parts weld cleanly;
                // build BFS strictly from anchor within compSet (respecting Cryo/SystemHeat, TPS & symmetry consistency).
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
                    for (int i = 0; i < cur.children.Count; i++)
                    {
                        Part ch = cur.children[i];
                        if (ch != null && compSet.Contains(ch) && !claimedForPlan.Contains(ch) &&
                            thermalCtx.TryAccept(ch, out _) &&
                            tpsCtx.TryAcceptAbsorbed(ch, out _))
                        {
                            bfs.Add(ch);
                            bfsQ.Enqueue(ch);
                        }
                    }
                }
                if (bfs.Count == 0) continue;

                List<Tuple<Part, List<Part>>> branches;
                if (anchor.symmetryCounterparts != null && anchor.symmetryCounterparts.Count > 0)
                {
                    branches = TryBuildSymmetricBranches(anchor, bfs, compSet);
                    if (branches == null) continue;
                }
                else
                {
                    // Ensure no absorbed part leaves dangling symmetry counterparts outside compSet
                    bool symOk = true;
                    for (int i = 0; i < bfs.Count; i++)
                    {
                        Part ap = bfs[i];
                        if (ap.symmetryCounterparts == null) continue;
                        for (int c = 0; c < ap.symmetryCounterparts.Count; c++)
                        {
                            Part cp = ap.symmetryCounterparts[c];
                            if (cp != null && !compSet.Contains(cp))
                            {
                                symOk = false;
                                break;
                            }
                        }
                        if (!symOk) break;
                    }
                    if (!symOk) continue;

                    branches = new List<Tuple<Part, List<Part>>>(1)
                    {
                        new Tuple<Part, List<Part>>(anchor, bfs)
                    };
                }

                // Check no overlap with already planned islands (e.g. symmetric booster already claimed)
                bool overlap = false;
                for (int b = 0; b < branches.Count && !overlap; b++)
                {
                    if (claimedForPlan.Contains(branches[b].Item1)) { overlap = true; break; }
                    List<Part> abs = branches[b].Item2;
                    for (int k = 0; k < abs.Count; k++)
                        if (claimedForPlan.Contains(abs[k])) { overlap = true; break; }
                }
                if (overlap) continue;

                int saved = 0;
                for (int b = 0; b < branches.Count; b++)
                {
                    claimedForPlan.Add(branches[b].Item1);
                    List<Part> abs = branches[b].Item2;
                    saved += abs.Count;
                    for (int k = 0; k < abs.Count; k++)
                        claimedForPlan.Add(abs[k]);
                }

                _autoCompactIslands.Add(new PlannedWeldIsland
                {
                    PrimaryAnchor = anchor,
                    PrimaryAbsorbed = bfs,
                    Branches = branches,
                    RootDepth = ComputeTreeDepth(anchor),
                    SavedParts = saved,
                    AnchorLabel = anchor.partInfo != null ? anchor.partInfo.title : anchor.name
                });
                _autoCompactWeldSaved += saved;
            }

            // Sort weld chains descending by size so _optWeldChains[0] is biggest manual Pick
            _optWeldChains.Sort((a, b) => b.Count.CompareTo(a.Count));
            // Sort Auto-Compact islands deepest-first (bottom-up execution guarantees parent anchors stay valid!)
            _autoCompactIslands.Sort((a, b) => b.RootDepth.CompareTo(a.RootDepth));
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

        private int RunAbsorbAllStandaloneRcs(ShipConstruct ship, bool createUndoBackup)
        {
            if (ship == null || ship.Parts == null) return 0;

            var hostToRcs = new Dictionary<Part, List<Part>>(8);
            var hostOrder = new List<Part>(8);

            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null || p.parent == null) continue;
                if (p.children != null && p.children.Count > 0) continue;
                if (!BPNPPartSafety.IsAbsorbableRcsPart(p, out _)) continue;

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

            ClearAllHighlights();
            if (createUndoBackup && EditorLogic.fetch != null)
                EditorLogic.fetch.SetBackup();

            int totalAbsorbed = 0;
            for (int h = 0; h < hostOrder.Count; h++)
            {
                Part host = hostOrder[h];
                List<Part> rcsList = hostToRcs[host];
                if (host == null || !ship.Contains(host) || rcsList == null || rcsList.Count == 0) continue;

                var liveList = new List<Part>(rcsList.Count);
                for (int r = 0; r < rcsList.Count; r++)
                {
                    Part rp = rcsList[r];
                    if (rp != null && ship.Contains(rp) && rp.parent == host &&
                        (rp.children == null || rp.children.Count == 0) &&
                        BPNPPartSafety.IsAbsorbableRcsPart(rp, out _))
                    {
                        liveList.Add(rp);
                    }
                }
                if (liveList.Count == 0) continue;

                var hostWeld = host.FindModuleImplementing<ModuleBPNPWeld>();
                if (hostWeld != null && hostWeld.AppendAbsorbedRcsParts(liveList, ship, isPreLaunch: false, out _))
                    totalAbsorbed += liveList.Count;
            }

            return totalAbsorbed;
        }

        private void RunAutoCompactEntireShip()
        {
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            ShipConstruct ship = EditorLogic.fetch.ship;

            bool hasMerge = _optMergeSaveableParts > 0;
            bool hasStruts = _optIncludeStruts && _optStruts.Count > 0;
            bool hasWelds = _optIncludeWelds && _autoCompactIslands.Count > 0;
            bool hasRcsAbsorb = _optIncludeRcsAbsorb && _optAbsorbableRcsParts.Count > 0;
            if (!hasMerge && !hasStruts && !hasWelds && !hasRcsAbsorb) return;

            ClearAllHighlights();
            _optHighlightMode = OptimizerHighlightKind.None;

            // Single Undo snapshot covers the entire Auto-Compact operation!
            EditorLogic.fetch.SetBackup();

            int welded = 0;
            if (hasWelds)
            {
                // Run Stage-Safe Weld Islands FIRST (bottom-up) so radial batteries/RW/RTGs attached to tanks
                // weld straight into the tank (1 part total) rather than being left separate by Leaf Merge!
                for (int i = 0; i < _autoCompactIslands.Count; i++)
                {
                    PlannedWeldIsland island = _autoCompactIslands[i];
                    if (island?.Branches == null) continue;
                    for (int b = 0; b < island.Branches.Count; b++)
                    {
                        Part anchor = island.Branches[b].Item1;
                        List<Part> abs = island.Branches[b].Item2;
                        if (anchor == null || !ship.Contains(anchor)) continue;
                        var wm = anchor.FindModuleImplementing<ModuleBPNPWeld>();
                        if (wm == null || wm.IsWelded) continue;

                        var liveAbs = new List<Part>(abs.Count);
                        for (int k = 0; k < abs.Count; k++)
                        {
                            Part ap = abs[k];
                            if (ap != null && ship.Contains(ap) && BPNPPartSafety.IsWeldEligiblePart(ap, out _))
                                liveAbs.Add(ap);
                        }
                        if (liveAbs.Count == 0) continue;

                        if (wm.ExecuteWeld(liveAbs, ship, out _))
                            welded += liveAbs.Count;
                    }
                }
            }

            // Absorb standalone RCS blocks (including InternalRCS!) straight into their host parts
            // (including newly-welded tanks/pods/cargo bays/lifting fuselages -> 0 RCS parts left!)
            int rcsAbsorbed = hasRcsAbsorb ? RunAbsorbAllStandaloneRcs(ship, createUndoBackup: false) : 0;

            // Then merge all remaining safe leaf groups (lights, Sepratrons, static radiators/antennas,
            // plus any RCS on non-host parents) and convert struts!
            int merged = RunMergeAllSafeLeafGroups(ship, createUndoBackup: false);
            int struts = hasStruts ? RunConvertStrutsToAutostrut(ship, createUndoBackup: false) : 0;

            int total = merged + struts + welded + rcsAbsorbed;
            if (total > 0)
            {
                GameEvents.onEditorShipModified.Fire(ship);
                RefreshCraftStatsAndAudit();
                ScreenMessages.PostScreenMessage(
                    $"[BPNP Auto-Compact] Eliminated {total} part{(total == 1 ? "" : "s")} (Weld: -{welded}, RCS: -{rcsAbsorbed}, Merge: -{merged}, Struts: -{struts}). Ctrl+Z to undo.",
                    4.5f,
                    ScreenMessageStyle.UPPER_CENTER);
            }
            else
            {
                RefreshCraftStatsAndAudit();
            }
        }

        private void RunUnweldAllAssemblies()
        {
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null) return;
            ShipConstruct ship = EditorLogic.fetch.ship;

            var weldedMods = new List<ModuleBPNPWeld>(16);
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                var wm = ship.Parts[i]?.FindModuleImplementing<ModuleBPNPWeld>();
                if (wm != null && wm.IsWelded) weldedMods.Add(wm);
            }
            if (weldedMods.Count == 0) return;

            ClearAllHighlights();
            _optHighlightMode = OptimizerHighlightKind.None;
            EditorLogic.fetch.SetBackup();

            int restored = 0;
            for (int i = 0; i < weldedMods.Count; i++)
            {
                ModuleBPNPWeld wm = weldedMods[i];
                if (wm != null && wm.part != null && wm.IsWelded && ship.Contains(wm.part))
                    restored += wm.ExecuteUnweld(ship);
            }

            if (restored > 0)
            {
                GameEvents.onEditorShipModified.Fire(ship);
                RefreshCraftStatsAndAudit();
                ScreenMessages.PostScreenMessage(
                    $"[BPNP] Expanded all welded assemblies (+{restored} editable part{(restored == 1 ? "" : "s")}).",
                    3.5f,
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
                case OptimizerHighlightKind.AbsorbableRcs:
                    HighlightList(_optAbsorbableRcsParts, ColorSelected);
                    break;
                case OptimizerHighlightKind.AutoCompactPreview:
                    if (_optIncludeWelds)
                    {
                        for (int i = 0; i < _autoCompactIslands.Count; i++)
                        {
                            Color islandCol = IslandPreviewPalette[i % IslandPreviewPalette.Length];
                            PlannedWeldIsland isl = _autoCompactIslands[i];
                            if (isl?.Branches == null) continue;
                            for (int b = 0; b < isl.Branches.Count; b++)
                            {
                                HighlightSingle(isl.Branches[b].Item1, islandCol);
                                HighlightList(isl.Branches[b].Item2, islandCol);
                            }
                        }
                    }
                    HighlightList(_optMergeHighlightParts, ColorHoverWelded);
                    if (_optIncludeRcsAbsorb)
                        HighlightList(_optAbsorbableRcsParts, ColorSelected);
                    if (_optIncludeStruts)
                    {
                        for (int i = 0; i < _optStruts.Count; i++)
                            HighlightSingle(_optStruts[i], Color.white);
                    }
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
            _highlightScratch.Clear();
            foreach (Part p in _highlightedParts)
                if (p != null) _highlightScratch.Add(p);

            for (int i = 0; i < _highlightScratch.Count; i++)
                ApplyPartHighlight(_highlightScratch[i]);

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
                else if (_hoverEligible) c = _hoverIsSpecialAnchor ? ColorHoverCrewedAnchor : ColorHoverValid;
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
            _anchorIsSpecial = false;
            _anchorKindTag = string.Empty;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _validationMsg = "Click structural/tank/RW/RTG parts (or Crewed/Probe Anchor).";
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;
        }

        #endregion

        #region Cluster Studio Helpers & 2D Blueprint

        private void RefreshStudioEngineList()
        {
            ModuleBPNPEngineCluster prevSelected = GetActiveStudioEngine();
            _studioEngines.Clear();

            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null || ship.Parts == null) return;

            var seenParts = new HashSet<Part>();
            for (int i = 0; i < ship.Parts.Count; i++)
            {
                Part p = ship.Parts[i];
                if (p == null || seenParts.Contains(p)) continue;
                var ec = p.FindModuleImplementing<ModuleBPNPEngineCluster>();
                if (ec == null) continue;

                _studioEngines.Add(ec);
                seenParts.Add(p);
                if (p.symmetryCounterparts != null)
                {
                    for (int s = 0; s < p.symmetryCounterparts.Count; s++)
                        if (p.symmetryCounterparts[s] != null) seenParts.Add(p.symmetryCounterparts[s]);
                }
            }

            if (prevSelected != null)
            {
                int idx = _studioEngines.IndexOf(prevSelected);
                if (idx >= 0) { _studioEngineIdx = idx; return; }
            }

            if (_studioEngineIdx >= _studioEngines.Count) _studioEngineIdx = 0;
        }

        private ModuleBPNPEngineCluster GetActiveStudioEngine()
        {
            if (_studioEngines.Count == 0) return null;
            if (_studioEngineIdx < 0 || _studioEngineIdx >= _studioEngines.Count) _studioEngineIdx = 0;
            ModuleBPNPEngineCluster ec = _studioEngines[_studioEngineIdx];
            if (ec == null || ec.part == null) return null;
            return ec;
        }

        private void HighlightStudioEngine()
        {
            foreach (Part p in _highlightedParts)
                if (p != null) p.SetHighlightDefault();
            _highlightedParts.Clear();

            if (_activeTab != HudTab.Cluster) return;
            ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
            if (ec == null || ec.part == null) return;

            HighlightSingle(ec.part, ColorAnchor);
            if (ec.part.symmetryCounterparts != null)
            {
                for (int i = 0; i < ec.part.symmetryCounterparts.Count; i++)
                    HighlightSingle(ec.part.symmetryCounterparts[i], ColorAnchor);
            }
        }

        private float GetCachedParentDiameterForStudio(ModuleBPNPEngineCluster ec)
        {
            if (ec == null || ec.part == null || ec.part.parent == null) return -1f;
            if (_studioCachedEnginePart != ec.part || _studioCachedParentPart != ec.part.parent)
            {
                _studioCachedEnginePart = ec.part;
                _studioCachedParentPart = ec.part.parent;
                _studioCachedParentDiam = ClusterGeometryBuilder.MeasureAttachmentPlaneDiameter(ec.part.parent, ec.part);
            }
            return _studioCachedParentDiam;
        }

        private void EnsureWhiteTexture()
        {
            if (_whiteTex != null) return;
            _whiteTex = new Texture2D(1, 1, TextureFormat.ARGB32, false);
            _whiteTex.SetPixel(0, 0, Color.white);
            _whiteTex.Apply(false, false);
        }

        private void DrawLine2D(Vector2 a, Vector2 b, Color col, float width)
        {
            EnsureWhiteTexture();
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.5f) return;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            Matrix4x4 prevMat = GUI.matrix;
            Color prevCol = GUI.color;
            GUI.color = col;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), _whiteTex);
            GUI.matrix = prevMat;
            GUI.color = prevCol;
        }

        private void DrawCircleOutline2D(Vector2 center, float radius, int segments, Color col, float width)
        {
            if (radius < 1.5f) return;
            float step = Mathf.PI * 2f / segments;
            Vector2 prev = new Vector2(center.x + radius, center.y);
            for (int i = 1; i <= segments; i++)
            {
                float ang = i * step;
                Vector2 next = new Vector2(center.x + Mathf.Cos(ang) * radius, center.y + Mathf.Sin(ang) * radius);
                DrawLine2D(prev, next, col, width);
                prev = next;
            }
        }

        private static bool MatchesPresetCategory(ClusterLayoutPreset p, PresetCategory cat)
        {
            if (p == null) return false;
            string id = p.Id;
            switch (cat)
            {
                case PresetCategory.Basic:
                    return id == "Single" || id == "Twin" || id == "Triple" || id == "Quad" || id == "Shuttle_1_2";
                case PresetCategory.Inline:
                    return id.StartsWith("Inline_", StringComparison.Ordinal) && id.IndexOf('x') < 0;
                case PresetCategory.Grid:
                    return (id.StartsWith("Inline_", StringComparison.Ordinal) && id.IndexOf('x') >= 0) ||
                           id.StartsWith("Grid_", StringComparison.Ordinal);
                case PresetCategory.Ring:
                    return id == "Five_1_4" || id == "Six_Ring" || id == "Seven_1_6" || id == "Eight_Ring" ||
                           id == "Nine_1_8" || id == "Nine_1_2_6" || id == "Ten_3_7" || id == "Twelve_3_9" || id == "Thirteen_1_4_8";
                case PresetCategory.Heavy:
                    return !MatchesPresetCategory(p, PresetCategory.Basic) &&
                           !MatchesPresetCategory(p, PresetCategory.Inline) &&
                           !MatchesPresetCategory(p, PresetCategory.Grid) &&
                           !MatchesPresetCategory(p, PresetCategory.Ring);
                default:
                    return false;
            }
        }

        #endregion

        #region Compact IMGUI HUD (Live Stats Banner + Weld / Optimizer / Cluster Studio)

        private void OnGUI()
        {
            if (!_windowOpen) return;

            EnsureStyles();
            GUI.skin = HighLogic.Skin;
            _windowRect = GUILayout.Window(WindowId, _windowRect, DrawWindow, "BestPartIsNoPart — Studio & Optimizer", GUILayout.Width(366f));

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
            _statusErrStyle = new GUIStyle(HighLogic.Skin.label)
            {
                wordWrap = true,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(1f, 0.35f, 0.35f) }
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

            // --- 4-Tab Bar + Close ---
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Weld", _activeTab == HudTab.Weld ? _tabActiveStyle : GUI.skin.button))
            {
                if (_activeTab != HudTab.Weld)
                {
                    _activeTab = HudTab.Weld;
                    _optHighlightMode = OptimizerHighlightKind.None;
                    RefreshAllHighlights();
                }
            }
            int effectiveMergeSaved = _optIncludeRcsAbsorb
                ? Mathf.Max(0, _optMergeSaveableParts - _optRcsMergeOverlapCount)
                : _optMergeSaveableParts;
            int optBadge = effectiveMergeSaved +
                           (_optIncludeRcsAbsorb ? _optAbsorbableRcsParts.Count : 0) +
                           (_optIncludeStruts ? _optStruts.Count : 0) +
                           (_optIncludeWelds ? _autoCompactWeldSaved : 0);
            string optTitle = optBadge > 0 ? $"Opt (-{optBadge})" : "Opt";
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
            string clTitle = _studioEngines.Count > 0 ? $"Cluster ({_studioEngines.Count})" : "Cluster";
            if (GUILayout.Button(clTitle, _activeTab == HudTab.Cluster ? _tabActiveStyle : GUI.skin.button))
            {
                if (_activeTab != HudTab.Cluster)
                {
                    _activeTab = HudTab.Cluster;
                    SetHoveredPart(null);
                    _optHighlightMode = OptimizerHighlightKind.None;
                    RefreshStudioEngineList();
                    HighlightStudioEngine();
                }
            }
            string rcsTitle = _rcsBalReport.ModuleCount > 0 ? $"RCS ({_rcsBalReport.ActiveNozzleCount})" : "RCS";
            if (GUILayout.Button(rcsTitle, _activeTab == HudTab.Rcs ? _tabActiveStyle : GUI.skin.button))
            {
                if (_activeTab != HudTab.Rcs)
                {
                    _activeTab = HudTab.Rcs;
                    SetHoveredPart(null);
                    _optHighlightMode = OptimizerHighlightKind.None;
                    ClearAllHighlights();
                    ShipConstruct sc = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                    _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(sc, _rcsBalComMode);
                }
            }
            if (GUILayout.Button("X", GUILayout.Width(26f)))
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
            else if (_activeTab == HudTab.Optimizer)
                DrawOptimizerTab();
            else if (_activeTab == HudTab.Cluster)
                DrawClusterStudioTab();
            else
                DrawRcsBalancerTab();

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
                string anchorTag = _anchorIsSpecial ? $" [{_anchorKindTag}]" : string.Empty;
                GUILayout.Label($"Anchor (Cyan): {_anchorPart.partInfo.title}{anchorTag}", _smallLabelStyle);
                GUILayout.Label($"Mass: {_cachedDryMass:F2} t dry / {_cachedTotalMass:F2} t wet", _smallLabelStyle);
            }

            GUILayout.Label(_validationMsg, _selectionValid ? _statusOkStyle : _statusWarnStyle);

            if (_hoveredPart != null && _hoveredPart.partInfo != null)
            {
                if (_hoverEligible)
                {
                    string hint = _hoverIsSpecialAnchor
                        ? $"({_hoverAnchorKind} — click to select)"
                        : (!string.IsNullOrEmpty(_hoverAnchorKind) ? $"({_hoverAnchorKind} — click to toggle)" : "(Click to toggle)");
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
            GUILayout.Label("Alt+W: Toggle | Cyan=Anchor, Green=Selected\nAbsorbable: Tanks, Structural, Batteries, RW, RTG, RCS | Hosts: Pods, Probes, Cargo Bays, Lifting Fuselages", _smallLabelStyle);
        }

        private void DrawOptimizerTab()
        {
            GUILayout.Label("Stage-Aware Auto-Compact & Craft Audit (Ctrl+Z Undo)", _headerStyle);
            GUILayout.Space(2f);

            // 0. Transparent Pre-Launch Compiler (VAB stays 100% editable; Keelworks / EL supported!)
            BPNPPerformanceSettings perfSettings = BPNPPerformanceSettings.Current;
            if (perfSettings != null)
            {
                GUILayout.BeginVertical(_bannerStyle);
                bool nextAutoBake = GUILayout.Toggle(
                    perfSettings.enableAutoAbsorbRcsOnLaunch,
                    " Auto-Absorb RCS on Launch (VAB stays editable)");
                bool nextFullLaunch = GUILayout.Toggle(
                    perfSettings.enableFullPreLaunchAutoCompact,
                    " Full Pre-Launch Auto-Compact (Weld+Merge+Struts)");
                bool nextZoneSplit = GUILayout.Toggle(
                    perfSettings.enableForeAftRcsZoneSplit,
                    " Auto Fore/Aft RCS Zone Split (MechJeb2-safe)");

                if (nextAutoBake != perfSettings.enableAutoAbsorbRcsOnLaunch ||
                    nextFullLaunch != perfSettings.enableFullPreLaunchAutoCompact ||
                    nextZoneSplit != perfSettings.enableForeAftRcsZoneSplit)
                {
                    perfSettings.enableAutoAbsorbRcsOnLaunch = nextAutoBake;
                    perfSettings.enableFullPreLaunchAutoCompact = nextFullLaunch;
                    perfSettings.enableForeAftRcsZoneSplit = nextZoneSplit;
                    RefreshCraftStatsAndAudit();
                }

                if (perfSettings.enableFullPreLaunchAutoCompact)
                {
                    int estLaunchSaved = _autoCompactWeldSaved + _optAbsorbableRcsParts.Count +
                                         Mathf.Max(0, _optMergeSaveableParts - _optRcsMergeOverlapCount) +
                                         (perfSettings.preLaunchCompactStruts ? _optStruts.Count : 0);
                    GUILayout.Label(
                        estLaunchSaved > 0
                            ? $"Pre-Launch Compact ON: ~-{estLaunchSaved} parts in Flight (VAB & EL/Keelworks ready)"
                            : "Pre-Launch Compact ON (VAB stays editable on Revert; EL/Keelworks ready)",
                        estLaunchSaved > 0 ? _statusOkStyle : _smallLabelStyle);
                }
                else if (perfSettings.enableAutoAbsorbRcsOnLaunch)
                {
                    string scopeTag = perfSettings.autoAbsorbInternalRcsOnly ? "InternalRCS only" : "All standalone RCS";
                    string readyMsg = _optAutoBakeLaunchRcsCount > 0
                        ? $"Launch Auto-Bake: -{_optAutoBakeLaunchRcsCount} RCS part{(_optAutoBakeLaunchRcsCount == 1 ? "" : "s")} ({scopeTag}) -> 0 in Flight"
                        : $"Launch Auto-Bake ready ({scopeTag}; Revert to VAB stays editable)";
                    GUILayout.Label(readyMsg, _optAutoBakeLaunchRcsCount > 0 ? _statusOkStyle : _smallLabelStyle);
                }
                else
                {
                    GUILayout.Label("Launch Auto-Bake OFF — use Absorb / Auto-Compact below or Difficulty Settings.", _smallLabelStyle);
                }
                GUILayout.EndVertical();
                GUILayout.Space(4f);
            }

            // 1. Standalone RCS -> Host Part Absorption
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                _optAbsorbableRcsParts.Count > 0
                    ? $"RCS Absorb: {_optAbsorbableRcsParts.Count} -> 0 ({_optAbsorbableRcsHostCount} host{(_optAbsorbableRcsHostCount == 1 ? "" : "s")})"
                    : "RCS Absorb: None pending",
                _optAbsorbableRcsParts.Count > 0 ? _statusOkStyle : _smallLabelStyle);
            GUI.enabled = _optAbsorbableRcsParts.Count > 0;
            if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.AbsorbableRcs ? "Hide" : "Show", GUILayout.Width(48f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.AbsorbableRcs);
            if (GUILayout.Button("Absorb", GUILayout.Width(58f)))
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunAbsorbAllStandaloneRcs(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage($"[BPNP] Absorbed {saved} RCS part{(saved == 1 ? "" : "s")} into host parts (Ctrl+Z to undo).", 3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // 2. Mergeable Leaf Groups
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                _optMergeSaveableParts > 0
                    ? $"Leaf Merge: {_optMergeGroupCount} grp (-{_optMergeSaveableParts})"
                    : "Leaf Merge: All merged",
                _optMergeSaveableParts > 0 ? _statusOkStyle : _smallLabelStyle);
            GUI.enabled = _optMergeSaveableParts > 0;
            if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.Mergeable ? "Hide" : "Show", GUILayout.Width(48f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.Mergeable);
            if (GUILayout.Button("Merge", GUILayout.Width(58f)))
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

            // 3. Strut Connectors -> Rigid Autostrut
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                _optStruts.Count > 0
                    ? $"Struts: {_optStruts.Count} -> Autostrut (-{_optStruts.Count})"
                    : "Struts: None detected",
                _optStruts.Count > 0 ? _statusWarnStyle : _smallLabelStyle);
            GUI.enabled = _optStruts.Count > 0;
            if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.Struts ? "Hide" : "Show", GUILayout.Width(48f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.Struts);
            if (GUILayout.Button("Convert", GUILayout.Width(58f)))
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

            // 4. Stage-Safe Weld Islands
            GUILayout.BeginHorizontal();
            int largestSave = _optWeldChains.Count > 0 ? (_optWeldChains[0].Count - 1) : 0;
            GUILayout.Label(
                _autoCompactIslands.Count > 0
                    ? $"Weld Islands: {_autoCompactIslands.Count} (-{_autoCompactWeldSaved} parts)"
                    : "Weld Islands: None remaining",
                _autoCompactIslands.Count > 0 ? _statusOkStyle : _smallLabelStyle);
            GUI.enabled = _optWeldChains.Count > 0;
            if (GUILayout.Button($"Pick (-{largestSave})", GUILayout.Width(76f)))
                SelectLargestWeldChain();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // 5. Radial RCS Symmetry Hint
            if (_optRcsGroupCount > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(
                    $"RCS Sym: {_optRcsGroupCount} grp (-{_optRcsPotentialSaved} via RCS Array/Merge)",
                    _smallLabelStyle);
                if (GUILayout.Button(_optHighlightMode == OptimizerHighlightKind.RcsSymmetry ? "Hide" : "Show", GUILayout.Width(48f)))
                    ToggleOptimizerHighlight(OptimizerHighlightKind.RcsSymmetry);
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6f);

            // Auto-Compact Options
            bool newWeldOpt = GUILayout.Toggle(_optIncludeWelds, " Include Stage-Safe Weld Islands (Crewed/Probe Anchors)");
            bool newRcsOpt = GUILayout.Toggle(_optIncludeRcsAbsorb, " Include Standalone RCS -> Host Parts (0 RCS parts)");
            bool newStrutOpt = GUILayout.Toggle(_optIncludeStruts, " Include Struts -> Rigid Autostrut");
            if (newWeldOpt != _optIncludeWelds || newStrutOpt != _optIncludeStruts || newRcsOpt != _optIncludeRcsAbsorb)
            {
                _optIncludeWelds = newWeldOpt;
                _optIncludeRcsAbsorb = newRcsOpt;
                _optIncludeStruts = newStrutOpt;
                if (_optHighlightMode == OptimizerHighlightKind.AutoCompactPreview)
                    ApplyOptimizerHighlights();
            }

            int effMerge = _optIncludeRcsAbsorb
                ? Mathf.Max(0, _optMergeSaveableParts - _optRcsMergeOverlapCount)
                : _optMergeSaveableParts;
            int totalPlanSaved = effMerge +
                (_optIncludeRcsAbsorb ? _optAbsorbableRcsParts.Count : 0) +
                (_optIncludeStruts ? _optStruts.Count : 0) +
                (_optIncludeWelds ? _autoCompactWeldSaved : 0);

            if (totalPlanSaved > 0 && _statCurrentParts > 0)
            {
                int afterEst = Mathf.Max(1, _statCurrentParts - totalPlanSaved);
                float pct = 100f * totalPlanSaved / _statCurrentParts;
                GUILayout.Label($"Plan: {_statCurrentParts} -> ~{afterEst} parts (-{totalPlanSaved}, -{pct:F0}%)", _statusOkStyle);
            }

            GUILayout.BeginHorizontal();
            GUI.enabled = totalPlanSaved > 0;
            bool previewing = _optHighlightMode == OptimizerHighlightKind.AutoCompactPreview;
            if (GUILayout.Button(previewing ? "Hide Preview" : "Preview 3D", GUILayout.Width(96f), GUILayout.Height(28f)))
                ToggleOptimizerHighlight(OptimizerHighlightKind.AutoCompactPreview);

            string applyLabel = totalPlanSaved > 0
                ? $"Auto-Compact Ship (-{totalPlanSaved})"
                : "Craft Already Compact!";
            if (GUILayout.Button(applyLabel, GUILayout.Height(28f)))
                RunAutoCompactEntireShip();
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (_statWeldedAssemblyCount > 0)
            {
                GUILayout.Space(4f);
                if (GUILayout.Button($"Unweld All Assemblies ({_statWeldedAssemblyCount} welded -> Editable)"))
                    RunUnweldAllAssemblies();
            }

            GUILayout.Space(4f);
            GUILayout.Label("Never crosses decouplers, docking ports, fairings, wings, wheels, robotics, decals, or Cryo/SystemHeat loops.", _smallLabelStyle);
        }

        private void DrawRcsBalancerTab()
        {
            GUILayout.Label("Smart Auto-Axis & Zero-Torque RCS Balancer", _headerStyle);
            GUILayout.Space(2f);

            if (_rcsBalReport.ModuleCount == 0)
            {
                GUILayout.Label("No active RCS modules found on this craft.", _statusWarnStyle);
                GUILayout.Label("Attach standalone RCS (e.g. InternalRCS, RV-105), RCS Arrays, or absorb RCS into hosts to analyze and balance translation torque.", _smallLabelStyle);
                return;
            }

            GUILayout.BeginVertical(_bannerStyle);
            GUILayout.Label($"RCS Modules: {_rcsBalReport.ModuleCount}  |  Active Nozzles: {_rcsBalReport.ActiveNozzleCount}", _headerStyle);
            GUILayout.Label($"Wet <-> Dry CoM Shift: {_rcsBalReport.CoMShiftMeters:F2} m", _smallLabelStyle);

            GUIStyle tauStyle = _rcsBalReport.MaxTranslationTorqueKNm < 0.15f
                ? _statusOkStyle
                : (_rcsBalReport.MaxTranslationTorqueKNm < 1.0f ? _statusWarnStyle : _statusErrStyle);
            GUILayout.Label($"Peak Parasitic Translation Torque: {_rcsBalReport.MaxTranslationTorqueKNm:F2} kN·m", tauStyle);
            GUILayout.Label(
                $"X (L/R): {_rcsBalReport.XForceKN:F1} kN (τ {_rcsBalReport.XTorqueKNm:F2}) | " +
                $"Y (U/D): {_rcsBalReport.YForceKN:F1} kN (τ {_rcsBalReport.YTorqueKNm:F2}) | " +
                $"Z (F/A): {_rcsBalReport.ZForceKN:F1} kN (τ {_rcsBalReport.ZTorqueKNm:F2})",
                _smallLabelStyle);

            string axesLine =
                $"Authority: P:{(_rcsBalReport.HasPitch ? "OK" : "-")}  Y:{(_rcsBalReport.HasYaw ? "OK" : "-")}  R:{(_rcsBalReport.HasRoll ? "OK" : "-")}  |  " +
                $"X:{(_rcsBalReport.HasX ? "OK" : "-")}  Y:{(_rcsBalReport.HasY ? "OK" : "-")}  Z:{(_rcsBalReport.HasZ ? "OK" : "-")}";
            GUILayout.Label(axesLine, _smallLabelStyle);
            GUILayout.EndVertical();

            GUILayout.Space(4f);

            // Target CoM selector
            GUILayout.BeginHorizontal();
            GUILayout.Label("Target CoM:", _smallLabelStyle, GUILayout.Width(72f));
            DrawRcsComPill("Mid (50%)", RcsBalanceComMode.Mid);
            DrawRcsComPill("Wet (100%)", RcsBalanceComMode.Wet);
            DrawRcsComPill("Dry (0%)", RcsBalanceComMode.Dry);
            GUILayout.EndHorizontal();

            GUILayout.Space(2f);
            _rcsBalOptimizeAxes = GUILayout.Toggle(_rcsBalOptimizeAxes, " Smart Axis Toggles (dedicate near-CoM RCS to translation)");
            _rcsBalZeroTorque = GUILayout.Toggle(_rcsBalZeroTorque, " Zero-Torque Translation Limiters (thrust % solver)");

            if (_rcsBalReport.HasLongHostUnbalanced)
            {
                GUILayout.Label(
                    "Note: A single RCS module spans both Fore & Aft of CoM. Enable 'Auto Fore/Aft RCS Zone Split' before welding/launching so nose & tail balance independently.",
                    _statusWarnStyle);
            }

            GUILayout.Space(6f);

            GUILayout.BeginHorizontal();
            GUI.enabled = _rcsBalOptimizeAxes || _rcsBalZeroTorque;
            if (GUILayout.Button("Auto-Balance RCS", GUILayout.Height(28f)))
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                if (ship != null)
                {
                    EditorLogic.fetch.SetBackup();
                    if (BPNPRcsBalancer.ApplyAutoBalance(
                            ship, _rcsBalComMode, _rcsBalOptimizeAxes, _rcsBalZeroTorque,
                            out RcsBalanceReport beforeR, out RcsBalanceReport afterR, out int modCount))
                    {
                        _rcsBalReport = afterR;
                        GameEvents.onEditorShipModified.Fire(ship);
                        ScreenMessages.PostScreenMessage(
                            $"[BPNP RCS] Balanced {modCount} module{(modCount == 1 ? "" : "s")}: residual torque {beforeR.MaxTranslationTorqueKNm:F2} -> {afterR.MaxTranslationTorqueKNm:F2} kN·m (Ctrl+Z to undo).",
                            4.5f,
                            ScreenMessageStyle.UPPER_CENTER);
                    }
                    else
                    {
                        ScreenMessages.PostScreenMessage("[BPNP RCS] Already optimally balanced for selected CoM.", 3f, ScreenMessageStyle.UPPER_CENTER);
                    }
                }
            }
            GUI.enabled = true;

            if (GUILayout.Button("Reset 100%", GUILayout.Width(86f), GUILayout.Height(28f)))
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                if (ship != null)
                {
                    EditorLogic.fetch.SetBackup();
                    int reset = BPNPRcsBalancer.ResetAllRcsToDefault(ship);
                    _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(ship, _rcsBalComMode);
                    if (reset > 0)
                    {
                        GameEvents.onEditorShipModified.Fire(ship);
                        ScreenMessages.PostScreenMessage($"[BPNP RCS] Reset {reset} RCS module{(reset == 1 ? "" : "s")} to 100% / all axes.", 3f, ScreenMessageStyle.UPPER_CENTER);
                    }
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.Label("Static Editor solver (0.000 ms Flight CPU). Complements MechJeb2 RCS Balancer & preserves all settings through Launch Auto-Bake.", _smallLabelStyle);
        }

        private void DrawRcsComPill(string label, RcsBalanceComMode mode)
        {
            if (GUILayout.Button(label, _rcsBalComMode == mode ? _tabActiveStyle : GUI.skin.button))
            {
                if (_rcsBalComMode != mode)
                {
                    _rcsBalComMode = mode;
                    ShipConstruct sc = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                    _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(sc, _rcsBalComMode);
                }
            }
        }

        private void DrawClusterStudioTab()
        {
            if (_studioEngines.Count == 0)
            {
                GUILayout.Label("No clustered-capable stack engines found on this craft.", _statusWarnStyle);
                GUILayout.Label("Attach any liquid, cryo, nuclear, or ion stack engine to design its cluster here.", _smallLabelStyle);
                return;
            }

            ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
            if (ec == null || ec.part == null)
            {
                RefreshStudioEngineList();
                return;
            }

            // Engine Selector Bar
            GUILayout.BeginHorizontal();
            GUI.enabled = _studioEngines.Count > 1;
            if (GUILayout.Button("<", GUILayout.Width(24f)))
            {
                _studioEngineIdx = (_studioEngineIdx - 1 + _studioEngines.Count) % _studioEngines.Count;
                HighlightStudioEngine();
                ec = GetActiveStudioEngine();
            }
            GUI.enabled = true;

            int symMult = (ec.part.symmetryCounterparts != null ? ec.part.symmetryCounterparts.Count : 0) + 1;
            string engTitle = ec.part.partInfo != null ? ec.part.partInfo.title : ec.part.name;
            if (engTitle.Length > 24) engTitle = engTitle.Substring(0, 22) + "..";
            string symTag = symMult > 1 ? $" [x{symMult}]" : string.Empty;
            GUILayout.Label($"{engTitle}{symTag} ({ec.TotalEngineCount}x)", _headerStyle);

            GUI.enabled = _studioEngines.Count > 1;
            if (GUILayout.Button(">", GUILayout.Width(24f)))
            {
                _studioEngineIdx = (_studioEngineIdx + 1) % _studioEngines.Count;
                HighlightStudioEngine();
                ec = GetActiveStudioEngine();
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (ec == null) return;

            // --- 2D Top-Down Blueprint + Auto-Fit Row ---
            GUILayout.BeginHorizontal();
            Rect bpRect = GUILayoutUtility.GetRect(128f, 128f, GUILayout.Width(128f), GUILayout.Height(128f));
            bool hasOverlap = DrawClusterBlueprint2D(bpRect, ec, out float spanMeters, out float parentDiam);

            GUILayout.BeginVertical();
            GUILayout.Label($"Total: {ec.TotalEngineCount}x", _headerStyle);
            GUILayout.Label($"Span: {spanMeters:F2} m", _smallLabelStyle);
            GUILayout.Label(parentDiam > 0f ? $"Parent: {parentDiam:F2} m" : "Parent: (none)", _smallLabelStyle);
            if (hasOverlap)
                GUILayout.Label("NOZZLE OVERLAP!", _statusErrStyle);
            else if (parentDiam > 0f && spanMeters > parentDiam * 1.02f)
                GUILayout.Label("Wider than parent", _statusWarnStyle);
            else if (ec.TotalEngineCount > 1)
                GUILayout.Label("Clearance OK", _statusOkStyle);

            GUILayout.Space(4f);
            GUI.enabled = ec.TotalEngineCount > 1 && ec.part.parent != null;
            if (GUILayout.Button("Auto-Fit Parent", GUILayout.Height(24f)))
            {
                if (ec.AutoFitToParentTank(out string msg) && !string.IsNullOrEmpty(msg))
                    ScreenMessages.PostScreenMessage(msg, 3f, ScreenMessageStyle.UPPER_CENTER);
            }
            GUI.enabled = true;

            if (ec.TotalEngineCount > 1)
            {
                bool newRad = GUILayout.Toggle(ec.radialYaw, ec.radialYaw ? "Orient: Radial" : "Orient: Uniform", GUI.skin.button);
                if (newRad != ec.radialYaw)
                {
                    ec.radialYaw = newRad;
                    ec.StudioSyncOffsetsToSymmetryAndReposition();
                }
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);

            // --- Category Selector Pills ---
            GUILayout.BeginHorizontal();
            DrawCategoryPill("Basic", PresetCategory.Basic);
            DrawCategoryPill("Inline", PresetCategory.Inline);
            DrawCategoryPill("Grid", PresetCategory.Grid);
            DrawCategoryPill("Ring", PresetCategory.Ring);
            DrawCategoryPill("Heavy", PresetCategory.Heavy);
            DrawCategoryPill("Custom", PresetCategory.Custom);
            GUILayout.EndHorizontal();

            // --- Preset Grid or Custom Ring Steppers ---
            if (_studioCategory == PresetCategory.Custom)
            {
                int c = Mathf.RoundToInt(ec.centerRingCount);
                int inn = Mathf.RoundToInt(ec.innerRingCount);
                int o = Mathf.RoundToInt(ec.outerRingCount);
                bool changed = false;
                changed |= DrawStepperRow("Center Ring (0-6)", ref c, 0, ClusterLayoutCatalog.MaxCustomCenter);
                changed |= DrawStepperRow("Inner Ring (0-16)", ref inn, 0, ClusterLayoutCatalog.MaxCustomInner);
                changed |= DrawStepperRow("Outer Ring (0-28)", ref o, 0, ClusterLayoutCatalog.MaxCustomOuter);
                if (changed)
                    ec.StudioApplyCustomCounts(c, inn, o);
            }
            else
            {
                ClusterLayoutPreset[] presets = ClusterLayoutCatalog.Presets;
                int col = 0;
                GUILayout.BeginHorizontal();
                for (int i = 0; i < presets.Length; i++)
                {
                    ClusterLayoutPreset pr = presets[i];
                    if (!MatchesPresetCategory(pr, _studioCategory)) continue;

                    bool active = !ec.customRingMode && string.Equals(ec.layoutPresetId, pr.Id, StringComparison.OrdinalIgnoreCase);
                    string shortName = pr.DisplayName.Length > 18 ? pr.DisplayName.Substring(0, 17) : pr.DisplayName;
                    if (GUILayout.Button(shortName, active ? _tabActiveStyle : GUI.skin.button, GUILayout.Width(112f)))
                        ec.StudioApplyPreset(pr.Id);

                    col++;
                    if (col % 3 == 0)
                    {
                        GUILayout.EndHorizontal();
                        GUILayout.BeginHorizontal();
                    }
                }
                GUILayout.EndHorizontal();
            }

            // --- Per-Ring Offset Controls ---
            if (ec.TotalEngineCount > 1)
            {
                GUILayout.Space(4f);
                int popGroups = (ec.GroupCenterCount > 0 ? 1 : 0) + (ec.GroupInnerCount > 0 ? 1 : 0) + (ec.GroupOuterCount > 0 ? 1 : 0);
                if (popGroups < 2)
                {
                    _studioRingScope = "All";
                }
                else
                {
                    if ((_studioRingScope == "Center" && ec.GroupCenterCount == 0) ||
                        (_studioRingScope == "Inner" && ec.GroupInnerCount == 0) ||
                        (_studioRingScope == "Outer" && ec.GroupOuterCount == 0))
                        _studioRingScope = "All";

                    GUILayout.BeginHorizontal();
                    DrawRingScopePill("All", "All");
                    if (ec.GroupCenterCount > 0) DrawRingScopePill($"C ({ec.GroupCenterCount})", "Center");
                    if (ec.GroupInnerCount > 0) DrawRingScopePill($"I ({ec.GroupInnerCount})", "Inner");
                    if (ec.GroupOuterCount > 0) DrawRingScopePill($"O ({ec.GroupOuterCount})", "Outer");
                    if (GUILayout.Button("Reset", GUILayout.Width(48f)))
                        ec.ResetRingOffsetsEvent();
                    GUILayout.EndHorizontal();
                }

                bool offsetChanged = false;
                if (_studioRingScope == "All")
                {
                    offsetChanged |= DrawStudioSlider("Spacing", ref ec.spacingMult, 0.65f, 2.50f, "F2", "x");
                    offsetChanged |= DrawStudioSlider("Cluster Rot", ref ec.rotationDeg, -180f, 180f, "F0", "°");
                    offsetChanged |= DrawStudioSlider("Vert Offset", ref ec.verticalOffset, -1.50f, 1.50f, "F2", "m");
                    offsetChanged |= DrawStudioSlider("Nozzle Spin", ref ec.engineSpinDeg, -180f, 180f, "F0", "°");
                }
                else if (_studioRingScope == "Center")
                {
                    if (ec.CenterHasRadialSpan)
                    {
                        offsetChanged |= DrawStudioSlider("Center Rad", ref ec.centerRadiusMult, 0.40f, 2.50f, "F2", "x");
                        offsetChanged |= DrawStudioSlider("Center Rot", ref ec.centerRotationDeg, -180f, 180f, "F0", "°");
                    }
                    offsetChanged |= DrawStudioSlider("Center Vert", ref ec.centerVerticalOffset, -1.50f, 1.50f, "F2", "m");
                    offsetChanged |= DrawStudioSlider("Center Spin", ref ec.centerNozzleSpinDeg, -180f, 180f, "F0", "°");
                }
                else if (_studioRingScope == "Inner")
                {
                    offsetChanged |= DrawStudioSlider("Inner Rad", ref ec.innerRadiusMult, 0.40f, 2.50f, "F2", "x");
                    offsetChanged |= DrawStudioSlider("Inner Rot", ref ec.innerRotationDeg, -180f, 180f, "F0", "°");
                    offsetChanged |= DrawStudioSlider("Inner Vert", ref ec.innerVerticalOffset, -1.50f, 1.50f, "F2", "m");
                    offsetChanged |= DrawStudioSlider("Inner Spin", ref ec.innerNozzleSpinDeg, -180f, 180f, "F0", "°");
                }
                else if (_studioRingScope == "Outer")
                {
                    offsetChanged |= DrawStudioSlider("Outer Rad", ref ec.outerRadiusMult, 0.40f, 2.50f, "F2", "x");
                    offsetChanged |= DrawStudioSlider("Outer Rot", ref ec.outerRotationDeg, -180f, 180f, "F0", "°");
                    offsetChanged |= DrawStudioSlider("Outer Vert", ref ec.outerVerticalOffset, -1.50f, 1.50f, "F2", "m");
                    offsetChanged |= DrawStudioSlider("Outer Spin", ref ec.outerNozzleSpinDeg, -180f, 180f, "F0", "°");
                }

                if (offsetChanged)
                    ec.StudioSyncOffsetsToSymmetryAndReposition();
            }
        }

        private void DrawCategoryPill(string label, PresetCategory cat)
        {
            if (GUILayout.Button(label, _studioCategory == cat ? _tabActiveStyle : GUI.skin.button))
                _studioCategory = cat;
        }

        private void DrawRingScopePill(string label, string scope)
        {
            if (GUILayout.Button(label, _studioRingScope == scope ? _tabActiveStyle : GUI.skin.button))
                _studioRingScope = scope;
        }

        private static bool DrawStepperRow(string label, ref int val, int min, int max)
        {
            int orig = val;
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {val}");
            if (GUILayout.Button("-", GUILayout.Width(30f)) && val > min) val--;
            if (GUILayout.Button("+", GUILayout.Width(30f)) && val < max) val++;
            GUILayout.EndHorizontal();
            return val != orig;
        }

        private bool DrawStudioSlider(string label, ref float val, float min, float max, string fmt, string unit)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _smallLabelStyle, GUILayout.Width(74f));
            float next = GUILayout.HorizontalSlider(val, min, max);
            GUILayout.Label(next.ToString(fmt) + unit, _smallLabelStyle, GUILayout.Width(48f));
            GUILayout.EndHorizontal();
            if (Mathf.Abs(next - val) > 0.001f)
            {
                val = next;
                return true;
            }
            return false;
        }

        private bool DrawClusterBlueprint2D(Rect rect, ModuleBPNPEngineCluster ec, out float spanMeters, out float parentWorldDiam)
        {
            EnsureWhiteTexture();
            GUI.Box(rect, string.Empty, _bannerStyle);

            float autoDiam = ec.AutoDiameter;
            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(ec.part) ?? ec.part.transform;
            Vector3 lossy = modelRoot.lossyScale;
            float engScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.z));
            if (engScale < 0.01f) engScale = 1f;
            float worldBellDiam = autoDiam * engScale;
            float bellR = worldBellDiam * 0.5f;

            parentWorldDiam = GetCachedParentDiameterForStudio(ec);

            Vector2[] xz = ec.SlotLocalXZ;
            ClusterSlot[] slots = ec.LayoutSlots;
            int count = (xz != null && slots != null) ? Mathf.Min(xz.Length, slots.Length) : 0;

            float maxWorldR = bellR;
            for (int i = 0; i < count; i++)
            {
                float d = xz[i].magnitude * engScale + bellR;
                if (d > maxWorldR) maxWorldR = d;
            }
            spanMeters = maxWorldR * 2f;

            float viewRadius = Mathf.Max(maxWorldR, parentWorldDiam > 0f ? parentWorldDiam * 0.5f : 0f) * 1.12f;
            if (viewRadius < 0.25f) viewRadius = 0.25f;

            Vector2 center = rect.center;
            float pxPerMeter = (Mathf.Min(rect.width, rect.height) * 0.46f) / viewRadius;

            // Crosshair
            Color gridCol = new Color(1f, 1f, 1f, 0.14f);
            DrawLine2D(new Vector2(rect.x + 4f, center.y), new Vector2(rect.xMax - 4f, center.y), gridCol, 1f);
            DrawLine2D(new Vector2(center.x, rect.y + 4f), new Vector2(center.x, rect.yMax - 4f), gridCol, 1f);

            // Parent tank rim outline
            if (parentWorldDiam > 0f)
                DrawCircleOutline2D(center, (parentWorldDiam * 0.5f) * pxPerMeter, 28, new Color(0.85f, 0.90f, 1f, 0.45f), 1.5f);

            // Detect overlaps between any 2 nozzles (dist < 0.97 * bellDiam)
            bool anyOverlap = false;
            float minDistSq = (worldBellDiam * 0.97f) * (worldBellDiam * 0.97f);
            float drawR = Mathf.Max(3f, bellR * pxPerMeter);

            for (int i = 0; i < count; i++)
            {
                Vector2 pi = xz[i] * engScale;
                bool overlapping = false;
                for (int j = 0; j < count; j++)
                {
                    if (i == j) continue;
                    Vector2 pj = xz[j] * engScale;
                    if ((pi - pj).sqrMagnitude < minDistSq)
                    {
                        overlapping = true;
                        anyOverlap = true;
                        break;
                    }
                }

                Color col;
                if (overlapping)
                {
                    col = ColorHoverInvalid;
                }
                else
                {
                    switch (slots[i].Group)
                    {
                        case EngineRingGroup.Center: col = ColorAnchor; break;
                        case EngineRingGroup.Inner: col = ColorSelected; break;
                        default: col = ColorOptHighlight; break;
                    }
                }

                Vector2 sc = new Vector2(center.x + pi.x * pxPerMeter, center.y - pi.y * pxPerMeter);
                DrawCircleOutline2D(sc, drawR, count > 20 ? 10 : 14, col, 1.6f);

                // Orientation tick showing live Nozzle Spin + Radial/Uniform heading!
                float ringRot = slots[i].Group == EngineRingGroup.Center ? ec.centerRotationDeg
                    : (slots[i].Group == EngineRingGroup.Inner ? ec.innerRotationDeg : ec.outerRotationDeg);
                float ringSpin = slots[i].Group == EngineRingGroup.Center ? ec.centerNozzleSpinDeg
                    : (slots[i].Group == EngineRingGroup.Inner ? ec.innerNozzleSpinDeg : ec.outerNozzleSpinDeg);
                float yaw = ec.radialYaw
                    ? (slots[i].BaseRotationDeg + (ec.rotationDeg + ringRot) * slots[i].RotationDir + ec.engineSpinDeg + ringSpin)
                    : (ec.rotationDeg + ec.engineSpinDeg + ringSpin);
                float rad = yaw * Mathf.Deg2Rad;
                Vector2 tip = new Vector2(sc.x + Mathf.Sin(rad) * drawR * 0.9f, sc.y - Mathf.Cos(rad) * drawR * 0.9f);
                DrawLine2D(sc, tip, col, 1.4f);
            }

            return anyOverlap;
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
