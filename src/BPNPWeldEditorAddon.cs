using System;
using System.Collections.Generic;
using System.Globalization;
using BestPartIsNoPart.UI;
using CompoundParts;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BestPartIsNoPart
{
    /// <summary>
    /// VAB/SPH Multi-Select Part Weld Tool, 1-Click Craft Optimizer, Cluster Studio &amp; RCS Auto-Balancer.
    /// Runs ONLY in EditorAny (0 bytes &amp; 0.000 ms in Flight!), rendered via pure-vector VectorHUD-style uGUI
    /// on an isolated ScreenSpaceOverlay Canvas (zero IMGUI OnGUI overhead).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    internal sealed class BPNPWeldEditorAddon : MonoBehaviour
    {
        private const string PickLockId = "BPNP_WeldPickLock";
        private const string HudLockId = "BPNP_WeldHudLock";

        private sealed class PlannedWeldIsland
        {
            public Part PrimaryAnchor;
            public List<Part> PrimaryAbsorbed;
            public List<Tuple<Part, List<Part>>> Branches;
            public int RootDepth;
            public int SavedParts;
            public string AnchorLabel;
        }

        private static readonly Color ColorAnchor = new Color(0.220f, 0.741f, 0.973f, 1f);         // Cyan #38BDF8
        private static readonly Color ColorSelected = new Color(0.133f, 0.773f, 0.369f, 1f);       // Green #22C55E
        private static readonly Color ColorHoverValid = new Color(0.961f, 0.620f, 0.043f, 1f);     // Amber #F59E0B
        private static readonly Color ColorHoverSpecialAnchor = new Color(0.220f, 0.741f, 0.973f, 1f);
        private static readonly Color ColorHoverWelded = new Color(0.659f, 0.333f, 0.969f, 1f);    // Purple #A855F7
        private static readonly Color ColorHoverInvalid = new Color(0.937f, 0.267f, 0.267f, 1f);   // Red #EF4444
        private static readonly Color ColorOptHighlight = new Color(0.961f, 0.620f, 0.043f, 1f);
        private static readonly Color[] IslandPreviewPalette =
        {
            new Color(0.220f, 0.741f, 0.973f, 1f),
            new Color(0.133f, 0.773f, 0.369f, 1f),
            new Color(0.961f, 0.620f, 0.043f, 1f),
            new Color(0.980f, 0.451f, 0.086f, 1f),
            new Color(0.659f, 0.333f, 0.969f, 1f),
            new Color(0.024f, 0.714f, 0.831f, 1f)
        };

        private ApplicationLauncherButton _toolbarBtn;
        private Texture2D _iconTex;
        private GameObject _canvasGo;
        private BPNPStudioWindow _window;
        private readonly BPNPStudioState _uiState = new BPNPStudioState();

        private bool _windowOpen;
        private BPNPStudioTab _activeTab = BPNPStudioTab.Weld;
        private bool _pickMode = true;
        private bool _autoIncludeSameParentSymmetry = true;
        private bool _optIncludeStruts = true;
        private bool _optIncludeWelds = true;
        private bool _optIncludeRcsAbsorb = true;
        private bool _pickLockActive;
        private bool _hudLockActive;

        // --- Weld Selection State ---
        private readonly List<Part> _selectedList = new List<Part>(32);
        private readonly HashSet<Part> _selectedSet = new HashSet<Part>();
        private readonly HashSet<Part> _highlightedParts = new HashSet<Part>();
        private readonly List<Part> _highlightScratch = new List<Part>(32);
        private Part _hoveredPart;
        private string _hoverReason = string.Empty;
        private bool _hoverEligible;
        private bool _hoverIsSpecialAnchor;
        private string _hoverBadge = string.Empty;
        private int _hoverSeverity;
        private ModuleBPNPWeld _unweldTarget;

        // Cached weld validation state (recomputed ONLY when selection changes -> 0 per-frame GC!)
        private Part _anchorPart;
        private string _anchorKindTag = string.Empty;
        private string _subsystemTags = string.Empty;
        private readonly List<Part> _absorbedBfs = new List<Part>(32);
        private bool _selectionValid;
        private bool _selectionHasError;
        private string _validationMsg = "Click parts to weld (tanks, lifting fuselages, static wings, lights, radiators, RTGs, sensors, antennas, RCS).";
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

        private BPNPOptHighlightKind _optHighlightMode = BPNPOptHighlightKind.None;

        // --- Cluster Studio State ---
        private readonly List<ModuleBPNPEngineCluster> _studioEngines = new List<ModuleBPNPEngineCluster>(8);
        private int _studioEngineIdx;
        private BPNPPresetCategory _studioCategory = BPNPPresetCategory.Inline;
        private string _studioRingScope = "All";
        private float _studioCachedParentDiam = -1f;
        private Part _studioCachedParentPart;
        private Part _studioCachedEnginePart;

        // Reusable raycast buffer (zero per-frame allocations)
        private readonly RaycastHit[] _rayHits = new RaycastHit[32];

        #region Lifecycle & Toolbar

        private void Awake()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnAppLauncherDestroyed);
            GameEvents.onEditorLoad.Add(OnEditorReset);
            GameEvents.onEditorRestart.Add(OnEditorRestart);
            GameEvents.onEditorShipModified.Add(OnShipModified);
            GameEvents.onEditorUndo.Add(OnShipModified);
            GameEvents.onEditorRedo.Add(OnShipModified);

            if (ApplicationLauncher.Ready)
                OnAppLauncherReady();
        }

        private void Start()
        {
            EnsureStudioWindow();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnAppLauncherDestroyed);
            GameEvents.onEditorLoad.Remove(OnEditorReset);
            GameEvents.onEditorRestart.Remove(OnEditorRestart);
            GameEvents.onEditorShipModified.Remove(OnShipModified);
            GameEvents.onEditorUndo.Remove(OnShipModified);
            GameEvents.onEditorRedo.Remove(OnShipModified);

            ClearAllHighlights();
            ReleaseAllLocks();
            RemoveToolbarButton();

            if (_canvasGo != null)
            {
                Destroy(_canvasGo);
                _canvasGo = null;
                _window = null;
            }
            if (_iconTex != null)
            {
                Destroy(_iconTex);
                _iconTex = null;
            }
        }

        private void EnsureStudioWindow()
        {
            if (_window != null) return;

            _canvasGo = new GameObject("BPNPStudio_Canvas");
            var canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 62;
            _canvasGo.AddComponent<GraphicRaycaster>();

            _window = BPNPStudioWindow.Create(_canvasGo.transform);

            _window.OnCloseRequested += CloseTool;
            _window.OnTabSelected += SwitchTab;

            // Weld tab callbacks
            _window.OnTogglePickMode += () =>
            {
                _pickMode = !_pickMode;
                if (!_pickMode) SetHoveredPart(null);
                PushUiState();
            };
            _window.OnToggleAutoSym += () =>
            {
                _autoIncludeSameParentSymmetry = !_autoIncludeSameParentSymmetry;
                PushUiState();
            };
            _window.OnSelectConnectedSafe += () =>
            {
                SelectConnectedSafeNeighbors();
                PushUiState();
            };
            _window.OnClearSelection += () =>
            {
                ClearAllHighlights();
                PushUiState();
            };
            _window.OnExecuteWeld += ExecuteSelectedWeld;
            _window.OnExecuteUnweld += () =>
            {
                if (_unweldTarget != null && _unweldTarget.IsWelded)
                {
                    ModuleBPNPWeld target = _unweldTarget;
                    _unweldTarget = null;
                    target.UnweldEvent();
                    RefreshCraftStatsAndAudit();
                    PushUiState();
                }
            };

            // Optimizer tab callbacks
            _window.OnPickLargestChain += () =>
            {
                SelectLargestWeldChain();
                PushUiState();
            };
            _window.OnToggleOptHighlight += kind =>
            {
                ToggleOptimizerHighlight(kind);
                PushUiState();
            };
            _window.OnAbsorbAllRcs += () =>
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunAbsorbAllStandaloneRcs(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage(
                        $"[BPNP] Absorbed {saved} RCS part{(saved == 1 ? "" : "s")} into host parts (Ctrl+Z to undo).",
                        3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
                PushUiState();
            };
            _window.OnMergeAllLeaves += () =>
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunMergeAllSafeLeafGroups(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage(
                        $"[BPNP Optimizer] Merged all safe leaf groups (-{saved} parts).",
                        3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
                PushUiState();
            };
            _window.OnConvertAllStruts += () =>
            {
                ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                int saved = RunConvertStrutsToAutostrut(ship, createUndoBackup: true);
                if (saved > 0)
                {
                    GameEvents.onEditorShipModified.Fire(ship);
                    RefreshCraftStatsAndAudit();
                    ScreenMessages.PostScreenMessage(
                        $"[BPNP Optimizer] Converted {saved} strut{(saved == 1 ? "" : "s")} to Rigid Autostrut.",
                        3.5f, ScreenMessageStyle.UPPER_CENTER);
                }
                PushUiState();
            };
            _window.OnOptScopeChanged += (welds, rcs, struts) =>
            {
                _optIncludeWelds = welds;
                _optIncludeRcsAbsorb = rcs;
                _optIncludeStruts = struts;
                if (_optHighlightMode == BPNPOptHighlightKind.AutoCompactPreview)
                    ApplyOptimizerHighlights();
                PushUiState();
            };
            _window.OnRunAutoCompact += RunAutoCompactEntireShip;
            _window.OnRunUnweldAll += RunUnweldAllAssemblies;
            _window.OnPreLaunchChanged += (launchRcs, fullCompact, zoneSplit) =>
            {
                BPNPPerformanceSettings perf = BPNPPerformanceSettings.Current;
                if (perf == null) return;
                perf.enableAutoAbsorbRcsOnLaunch = launchRcs;
                perf.enableFullPreLaunchAutoCompact = fullCompact;
                perf.enableForeAftRcsZoneSplit = zoneSplit;
                RefreshCraftStatsAndAudit();
                PushUiState();
            };

            // Cluster Studio callbacks
            _window.OnCycleEngine += delta =>
            {
                if (_studioEngines.Count <= 1) return;
                _studioEngineIdx = (_studioEngineIdx + delta + _studioEngines.Count) % _studioEngines.Count;
                HighlightStudioEngine();
                PushUiState();
            };
            _window.OnAutoFitParent += () =>
            {
                ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
                if (ec != null && ec.AutoFitToParentTank(out string msg) && !string.IsNullOrEmpty(msg))
                    ScreenMessages.PostScreenMessage(msg, 3f, ScreenMessageStyle.UPPER_CENTER);
                PushUiState();
            };
            _window.OnToggleRadialYaw += () =>
            {
                ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
                if (ec == null) return;
                ec.radialYaw = !ec.radialYaw;
                ec.StudioSyncOffsetsToSymmetryAndReposition();
                PushUiState();
            };
            _window.OnCategorySelected += cat =>
            {
                _studioCategory = cat;
                PushUiState();
            };
            _window.OnPresetClicked += presetId =>
            {
                ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
                if (ec == null || string.IsNullOrEmpty(presetId)) return;
                ec.StudioApplyPreset(presetId);
                RefreshCraftStatsAndAudit();
                PushUiState();
            };
            _window.OnCustomRingDelta += (ringIdx, delta) =>
            {
                ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
                if (ec == null) return;
                int c = Mathf.RoundToInt(ec.centerRingCount);
                int inn = Mathf.RoundToInt(ec.innerRingCount);
                int o = Mathf.RoundToInt(ec.outerRingCount);
                if (ringIdx == 0) c = Mathf.Clamp(c + delta, 0, ClusterLayoutCatalog.MaxCustomCenter);
                else if (ringIdx == 1) inn = Mathf.Clamp(inn + delta, 0, ClusterLayoutCatalog.MaxCustomInner);
                else if (ringIdx == 2) o = Mathf.Clamp(o + delta, 0, ClusterLayoutCatalog.MaxCustomOuter);
                ec.StudioApplyCustomCounts(c, inn, o);
                RefreshCraftStatsAndAudit();
                PushUiState();
            };
            _window.OnRingScopeSelected += scope =>
            {
                _studioRingScope = scope;
                PushUiState();
            };
            _window.OnResetRingOffsets += () =>
            {
                ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
                if (ec == null) return;
                ec.ResetRingOffsetsEvent();
                PushUiState();
            };
            _window.OnClusterSliderChanged += HandleClusterSliderChanged;

            // RCS Balancer callbacks
            _window.OnRcsComModeSelected += mode =>
            {
                if (_rcsBalComMode == mode) return;
                _rcsBalComMode = mode;
                ShipConstruct sc = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(sc, _rcsBalComMode);
                PushUiState();
            };
            _window.OnRcsOptionsChanged += (smartAxes, zeroTorque) =>
            {
                _rcsBalOptimizeAxes = smartAxes;
                _rcsBalZeroTorque = zeroTorque;
                PushUiState();
            };
            _window.OnRunRcsAutoBalance += RunRcsAutoBalance;
            _window.OnRunRcsReset += RunRcsReset;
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

        private void OnToolbarOn() => OpenTool();
        private void OnToolbarOff() => CloseTool();

        private void OpenTool()
        {
            EnsureStudioWindow();
            _windowOpen = true;
            _pickMode = true;
            _window.Show();
            RevalidateSelection();
            RefreshCraftStatsAndAudit();
            if (_activeTab == BPNPStudioTab.Optimizer && _optHighlightMode != BPNPOptHighlightKind.None)
                ApplyOptimizerHighlights();
            else if (_activeTab == BPNPStudioTab.Cluster)
                HighlightStudioEngine();
            PushUiState();
        }

        private void CloseTool()
        {
            _windowOpen = false;
            _optHighlightMode = BPNPOptHighlightKind.None;
            ClearAllHighlights();
            ReleaseAllLocks();
            if (_window != null) _window.Hide();
            if (_toolbarBtn != null) _toolbarBtn.SetFalse(false);
        }

        private void SwitchTab(BPNPStudioTab next)
        {
            if (_activeTab == next) return;
            _activeTab = next;
            SetHoveredPart(null);

            if (next == BPNPStudioTab.Weld)
            {
                _optHighlightMode = BPNPOptHighlightKind.None;
                RefreshAllHighlights();
            }
            else if (next == BPNPStudioTab.Optimizer)
            {
                RefreshCraftStatsAndAudit();
                ApplyOptimizerHighlights();
            }
            else if (next == BPNPStudioTab.Cluster)
            {
                _optHighlightMode = BPNPOptHighlightKind.None;
                RefreshStudioEngineList();
                HighlightStudioEngine();
            }
            else
            {
                _optHighlightMode = BPNPOptHighlightKind.None;
                ClearAllHighlights();
                ShipConstruct sc = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
                _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(sc, _rcsBalComMode);
            }

            PushUiState();
        }

        private void OnEditorReset(ShipConstruct sc, CraftBrowserDialog.LoadType loadType)
        {
            _optHighlightMode = BPNPOptHighlightKind.None;
            ClearAllHighlights();
            if (_windowOpen)
            {
                RefreshCraftStatsAndAudit();
                PushUiState();
            }
        }

        private void OnEditorRestart()
        {
            _optHighlightMode = BPNPOptHighlightKind.None;
            ClearAllHighlights();
            if (_windowOpen)
            {
                RefreshCraftStatsAndAudit();
                PushUiState();
            }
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
            if (_activeTab == BPNPStudioTab.Optimizer && _optHighlightMode != BPNPOptHighlightKind.None)
                ApplyOptimizerHighlights();
            else if (_activeTab == BPNPStudioTab.Cluster)
                HighlightStudioEngine();

            PushUiState();
        }

        #endregion

        #region Update (Hotkey, Input Locks & Raycast Picking)

        private void Update()
        {
            // Alt+W shortcut toggles the Studio & Optimizer HUD in VAB/SPH
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.W))
            {
                if (_windowOpen)
                    CloseTool();
                else
                {
                    OpenTool();
                    if (_toolbarBtn != null) _toolbarBtn.SetTrue(false);
                }
            }

            if (!_windowOpen)
            {
                if (_pickLockActive || _hudLockActive) ReleaseAllLocks();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (_selectedList.Count > 0 || _unweldTarget != null || _optHighlightMode != BPNPOptHighlightKind.None)
                {
                    _optHighlightMode = BPNPOptHighlightKind.None;
                    ClearAllHighlights();
                    PushUiState();
                }
                else
                {
                    CloseTool();
                }
                return;
            }

            bool mouseOverHud = _window != null && _window.PointerInside;
            UpdateInputLocks(mouseOverHud);

            bool pointerOverKspUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            bool canPick = _activeTab == BPNPStudioTab.Weld && _pickMode && !mouseOverHud && !pointerOverKspUi && EditorLogic.SelectedPart == null;
            if (!canPick)
            {
                if (_hoveredPart != null)
                {
                    SetHoveredPart(null);
                    PushUiState();
                }
                return;
            }

            Part hitPart = RaycastShipPart();
            if (hitPart != _hoveredPart)
            {
                SetHoveredPart(hitPart);
                PushUiState();
            }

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

            bool wantPickLock = _windowOpen && _activeTab == BPNPStudioTab.Weld && _pickMode && EditorLogic.SelectedPart == null;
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
                _hoverBadge = string.Empty;
                _hoverReason = string.Empty;
                _hoverSeverity = 0;
                return;
            }

            var w = p.FindModuleImplementing<ModuleBPNPWeld>();
            if (w != null && w.IsWelded)
            {
                _hoverEligible = false;
                _hoverIsSpecialAnchor = false;
                _hoverBadge = "WELDED (" + w.WeldedPartCount + ")";
                _hoverReason = "Click to target for Unweld Assembly";
                _hoverSeverity = 2;
            }
            else if (BPNPPartSafety.IsAbsorbableFunctionalLeafPart(p, out string leafKind))
            {
                _hoverEligible = true;
                _hoverIsSpecialAnchor = false;
                _hoverBadge = "ABSORB " + leafKind.ToUpperInvariant();
                _hoverReason = "Click to toggle — absorbed dynamically into host Anchor";
                _hoverSeverity = 0;
            }
            else if (BPNPPartSafety.IsWeldEligiblePart(p, out string absReason))
            {
                _hoverIsSpecialAnchor = false;
                if (w == null)
                {
                    _hoverEligible = false;
                    _hoverBadge = "NO MODULE";
                    _hoverReason = "Part lacks ModuleBPNPWeld";
                    _hoverSeverity = 3;
                }
                else
                {
                    bool isLift = p.FindModuleImplementing<ModuleLiftingSurface>() != null;
                    _hoverEligible = true;
                    _hoverBadge = isLift ? "LIFTING WELD" : "WELDABLE";
                    _hoverReason = "Click to toggle in weld selection";
                    _hoverSeverity = 0;
                }
            }
            else if (BPNPPartSafety.IsAnchorOnlyPart(p))
            {
                string kind = BPNPPartSafety.GetAnchorKindLabel(p);
                if (w == null)
                {
                    _hoverEligible = false;
                    _hoverIsSpecialAnchor = false;
                    _hoverBadge = "NO MODULE";
                    _hoverReason = kind + " lacks ModuleBPNPWeld";
                    _hoverSeverity = 3;
                }
                else
                {
                    _hoverEligible = true;
                    _hoverIsSpecialAnchor = true;
                    _hoverBadge = kind;
                    _hoverReason = "Surviving root Anchor — absorbs attached passive & functional parts";
                    _hoverSeverity = 1;
                }
            }
            else if (BPNPPartSafety.IsRcsHostOnlyAnchorPart(p))
            {
                _hoverEligible = true;
                _hoverIsSpecialAnchor = true;
                _hoverBadge = "RCS HOST";
                _hoverReason = "Host-Only Anchor — absorbs attached standalone RCS thrusters only";
                _hoverSeverity = 1;
            }
            else
            {
                _hoverEligible = false;
                _hoverIsSpecialAnchor = false;
                _hoverBadge = "BLOCKED";
                _hoverReason = absReason;
                _hoverSeverity = 3;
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
                PushUiState();
                return;
            }

            bool isAbsorbableLeaf = BPNPPartSafety.IsAbsorbableFunctionalLeafPart(clicked, out _);
            bool isSpecialAnchor = BPNPPartSafety.IsAnchorOnlyPart(clicked) || BPNPPartSafety.IsRcsHostOnlyAnchorPart(clicked);
            bool canSelect = isAbsorbableLeaf ||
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
                            (BPNPPartSafety.IsAbsorbableFunctionalLeafPart(cp, out _) ||
                             (BPNPPartSafety.IsWeldEligiblePart(cp, out _) && cp.FindModuleImplementing<ModuleBPNPWeld>() != null)))
                        {
                            AddSelected(cp);
                        }
                    }
                }
            }

            RevalidateSelection();
            RefreshAllHighlights();
            PushUiState();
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
            var seenExpIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _selectedList.Count; i++)
            {
                Part sp = _selectedList[i];
                if (sp == null) continue;
                if (BPNPPartSafety.IsRcsHostOnlyAnchorPart(sp)) hasRcsHostOnlyRoot = true;
                CollectScienceExpIds(sp, seenExpIds);
            }

            var queue = new Queue<Part>(_selectedList);
            int added = 0;

            while (queue.Count > 0 && _selectedList.Count < 120)
            {
                Part cur = queue.Dequeue();
                if (cur == null) continue;

                bool curIsRcsHostOnly = BPNPPartSafety.IsRcsHostOnlyAnchorPart(cur);
                bool curIsAnchorOnly = BPNPPartSafety.IsAnchorOnlyPart(cur);

                // Never climb upward past an Anchor-Only or RCS-Host-Only root (it must stay the root Anchor!)
                if (!curIsAnchorOnly && !curIsRcsHostOnly && !hasRcsHostOnlyRoot &&
                    cur.parent != null && !_selectedSet.Contains(cur.parent) && IsFloodFillPassiveCandidate(cur.parent))
                {
                    AddSelected(cur.parent);
                    queue.Enqueue(cur.parent);
                    added++;
                }

                // Expand downward into safe children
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
                        else if ((ch.children == null || ch.children.Count == 0) &&
                                 BPNPPartSafety.IsAbsorbableFunctionalLeafPart(ch, out _))
                        {
                            // Avoid pulling duplicate science sensors into +SAFE flood-fill
                            if (BPNPPartSafety.IsAbsorbableStaticSciencePart(ch, out _) && HasDuplicateScienceExp(ch, seenExpIds))
                                continue;
                            AddSelected(ch);
                            CollectScienceExpIds(ch, seenExpIds);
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

        private static void CollectScienceExpIds(Part p, HashSet<string> ids)
        {
            if (p == null || p.Modules == null) return;
            for (int m = 0; m < p.Modules.Count; m++)
            {
                if (p.Modules[m] is ModuleScienceExperiment exp && !string.IsNullOrEmpty(exp.experimentID))
                    ids.Add(exp.experimentID);
            }
        }

        private static bool HasDuplicateScienceExp(Part p, HashSet<string> existing)
        {
            if (p == null || p.Modules == null) return false;
            for (int m = 0; m < p.Modules.Count; m++)
            {
                if (p.Modules[m] is ModuleScienceExperiment exp && !string.IsNullOrEmpty(exp.experimentID) && existing.Contains(exp.experimentID))
                    return true;
            }
            return false;
        }

        private static bool IsFloodFillPassiveCandidate(Part p)
        {
            return p != null &&
                   BPNPPartSafety.IsWeldEligiblePart(p, out _) &&
                   p.FindModuleImplementing<ModuleBPNPWeld>() != null;
        }

        private void RevalidateSelection()
        {
            _anchorPart = null;
            _anchorKindTag = string.Empty;
            _subsystemTags = string.Empty;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _selectionHasError = false;
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;

            if (_selectedList.Count == 0)
            {
                _validationMsg = "Click parts to weld (tanks, lifting fuselages, static wings, lights, radiators, RTGs, sensors, antennas, RCS).";
                return;
            }

            if (_selectedList.Count < 2)
            {
                _anchorPart = _selectedList[0];
                _anchorKindTag = BPNPPartSafety.GetAnchorKindLabel(_anchorPart);
                ComputeMassPreview();
                _subsystemTags = BuildSubsystemTagsForSelection(_anchorPart, null);

                if (BPNPPartSafety.IsAbsorbableFunctionalLeafPart(_anchorPart, out string leafKind))
                    _validationMsg = leafKind + " selected — click its parent host part as Anchor.";
                else if (BPNPPartSafety.IsRcsHostOnlyAnchorPart(_anchorPart))
                    _validationMsg = "RCS Host selected — click '+ SAFE TREE' or attached RCS blocks.";
                else if (BPNPPartSafety.IsAnchorOnlyPart(_anchorPart))
                    _validationMsg = _anchorKindTag + " selected — click '+ SAFE TREE' or attached parts.";
                else
                    _validationMsg = "Select at least 2 connected parts.";
                return;
            }

            // Find roots of the induced subgraph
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
                _selectionHasError = true;
                _validationMsg = $"Disconnected selection ({rootCount} separate groups).";
                ComputeMassPreview();
                return;
            }

            _anchorPart = uniqueRoot;
            bool rootIsRcsHostOnly = BPNPPartSafety.IsRcsHostOnlyAnchorPart(uniqueRoot);
            _anchorKindTag = BPNPPartSafety.GetAnchorKindLabel(uniqueRoot);

            if (BPNPPartSafety.IsAbsorbableFunctionalLeafPart(uniqueRoot, out string rootLeafKind))
            {
                _selectionHasError = true;
                _validationMsg = rootLeafKind + " cannot be root Anchor — also select its parent host part.";
                ComputeMassPreview();
                return;
            }

            if (!BPNPPartSafety.IsRcsHostAnchorEligiblePart(uniqueRoot, out string rootErr, allowAlreadyWelded: false) ||
                uniqueRoot.FindModuleImplementing<ModuleBPNPWeld>() == null)
            {
                _selectionHasError = true;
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
                _selectionHasError = true;
                _validationMsg = "Selection is not a single connected tree.";
                ComputeMassPreview();
                return;
            }

            _subsystemTags = BuildSubsystemTagsForSelection(uniqueRoot, _absorbedBfs);

            bool allAbsorbedAreRcs = true;
            for (int i = 0; i < _absorbedBfs.Count; i++)
            {
                Part ap = _absorbedBfs[i];
                if (!BPNPPartSafety.IsWeldAbsorbablePart(ap, out string absErr))
                {
                    _selectionHasError = true;
                    _validationMsg = (BPNPPartSafety.IsAnchorOnlyPart(ap) || BPNPPartSafety.IsRcsHostOnlyAnchorPart(ap))
                        ? $"'{ap.partInfo.title}' is Anchor-Only (must be root, not absorbed)."
                        : $"Cannot absorb '{ap.partInfo.title}': {absErr}";
                    ComputeMassPreview();
                    return;
                }
                if (!BPNPPartSafety.IsAbsorbableRcsPart(ap, out _))
                    allAbsorbedAreRcs = false;
            }

            if (rootIsRcsHostOnly && !allAbsorbedAreRcs)
            {
                _selectionHasError = true;
                _validationMsg = $"'{uniqueRoot.partInfo.title}' is RCS Host-Only (select only RCS children).";
                ComputeMassPreview();
                return;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreCryoAndSystemHeatCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string cryoErr))
            {
                _selectionHasError = true;
                _validationMsg = cryoErr ?? "Cryo/SystemHeat incompatibility.";
                ComputeMassPreview();
                return;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreTpsStatesCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string tpsErr))
            {
                _selectionHasError = true;
                _validationMsg = tpsErr ?? "Thermal Protection state mismatch.";
                ComputeMassPreview();
                return;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string liftErr))
            {
                _selectionHasError = true;
                _validationMsg = liftErr ?? "Lifting surface incompatibility.";
                ComputeMassPreview();
                return;
            }

            if (!allAbsorbedAreRcs &&
                !BPNPPartSafety.AreScienceExperimentsCompatibleForWeldBatch(uniqueRoot, _absorbedBfs, out string sciErr))
            {
                _selectionHasError = true;
                _validationMsg = sciErr ?? "Duplicate science sensor in batch.";
                ComputeMassPreview();
                return;
            }

            // Symmetry consistency check
            if (_anchorPart.symmetryCounterparts != null && _anchorPart.symmetryCounterparts.Count > 0)
            {
                var branches = TryBuildSymmetricBranches(_anchorPart, _absorbedBfs, _selectedSet, allAbsorbedAreRcs);
                if (branches != null)
                    _cachedSymBranches = branches.Count;
                else
                {
                    _selectionHasError = true;
                    _validationMsg = "Partial symmetry mismatch — select full symmetry group or strip symmetry.";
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
                            _selectionHasError = true;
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
            _validationMsg = _cachedSymBranches > 1
                ? $"Valid weld: {_cachedSymBranches}x symmetric branches (-{totalSaved} parts & joints)."
                : $"Valid weld: {_selectedList.Count} -> 1 part (-{_absorbedBfs.Count} parts & joints).";
        }

        private static string BuildSubsystemTagsForSelection(Part anchor, List<Part> absorbed)
        {
            bool hasTps = false, hasCryo = false, hasOre = false;
            float liftSum = 0f, rwTorque = 0f;
            int rcs = 0, lights = 0, rads = 0, rtgs = 0, sci = 0, ants = 0;

            void Scan(Part p, bool isAbsorbed)
            {
                if (p == null) return;
                if (SoftInterop.TryGetTpsOverlayInfo(p, out bool tAct, out _, out _, out _, out _, out _) && tAct)
                    hasTps = true;
                if (SoftInterop.TryGetCryoInfo(p, out _, out _, out _))
                    hasCryo = true;

                if (isAbsorbed)
                {
                    if (BPNPPartSafety.IsAbsorbableRcsPart(p, out _)) rcs++;
                    else if (BPNPPartSafety.IsAbsorbableStaticLightPart(p, out _)) lights++;
                    else if (BPNPPartSafety.IsAbsorbableStaticRadiatorPart(p, out _)) rads++;
                    else if (BPNPPartSafety.IsAbsorbableNfeRtgPart(p, out _)) rtgs++;
                    else if (BPNPPartSafety.IsAbsorbableStaticSciencePart(p, out _)) sci++;
                    else if (BPNPPartSafety.IsAbsorbableStaticAntennaPart(p, out _)) ants++;
                }

                if (p.Modules != null)
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule pm = p.Modules[m];
                        if (pm == null) continue;
                        if (pm is ModuleLiftingSurface ls && !(pm is ModuleControlSurface) && !(pm is ModuleAeroSurface))
                            liftSum += Mathf.Max(0f, ls.deflectionLiftCoeff);
                        else if (isAbsorbed && pm is ModuleReactionWheel rw)
                            rwTorque += Mathf.Max(rw.PitchTorque, Mathf.Max(rw.YawTorque, rw.RollTorque));
                        else if (isAbsorbed && pm is ModuleGenerator gen && BPNPPartSafety.IsSafeAbsorbableGenerator(gen, out _))
                            rtgs++;
                        else if (pm is ModuleFuelJettison)
                            hasOre = true;
                    }
                }
            }

            Scan(anchor, false);
            if (absorbed != null)
            {
                for (int i = 0; i < absorbed.Count; i++)
                    Scan(absorbed[i], true);
            }

            var tags = new List<string>(8);
            if (hasTps) tags.Add("TPS");
            if (liftSum > 0.01f) tags.Add(string.Format(CultureInfo.InvariantCulture, "LIFT {0:0.0}", liftSum));
            if (hasCryo) tags.Add("CRYO");
            if (hasOre) tags.Add("JETTISON");
            if (rwTorque > 0.01f) tags.Add(string.Format(CultureInfo.InvariantCulture, "+RW {0:0.#}", rwTorque));
            if (rtgs > 0) tags.Add($"+{rtgs} RTG");
            if (rcs > 0) tags.Add($"+{rcs} RCS");
            if (lights > 0) tags.Add($"+{lights} LIGHT");
            if (rads > 0) tags.Add($"+{rads} RAD");
            if (sci > 0) tags.Add($"+{sci} SCI");
            if (ants > 0) tags.Add($"+{ants} ANT");
            return tags.Count > 0 ? string.Join(" · ", tags.ToArray()) : string.Empty;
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
            PushUiState();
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
            if (ship == null || ship.Parts == null || ship.Parts.Count == 0)
            {
                _rcsBalReport = default(RcsBalanceReport);
                return;
            }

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

                // 2. Struts (CModuleStrut only — NEVER fuelLine!)
                if (p is CompoundPart cp && p.FindModuleImplementing<CModuleStrut>() != null)
                    _optStruts.Add(cp);

                // 3. Safe Leaf Merge Groups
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

                // 4. Unmerged Radial RCS Symmetry Groups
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

                // 5. Standalone Leaf RCS -> Host Absorption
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

                // 6. Passive & Lifting Weldable Pool
                if (IsFloodFillPassiveCandidate(p))
                    passiveWeldable.Add(p);
            }

            _optAbsorbableRcsHostCount = rcsHostsSeen.Count;
            for (int i = 0; i < _optAbsorbableRcsParts.Count; i++)
            {
                if (mergeSavedPartsSet.Contains(_optAbsorbableRcsParts[i]))
                    _optRcsMergeOverlapCount++;
            }

            _statTotalSaved = _statSavedCluster + _statSavedRcs + _statSavedDeployable + _statSavedSymMerge + _statSavedWeld;
            if (_statTotalSaved > 0)
            {
                var segs = new List<string>(5);
                if (_statSavedCluster > 0) segs.Add($"Cluster -{_statSavedCluster}");
                if (_statSavedRcs > 0) segs.Add($"RCS -{_statSavedRcs}");
                if (_statSavedDeployable > 0) segs.Add($"Array -{_statSavedDeployable}");
                if (_statSavedSymMerge > 0) segs.Add($"Merge -{_statSavedSymMerge}");
                if (_statSavedWeld > 0) segs.Add($"Weld -{_statSavedWeld}");
                _statBreakdownLine = string.Join(" · ", segs.ToArray());
            }

            BuildWeldableChainsAndAutoCompactPlan(passiveWeldable);
            _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(ship, _rcsBalComMode);
        }

        private void BuildWeldableChainsAndAutoCompactPlan(HashSet<Part> passiveWeldable)
        {
            if (passiveWeldable.Count < 1) return;

            var visited = new HashSet<Part>();
            var usedSpecialAnchors = new HashSet<Part>();
            var claimedForPlan = new HashSet<Part>();
            var queue = new Queue<Part>();
            var singleCheckScratch = new List<Part>(1);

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

                // Promote ONLY safe Crewed/Probe Anchors (never Cargo Bays or Cargo Containers so interior payloads stay untouched!)
                Part anchor = compRoot;
                if (compRoot.parent != null &&
                    !usedSpecialAnchors.Contains(compRoot.parent) &&
                    BPNPPartSafety.IsAutoCompactPromotableAnchor(compRoot.parent) &&
                    compRoot.parent.FindModuleImplementing<ModuleBPNPWeld>() != null &&
                    BPNPPartSafety.AreTpsStatesCompatibleForWeld(compRoot.parent, compRoot, out _))
                {
                    singleCheckScratch.Clear();
                    singleCheckScratch.Add(compRoot);
                    if (BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(compRoot.parent, singleCheckScratch, out _))
                    {
                        usedSpecialAnchors.Add(compRoot.parent);
                        anchor = compRoot.parent;
                        comp.Insert(0, anchor);
                    }
                }

                if (comp.Count >= 3)
                {
                    _optWeldChains.Add(comp);
                    _optWeldPotentialSaved += comp.Count - 1;
                }

                if (comp.Count < 2 || claimedForPlan.Contains(anchor)) continue;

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
                    for (int i = 0; i < cur.children.Count; i++)
                    {
                        Part ch = cur.children[i];
                        if (ch == null || !compSet.Contains(ch) || claimedForPlan.Contains(ch)) continue;
                        if (!thermalCtx.TryAccept(ch, out _)) continue;
                        if (!tpsCtx.TryAcceptAbsorbed(ch, out _)) continue;
                        singleCheckScratch.Clear();
                        singleCheckScratch.Add(ch);
                        if (!BPNPPartSafety.AreLiftingSurfacesCompatibleForWeldBatch(anchor, singleCheckScratch, out _)) continue;

                        bfs.Add(ch);
                        bfsQ.Enqueue(ch);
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

            _optWeldChains.Sort((a, b) => b.Count.CompareTo(a.Count));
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
            _optHighlightMode = BPNPOptHighlightKind.None;
            EditorLogic.fetch.SetBackup();

            int welded = 0;
            if (hasWelds)
            {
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

            int rcsAbsorbed = hasRcsAbsorb ? RunAbsorbAllStandaloneRcs(ship, createUndoBackup: false) : 0;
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
            PushUiState();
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
            _optHighlightMode = BPNPOptHighlightKind.None;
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
            PushUiState();
        }

        private void SelectLargestWeldChain()
        {
            if (_optWeldChains.Count == 0) return;
            List<Part> chain = new List<Part>(_optWeldChains[0]);

            _optHighlightMode = BPNPOptHighlightKind.None;
            ClearAllHighlights();
            _activeTab = BPNPStudioTab.Weld;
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

        #region RCS Balancer Actions & Cluster Studio Actions

        private void RunRcsAutoBalance()
        {
            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null) return;
            EditorLogic.fetch.SetBackup();

            if (BPNPRcsBalancer.ApplyAutoBalance(
                    ship, _rcsBalComMode, _rcsBalOptimizeAxes, _rcsBalZeroTorque,
                    out RcsBalanceReport beforeR, out RcsBalanceReport afterR, out int modCount))
            {
                _rcsBalReport = afterR;
                GameEvents.onEditorShipModified.Fire(ship);
                ScreenMessages.PostScreenMessage(
                    $"[BPNP RCS] Balanced {modCount} module{(modCount == 1 ? "" : "s")}: residual torque {beforeR.MaxTranslationTorqueKNm:F2} -> {afterR.MaxTranslationTorqueKNm:F2} kN·m (Ctrl+Z to undo).",
                    4.5f, ScreenMessageStyle.UPPER_CENTER);
            }
            else
            {
                ScreenMessages.PostScreenMessage("[BPNP RCS] Already optimally balanced for selected CoM.", 3f, ScreenMessageStyle.UPPER_CENTER);
            }
            PushUiState();
        }

        private void RunRcsReset()
        {
            ShipConstruct ship = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null;
            if (ship == null) return;
            EditorLogic.fetch.SetBackup();
            int reset = BPNPRcsBalancer.ResetAllRcsToDefault(ship);
            _rcsBalReport = BPNPRcsBalancer.AnalyzeShip(ship, _rcsBalComMode);
            if (reset > 0)
            {
                GameEvents.onEditorShipModified.Fire(ship);
                ScreenMessages.PostScreenMessage($"[BPNP RCS] Reset {reset} RCS module{(reset == 1 ? "" : "s")} to 100% / all axes.", 3f, ScreenMessageStyle.UPPER_CENTER);
            }
            PushUiState();
        }

        private void HandleClusterSliderChanged(int sliderIdx, float val)
        {
            ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
            if (ec == null) return;

            int popGroups = (ec.GroupCenterCount > 0 ? 1 : 0) + (ec.GroupInnerCount > 0 ? 1 : 0) + (ec.GroupOuterCount > 0 ? 1 : 0);
            string scope = popGroups >= 2 ? _studioRingScope : "All";

            if (scope == "All")
            {
                if (sliderIdx == 0) ec.spacingMult = val;
                else if (sliderIdx == 1) ec.rotationDeg = Mathf.Round(val);
                else if (sliderIdx == 2) ec.verticalOffset = val;
                else if (sliderIdx == 3) ec.engineSpinDeg = Mathf.Round(val);
            }
            else if (scope == "Center")
            {
                if (sliderIdx == 0) ec.centerRadiusMult = val;
                else if (sliderIdx == 1) ec.centerRotationDeg = Mathf.Round(val);
                else if (sliderIdx == 2) ec.centerVerticalOffset = val;
                else if (sliderIdx == 3) ec.centerNozzleSpinDeg = Mathf.Round(val);
            }
            else if (scope == "Inner")
            {
                if (sliderIdx == 0) ec.innerRadiusMult = val;
                else if (sliderIdx == 1) ec.innerRotationDeg = Mathf.Round(val);
                else if (sliderIdx == 2) ec.innerVerticalOffset = val;
                else if (sliderIdx == 3) ec.innerNozzleSpinDeg = Mathf.Round(val);
            }
            else
            {
                if (sliderIdx == 0) ec.outerRadiusMult = val;
                else if (sliderIdx == 1) ec.outerRotationDeg = Mathf.Round(val);
                else if (sliderIdx == 2) ec.outerVerticalOffset = val;
                else if (sliderIdx == 3) ec.outerNozzleSpinDeg = Mathf.Round(val);
            }

            ec.StudioSyncOffsetsToSymmetryAndReposition();
            PushUiState();
        }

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

        #endregion

        #region Highlights

        private void ToggleOptimizerHighlight(BPNPOptHighlightKind kind)
        {
            _optHighlightMode = (_optHighlightMode == kind) ? BPNPOptHighlightKind.None : kind;
            ApplyOptimizerHighlights();
        }

        private void ApplyOptimizerHighlights()
        {
            foreach (Part p in _highlightedParts)
                if (p != null) p.SetHighlightDefault();
            _highlightedParts.Clear();

            if (_activeTab != BPNPStudioTab.Optimizer || _optHighlightMode == BPNPOptHighlightKind.None)
                return;

            switch (_optHighlightMode)
            {
                case BPNPOptHighlightKind.Mergeable:
                    HighlightList(_optMergeHighlightParts, ColorOptHighlight);
                    break;
                case BPNPOptHighlightKind.Struts:
                    for (int i = 0; i < _optStruts.Count; i++)
                        HighlightSingle(_optStruts[i], ColorOptHighlight);
                    break;
                case BPNPOptHighlightKind.RcsSymmetry:
                    HighlightList(_optRcsSymParts, ColorAnchor);
                    break;
                case BPNPOptHighlightKind.AbsorbableRcs:
                    HighlightList(_optAbsorbableRcsParts, ColorSelected);
                    break;
                case BPNPOptHighlightKind.AutoCompactPreview:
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

        private void HighlightStudioEngine()
        {
            foreach (Part p in _highlightedParts)
                if (p != null) p.SetHighlightDefault();
            _highlightedParts.Clear();

            if (_activeTab != BPNPStudioTab.Cluster) return;
            ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
            if (ec == null || ec.part == null) return;

            HighlightSingle(ec.part, ColorAnchor);
            if (ec.part.symmetryCounterparts != null)
            {
                for (int i = 0; i < ec.part.symmetryCounterparts.Count; i++)
                    HighlightSingle(ec.part.symmetryCounterparts[i], ColorAnchor);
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
                if (_selectedList[i] != null) ApplyPartHighlight(_selectedList[i]);

            if (_hoveredPart != null)
                ApplyPartHighlight(_hoveredPart);
        }

        private void ApplyPartHighlight(Part p)
        {
            if (p == null) return;

            if (_selectedSet.Contains(p))
            {
                HighlightSingle(p, p == _anchorPart ? ColorAnchor : ColorSelected);
                return;
            }

            if (p == _hoveredPart)
            {
                Color c;
                var w = p.FindModuleImplementing<ModuleBPNPWeld>();
                if (w != null && w.IsWelded) c = ColorHoverWelded;
                else if (_hoverEligible) c = _hoverIsSpecialAnchor ? ColorHoverSpecialAnchor : ColorHoverValid;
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
                if (p != null) p.SetHighlightDefault();
            _highlightedParts.Clear();
            _selectedList.Clear();
            _selectedSet.Clear();
            _hoveredPart = null;
            _unweldTarget = null;
            _anchorPart = null;
            _anchorKindTag = string.Empty;
            _subsystemTags = string.Empty;
            _absorbedBfs.Clear();
            _selectionValid = false;
            _selectionHasError = false;
            _validationMsg = "Click parts to weld (tanks, lifting fuselages, static wings, lights, radiators, RTGs, sensors, antennas, RCS).";
            _cachedDryMass = 0f;
            _cachedTotalMass = 0f;
            _cachedSymBranches = 1;
        }

        #endregion

        #region UI State Binding & Matte Vector Toolbar Icon

        private void PushUiState()
        {
            if (_window == null || !_windowOpen) return;

            BPNPStudioState s = _uiState;
            s.ActiveTab = _activeTab;
            s.CurrentParts = _statCurrentParts;
            s.TotalSaved = _statTotalSaved;
            s.EstDrawCallsSaved = _statEstDrawCallsSaved;
            s.WeldedAssemblyCount = _statWeldedAssemblyCount;
            s.SavingsBreakdown = _statBreakdownLine;

            // Weld tab
            s.PickMode = _pickMode;
            s.AutoIncludeSym = _autoIncludeSameParentSymmetry;
            s.SelectedCount = _selectedList.Count;
            s.DryMass = _cachedDryMass;
            s.TotalMass = _cachedTotalMass;
            s.SymBranches = _cachedSymBranches;
            s.AnchorTitle = _anchorPart != null && _anchorPart.partInfo != null ? _anchorPart.partInfo.title : string.Empty;
            s.AnchorKindBadge = _anchorKindTag;
            s.SubsystemTags = _subsystemTags;
            s.SelectionValid = _selectionValid;
            s.SelectionHasError = _selectionHasError;
            s.ValidationMessage = _validationMsg;
            s.WeldPotentialSaved = _selectionValid ? (_absorbedBfs.Count * _cachedSymBranches) : 0;

            s.HasHover = _hoveredPart != null && _hoveredPart.partInfo != null;
            if (s.HasHover)
            {
                s.HoverTitle = _hoveredPart.partInfo.title;
                s.HoverBadge = _hoverBadge;
                s.HoverDetail = _hoverReason;
                s.HoverSeverity = _hoverSeverity;
            }

            s.HasUnweldTarget = _unweldTarget != null && _unweldTarget.IsWelded && _unweldTarget.part != null;
            if (s.HasUnweldTarget)
            {
                s.UnweldTitle = _unweldTarget.part.partInfo != null ? _unweldTarget.part.partInfo.title : _unweldTarget.part.name;
                s.UnweldPartCount = _unweldTarget.WeldedPartCount;
            }

            // Optimizer tab
            int effMerge = _optIncludeRcsAbsorb
                ? Mathf.Max(0, _optMergeSaveableParts - _optRcsMergeOverlapCount)
                : _optMergeSaveableParts;
            int totalPlanSaved = effMerge +
                (_optIncludeRcsAbsorb ? _optAbsorbableRcsParts.Count : 0) +
                (_optIncludeStruts ? _optStruts.Count : 0) +
                (_optIncludeWelds ? _autoCompactWeldSaved : 0);

            s.OptWeldIslandCount = _autoCompactIslands.Count;
            s.OptWeldSaved = _autoCompactWeldSaved;
            s.OptLargestChainSaved = _optWeldChains.Count > 0 ? (_optWeldChains[0].Count - 1) : 0;
            s.OptAbsorbRcsCount = _optAbsorbableRcsParts.Count;
            s.OptAbsorbRcsHosts = _optAbsorbableRcsHostCount;
            s.OptMergeGroupCount = _optMergeGroupCount;
            s.OptMergeSaved = _optMergeSaveableParts;
            s.OptStrutCount = _optStruts.Count;
            s.OptRcsSymGroupCount = _optRcsGroupCount;
            s.OptRcsSymSaved = _optRcsPotentialSaved;
            s.OptTotalPlanSaved = totalPlanSaved;
            s.OptIncludeWelds = _optIncludeWelds;
            s.OptIncludeRcsAbsorb = _optIncludeRcsAbsorb;
            s.OptIncludeStruts = _optIncludeStruts;
            s.OptHighlightMode = _optHighlightMode;

            BPNPPerformanceSettings perf = BPNPPerformanceSettings.Current;
            s.PreLaunchAvailable = perf != null;
            if (perf != null)
            {
                s.PreLaunchRcs = perf.enableAutoAbsorbRcsOnLaunch;
                s.PreLaunchFullCompact = perf.enableFullPreLaunchAutoCompact;
                s.PreLaunchZoneSplit = perf.enableForeAftRcsZoneSplit;

                if (perf.enableFullPreLaunchAutoCompact)
                {
                    int estLaunchSaved = _autoCompactWeldSaved + _optAbsorbableRcsParts.Count +
                                         Mathf.Max(0, _optMergeSaveableParts - _optRcsMergeOverlapCount) +
                                         (perf.preLaunchCompactStruts ? _optStruts.Count : 0);
                    s.PreLaunchStatusPositive = estLaunchSaved > 0;
                    s.PreLaunchStatus = estLaunchSaved > 0
                        ? $"FLIGHT: ~-{estLaunchSaved} PARTS ON LAUNCH (REVERT & EL/KEELWORKS SAFE)"
                        : "FULL PRE-LAUNCH COMPACT ARMED (VAB STAYS EDITABLE ON REVERT)";
                }
                else if (perf.enableAutoAbsorbRcsOnLaunch)
                {
                    string scopeTag = perf.autoAbsorbInternalRcsOnly ? "INTERNAL RCS" : "ALL STANDALONE RCS";
                    s.PreLaunchStatusPositive = _optAutoBakeLaunchRcsCount > 0;
                    s.PreLaunchStatus = _optAutoBakeLaunchRcsCount > 0
                        ? $"FLIGHT: -{_optAutoBakeLaunchRcsCount} RCS PART{(_optAutoBakeLaunchRcsCount == 1 ? "" : "S")} ({scopeTag}) -> 0 IN FLIGHT"
                        : $"LAUNCH RCS AUTO-BAKE ARMED ({scopeTag}; REVERT STAYS EDITABLE)";
                }
                else
                {
                    s.PreLaunchStatusPositive = false;
                    s.PreLaunchStatus = "PRE-LAUNCH COMPILER OFF — MANUAL EDITOR COMPACT ONLY";
                }
            }

            // Cluster tab
            ModuleBPNPEngineCluster ec = GetActiveStudioEngine();
            s.EngineCount = _studioEngines.Count;
            s.ActiveEngineIndex = _studioEngineIdx;
            s.ActiveEngine = ec;
            if (ec != null && ec.part != null)
            {
                s.EngineTitle = ec.part.partInfo != null ? ec.part.partInfo.title : ec.part.name;
                s.EngineSymMult = (ec.part.symmetryCounterparts != null ? ec.part.symmetryCounterparts.Count : 0) + 1;
                s.ParentDiameterMeters = GetCachedParentDiameterForStudio(ec);

                if ((_studioRingScope == "Center" && ec.GroupCenterCount == 0) ||
                    (_studioRingScope == "Inner" && ec.GroupInnerCount == 0) ||
                    (_studioRingScope == "Outer" && ec.GroupOuterCount == 0))
                    _studioRingScope = "All";
            }
            else
            {
                s.EngineTitle = string.Empty;
                s.EngineSymMult = 1;
                s.ParentDiameterMeters = -1f;
            }
            s.ClusterCategory = _studioCategory;
            s.ClusterRingScope = _studioRingScope;

            // RCS tab
            s.RcsReport = _rcsBalReport;
            s.RcsComMode = _rcsBalComMode;
            s.RcsSmartAxes = _rcsBalOptimizeAxes;
            s.RcsZeroTorque = _rcsBalZeroTorque;

            _window.RenderState(s);
        }

        /// <summary>
        /// Matte tactical aerospace 38x38 toolbar icon matching VectorHUD / VectorAeroLab visual language.
        /// </summary>
        private static Texture2D CreateProceduralToolbarIcon()
        {
            const int S = 38;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            var clear = new Color32(0, 0, 0, 0);
            var bg = new Color32(14, 18, 25, 255);      // #0E1219
            var border = new Color32(62, 74, 92, 255);  // #3E4A5C
            var grid = new Color32(28, 35, 48, 255);
            var block = new Color32(226, 234, 244, 255);
            var cyan = new Color32(56, 189, 248, 255);  // #38BDF8
            var green = new Color32(34, 197, 94, 255);  // #22C55E

            var px = new Color32[S * S];
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    bool isOuter = x == 0 || x == S - 1 || y == 0 || y == S - 1;
                    bool isBorder = x == 1 || x == S - 2 || y == 1 || y == S - 2;
                    if (isOuter) { px[y * S + x] = clear; continue; }
                    if (isBorder) { px[y * S + x] = border; continue; }
                    if (x == S / 2 || y == S / 2) { px[y * S + x] = grid; continue; }
                    px[y * S + x] = bg;
                }
            }

            // Crisp twin welded structural modules fused by a cyan/green seam
            DrawRect(px, S, 7, 10, 14, 27, block);
            DrawRect(px, S, 23, 10, 30, 27, block);
            DrawRect(px, S, 15, 14, 22, 23, green);
            DrawRect(px, S, 18, 7, 19, 30, cyan);

            tex.SetPixels32(px);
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
