using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BestPartIsNoPart.UI
{
    internal enum BPNPStudioTab
    {
        Weld = 0,
        Optimizer = 1,
        Cluster = 2,
        Rcs = 3
    }

    internal enum BPNPOptHighlightKind
    {
        None = 0,
        Mergeable = 1,
        Struts = 2,
        RcsSymmetry = 3,
        AutoCompactPreview = 4,
        AbsorbableRcs = 5
    }

    internal enum BPNPPresetCategory
    {
        Basic = 0,
        Inline = 1,
        Grid = 2,
        Ring = 3,
        Heavy = 4,
        Custom = 5
    }

    /// <summary>
    /// Reusable mutable snapshot pushed from BPNPWeldEditorAddon into BPNPStudioWindow (event-driven, 0 B/frame steady state).
    /// </summary>
    internal sealed class BPNPStudioState
    {
        public BPNPStudioTab ActiveTab;

        // Header / Footer live stats
        public int CurrentParts;
        public int TotalSaved;
        public int EstDrawCallsSaved;
        public int WeldedAssemblyCount;
        public string SavingsBreakdown = string.Empty;

        // Weld Tab
        public bool PickMode = true;
        public bool AutoIncludeSym = true;
        public int SelectedCount;
        public float DryMass;
        public float TotalMass;
        public int SymBranches = 1;
        public string AnchorTitle = string.Empty;
        public string AnchorKindBadge = string.Empty;
        public string SubsystemTags = string.Empty;
        public bool SelectionValid;
        public bool SelectionHasError;
        public string ValidationMessage = string.Empty;
        public int WeldPotentialSaved;

        public bool HasHover;
        public string HoverTitle = string.Empty;
        public string HoverBadge = string.Empty;
        public string HoverDetail = string.Empty;
        public int HoverSeverity; // 0=ok/valid, 1=accent/anchor, 2=purple/welded, 3=danger/blocked

        public bool HasUnweldTarget;
        public string UnweldTitle = string.Empty;
        public int UnweldPartCount;

        // Optimizer Tab
        public int OptWeldIslandCount;
        public int OptWeldSaved;
        public int OptLargestChainSaved;
        public int OptAbsorbRcsCount;
        public int OptAbsorbRcsHosts;
        public int OptMergeGroupCount;
        public int OptMergeSaved;
        public int OptStrutCount;
        public int OptRcsSymGroupCount;
        public int OptRcsSymSaved;
        public int OptTotalPlanSaved;
        public bool OptIncludeWelds = true;
        public bool OptIncludeRcsAbsorb = true;
        public bool OptIncludeStruts = true;
        public BPNPOptHighlightKind OptHighlightMode;

        public bool PreLaunchAvailable;
        public bool PreLaunchRcs;
        public bool PreLaunchFullCompact;
        public bool PreLaunchZoneSplit;
        public string PreLaunchStatus = string.Empty;
        public bool PreLaunchStatusPositive;

        // Cluster Tab
        public int EngineCount;
        public int ActiveEngineIndex;
        public ModuleBPNPEngineCluster ActiveEngine;
        public string EngineTitle = string.Empty;
        public int EngineSymMult = 1;
        public float ParentDiameterMeters = -1f;
        public BPNPPresetCategory ClusterCategory = BPNPPresetCategory.Inline;
        public string ClusterRingScope = "All";

        // RCS Tab
        public RcsBalanceReport RcsReport;
        public RcsBalanceComMode RcsComMode = RcsBalanceComMode.Mid;
        public bool RcsSmartAxes = true;
        public bool RcsZeroTorque = true;
    }

    /// <summary>
    /// Pure-vector VectorHUD-style VAB/SPH Studio &amp; Optimizer window (fixed 420x456 px, header-draggable,
    /// zero IMGUI, zero layout jitter across tabs, matte stepped surfaces, uniform 1 px seams, 3 px overlay scrollbar).
    /// </summary>
    internal sealed class BPNPStudioWindow : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public const float WindowWidth = 420f;
        public const float WindowHeight = 456f;
        private const float HeaderH = 26f;
        private const float TabBarH = 26f;
        private const float FooterH = 24f;
        private const float ContentY = HeaderH + TabBarH;
        private const float ContentH = WindowHeight - ContentY - FooterH; // 380 px
        private const float InnerW = WindowWidth - 16f; // 404 px

        public bool IsOpen => gameObject.activeSelf;
        public bool PointerInside => _pointerInside;

        // Events to controller
        public event Action OnCloseRequested;
        public event Action<BPNPStudioTab> OnTabSelected;

        // Weld tab events
        public event Action OnTogglePickMode;
        public event Action OnToggleAutoSym;
        public event Action OnSelectConnectedSafe;
        public event Action OnClearSelection;
        public event Action OnExecuteWeld;
        public event Action OnExecuteUnweld;

        // Optimizer tab events
        public event Action OnPickLargestChain;
        public event Action<BPNPOptHighlightKind> OnToggleOptHighlight;
        public event Action OnAbsorbAllRcs;
        public event Action OnMergeAllLeaves;
        public event Action OnConvertAllStruts;
        public event Action<bool, bool, bool> OnOptScopeChanged;
        public event Action OnRunAutoCompact;
        public event Action OnRunUnweldAll;
        public event Action<bool, bool, bool> OnPreLaunchChanged;

        // Cluster tab events
        public event Action<int> OnCycleEngine;
        public event Action OnAutoFitParent;
        public event Action OnToggleRadialYaw;
        public event Action<BPNPPresetCategory> OnCategorySelected;
        public event Action<string> OnPresetClicked;
        public event Action<int, int> OnCustomRingDelta;
        public event Action<string> OnRingScopeSelected;
        public event Action OnResetRingOffsets;
        public event Action<int, float> OnClusterSliderChanged;

        // RCS tab events
        public event Action<RcsBalanceComMode> OnRcsComModeSelected;
        public event Action<bool, bool> OnRcsOptionsChanged;
        public event Action OnRunRcsAutoBalance;
        public event Action OnRunRcsReset;

        private RectTransform _rootRt;
        private BPNPPanelGraphic _frameBg;
        private bool _posInit;
        private bool _pointerInside;
        private bool _suppressCallbacks;
        private BPNPStudioState _lastState;

        // Header & Footer
        private TextMeshProUGUI _hdrStatsLbl;
        private BPNPPanelGraphic _footerDot;
        private TextMeshProUGUI _footerStatusLbl;

        // 4-Tab Bar
        private readonly BPNPButtonBehavior[] _tabBtns = new BPNPButtonBehavior[4];
        private readonly TextMeshProUGUI[] _tabLbls = new TextMeshProUGUI[4];
        private readonly GameObject[] _tabPages = new GameObject[4];

        // --- Tab 1: Weld ---
        private BPNPButtonBehavior _btnPick, _btnAutoSym, _btnSafe, _btnClear, _btnWeldCommit, _btnUnweld;
        private TextMeshProUGUI _lblPick, _lblWeldCommit;
        private TextMeshProUGUI _wSelVal, _wMassVal, _wSymVal;
        private BPNPPanelGraphic _wAnchorDot;
        private TextMeshProUGUI _wAnchorLbl, _wAnchorBadge, _wSubsysLbl, _wValidLbl;
        private TextMeshProUGUI _wHoverTitle, _wHoverBadge, _wHoverDetail;
        private GameObject _wUnweldRow;
        private TextMeshProUGUI _wUnweldLbl;

        // --- Tab 2: Optimizer ---
        private TextMeshProUGUI _oWeldVal, _oRcsVal, _oMergeVal, _oStrutVal, _oRcsSymVal;
        private BPNPButtonBehavior _oBtnPickChain, _oBtnShowRcs, _oBtnAbsorbRcs, _oBtnShowMerge, _oBtnMerge;
        private BPNPButtonBehavior _oBtnShowStruts, _oBtnConvertStruts, _oBtnShowRcsSym;
        private TextMeshProUGUI _oLblPickChain, _oLblShowRcs, _oLblShowMerge, _oLblShowStruts, _oLblShowRcsSym;
        private GameObject _oRcsSymRow;
        private BPNPButtonBehavior _oScopeWelds, _oScopeRcs, _oScopeStruts;
        private TextMeshProUGUI _oPlanLbl;
        private BPNPButtonBehavior _oBtnPreview, _oBtnCompact, _oBtnUnweldAll;
        private TextMeshProUGUI _oLblPreview, _oLblCompact, _oLblUnweldAll;
        private GameObject _oUnweldAllGo;
        private GameObject _oPreLaunchBox;
        private BPNPButtonBehavior _oPreRcs, _oPreFull, _oPreSplit;
        private TextMeshProUGUI _oPreStatusLbl;

        // --- Tab 3: Cluster Studio ---
        private GameObject _cEmptyBox, _cActiveBox;
        private BPNPButtonBehavior _cBtnPrev, _cBtnNext, _cBtnAutoFit, _cBtnOrient;
        private TextMeshProUGUI _cEngineLbl, _cBtnOrientLbl;
        private BPNPClusterBlueprintGraphic _cBlueprint;
        private TextMeshProUGUI _cTotVal, _cSpanVal, _cParentVal, _cClearanceLbl;
        private readonly BPNPButtonBehavior[] _cCatBtns = new BPNPButtonBehavior[6];
        private GameObject _cPresetScrollGo, _cCustomBoxGo;
        private RectTransform _cPresetContentRt;
        private readonly List<BPNPButtonBehavior> _cPresetPool = new List<BPNPButtonBehavior>(18);
        private readonly List<string> _cPresetPoolIds = new List<string>(18);
        private BPNPPresetCategory _cBuiltCategory = (BPNPPresetCategory)(-1);
        private readonly TextMeshProUGUI[] _cCustomVals = new TextMeshProUGUI[3];
        private GameObject _cOffsetsRoot;
        private GameObject _cScopeBarGo;
        private readonly BPNPButtonBehavior[] _cScopeBtns = new BPNPButtonBehavior[4];
        private readonly TextMeshProUGUI[] _cScopeLbls = new TextMeshProUGUI[4];
        private readonly GameObject[] _cSliderRows = new GameObject[4];
        private readonly TextMeshProUGUI[] _cSliderNames = new TextMeshProUGUI[4];
        private readonly Slider[] _cSliders = new Slider[4];
        private readonly TextMeshProUGUI[] _cSliderVals = new TextMeshProUGUI[4];

        // --- Tab 4: RCS Balancer ---
        private GameObject _rEmptyBox, _rActiveBox;
        private TextMeshProUGUI _rModVal, _rComShiftVal, _rPeakTauVal;
        private TextMeshProUGUI _rAxisXVal, _rAxisYVal, _rAxisZVal;
        private readonly BPNPPanelGraphic[] _rAuthBgs = new BPNPPanelGraphic[6];
        private readonly TextMeshProUGUI[] _rAuthLbls = new TextMeshProUGUI[6];
        private readonly BPNPButtonBehavior[] _rComBtns = new BPNPButtonBehavior[3];
        private BPNPButtonBehavior _rBtnSmartAxes, _rBtnZeroTorque, _rBtnBalance, _rBtnReset;
        private GameObject _rWarnBox;

        public static BPNPStudioWindow Create(Transform canvasRoot)
        {
            var go = BPNPVectorResources.CreateUIObject("BPNPStudioWindow", canvasRoot);
            var w = go.AddComponent<BPNPStudioWindow>();
            w.Initialize();
            go.SetActive(false);
            return w;
        }

        private void Initialize()
        {
            _rootRt = GetComponent<RectTransform>();
            BPNPVectorResources.SetTopLeft(_rootRt, 290f, 88f, WindowWidth, WindowHeight);

            _frameBg = BPNPVectorResources.CreatePanel("Frame", transform,
                BPNPVectorResources.PanelBg, BPNPVectorResources.LineStrong, 1f, raycast: true);
            BPNPVectorResources.Stretch(_frameBg.rectTransform);

            BuildHeader();
            BuildTabBar();
            BuildWeldTab();
            BuildOptimizerTab();
            BuildClusterTab();
            BuildRcsTab();
            BuildFooter();

            SetActiveTabVisual(BPNPStudioTab.Weld);
        }

        #region Header, Tab Bar & Footer

        private void BuildHeader()
        {
            var hdr = BPNPVectorResources.CreatePanel("Header", transform,
                BPNPVectorResources.Surface1, BPNPVectorResources.Line, 1f, raycast: true);
            hdr.BorderTop = hdr.BorderLeft = hdr.BorderRight = false;
            BPNPVectorResources.SetTopLeft(hdr.rectTransform, 0f, 0f, WindowWidth, HeaderH);

            var drag = hdr.gameObject.AddComponent<HeaderDragHandler>();
            drag.Owner = this;

            var title = BPNPVectorResources.CreateText("Title", hdr.transform, "BPNP", 8.8f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(title.rectTransform, 10f, 5f, 44f, 16f);

            var sep = BPNPVectorResources.CreatePanel("Sep", hdr.transform, BPNPVectorResources.Line, Color.clear, 0f);
            BPNPVectorResources.SetTopLeft(sep.rectTransform, 58f, 6f, 1f, 14f);

            _hdrStatsLbl = BPNPVectorResources.CreateText("Stats", hdr.transform, "PARTS 0", 7.4f,
                BPNPVectorResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_hdrStatsLbl.rectTransform, 66f, 5f, 322f, 16f);

            BPNPVectorResources.CreateGlyphButton("Close", hdr.transform, BPNPVectorGlyph.CloseX,
                () => OnCloseRequested?.Invoke(), out RectTransform closeRt, BPNPButtonTone.Ghost, 1.5f);
            BPNPVectorResources.SetTopLeft(closeRt, WindowWidth - 24f, 3f, 20f, 20f);
        }

        private void BuildTabBar()
        {
            var bar = BPNPVectorResources.CreatePanel("TabBar", transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f, raycast: false);
            bar.BorderTop = bar.BorderLeft = bar.BorderRight = false;
            BPNPVectorResources.SetTopLeft(bar.rectTransform, 0f, HeaderH, WindowWidth, TabBarH);

            string[] names = { "WELD", "OPT", "CLUSTER", "RCS" };
            float tabW = 99f;
            for (int i = 0; i < 4; i++)
            {
                BPNPStudioTab tab = (BPNPStudioTab)i;
                _tabBtns[i] = BPNPVectorResources.CreateButton("Tab_" + names[i], bar.transform, names[i], 7.4f,
                    () => OnTabSelected?.Invoke(tab), out RectTransform rt, out _tabLbls[i], BPNPButtonTone.Default);
                BPNPVectorResources.SetTopLeft(rt, 6f + i * (tabW + 4f), 3f, tabW, 20f);
            }
        }

        private void BuildFooter()
        {
            var ftr = BPNPVectorResources.CreatePanel("Footer", transform,
                BPNPVectorResources.Surface1, BPNPVectorResources.Line, 1f, raycast: false);
            ftr.BorderBottom = ftr.BorderLeft = ftr.BorderRight = false;
            BPNPVectorResources.SetTopLeft(ftr.rectTransform, 0f, WindowHeight - FooterH, WindowWidth, FooterH);

            _footerDot = BPNPVectorResources.CreatePanel("Dot", ftr.transform, Color.clear, Color.clear, 0f);
            _footerDot.Glyph = BPNPVectorGlyph.Dot;
            _footerDot.GlyphColor = BPNPVectorResources.FgDim;
            BPNPVectorResources.SetTopLeft(_footerDot.rectTransform, 8f, 8f, 8f, 8f);

            _footerStatusLbl = BPNPVectorResources.CreateText("Status", ftr.transform, string.Empty, 7.0f,
                BPNPVectorResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_footerStatusLbl.rectTransform, 20f, 4f, 344f, 16f);

            var keyHint = BPNPVectorResources.CreateText("Key", ftr.transform, "ALT+W", 6.6f,
                BPNPVectorResources.FgDim, TextAlignmentOptions.Right, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(keyHint.rectTransform, WindowWidth - 52f, 4f, 44f, 16f);
        }

        private GameObject CreateTabPage(string name, int index)
        {
            var go = BPNPVectorResources.CreateUIObject(name, transform);
            BPNPVectorResources.SetTopLeft(go.GetComponent<RectTransform>(), 0f, ContentY, WindowWidth, ContentH);
            _tabPages[index] = go;
            return go;
        }

        #endregion

        #region Tab 1: Part Weld

        private void BuildWeldTab()
        {
            var page = CreateTabPage("TabWeld", (int)BPNPStudioTab.Weld);

            // Top action strip (y=8, h=24)
            _btnPick = BPNPVectorResources.CreateButton("BtnPick", page.transform, "PICK: ON", 7.4f,
                () => OnTogglePickMode?.Invoke(), out RectTransform rPick, out _lblPick, BPNPButtonTone.Accent);
            BPNPVectorResources.SetTopLeft(rPick, 8f, 8f, 104f, 24f);

            _btnAutoSym = BPNPVectorResources.CreateButton("BtnSym", page.transform, "AUTO-SYM", 7.4f,
                () => OnToggleAutoSym?.Invoke(), out RectTransform rSym, out _, BPNPButtonTone.Accent);
            BPNPVectorResources.SetTopLeft(rSym, 116f, 8f, 96f, 24f);

            _btnSafe = BPNPVectorResources.CreateButton("BtnSafe", page.transform, "+ SAFE TREE", 7.4f,
                () => OnSelectConnectedSafe?.Invoke(), out RectTransform rSafe, out _, BPNPButtonTone.Default);
            BPNPVectorResources.SetTopLeft(rSafe, 216f, 8f, 116f, 24f);

            _btnClear = BPNPVectorResources.CreateButton("BtnClear", page.transform, "CLEAR", 7.4f,
                () => OnClearSelection?.Invoke(), out RectTransform rClr, out _, BPNPButtonTone.Default);
            BPNPVectorResources.SetTopLeft(rClr, 336f, 8f, 76f, 24f);

            // Primary Selection Inspection Well (y=38, h=156)
            var well = BPNPVectorResources.CreatePanel("SelWell", page.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(well.rectTransform, 8f, 38f, InnerW, 156f);

            // 3 Metric cells (y=6..44)
            CreateMetricCell(well.transform, "SELECTED", 8f, 6f, 124f, out _wSelVal);
            CreateVerticalHairline(well.transform, 136f, 8f, 34f);
            CreateMetricCell(well.transform, "DRY / WET MASS", 142f, 6f, 148f, out _wMassVal);
            CreateVerticalHairline(well.transform, 294f, 8f, 34f);
            CreateMetricCell(well.transform, "BRANCHES", 300f, 6f, 96f, out _wSymVal);

            CreateHorizontalHairline(well.transform, 8f, 48f, InnerW - 16f);

            // Anchor row (y=54..74)
            _wAnchorDot = BPNPVectorResources.CreatePanel("ADot", well.transform, Color.clear, Color.clear, 0f);
            _wAnchorDot.Glyph = BPNPVectorGlyph.Dot;
            _wAnchorDot.GlyphColor = BPNPVectorResources.FgDim;
            BPNPVectorResources.SetTopLeft(_wAnchorDot.rectTransform, 8f, 60f, 8f, 8f);

            var aKey = BPNPVectorResources.CreateText("AKey", well.transform, "ANCHOR", 6.6f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(aKey.rectTransform, 20f, 56f, 52f, 16f);

            _wAnchorLbl = BPNPVectorResources.CreateText("AVal", well.transform, "—", 7.8f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_wAnchorLbl.rectTransform, 74f, 56f, 224f, 16f);

            _wAnchorBadge = BPNPVectorResources.CreateText("ABdg", well.transform, string.Empty, 6.8f,
                BPNPVectorResources.Accent, TextAlignmentOptions.Right, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(_wAnchorBadge.rectTransform, 300f, 56f, 96f, 16f);

            // Active subsystem summary line (y=76..94)
            _wSubsysLbl = BPNPVectorResources.CreateText("Subsys", well.transform, string.Empty, 6.8f,
                BPNPVectorResources.Accent, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_wSubsysLbl.rectTransform, 8f, 76f, InnerW - 16f, 16f);

            CreateHorizontalHairline(well.transform, 8f, 96f, InnerW - 16f);

            // Validation message (y=102..148)
            _wValidLbl = BPNPVectorResources.CreateText("Valid", well.transform, string.Empty, 7.6f,
                BPNPVectorResources.Fg2, TextAlignmentOptions.TopLeft, FontStyles.Normal, useEllipsis: true, wordWrap: true);
            BPNPVectorResources.SetTopLeft(_wValidLbl.rectTransform, 8f, 102f, InnerW - 16f, 48f);

            // Live Hover Inspector (y=200, h=62)
            var hov = BPNPVectorResources.CreatePanel("HoverWell", page.transform,
                BPNPVectorResources.Surface1, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(hov.rectTransform, 8f, 200f, InnerW, 62f);

            _wHoverTitle = BPNPVectorResources.CreateText("HTitle", hov.transform, string.Empty, 7.8f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_wHoverTitle.rectTransform, 8f, 7f, 276f, 16f);

            _wHoverBadge = BPNPVectorResources.CreateText("HBdg", hov.transform, string.Empty, 6.8f,
                BPNPVectorResources.Ok, TextAlignmentOptions.Right, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(_wHoverBadge.rectTransform, 286f, 7f, 110f, 16f);

            _wHoverDetail = BPNPVectorResources.CreateText("HDet", hov.transform, string.Empty, 7.2f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.TopLeft, FontStyles.Normal, useEllipsis: true, wordWrap: true);
            BPNPVectorResources.SetTopLeft(_wHoverDetail.rectTransform, 8f, 26f, InnerW - 16f, 32f);

            // Context Unweld Bar (y=270, h=46 — auto-hides when no welded part clicked!)
            var uw = BPNPVectorResources.CreatePanel("UnweldBar", page.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Normal, 1f);
            BPNPVectorResources.SetTopLeft(uw.rectTransform, 8f, 270f, InnerW, 46f);
            _wUnweldRow = uw.gameObject;

            var uwKey = BPNPVectorResources.CreateText("UwK", uw.transform, "WELDED ASSEMBLY", 6.4f,
                BPNPVectorResources.Normal, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(uwKey.rectTransform, 8f, 6f, 250f, 13f);

            _wUnweldLbl = BPNPVectorResources.CreateText("UwV", uw.transform, string.Empty, 7.8f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_wUnweldLbl.rectTransform, 8f, 21f, 250f, 18f);

            _btnUnweld = BPNPVectorResources.CreateButton("BtnUnweld", uw.transform, "UNWELD", 7.4f,
                () => OnExecuteUnweld?.Invoke(), out RectTransform rUw, out _, BPNPButtonTone.Amber);
            BPNPVectorResources.SetTopLeft(rUw, InnerW - 134f, 10f, 126f, 26f);
            _wUnweldRow.SetActive(false);

            // Dominant Bottom Primary CTA (y=338, h=34)
            _btnWeldCommit = BPNPVectorResources.CreateButton("BtnWeld", page.transform, "SELECT CONNECTED PARTS", 8.2f,
                () => OnExecuteWeld?.Invoke(), out RectTransform rCommit, out _lblWeldCommit, BPNPButtonTone.Disabled);
            BPNPVectorResources.SetTopLeft(rCommit, 8f, ContentH - 42f, InnerW, 34f);
        }

        #endregion

        #region Tab 2: Craft Optimizer

        private void BuildOptimizerTab()
        {
            var page = CreateTabPage("TabOpt", (int)BPNPStudioTab.Optimizer);

            // 1. Audit Table Well (y=8, h=132)
            var audit = BPNPVectorResources.CreatePanel("AuditWell", page.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(audit.rectTransform, 8f, 8f, InnerW, 132f);

            // Row 0: Weld Islands
            CreateAuditRowLabel(audit.transform, "WELD ISLANDS", 6f, out _oWeldVal);
            _oBtnPickChain = BPNPVectorResources.CreateButton("OPick", audit.transform, "PICK", 6.8f,
                () => OnPickLargestChain?.Invoke(), out RectTransform rPickCh, out _oLblPickChain);
            BPNPVectorResources.SetTopLeft(rPickCh, InnerW - 114f, 5f, 106f, 20f);
            CreateHorizontalHairline(audit.transform, 8f, 29f, InnerW - 16f);

            // Row 1: RCS Absorb
            CreateAuditRowLabel(audit.transform, "RCS ABSORB", 32f, out _oRcsVal);
            _oBtnShowRcs = BPNPVectorResources.CreateButton("OShowRcs", audit.transform, "SHOW", 6.8f,
                () => OnToggleOptHighlight?.Invoke(BPNPOptHighlightKind.AbsorbableRcs), out RectTransform rSRcs, out _oLblShowRcs);
            BPNPVectorResources.SetTopLeft(rSRcs, InnerW - 114f, 31f, 44f, 20f);
            _oBtnAbsorbRcs = BPNPVectorResources.CreateButton("OAbsRcs", audit.transform, "ABSORB", 6.8f,
                () => OnAbsorbAllRcs?.Invoke(), out RectTransform rARcs, out _);
            BPNPVectorResources.SetTopLeft(rARcs, InnerW - 66f, 31f, 58f, 20f);
            CreateHorizontalHairline(audit.transform, 8f, 55f, InnerW - 16f);

            // Row 2: Leaf Merge
            CreateAuditRowLabel(audit.transform, "LEAF MERGE", 58f, out _oMergeVal);
            _oBtnShowMerge = BPNPVectorResources.CreateButton("OShowMrg", audit.transform, "SHOW", 6.8f,
                () => OnToggleOptHighlight?.Invoke(BPNPOptHighlightKind.Mergeable), out RectTransform rSMrg, out _oLblShowMerge);
            BPNPVectorResources.SetTopLeft(rSMrg, InnerW - 114f, 57f, 44f, 20f);
            _oBtnMerge = BPNPVectorResources.CreateButton("OMrg", audit.transform, "MERGE", 6.8f,
                () => OnMergeAllLeaves?.Invoke(), out RectTransform rMrg, out _);
            BPNPVectorResources.SetTopLeft(rMrg, InnerW - 66f, 57f, 58f, 20f);
            CreateHorizontalHairline(audit.transform, 8f, 81f, InnerW - 16f);

            // Row 3: Struts
            CreateAuditRowLabel(audit.transform, "STRUTS", 84f, out _oStrutVal);
            _oBtnShowStruts = BPNPVectorResources.CreateButton("OShowStr", audit.transform, "SHOW", 6.8f,
                () => OnToggleOptHighlight?.Invoke(BPNPOptHighlightKind.Struts), out RectTransform rSStr, out _oLblShowStruts);
            BPNPVectorResources.SetTopLeft(rSStr, InnerW - 114f, 83f, 44f, 20f);
            _oBtnConvertStruts = BPNPVectorResources.CreateButton("OCnvStr", audit.transform, "CONVERT", 6.8f,
                () => OnConvertAllStruts?.Invoke(), out RectTransform rCStr, out _);
            BPNPVectorResources.SetTopLeft(rCStr, InnerW - 66f, 83f, 58f, 20f);

            // Row 4 (auto-hide): RCS Symmetry Hint
            _oRcsSymRow = BPNPVectorResources.CreateUIObject("RcsSymRow", audit.transform);
            BPNPVectorResources.SetTopLeft(_oRcsSymRow.GetComponent<RectTransform>(), 0f, 106f, InnerW, 24f);
            CreateHorizontalHairline(_oRcsSymRow.transform, 8f, 0f, InnerW - 16f);
            CreateAuditRowLabel(_oRcsSymRow.transform, "RCS SYM", 3f, out _oRcsSymVal);
            _oBtnShowRcsSym = BPNPVectorResources.CreateButton("OShowSym", _oRcsSymRow.transform, "SHOW", 6.8f,
                () => OnToggleOptHighlight?.Invoke(BPNPOptHighlightKind.RcsSymmetry), out RectTransform rSSym, out _oLblShowRcsSym);
            BPNPVectorResources.SetTopLeft(rSSym, InnerW - 114f, 2f, 106f, 20f);
            _oRcsSymRow.SetActive(false);

            // 2. Scope Toggles (y=146, h=22)
            float scW = 132f;
            _oScopeWelds = BPNPVectorResources.CreateButton("ScWeld", page.transform, "WELDS", 7.0f,
                () => EmitOptScope(toggleWelds: true), out RectTransform rScW, out _);
            BPNPVectorResources.SetTopLeft(rScW, 8f, 146f, scW, 22f);

            _oScopeRcs = BPNPVectorResources.CreateButton("ScRcs", page.transform, "RCS ABSORB", 7.0f,
                () => EmitOptScope(toggleRcs: true), out RectTransform rScR, out _);
            BPNPVectorResources.SetTopLeft(rScR, 8f + scW + 4f, 146f, scW, 22f);

            _oScopeStruts = BPNPVectorResources.CreateButton("ScStr", page.transform, "STRUTS", 7.0f,
                () => EmitOptScope(toggleStruts: true), out RectTransform rScS, out _);
            BPNPVectorResources.SetTopLeft(rScS, 8f + (scW + 4f) * 2f, 146f, scW, 22f);

            // 3. Plan Readout + Preview + Dominant Auto-Compact CTA (y=174..230)
            _oPlanLbl = BPNPVectorResources.CreateText("Plan", page.transform, string.Empty, 7.6f,
                BPNPVectorResources.Ok, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(_oPlanLbl.rectTransform, 8f, 174f, InnerW, 18f);

            _oBtnPreview = BPNPVectorResources.CreateButton("OPrev", page.transform, "PREVIEW 3D", 7.4f,
                () => OnToggleOptHighlight?.Invoke(BPNPOptHighlightKind.AutoCompactPreview), out RectTransform rPrev, out _oLblPreview);
            BPNPVectorResources.SetTopLeft(rPrev, 8f, 196f, 110f, 32f);

            _oBtnCompact = BPNPVectorResources.CreateButton("OComp", page.transform, "AUTO-COMPACT SHIP", 8.0f,
                () => OnRunAutoCompact?.Invoke(), out RectTransform rComp, out _oLblCompact, BPNPButtonTone.PrimarySolid);
            BPNPVectorResources.SetTopLeft(rComp, 122f, 196f, InnerW - 114f, 32f);

            // 4. Context Unweld All Bar (y=234, h=24 — auto-hides when 0 welded assemblies)
            _oBtnUnweldAll = BPNPVectorResources.CreateButton("OUwAll", page.transform, "UNWELD ALL ASSEMBLIES", 7.2f,
                () => OnRunUnweldAll?.Invoke(), out RectTransform rUwAll, out _oLblUnweldAll, BPNPButtonTone.Amber);
            BPNPVectorResources.SetTopLeft(rUwAll, 8f, 234f, InnerW, 24f);
            _oUnweldAllGo = rUwAll.gameObject;
            _oUnweldAllGo.SetActive(false);

            // 5. Transparent Pre-Launch Compiler Well (y=276, h=96 — pinned cleanly to bottom)
            var pre = BPNPVectorResources.CreatePanel("PreLaunch", page.transform,
                BPNPVectorResources.Surface1, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(pre.rectTransform, 8f, ContentH - 104f, InnerW, 96f);
            _oPreLaunchBox = pre.gameObject;

            var preHdr = BPNPVectorResources.CreateText("PreH", pre.transform, "PRE-LAUNCH COMPILER", 7.0f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(preHdr.rectTransform, 8f, 6f, 200f, 15f);

            var preNote = BPNPVectorResources.CreateText("PreN", pre.transform, "VAB STAYS EDITABLE", 6.6f,
                BPNPVectorResources.FgDim, TextAlignmentOptions.Right, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(preNote.rectTransform, 210f, 6f, InnerW - 218f, 15f);

            float pW = 126f;
            _oPreRcs = BPNPVectorResources.CreateButton("PreRcs", pre.transform, "LAUNCH RCS", 7.0f,
                () => EmitPreLaunch(toggleRcs: true), out RectTransform rPR, out _);
            BPNPVectorResources.SetTopLeft(rPR, 8f, 25f, pW, 24f);

            _oPreFull = BPNPVectorResources.CreateButton("PreFull", pre.transform, "FULL COMPACT", 7.0f,
                () => EmitPreLaunch(toggleFull: true), out RectTransform rPF, out _);
            BPNPVectorResources.SetTopLeft(rPF, 8f + pW + 5f, 25f, pW, 24f);

            _oPreSplit = BPNPVectorResources.CreateButton("PreSplit", pre.transform, "FORE/AFT SPLIT", 7.0f,
                () => EmitPreLaunch(toggleSplit: true), out RectTransform rPS, out _);
            BPNPVectorResources.SetTopLeft(rPS, 8f + (pW + 5f) * 2f, 25f, pW, 24f);

            _oPreStatusLbl = BPNPVectorResources.CreateText("PreSt", pre.transform, string.Empty, 7.2f,
                BPNPVectorResources.Fg2, TextAlignmentOptions.TopLeft, FontStyles.Normal, useEllipsis: true, wordWrap: true);
            BPNPVectorResources.SetTopLeft(_oPreStatusLbl.rectTransform, 8f, 55f, InnerW - 16f, 34f);
        }

        private void EmitOptScope(bool toggleWelds = false, bool toggleRcs = false, bool toggleStruts = false)
        {
            if (_lastState == null) return;
            OnOptScopeChanged?.Invoke(
                toggleWelds ? !_lastState.OptIncludeWelds : _lastState.OptIncludeWelds,
                toggleRcs ? !_lastState.OptIncludeRcsAbsorb : _lastState.OptIncludeRcsAbsorb,
                toggleStruts ? !_lastState.OptIncludeStruts : _lastState.OptIncludeStruts);
        }

        private void EmitPreLaunch(bool toggleRcs = false, bool toggleFull = false, bool toggleSplit = false)
        {
            if (_lastState == null) return;
            OnPreLaunchChanged?.Invoke(
                toggleRcs ? !_lastState.PreLaunchRcs : _lastState.PreLaunchRcs,
                toggleFull ? !_lastState.PreLaunchFullCompact : _lastState.PreLaunchFullCompact,
                toggleSplit ? !_lastState.PreLaunchZoneSplit : _lastState.PreLaunchZoneSplit);
        }

        #endregion

        #region Tab 3: Cluster Studio

        private void BuildClusterTab()
        {
            var page = CreateTabPage("TabCluster", (int)BPNPStudioTab.Cluster);

            // Empty state well
            var empty = BPNPVectorResources.CreatePanel("ClEmpty", page.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(empty.rectTransform, 8f, 120f, InnerW, 64f);
            var eLbl = BPNPVectorResources.CreateText("ELbl", empty.transform,
                "NO CLUSTER-CAPABLE STACK ENGINES ON CRAFT", 7.8f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Center, FontStyles.Bold);
            BPNPVectorResources.Stretch(eLbl.rectTransform, 8f, 8f, 8f, 8f);
            _cEmptyBox = empty.gameObject;

            // Active state container
            _cActiveBox = BPNPVectorResources.CreateUIObject("ClActive", page.transform);
            BPNPVectorResources.Stretch(_cActiveBox.GetComponent<RectTransform>());

            // 1. Engine Selector Bar (y=8, h=24)
            _cBtnPrev = BPNPVectorResources.CreateGlyphButton("EPrev", _cActiveBox.transform, BPNPVectorGlyph.ChevronLeft,
                () => OnCycleEngine?.Invoke(-1), out RectTransform rPrev);
            BPNPVectorResources.SetTopLeft(rPrev, 8f, 8f, 26f, 24f);

            var engWell = BPNPVectorResources.CreatePanel("EngWell", _cActiveBox.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(engWell.rectTransform, 38f, 8f, 344f, 24f);
            _cEngineLbl = BPNPVectorResources.CreateText("ELbl", engWell.transform, "—", 7.8f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Center, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.Stretch(_cEngineLbl.rectTransform, 6f, 0f, 6f, 0f);

            _cBtnNext = BPNPVectorResources.CreateGlyphButton("ENext", _cActiveBox.transform, BPNPVectorGlyph.ChevronRight,
                () => OnCycleEngine?.Invoke(+1), out RectTransform rNext);
            BPNPVectorResources.SetTopLeft(rNext, 386f, 8f, 26f, 24f);

            // 2. Hero Blueprint + Metrics/Auto-Fit (y=38, h=124)
            var bpGo = BPNPVectorResources.CreateUIObject("Blueprint", _cActiveBox.transform);
            BPNPVectorResources.SetTopLeft(bpGo.GetComponent<RectTransform>(), 8f, 38f, 124f, 124f);
            _cBlueprint = bpGo.AddComponent<BPNPClusterBlueprintGraphic>();
            _cBlueprint.raycastTarget = false;

            var clMet = BPNPVectorResources.CreatePanel("ClMet", _cActiveBox.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(clMet.rectTransform, 140f, 38f, 272f, 62f);

            CreateMetricCell(clMet.transform, "TOTAL", 8f, 4f, 66f, out _cTotVal);
            CreateVerticalHairline(clMet.transform, 78f, 6f, 32f);
            CreateMetricCell(clMet.transform, "SPAN", 84f, 4f, 86f, out _cSpanVal);
            CreateVerticalHairline(clMet.transform, 174f, 6f, 32f);
            CreateMetricCell(clMet.transform, "PARENT", 180f, 4f, 84f, out _cParentVal);
            CreateHorizontalHairline(clMet.transform, 8f, 40f, 256f);

            _cClearanceLbl = BPNPVectorResources.CreateText("Clr", clMet.transform, string.Empty, 7.0f,
                BPNPVectorResources.Ok, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(_cClearanceLbl.rectTransform, 8f, 44f, 256f, 14f);

            _cBtnAutoFit = BPNPVectorResources.CreateButton("AutoFit", _cActiveBox.transform, "AUTO-FIT PARENT", 7.6f,
                () => OnAutoFitParent?.Invoke(), out RectTransform rFit, out _, BPNPButtonTone.PrimarySolid);
            BPNPVectorResources.SetTopLeft(rFit, 140f, 106f, 272f, 26f);

            _cBtnOrient = BPNPVectorResources.CreateButton("Orient", _cActiveBox.transform, "ORIENT: RADIAL", 7.2f,
                () => OnToggleRadialYaw?.Invoke(), out RectTransform rOri, out _cBtnOrientLbl, BPNPButtonTone.Accent);
            BPNPVectorResources.SetTopLeft(rOri, 140f, 136f, 272f, 24f);

            // 3. 6-Category Strip (y=168, h=22)
            string[] cats = { "BASIC", "INLINE", "GRID", "RING", "HEAVY", "CUSTOM" };
            float catW = 64f;
            for (int i = 0; i < 6; i++)
            {
                BPNPPresetCategory cat = (BPNPPresetCategory)i;
                _cCatBtns[i] = BPNPVectorResources.CreateButton("Cat_" + cats[i], _cActiveBox.transform, cats[i], 6.8f,
                    () => OnCategorySelected?.Invoke(cat), out RectTransform rCat, out _);
                BPNPVectorResources.SetTopLeft(rCat, 8f + i * (catW + 4f), 168f, catW, 22f);
            }

            // 4. Preset Grid (with 3 px overlay scrollbar!) / Custom Ring Steppers (y=194, h=76)
            var presetWell = BPNPVectorResources.CreatePanel("PresetWell", _cActiveBox.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(presetWell.rectTransform, 8f, 194f, InnerW, 76f);

            var scroll = BPNPVectorResources.CreateOverlayScrollRect("PresetScroll", presetWell.transform,
                InnerW - 2f, 74f, out _, out _cPresetContentRt, out _);
            BPNPVectorResources.SetTopLeft(scroll.GetComponent<RectTransform>(), 1f, 1f, InnerW - 2f, 74f);
            _cPresetScrollGo = scroll.gameObject;

            _cCustomBoxGo = BPNPVectorResources.CreateUIObject("CustomRings", presetWell.transform);
            BPNPVectorResources.Stretch(_cCustomBoxGo.GetComponent<RectTransform>(), 8f, 4f, 8f, 4f);
            string[] ringLabels = { "CENTER RING (0–6)", "INNER RING (0–16)", "OUTER RING (0–28)" };
            for (int r = 0; r < 3; r++)
            {
                int ringIdx = r;
                float ry = r * 23f;
                var lbl = BPNPVectorResources.CreateText("CR_" + r, _cCustomBoxGo.transform, ringLabels[r], 7.2f,
                    BPNPVectorResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold);
                BPNPVectorResources.SetTopLeft(lbl.rectTransform, 0f, ry + 3f, 220f, 16f);

                BPNPVectorResources.CreateButton("CM_" + r, _cCustomBoxGo.transform, "−", 9.0f,
                    () => OnCustomRingDelta?.Invoke(ringIdx, -1), out RectTransform rMinus, out _);
                BPNPVectorResources.SetTopLeft(rMinus, 294f, ry, 28f, 20f);

                _cCustomVals[r] = BPNPVectorResources.CreateText("CV_" + r, _cCustomBoxGo.transform, "0", 8.2f,
                    BPNPVectorResources.Fg, TextAlignmentOptions.Center, FontStyles.Bold);
                BPNPVectorResources.SetTopLeft(_cCustomVals[r].rectTransform, 324f, ry + 1f, 34f, 18f);

                BPNPVectorResources.CreateButton("CP_" + r, _cCustomBoxGo.transform, "+", 9.0f,
                    () => OnCustomRingDelta?.Invoke(ringIdx, +1), out RectTransform rPlus, out _);
                BPNPVectorResources.SetTopLeft(rPlus, 360f, ry, 28f, 20f);
            }
            _cCustomBoxGo.SetActive(false);

            // 5. Per-Ring Scope Bar & 4 Matte Sliders (y=276, h=98)
            _cOffsetsRoot = BPNPVectorResources.CreateUIObject("Offsets", _cActiveBox.transform);
            BPNPVectorResources.SetTopLeft(_cOffsetsRoot.GetComponent<RectTransform>(), 8f, 276f, InnerW, 98f);

            _cScopeBarGo = BPNPVectorResources.CreateUIObject("ScopeBar", _cOffsetsRoot.transform);
            BPNPVectorResources.SetTopLeft(_cScopeBarGo.GetComponent<RectTransform>(), 0f, 0f, InnerW, 22f);
            string[] scIds = { "All", "Center", "Inner", "Outer" };
            string[] scLbls = { "ALL", "C", "I", "O" };
            for (int i = 0; i < 4; i++)
            {
                string sc = scIds[i];
                _cScopeBtns[i] = BPNPVectorResources.CreateButton("RSc_" + sc, _cScopeBarGo.transform, scLbls[i], 7.0f,
                    () => OnRingScopeSelected?.Invoke(sc), out RectTransform rS, out _cScopeLbls[i]);
                BPNPVectorResources.SetTopLeft(rS, i * 85f, 0f, 81f, 20f);
            }
            BPNPVectorResources.CreateButton("RReset", _cScopeBarGo.transform, "RESET", 6.8f,
                () => OnResetRingOffsets?.Invoke(), out RectTransform rRst, out _);
            BPNPVectorResources.SetTopLeft(rRst, InnerW - 58f, 0f, 58f, 20f);

            string[] slLabels = { "SPACING", "ROTATION", "VERT OFF", "NOZZLE SPIN" };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var row = BPNPVectorResources.CreateUIObject("SlRow_" + i, _cOffsetsRoot.transform);
                BPNPVectorResources.SetTopLeft(row.GetComponent<RectTransform>(), 0f, 25f + i * 18f, InnerW, 16f);
                _cSliderRows[i] = row;

                _cSliderNames[i] = BPNPVectorResources.CreateText("Name", row.transform, slLabels[i], 6.8f,
                    BPNPVectorResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold);
                BPNPVectorResources.SetTopLeft(_cSliderNames[i].rectTransform, 0f, 1f, 76f, 14f);

                _cSliders[i] = BPNPVectorResources.CreateSlider("Sl", row.transform, 0f, 1f, 0.5f, v =>
                {
                    if (!_suppressCallbacks) OnClusterSliderChanged?.Invoke(idx, v);
                }, out RectTransform rSl);
                BPNPVectorResources.SetTopLeft(rSl, 80f, 1f, 270f, 14f);

                _cSliderVals[i] = BPNPVectorResources.CreateText("Val", row.transform, "0", 7.2f,
                    BPNPVectorResources.Fg, TextAlignmentOptions.Right, FontStyles.Bold);
                BPNPVectorResources.SetTopLeft(_cSliderVals[i].rectTransform, 354f, 1f, 50f, 14f);
            }
        }

        #endregion

        #region Tab 4: RCS Balancer

        private void BuildRcsTab()
        {
            var page = CreateTabPage("TabRcs", (int)BPNPStudioTab.Rcs);

            // Empty state
            var empty = BPNPVectorResources.CreatePanel("RcsEmpty", page.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(empty.rectTransform, 8f, 120f, InnerW, 64f);
            var eLbl = BPNPVectorResources.CreateText("ELbl", empty.transform,
                "NO ACTIVE RCS MODULES ON CRAFT", 7.8f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Center, FontStyles.Bold);
            BPNPVectorResources.Stretch(eLbl.rectTransform, 8f, 8f, 8f, 8f);
            _rEmptyBox = empty.gameObject;

            // Active state
            _rActiveBox = BPNPVectorResources.CreateUIObject("RcsActive", page.transform);
            BPNPVectorResources.Stretch(_rActiveBox.GetComponent<RectTransform>());

            // 1. Telemetry Well (y=8, h=142)
            var well = BPNPVectorResources.CreatePanel("RcsWell", _rActiveBox.transform,
                BPNPVectorResources.WellBg, BPNPVectorResources.Line, 1f);
            BPNPVectorResources.SetTopLeft(well.rectTransform, 8f, 8f, InnerW, 142f);

            CreateMetricCell(well.transform, "MODS / NOZZLES", 8f, 6f, 120f, out _rModVal);
            CreateVerticalHairline(well.transform, 132f, 8f, 34f);
            CreateMetricCell(well.transform, "WET-DRY CoM", 138f, 6f, 114f, out _rComShiftVal);
            CreateVerticalHairline(well.transform, 256f, 8f, 34f);
            CreateMetricCell(well.transform, "PEAK TORQUE", 262f, 6f, 134f, out _rPeakTauVal);

            CreateHorizontalHairline(well.transform, 8f, 48f, InnerW - 16f);

            CreateMetricCell(well.transform, "X (L/R) FORCE · τ", 8f, 54f, 126f, out _rAxisXVal);
            CreateVerticalHairline(well.transform, 138f, 56f, 34f);
            CreateMetricCell(well.transform, "Y (U/D) FORCE · τ", 144f, 54f, 126f, out _rAxisYVal);
            CreateVerticalHairline(well.transform, 274f, 56f, 34f);
            CreateMetricCell(well.transform, "Z (F/A) FORCE · τ", 280f, 54f, 116f, out _rAxisZVal);

            CreateHorizontalHairline(well.transform, 8f, 98f, InnerW - 16f);

            var authKey = BPNPVectorResources.CreateText("AuthK", well.transform, "AUTHORITY", 6.6f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(authKey.rectTransform, 8f, 112f, 74f, 16f);

            string[] axisNames = { "P", "Y", "R", "X", "Y", "Z" };
            for (int i = 0; i < 6; i++)
            {
                float ax = 88f + i * 48f + (i >= 3 ? 16f : 0f);
                _rAuthBgs[i] = BPNPVectorResources.CreatePanel("Auth_" + i, well.transform,
                    BPNPVectorResources.Surface1, BPNPVectorResources.Line, 1f);
                BPNPVectorResources.SetTopLeft(_rAuthBgs[i].rectTransform, ax, 108f, 42f, 22f);
                _rAuthLbls[i] = BPNPVectorResources.CreateText("AL_" + i, _rAuthBgs[i].transform, axisNames[i], 7.4f,
                    BPNPVectorResources.FgDim, TextAlignmentOptions.Center, FontStyles.Bold);
                BPNPVectorResources.Stretch(_rAuthLbls[i].rectTransform);
            }
            CreateVerticalHairline(well.transform, 238f, 110f, 18f);

            // 2. Target CoM Segmented Strip (y=160, h=26)
            var comLbl = BPNPVectorResources.CreateText("ComK", _rActiveBox.transform, "TARGET CoM", 7.0f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(comLbl.rectTransform, 8f, 165f, 84f, 16f);

            string[] comNames = { "MID 50%", "WET 100%", "DRY 0%" };
            RcsBalanceComMode[] comModes = { RcsBalanceComMode.Mid, RcsBalanceComMode.Wet, RcsBalanceComMode.Dry };
            for (int i = 0; i < 3; i++)
            {
                RcsBalanceComMode m = comModes[i];
                _rComBtns[i] = BPNPVectorResources.CreateButton("Com_" + i, _rActiveBox.transform, comNames[i], 7.2f,
                    () => OnRcsComModeSelected?.Invoke(m), out RectTransform rC, out _);
                BPNPVectorResources.SetTopLeft(rC, 96f + i * 106f, 160f, 102f, 26f);
            }

            // 3. Solver Strategy Toggles (y=194, h=26)
            _rBtnSmartAxes = BPNPVectorResources.CreateButton("RSmart", _rActiveBox.transform, "SMART AXIS TOGGLES", 7.2f,
                () =>
                {
                    if (_lastState != null) OnRcsOptionsChanged?.Invoke(!_lastState.RcsSmartAxes, _lastState.RcsZeroTorque);
                }, out RectTransform rSm, out _);
            BPNPVectorResources.SetTopLeft(rSm, 8f, 194f, 200f, 26f);

            _rBtnZeroTorque = BPNPVectorResources.CreateButton("RZero", _rActiveBox.transform, "ZERO-TORQUE THRUST %", 7.2f,
                () =>
                {
                    if (_lastState != null) OnRcsOptionsChanged?.Invoke(_lastState.RcsSmartAxes, !_lastState.RcsZeroTorque);
                }, out RectTransform rZt, out _);
            BPNPVectorResources.SetTopLeft(rZt, 212f, 194f, 200f, 26f);

            // 4. Context Warning Box (y=230, h=48 — auto-hides unless HasLongHostUnbalanced!)
            var warn = BPNPVectorResources.CreatePanel("RcsWarn", _rActiveBox.transform,
                BPNPVectorResources.AmberFill, BPNPVectorResources.Amber, 1f);
            BPNPVectorResources.SetTopLeft(warn.rectTransform, 8f, 230f, InnerW, 48f);
            var wLbl = BPNPVectorResources.CreateText("WLbl", warn.transform,
                "RCS MODULE SPANS FORE & AFT OF CoM — ENABLE FORE/AFT SPLIT IN OPT BEFORE WELDING OR LAUNCHING.",
                7.0f, BPNPVectorResources.Amber, TextAlignmentOptions.Left, FontStyles.Bold, wordWrap: true);
            BPNPVectorResources.Stretch(wLbl.rectTransform, 8f, 6f, 8f, 6f);
            _rWarnBox = warn.gameObject;
            _rWarnBox.SetActive(false);

            // 5. Dominant Bottom Action Row (y=338, h=34)
            _rBtnBalance = BPNPVectorResources.CreateButton("RBal", _rActiveBox.transform, "AUTO-BALANCE RCS", 8.0f,
                () => OnRunRcsAutoBalance?.Invoke(), out RectTransform rBal, out _, BPNPButtonTone.PrimarySolid);
            BPNPVectorResources.SetTopLeft(rBal, 8f, ContentH - 42f, 296f, 34f);

            _rBtnReset = BPNPVectorResources.CreateButton("RRst", _rActiveBox.transform, "RESET 100%", 7.4f,
                () => OnRunRcsReset?.Invoke(), out RectTransform rRst, out _);
            BPNPVectorResources.SetTopLeft(rRst, 308f, ContentH - 42f, 104f, 34f);
        }

        #endregion

        #region Render / Data Binding (Event-Driven)

        public void RenderState(BPNPStudioState s)
        {
            if (s == null) return;
            _lastState = s;

            // Header stats
            if (s.TotalSaved > 0)
            {
                _hdrStatsLbl.text = s.EstDrawCallsSaved > 0
                    ? string.Format(CultureInfo.InvariantCulture, "PARTS {0}  ·  SAVED -{1}  ·  ~{2} DRAWS", s.CurrentParts, s.TotalSaved, s.EstDrawCallsSaved)
                    : string.Format(CultureInfo.InvariantCulture, "PARTS {0}  ·  SAVED -{1}", s.CurrentParts, s.TotalSaved);
                _hdrStatsLbl.color = BPNPVectorResources.Ok;
            }
            else
            {
                _hdrStatsLbl.text = string.Format(CultureInfo.InvariantCulture, "PARTS {0}  ·  NO REDUCTIONS YET", s.CurrentParts);
                _hdrStatsLbl.color = BPNPVectorResources.Fg2;
            }

            // Tab badges & active state
            _tabLbls[0].text = s.SelectedCount > 0 ? ("WELD (" + s.SelectedCount + ")") : "WELD";
            _tabLbls[1].text = s.OptTotalPlanSaved > 0 ? ("OPT (-" + s.OptTotalPlanSaved + ")") : "OPT";
            _tabLbls[2].text = s.EngineCount > 0 ? ("CLUSTER (" + s.EngineCount + ")") : "CLUSTER";
            _tabLbls[3].text = s.RcsReport.ActiveNozzleCount > 0 ? ("RCS (" + s.RcsReport.ActiveNozzleCount + ")") : "RCS";
            SetActiveTabVisual(s.ActiveTab);

            // Render active tab only (plus cheap footer)
            switch (s.ActiveTab)
            {
                case BPNPStudioTab.Weld: RenderWeldTab(s); break;
                case BPNPStudioTab.Optimizer: RenderOptimizerTab(s); break;
                case BPNPStudioTab.Cluster: RenderClusterTab(s); break;
                case BPNPStudioTab.Rcs: RenderRcsTab(s); break;
            }

            // Footer
            if (s.ActiveTab == BPNPStudioTab.Weld && s.SelectionHasError && !string.IsNullOrEmpty(s.ValidationMessage))
                SetFooter(BPNPVectorResources.Danger, s.ValidationMessage, BPNPVectorResources.Danger);
            else if (s.TotalSaved > 0 && !string.IsNullOrEmpty(s.SavingsBreakdown))
                SetFooter(BPNPVectorResources.Ok, s.SavingsBreakdown.ToUpperInvariant(), BPNPVectorResources.Fg2);
            else if (s.OptTotalPlanSaved > 0)
                SetFooter(BPNPVectorResources.Accent, string.Format(CultureInfo.InvariantCulture, "COMPACTABLE: -{0} PARTS AVAILABLE IN OPT", s.OptTotalPlanSaved), BPNPVectorResources.Fg2);
            else
                SetFooter(BPNPVectorResources.FgDim, string.Empty, BPNPVectorResources.FgMuted);
        }

        private void SetActiveTabVisual(BPNPStudioTab active)
        {
            for (int i = 0; i < 4; i++)
            {
                bool isAct = i == (int)active;
                _tabBtns[i].SetTone(isAct ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                if (_tabPages[i].activeSelf != isAct)
                    _tabPages[i].SetActive(isAct);
            }
        }

        private void RenderWeldTab(BPNPStudioState s)
        {
            _lblPick.text = s.PickMode ? "PICK: ON" : "PICK: OFF";
            _btnPick.SetTone(s.PickMode ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _btnAutoSym.SetTone(s.AutoIncludeSym ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _btnSafe.SetTone(BPNPButtonTone.Default, s.SelectedCount > 0);
            _btnClear.SetTone(BPNPButtonTone.Default, s.SelectedCount > 0);

            _wSelVal.text = string.Format(CultureInfo.InvariantCulture, "{0} PART{1}", s.SelectedCount, s.SelectedCount == 1 ? "" : "S");
            _wSelVal.color = s.SelectedCount > 0 ? BPNPVectorResources.Fg : BPNPVectorResources.FgMuted;

            _wMassVal.text = s.SelectedCount > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.00} / {1:0.00} t", s.DryMass, s.TotalMass)
                : "—";
            _wMassVal.color = s.SelectedCount > 0 ? BPNPVectorResources.Fg2 : BPNPVectorResources.FgDim;

            _wSymVal.text = s.SymBranches > 1
                ? string.Format(CultureInfo.InvariantCulture, "{0}x (-{1})", s.SymBranches, s.WeldPotentialSaved)
                : (s.WeldPotentialSaved > 0 ? string.Format(CultureInfo.InvariantCulture, "1x (-{0})", s.WeldPotentialSaved) : "1x");
            _wSymVal.color = s.SelectionValid ? BPNPVectorResources.Ok : BPNPVectorResources.Fg2;

            bool hasAnchor = !string.IsNullOrEmpty(s.AnchorTitle);
            Color dotCol = hasAnchor ? BPNPVectorResources.Accent : BPNPVectorResources.FgDim;
            if (_wAnchorDot.GlyphColor != dotCol) { _wAnchorDot.GlyphColor = dotCol; _wAnchorDot.SetVerticesDirty(); }
            _wAnchorLbl.text = hasAnchor ? s.AnchorTitle : "—";
            _wAnchorLbl.color = hasAnchor ? BPNPVectorResources.Fg : BPNPVectorResources.FgDim;
            _wAnchorBadge.text = s.AnchorKindBadge ?? string.Empty;

            _wSubsysLbl.text = s.SubsystemTags ?? string.Empty;
            _wValidLbl.text = s.ValidationMessage ?? string.Empty;
            _wValidLbl.color = s.SelectionValid
                ? BPNPVectorResources.Ok
                : (s.SelectionHasError ? BPNPVectorResources.Danger : BPNPVectorResources.Fg2);

            // Hover inspector
            if (s.HasHover)
            {
                _wHoverTitle.text = s.HoverTitle;
                _wHoverTitle.color = BPNPVectorResources.Fg;
                _wHoverBadge.text = s.HoverBadge;
                switch (s.HoverSeverity)
                {
                    case 0: _wHoverBadge.color = BPNPVectorResources.Ok; break;
                    case 1: _wHoverBadge.color = BPNPVectorResources.Accent; break;
                    case 2: _wHoverBadge.color = BPNPVectorResources.Normal; break;
                    default: _wHoverBadge.color = BPNPVectorResources.Danger; break;
                }
                _wHoverDetail.text = s.HoverDetail;
                _wHoverDetail.color = s.HoverSeverity == 3 ? BPNPVectorResources.Danger : BPNPVectorResources.Fg2;
            }
            else
            {
                _wHoverTitle.text = s.PickMode ? "HOVER PART TO INSPECT" : "PICK MODE PAUSED";
                _wHoverTitle.color = BPNPVectorResources.FgMuted;
                _wHoverBadge.text = string.Empty;
                _wHoverDetail.text = "Cyan = Anchor · Green = Absorbed · Magenta = Welded";
                _wHoverDetail.color = BPNPVectorResources.FgDim;
            }

            // Context unweld bar
            _wUnweldRow.SetActive(s.HasUnweldTarget);
            if (s.HasUnweldTarget)
                _wUnweldLbl.text = string.Format(CultureInfo.InvariantCulture, "{0} ({1} parts)", s.UnweldTitle, s.UnweldPartCount);

            // Primary CTA
            if (s.SelectionValid)
            {
                _lblWeldCommit.text = s.SymBranches > 1
                    ? string.Format(CultureInfo.InvariantCulture, "WELD {0} -> 1 (×{1} BRANCHES, -{2} PARTS)", s.SelectedCount, s.SymBranches, s.WeldPotentialSaved)
                    : string.Format(CultureInfo.InvariantCulture, "WELD {0} PARTS -> 1 PART (-{1})", s.SelectedCount, s.WeldPotentialSaved);
                _btnWeldCommit.SetTone(BPNPButtonTone.PrimarySolid, true);
            }
            else
            {
                _lblWeldCommit.text = "WELD SELECTED";
                _btnWeldCommit.SetTone(BPNPButtonTone.Disabled, false);
            }
        }

        private void RenderOptimizerTab(BPNPStudioState s)
        {
            // Row 0: Weld Islands
            _oWeldVal.text = s.OptWeldIslandCount > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} ISL  ·  -{1}", s.OptWeldIslandCount, s.OptWeldSaved)
                : "NONE";
            _oWeldVal.color = s.OptWeldIslandCount > 0 ? BPNPVectorResources.Ok : BPNPVectorResources.FgDim;
            _oLblPickChain.text = s.OptLargestChainSaved > 0
                ? string.Format(CultureInfo.InvariantCulture, "PICK (-{0})", s.OptLargestChainSaved)
                : "PICK";
            _oBtnPickChain.SetTone(BPNPButtonTone.Default, s.OptLargestChainSaved > 0);

            // Row 1: RCS Absorb
            _oRcsVal.text = s.OptAbsorbRcsCount > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} -> 0 ({1} HOST{2})", s.OptAbsorbRcsCount, s.OptAbsorbRcsHosts, s.OptAbsorbRcsHosts == 1 ? "" : "S")
                : "NONE";
            _oRcsVal.color = s.OptAbsorbRcsCount > 0 ? BPNPVectorResources.Ok : BPNPVectorResources.FgDim;
            bool showRcs = s.OptHighlightMode == BPNPOptHighlightKind.AbsorbableRcs;
            _oLblShowRcs.text = showRcs ? "HIDE" : "SHOW";
            _oBtnShowRcs.SetTone(showRcs ? BPNPButtonTone.Accent : BPNPButtonTone.Default, s.OptAbsorbRcsCount > 0);
            _oBtnAbsorbRcs.SetTone(BPNPButtonTone.Default, s.OptAbsorbRcsCount > 0);

            // Row 2: Leaf Merge
            _oMergeVal.text = s.OptMergeSaved > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} GRP  ·  -{1}", s.OptMergeGroupCount, s.OptMergeSaved)
                : "ALL MERGED";
            _oMergeVal.color = s.OptMergeSaved > 0 ? BPNPVectorResources.Ok : BPNPVectorResources.FgDim;
            bool showMrg = s.OptHighlightMode == BPNPOptHighlightKind.Mergeable;
            _oLblShowMerge.text = showMrg ? "HIDE" : "SHOW";
            _oBtnShowMerge.SetTone(showMrg ? BPNPButtonTone.Accent : BPNPButtonTone.Default, s.OptMergeSaved > 0);
            _oBtnMerge.SetTone(BPNPButtonTone.Default, s.OptMergeSaved > 0);

            // Row 3: Struts
            _oStrutVal.text = s.OptStrutCount > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} -> AUTO (-{0})", s.OptStrutCount)
                : "NONE";
            _oStrutVal.color = s.OptStrutCount > 0 ? BPNPVectorResources.Amber : BPNPVectorResources.FgDim;
            bool showStr = s.OptHighlightMode == BPNPOptHighlightKind.Struts;
            _oLblShowStruts.text = showStr ? "HIDE" : "SHOW";
            _oBtnShowStruts.SetTone(showStr ? BPNPButtonTone.Accent : BPNPButtonTone.Default, s.OptStrutCount > 0);
            _oBtnConvertStruts.SetTone(BPNPButtonTone.Default, s.OptStrutCount > 0);

            // Row 4 (auto-hide): RCS Sym
            _oRcsSymRow.SetActive(s.OptRcsSymGroupCount > 0);
            if (s.OptRcsSymGroupCount > 0)
            {
                _oRcsSymVal.text = string.Format(CultureInfo.InvariantCulture, "{0} GRP  ·  -{1} VIA ARRAY", s.OptRcsSymGroupCount, s.OptRcsSymSaved);
                _oRcsSymVal.color = BPNPVectorResources.Fg2;
                bool showSym = s.OptHighlightMode == BPNPOptHighlightKind.RcsSymmetry;
                _oLblShowRcsSym.text = showSym ? "HIDE" : "SHOW";
                _oBtnShowRcsSym.SetTone(showSym ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            }

            // Scope pills
            _oScopeWelds.SetTone(s.OptIncludeWelds ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _oScopeRcs.SetTone(s.OptIncludeRcsAbsorb ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _oScopeStruts.SetTone(s.OptIncludeStruts ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);

            // Plan + Preview + Primary CTA
            if (s.OptTotalPlanSaved > 0 && s.CurrentParts > 0)
            {
                int afterEst = Mathf.Max(1, s.CurrentParts - s.OptTotalPlanSaved);
                float pct = 100f * s.OptTotalPlanSaved / s.CurrentParts;
                _oPlanLbl.text = string.Format(CultureInfo.InvariantCulture, "PLAN: {0} -> ~{1} PARTS (-{2}, -{3:0}%)", s.CurrentParts, afterEst, s.OptTotalPlanSaved, pct);
                _oPlanLbl.color = BPNPVectorResources.Ok;
                _oLblCompact.text = string.Format(CultureInfo.InvariantCulture, "AUTO-COMPACT SHIP (-{0})", s.OptTotalPlanSaved);
                _oBtnCompact.SetTone(BPNPButtonTone.PrimarySolid, true);
            }
            else
            {
                _oPlanLbl.text = "CRAFT ALREADY COMPACT";
                _oPlanLbl.color = BPNPVectorResources.FgMuted;
                _oLblCompact.text = "CRAFT ALREADY COMPACT";
                _oBtnCompact.SetTone(BPNPButtonTone.Disabled, false);
            }

            bool prev3d = s.OptHighlightMode == BPNPOptHighlightKind.AutoCompactPreview;
            _oLblPreview.text = prev3d ? "HIDE 3D" : "PREVIEW 3D";
            _oBtnPreview.SetTone(prev3d ? BPNPButtonTone.Amber : BPNPButtonTone.Default, s.OptTotalPlanSaved > 0);

            // Context Unweld All
            _oUnweldAllGo.SetActive(s.WeldedAssemblyCount > 0);
            if (s.WeldedAssemblyCount > 0)
            {
                _oLblUnweldAll.text = string.Format(CultureInfo.InvariantCulture, "UNWELD ALL ASSEMBLIES ({0} WELDED -> EDITABLE)", s.WeldedAssemblyCount);
                _oBtnUnweldAll.SetTone(BPNPButtonTone.Amber, true);
            }

            // Pre-Launch Compiler
            _oPreLaunchBox.SetActive(s.PreLaunchAvailable);
            if (s.PreLaunchAvailable)
            {
                _oPreRcs.SetTone(s.PreLaunchRcs ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                _oPreFull.SetTone(s.PreLaunchFullCompact ? BPNPButtonTone.Ok : BPNPButtonTone.Default, true);
                _oPreSplit.SetTone(s.PreLaunchZoneSplit ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                _oPreStatusLbl.text = s.PreLaunchStatus ?? string.Empty;
                _oPreStatusLbl.color = s.PreLaunchStatusPositive ? BPNPVectorResources.Ok : BPNPVectorResources.FgMuted;
            }
        }

        private void RenderClusterTab(BPNPStudioState s)
        {
            bool hasEng = s.EngineCount > 0 && s.ActiveEngine != null && s.ActiveEngine.part != null;
            _cEmptyBox.SetActive(!hasEng);
            _cActiveBox.SetActive(hasEng);
            if (!hasEng) return;

            ModuleBPNPEngineCluster ec = s.ActiveEngine;

            _cBtnPrev.SetTone(BPNPButtonTone.Default, s.EngineCount > 1);
            _cBtnNext.SetTone(BPNPButtonTone.Default, s.EngineCount > 1);
            string symTag = s.EngineSymMult > 1 ? string.Format(CultureInfo.InvariantCulture, " [×{0}]", s.EngineSymMult) : string.Empty;
            _cEngineLbl.text = string.Format(CultureInfo.InvariantCulture, "{0}{1}  ·  {2}x", s.EngineTitle, symTag, ec.TotalEngineCount);

            _cBlueprint.SetCluster(ec, s.ParentDiameterMeters);
            _cTotVal.text = ec.TotalEngineCount + "x";
            _cTotVal.color = BPNPVectorResources.Fg;
            _cSpanVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", _cBlueprint.SpanMeters);
            _cSpanVal.color = BPNPVectorResources.Fg2;
            _cParentVal.text = s.ParentDiameterMeters > 0f
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", s.ParentDiameterMeters)
                : "NONE";
            _cParentVal.color = s.ParentDiameterMeters > 0f ? BPNPVectorResources.Fg2 : BPNPVectorResources.FgDim;

            if (_cBlueprint.HasOverlap)
            {
                _cClearanceLbl.text = "NOZZLE OVERLAP DETECTED";
                _cClearanceLbl.color = BPNPVectorResources.Danger;
            }
            else if (s.ParentDiameterMeters > 0f && _cBlueprint.SpanMeters > s.ParentDiameterMeters * 1.02f)
            {
                _cClearanceLbl.text = "CLUSTER WIDER THAN PARENT";
                _cClearanceLbl.color = BPNPVectorResources.Amber;
            }
            else if (ec.TotalEngineCount > 1)
            {
                _cClearanceLbl.text = "CLEARANCE NOMINAL";
                _cClearanceLbl.color = BPNPVectorResources.Ok;
            }
            else
            {
                _cClearanceLbl.text = "SINGLE ENGINE";
                _cClearanceLbl.color = BPNPVectorResources.FgMuted;
            }

            bool canFit = ec.TotalEngineCount > 1 && ec.part.parent != null;
            _cBtnAutoFit.SetTone(canFit ? BPNPButtonTone.PrimarySolid : BPNPButtonTone.Disabled, canFit);

            _cBtnOrient.gameObject.SetActive(ec.TotalEngineCount > 1);
            if (ec.TotalEngineCount > 1)
            {
                _cBtnOrientLbl.text = ec.radialYaw ? "ORIENT: RADIAL" : "ORIENT: UNIFORM";
                _cBtnOrient.SetTone(ec.radialYaw ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            }

            // Category strip
            for (int i = 0; i < 6; i++)
                _cCatBtns[i].SetTone(i == (int)s.ClusterCategory ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);

            // Preset grid vs Custom steppers
            bool isCustom = s.ClusterCategory == BPNPPresetCategory.Custom;
            _cPresetScrollGo.SetActive(!isCustom);
            _cCustomBoxGo.SetActive(isCustom);

            if (isCustom)
            {
                _cCustomVals[0].text = Mathf.RoundToInt(ec.centerRingCount).ToString(CultureInfo.InvariantCulture);
                _cCustomVals[1].text = Mathf.RoundToInt(ec.innerRingCount).ToString(CultureInfo.InvariantCulture);
                _cCustomVals[2].text = Mathf.RoundToInt(ec.outerRingCount).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                RebuildPresetGridIfNeeded(s.ClusterCategory);
                for (int i = 0; i < _cPresetPool.Count; i++)
                {
                    if (!_cPresetPool[i].gameObject.activeSelf) continue;
                    bool act = !ec.customRingMode &&
                               string.Equals(ec.layoutPresetId, _cPresetPoolIds[i], StringComparison.OrdinalIgnoreCase);
                    _cPresetPool[i].SetTone(act ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                }
            }

            // Per-ring offset sliders
            bool showOffsets = ec.TotalEngineCount > 1;
            _cOffsetsRoot.SetActive(showOffsets);
            if (!showOffsets) return;

            int popGroups = (ec.GroupCenterCount > 0 ? 1 : 0) + (ec.GroupInnerCount > 0 ? 1 : 0) + (ec.GroupOuterCount > 0 ? 1 : 0);
            bool showScope = popGroups >= 2;
            _cScopeBarGo.SetActive(showScope);

            string scope = showScope ? (s.ClusterRingScope ?? "All") : "All";
            if (showScope)
            {
                float sx = 0f;
                const float sw = 78f;
                const float sgap = 4f;

                BPNPVectorResources.SetTopLeft(_cScopeBtns[0].GetComponent<RectTransform>(), sx, 0f, sw, 20f);
                _cScopeBtns[0].SetTone(scope == "All" ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                sx += sw + sgap;

                bool hasC = ec.GroupCenterCount > 0;
                _cScopeBtns[1].gameObject.SetActive(hasC);
                if (hasC)
                {
                    BPNPVectorResources.SetTopLeft(_cScopeBtns[1].GetComponent<RectTransform>(), sx, 0f, sw, 20f);
                    _cScopeLbls[1].text = "C (" + ec.GroupCenterCount + ")";
                    _cScopeBtns[1].SetTone(scope == "Center" ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                    sx += sw + sgap;
                }

                bool hasI = ec.GroupInnerCount > 0;
                _cScopeBtns[2].gameObject.SetActive(hasI);
                if (hasI)
                {
                    BPNPVectorResources.SetTopLeft(_cScopeBtns[2].GetComponent<RectTransform>(), sx, 0f, sw, 20f);
                    _cScopeLbls[2].text = "I (" + ec.GroupInnerCount + ")";
                    _cScopeBtns[2].SetTone(scope == "Inner" ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                    sx += sw + sgap;
                }

                bool hasO = ec.GroupOuterCount > 0;
                _cScopeBtns[3].gameObject.SetActive(hasO);
                if (hasO)
                {
                    BPNPVectorResources.SetTopLeft(_cScopeBtns[3].GetComponent<RectTransform>(), sx, 0f, sw, 20f);
                    _cScopeLbls[3].text = "O (" + ec.GroupOuterCount + ")";
                    _cScopeBtns[3].SetTone(scope == "Outer" ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
                }
            }

            _suppressCallbacks = true;
            if (scope == "All")
            {
                BindSlider(0, true,  "SPACING",     ec.spacingMult,    0.65f, 2.50f, "{0:0.00}x");
                BindSlider(1, true,  "CLUSTER ROT", ec.rotationDeg,   -180f,  180f,  "{0:0}°");
                BindSlider(2, true,  "VERT OFF",    ec.verticalOffset,-1.50f, 1.50f, "{0:+0.00;-0.00;0.00}m");
                BindSlider(3, true,  "NOZZLE SPIN", ec.engineSpinDeg, -180f,  180f,  "{0:0}°");
            }
            else if (scope == "Center")
            {
                BindSlider(0, ec.CenterHasRadialSpan, "CENTER RAD",  ec.centerRadiusMult,     0.40f, 2.50f, "{0:0.00}x");
                BindSlider(1, ec.CenterHasRadialSpan, "CENTER ROT",  ec.centerRotationDeg,   -180f,  180f,  "{0:0}°");
                BindSlider(2, true,                   "CENTER VERT", ec.centerVerticalOffset,-1.50f, 1.50f, "{0:+0.00;-0.00;0.00}m");
                BindSlider(3, true,                   "CENTER SPIN", ec.centerNozzleSpinDeg, -180f,  180f,  "{0:0}°");
            }
            else if (scope == "Inner")
            {
                BindSlider(0, true, "INNER RAD",  ec.innerRadiusMult,     0.40f, 2.50f, "{0:0.00}x");
                BindSlider(1, true, "INNER ROT",  ec.innerRotationDeg,   -180f,  180f,  "{0:0}°");
                BindSlider(2, true, "INNER VERT", ec.innerVerticalOffset,-1.50f, 1.50f, "{0:+0.00;-0.00;0.00}m");
                BindSlider(3, true, "INNER SPIN", ec.innerNozzleSpinDeg, -180f,  180f,  "{0:0}°");
            }
            else
            {
                BindSlider(0, true, "OUTER RAD",  ec.outerRadiusMult,     0.40f, 2.50f, "{0:0.00}x");
                BindSlider(1, true, "OUTER ROT",  ec.outerRotationDeg,   -180f,  180f,  "{0:0}°");
                BindSlider(2, true, "OUTER VERT", ec.outerVerticalOffset,-1.50f, 1.50f, "{0:+0.00;-0.00;0.00}m");
                BindSlider(3, true, "OUTER SPIN", ec.outerNozzleSpinDeg, -180f,  180f,  "{0:0}°");
            }
            _suppressCallbacks = false;
        }

        private void BindSlider(int idx, bool visible, string label, float val, float min, float max, string fmt)
        {
            _cSliderRows[idx].SetActive(visible);
            if (!visible) return;
            _cSliderNames[idx].text = label;
            _cSliders[idx].minValue = min;
            _cSliders[idx].maxValue = max;
            _cSliders[idx].value = Mathf.Clamp(val, min, max);
            _cSliderVals[idx].text = string.Format(CultureInfo.InvariantCulture, fmt, val);
        }

        private void RebuildPresetGridIfNeeded(BPNPPresetCategory cat)
        {
            if (_cBuiltCategory == cat) return;
            _cBuiltCategory = cat;

            ClusterLayoutPreset[] all = ClusterLayoutCatalog.Presets;
            int idx = 0;
            const float btnW = 125f;
            const float btnH = 21f;
            const float gapX = 4f;
            const float gapY = 3f;

            for (int i = 0; i < all.Length; i++)
            {
                ClusterLayoutPreset pr = all[i];
                if (!MatchesPresetCategory(pr, cat)) continue;

                while (_cPresetPool.Count <= idx)
                {
                    int poolIdx = _cPresetPool.Count;
                    var btn = BPNPVectorResources.CreateButton("Pr_" + poolIdx, _cPresetContentRt, string.Empty, 6.8f,
                        () =>
                        {
                            if (poolIdx < _cPresetPoolIds.Count)
                                OnPresetClicked?.Invoke(_cPresetPoolIds[poolIdx]);
                        }, out _, out _);
                    _cPresetPool.Add(btn);
                    _cPresetPoolIds.Add(string.Empty);
                }

                BPNPButtonBehavior b = _cPresetPool[idx];
                _cPresetPoolIds[idx] = pr.Id;
                b.Label.text = pr.DisplayName;
                b.gameObject.SetActive(true);

                int col = idx % 3;
                int row = idx / 3;
                BPNPVectorResources.SetTopLeft(b.GetComponent<RectTransform>(),
                    6f + col * (btnW + gapX), 4f + row * (btnH + gapY), btnW, btnH);
                idx++;
            }

            for (int i = idx; i < _cPresetPool.Count; i++)
                _cPresetPool[i].gameObject.SetActive(false);

            int rows = (idx + 2) / 3;
            float contentH = Mathf.Max(74f, 8f + rows * (btnH + gapY));
            _cPresetContentRt.sizeDelta = new Vector2(0f, contentH);
            _cPresetContentRt.anchoredPosition = Vector2.zero;
        }

        internal static bool MatchesPresetCategory(ClusterLayoutPreset p, BPNPPresetCategory cat)
        {
            if (p == null) return false;
            string id = p.Id;
            switch (cat)
            {
                case BPNPPresetCategory.Basic:
                    return id == "Single" || id == "Twin" || id == "Triple" || id == "Quad" || id == "Shuttle_1_2";
                case BPNPPresetCategory.Inline:
                    return id.StartsWith("Inline_", StringComparison.Ordinal) && id.IndexOf('x') < 0;
                case BPNPPresetCategory.Grid:
                    return (id.StartsWith("Inline_", StringComparison.Ordinal) && id.IndexOf('x') >= 0) ||
                           id.StartsWith("Grid_", StringComparison.Ordinal);
                case BPNPPresetCategory.Ring:
                    return id == "Five_1_4" || id == "Six_Ring" || id == "Seven_1_6" || id == "Eight_Ring" ||
                           id == "Nine_1_8" || id == "Nine_1_2_6" || id == "Ten_3_7" || id == "Twelve_3_9" || id == "Thirteen_1_4_8";
                case BPNPPresetCategory.Heavy:
                    return !MatchesPresetCategory(p, BPNPPresetCategory.Basic) &&
                           !MatchesPresetCategory(p, BPNPPresetCategory.Inline) &&
                           !MatchesPresetCategory(p, BPNPPresetCategory.Grid) &&
                           !MatchesPresetCategory(p, BPNPPresetCategory.Ring);
                default:
                    return false;
            }
        }

        private void RenderRcsTab(BPNPStudioState s)
        {
            RcsBalanceReport rep = s.RcsReport;
            bool hasRcs = rep.ModuleCount > 0;
            _rEmptyBox.SetActive(!hasRcs);
            _rActiveBox.SetActive(hasRcs);
            if (!hasRcs) return;

            _rModVal.text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}", rep.ModuleCount, rep.ActiveNozzleCount);
            _rComShiftVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", rep.CoMShiftMeters);

            _rPeakTauVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.00} kN·m", rep.MaxTranslationTorqueKNm);
            _rPeakTauVal.color = rep.MaxTranslationTorqueKNm < 0.15f
                ? BPNPVectorResources.Ok
                : (rep.MaxTranslationTorqueKNm < 1.0f ? BPNPVectorResources.Amber : BPNPVectorResources.Danger);

            _rAxisXVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}kN · {1:0.00}", rep.XForceKN, rep.XTorqueKNm);
            _rAxisYVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}kN · {1:0.00}", rep.YForceKN, rep.YTorqueKNm);
            _rAxisZVal.text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}kN · {1:0.00}", rep.ZForceKN, rep.ZTorqueKNm);

            bool[] auth = { rep.HasPitch, rep.HasYaw, rep.HasRoll, rep.HasX, rep.HasY, rep.HasZ };
            for (int i = 0; i < 6; i++)
            {
                Color fill = auth[i] ? BPNPVectorResources.OkFill : BPNPVectorResources.WellBg;
                Color brd = auth[i] ? BPNPVectorResources.Ok : BPNPVectorResources.LineSoft;
                Color txt = auth[i] ? BPNPVectorResources.Ok : BPNPVectorResources.FgDim;
                if (_rAuthBgs[i].FillColor != fill || _rAuthBgs[i].BorderColor != brd)
                {
                    _rAuthBgs[i].FillColor = fill;
                    _rAuthBgs[i].BorderColor = brd;
                    _rAuthBgs[i].SetVerticesDirty();
                }
                _rAuthLbls[i].color = txt;
            }

            _rComBtns[0].SetTone(s.RcsComMode == RcsBalanceComMode.Mid ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _rComBtns[1].SetTone(s.RcsComMode == RcsBalanceComMode.Wet ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _rComBtns[2].SetTone(s.RcsComMode == RcsBalanceComMode.Dry ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);

            _rBtnSmartAxes.SetTone(s.RcsSmartAxes ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);
            _rBtnZeroTorque.SetTone(s.RcsZeroTorque ? BPNPButtonTone.Accent : BPNPButtonTone.Default, true);

            _rWarnBox.SetActive(rep.HasLongHostUnbalanced);

            bool canRun = s.RcsSmartAxes || s.RcsZeroTorque;
            _rBtnBalance.SetTone(canRun ? BPNPButtonTone.PrimarySolid : BPNPButtonTone.Disabled, canRun);
            _rBtnReset.SetTone(BPNPButtonTone.Default, true);
        }

        private void SetFooter(Color dot, string text, Color textCol)
        {
            if (_footerDot.GlyphColor != dot)
            {
                _footerDot.GlyphColor = dot;
                _footerDot.SetVerticesDirty();
            }
            _footerStatusLbl.text = text;
            _footerStatusLbl.color = textCol;
        }

        #endregion

        #region Show, Hide, Drag & Clamping

        public void Show()
        {
            gameObject.SetActive(true);
            if (!_posInit)
            {
                float x = Mathf.Clamp(290f, 12f, Mathf.Max(12f, Screen.width - WindowWidth - 12f));
                BPNPVectorResources.SetTopLeft(_rootRt, x, 84f, WindowWidth, WindowHeight);
                _posInit = true;
            }
            Clamp();
        }

        public void Hide()
        {
            _pointerInside = false;
            if (gameObject.activeSelf)
                gameObject.SetActive(false);
        }

        internal void DragBy(Vector2 delta)
        {
            _rootRt.anchoredPosition += delta;
            Clamp();
        }

        internal void SetDragBorder(bool dragging)
        {
            _frameBg.BorderColor = dragging ? BPNPVectorResources.Accent : BPNPVectorResources.LineStrong;
            _frameBg.SetVerticesDirty();
        }

        private void Clamp()
        {
            float maxX = Mathf.Max(0f, Screen.width - _rootRt.sizeDelta.x);
            float maxY = Mathf.Max(0f, Screen.height - _rootRt.sizeDelta.y);
            float x = Mathf.Clamp(_rootRt.anchoredPosition.x, 0f, maxX);
            float y = Mathf.Clamp(-_rootRt.anchoredPosition.y, 0f, maxY);
            _rootRt.anchoredPosition = new Vector2(Mathf.Round(x), -Mathf.Round(y));
        }

        public void OnPointerEnter(PointerEventData eventData) => _pointerInside = true;
        public void OnPointerExit(PointerEventData eventData) => _pointerInside = false;
        private void OnDisable() => _pointerInside = false;

        private sealed class HeaderDragHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public BPNPStudioWindow Owner;
            private bool _dragging;

            public void OnBeginDrag(PointerEventData e)
            {
                if (e.pointerCurrentRaycast.gameObject != gameObject) return;
                _dragging = true;
                Owner.SetDragBorder(true);
            }

            public void OnDrag(PointerEventData e)
            {
                if (_dragging) Owner.DragBy(e.delta);
            }

            public void OnEndDrag(PointerEventData e)
            {
                if (_dragging)
                {
                    _dragging = false;
                    Owner.SetDragBorder(false);
                }
            }
        }

        #endregion

        #region Small Layout Builders

        private static void CreateMetricCell(Transform parent, string label, float x, float y, float w, out TextMeshProUGUI valLbl)
        {
            var k = BPNPVectorResources.CreateText("K_" + label, parent, label, 6.2f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(k.rectTransform, x, y, w, 12f);

            valLbl = BPNPVectorResources.CreateText("V_" + label, parent, "—", 8.6f,
                BPNPVectorResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(valLbl.rectTransform, x, y + 14f, w, 20f);
        }

        private static void CreateAuditRowLabel(Transform parent, string key, float y, out TextMeshProUGUI valLbl)
        {
            var k = BPNPVectorResources.CreateText("AK_" + key, parent, key, 6.8f,
                BPNPVectorResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            BPNPVectorResources.SetTopLeft(k.rectTransform, 8f, y, 96f, 18f);

            valLbl = BPNPVectorResources.CreateText("AV_" + key, parent, "—", 7.4f,
                BPNPVectorResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold, useEllipsis: true);
            BPNPVectorResources.SetTopLeft(valLbl.rectTransform, 106f, y, 180f, 18f);
        }

        private static void CreateHorizontalHairline(Transform parent, float x, float y, float w)
        {
            var line = BPNPVectorResources.CreatePanel("HLine", parent, BPNPVectorResources.LineSoft, Color.clear, 0f);
            BPNPVectorResources.SetTopLeft(line.rectTransform, x, y, w, 1f);
        }

        private static void CreateVerticalHairline(Transform parent, float x, float y, float h)
        {
            var line = BPNPVectorResources.CreatePanel("VLine", parent, BPNPVectorResources.LineSoft, Color.clear, 0f);
            BPNPVectorResources.SetTopLeft(line.rectTransform, x, y, 1f, h);
        }

        #endregion
    }
}
