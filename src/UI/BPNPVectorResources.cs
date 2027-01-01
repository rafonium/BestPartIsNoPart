using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BestPartIsNoPart.UI
{
    internal enum BPNPButtonTone
    {
        Default = 0,
        Ghost = 1,
        Accent = 2,
        Ok = 3,
        Amber = 4,
        Danger = 5,
        PrimarySolid = 6,
        Disabled = 7
    }

    /// <summary>
    /// Tactile matte hover/press feedback for pure-vector buttons (0 px layout shift, clear rest vs hover vs press).
    /// </summary>
    internal sealed class BPNPButtonBehavior : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        public BPNPPanelGraphic Bg;
        public TextMeshProUGUI Label;
        public Button Button;

        private BPNPButtonTone _tone = BPNPButtonTone.Default;
        private bool _hovered;
        private bool _pressed;

        public BPNPButtonTone Tone => _tone;

        public void SetTone(BPNPButtonTone tone, bool interactable = true)
        {
            bool changed = _tone != tone || (Button != null && Button.interactable != interactable);
            _tone = tone;
            if (Button != null) Button.interactable = interactable;
            if (!interactable) { _hovered = false; _pressed = false; }
            if (changed) ApplyVisuals();
        }

        public void ForceApplyVisuals() => ApplyVisuals();

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (Button != null && !Button.interactable) return;
            _hovered = true;
            ApplyVisuals();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hovered = false;
            _pressed = false;
            ApplyVisuals();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (Button != null && !Button.interactable) return;
            _pressed = true;
            ApplyVisuals();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _pressed = false;
            ApplyVisuals();
        }

        private void OnDisable()
        {
            _hovered = false;
            _pressed = false;
        }

        private void ApplyVisuals()
        {
            if (Bg == null) return;

            bool enabled = Button == null || Button.interactable;
            BPNPButtonTone eff = enabled ? _tone : BPNPButtonTone.Disabled;

            Color fill, border, text, hi = Color.clear;
            switch (eff)
            {
                case BPNPButtonTone.Ghost:
                    fill = _pressed ? BPNPVectorResources.WellBg : (_hovered ? BPNPVectorResources.Surface2 : Color.clear);
                    border = _hovered ? BPNPVectorResources.Line : Color.clear;
                    text = _hovered ? BPNPVectorResources.Fg : BPNPVectorResources.FgMuted;
                    break;
                case BPNPButtonTone.Accent:
                    fill = _pressed ? BPNPVectorResources.AccentFillPress : (_hovered ? BPNPVectorResources.AccentFillHover : BPNPVectorResources.AccentFill);
                    border = BPNPVectorResources.Accent;
                    text = BPNPVectorResources.Accent;
                    hi = _pressed ? Color.clear : BPNPVectorResources.BevelHi;
                    break;
                case BPNPButtonTone.Ok:
                    fill = _pressed ? BPNPVectorResources.OkFillPress : (_hovered ? BPNPVectorResources.OkFillHover : BPNPVectorResources.OkFill);
                    border = BPNPVectorResources.Ok;
                    text = BPNPVectorResources.Ok;
                    hi = _pressed ? Color.clear : BPNPVectorResources.BevelHi;
                    break;
                case BPNPButtonTone.Amber:
                    fill = _pressed ? BPNPVectorResources.AmberFillPress : (_hovered ? BPNPVectorResources.AmberFillHover : BPNPVectorResources.AmberFill);
                    border = BPNPVectorResources.Amber;
                    text = BPNPVectorResources.Amber;
                    hi = _pressed ? Color.clear : BPNPVectorResources.BevelHi;
                    break;
                case BPNPButtonTone.Danger:
                    fill = _pressed ? BPNPVectorResources.DangerFillPress : (_hovered ? BPNPVectorResources.DangerFillHover : BPNPVectorResources.DangerFill);
                    border = BPNPVectorResources.Danger;
                    text = BPNPVectorResources.Danger;
                    hi = _pressed ? Color.clear : BPNPVectorResources.BevelHi;
                    break;
                case BPNPButtonTone.PrimarySolid:
                    fill = _pressed ? BPNPVectorResources.PrimaryPress : (_hovered ? BPNPVectorResources.PrimaryHover : BPNPVectorResources.PrimaryFill);
                    border = BPNPVectorResources.Accent;
                    text = BPNPVectorResources.PrimaryText;
                    hi = _pressed ? Color.clear : BPNPVectorResources.PrimaryBevel;
                    break;
                case BPNPButtonTone.Disabled:
                    fill = BPNPVectorResources.WellBg;
                    border = BPNPVectorResources.LineSoft;
                    text = BPNPVectorResources.FgDim;
                    break;
                default: // Default raised matte button
                    fill = _pressed ? BPNPVectorResources.WellBg : (_hovered ? BPNPVectorResources.Surface2 : BPNPVectorResources.Surface1);
                    border = _hovered ? BPNPVectorResources.LineStrong : BPNPVectorResources.Line;
                    text = _hovered ? BPNPVectorResources.Fg : BPNPVectorResources.Fg2;
                    hi = _pressed ? Color.clear : BPNPVectorResources.BevelHi;
                    break;
            }

            if (Bg.FillColor != fill || Bg.BorderColor != border || Bg.TopHighlightColor != hi || Bg.GlyphColor != text)
            {
                Bg.FillColor = fill;
                Bg.BorderColor = border;
                Bg.TopHighlightColor = hi;
                Bg.GlyphColor = text;
                Bg.SetVerticesDirty();
            }
            if (Label != null && Label.color != text)
                Label.color = text;
        }
    }

    /// <summary>
    /// Stepped Matte Tactical Aerospace palette &amp; pure-vector uGUI builder helpers for BestPartIsNoPart Studio,
    /// matching VectorHUD's DESIGN_GUIDE.md visual tokens with zero IMGUI and zero external mod dependencies.
    /// </summary>
    internal static class BPNPVectorResources
    {
        // Surface hierarchy (VectorHUD Stepped Matte Tactical Aerospace)
        public static readonly Color PanelBg    = new Color(0.039f, 0.047f, 0.063f, 0.96f); // #0A0C10
        public static readonly Color Surface1   = new Color(0.067f, 0.082f, 0.110f, 1.00f); // #11151C
        public static readonly Color Surface2   = new Color(0.098f, 0.122f, 0.161f, 1.00f); // #191F29
        public static readonly Color WellBg     = new Color(0.024f, 0.031f, 0.043f, 1.00f); // #06080B

        public static readonly Color Line       = new Color(1.00f, 1.00f, 1.00f, 0.13f);
        public static readonly Color LineSoft   = new Color(1.00f, 1.00f, 1.00f, 0.06f);
        public static readonly Color LineStrong = new Color(1.00f, 1.00f, 1.00f, 0.25f);
        public static readonly Color BevelHi    = new Color(1.00f, 1.00f, 1.00f, 0.055f);

        // Text hierarchy
        public static readonly Color Fg         = new Color(0.957f, 0.969f, 0.980f, 1.00f); // #F4F7FA
        public static readonly Color Fg2        = new Color(0.722f, 0.761f, 0.816f, 1.00f); // #B8C2D0
        public static readonly Color FgMuted    = new Color(0.455f, 0.502f, 0.575f, 1.00f); // #748093
        public static readonly Color FgDim      = new Color(0.285f, 0.324f, 0.385f, 1.00f);

        // Functional semantic accents
        public static readonly Color Accent          = new Color(0.220f, 0.741f, 0.973f, 1.00f); // #38BDF8
        public static readonly Color AccentFill      = new Color(0.220f, 0.741f, 0.973f, 0.14f);
        public static readonly Color AccentFillHover = new Color(0.220f, 0.741f, 0.973f, 0.22f);
        public static readonly Color AccentFillPress = new Color(0.220f, 0.741f, 0.973f, 0.09f);

        public static readonly Color PrimaryFill     = new Color(0.094f, 0.557f, 0.773f, 0.92f);
        public static readonly Color PrimaryHover    = new Color(0.145f, 0.655f, 0.890f, 0.96f);
        public static readonly Color PrimaryPress    = new Color(0.067f, 0.447f, 0.635f, 0.95f);
        public static readonly Color PrimaryBevel    = new Color(1.00f, 1.00f, 1.00f, 0.16f);
        public static readonly Color PrimaryText     = new Color(0.975f, 0.990f, 1.00f, 1.00f);

        public static readonly Color Ok              = new Color(0.133f, 0.773f, 0.369f, 1.00f); // #22C55E
        public static readonly Color OkFill          = new Color(0.133f, 0.773f, 0.369f, 0.14f);
        public static readonly Color OkFillHover     = new Color(0.133f, 0.773f, 0.369f, 0.22f);
        public static readonly Color OkFillPress     = new Color(0.133f, 0.773f, 0.369f, 0.09f);

        public static readonly Color Amber           = new Color(0.961f, 0.620f, 0.043f, 1.00f); // #F59E0B
        public static readonly Color AmberFill       = new Color(0.961f, 0.620f, 0.043f, 0.14f);
        public static readonly Color AmberFillHover  = new Color(0.961f, 0.620f, 0.043f, 0.22f);
        public static readonly Color AmberFillPress  = new Color(0.961f, 0.620f, 0.043f, 0.09f);

        public static readonly Color Danger          = new Color(0.937f, 0.267f, 0.267f, 1.00f); // #EF4444
        public static readonly Color DangerFill      = new Color(0.937f, 0.267f, 0.267f, 0.16f);
        public static readonly Color DangerFillHover = new Color(0.937f, 0.267f, 0.267f, 0.25f);
        public static readonly Color DangerFillPress = new Color(0.937f, 0.267f, 0.267f, 0.10f);

        public static readonly Color Normal          = new Color(0.659f, 0.333f, 0.969f, 1.00f); // #A855F7
        public static readonly Color NormalFill      = new Color(0.659f, 0.333f, 0.969f, 0.14f);

        public const float FontScale = 1.24f;

        private static TMP_FontAsset _font;
        // CRITICAL KSP 1.12.5 TMPro fix: prevents inactive-tab text from snapping to TopLeft on activation!
        private static readonly FieldInfo FAlignConverted =
            typeof(TMP_Text).GetField("m_isAlignmentEnumConverted", BindingFlags.NonPublic | BindingFlags.Instance);

        public static TMP_FontAsset Font
        {
            get
            {
                if (_font == null)
                {
                    _font = UISkinManager.TMPFont;
                    if (_font == null)
                        _font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
                }
                return _font;
            }
        }

        public static GameObject CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(parent, false);
            return go;
        }

        public static BPNPPanelGraphic CreatePanel(
            string name, Transform parent, Color fill, Color border, float borderWidth = 1f, bool raycast = false)
        {
            var go = CreateUIObject(name, parent);
            var g = go.AddComponent<BPNPPanelGraphic>();
            g.FillColor = fill;
            g.BorderColor = border;
            g.BorderThickness = borderWidth;
            g.raycastTarget = raycast;
            return g;
        }

        public static TextMeshProUGUI CreateText(
            string name, Transform parent, string text, float size, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.Left, FontStyles style = FontStyles.Normal,
            bool useEllipsis = false, bool wordWrap = false)
        {
            var go = CreateUIObject(name, parent);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            FAlignConverted?.SetValue(tmp, true);
            if (Font != null) tmp.font = Font;
            tmp.text = text;
            tmp.fontSize = size * FontScale;
            tmp.color = color;
            tmp.alignment = align;
            tmp.fontStyle = style;
            tmp.enableWordWrapping = wordWrap;
            tmp.overflowMode = useEllipsis ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;
            tmp.margin = Vector4.zero;
            tmp.raycastTarget = false;
            return tmp;
        }

        public static BPNPButtonBehavior CreateButton(
            string name, Transform parent, string label, float fontSize,
            Action onClick, out RectTransform rt, out TextMeshProUGUI lbl,
            BPNPButtonTone initialTone = BPNPButtonTone.Default)
        {
            var go = CreateUIObject(name, parent);
            rt = go.GetComponent<RectTransform>();

            var bg = go.AddComponent<BPNPPanelGraphic>();
            bg.BorderThickness = 1f;
            bg.raycastTarget = true;

            var btn = go.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            lbl = CreateText("Lbl", go.transform, label, fontSize, Fg2, TextAlignmentOptions.Center, FontStyles.Bold, useEllipsis: true);
            Stretch(lbl.rectTransform, 3f, 0f, 3f, 0f);

            var beh = go.AddComponent<BPNPButtonBehavior>();
            beh.Bg = bg;
            beh.Label = lbl;
            beh.Button = btn;
            beh.SetTone(initialTone, true);
            beh.ForceApplyVisuals();
            return beh;
        }

        public static BPNPButtonBehavior CreateGlyphButton(
            string name, Transform parent, BPNPVectorGlyph glyph,
            Action onClick, out RectTransform rt,
            BPNPButtonTone initialTone = BPNPButtonTone.Default, float stroke = 1.4f)
        {
            var go = CreateUIObject(name, parent);
            rt = go.GetComponent<RectTransform>();

            var bg = go.AddComponent<BPNPPanelGraphic>();
            bg.BorderThickness = 1f;
            bg.Glyph = glyph;
            bg.GlyphStroke = stroke;
            bg.raycastTarget = true;

            var btn = go.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var beh = go.AddComponent<BPNPButtonBehavior>();
            beh.Bg = bg;
            beh.Button = btn;
            beh.SetTone(initialTone, true);
            beh.ForceApplyVisuals();
            return beh;
        }

        public static Slider CreateSlider(
            string name, Transform parent, float minVal, float maxVal, float initVal,
            Action<float> onChanged, out RectTransform rt)
        {
            var go = CreateUIObject(name, parent);
            rt = go.GetComponent<RectTransform>();

            var track = CreatePanel("Track", go.transform, WellBg, Line, 1f, true);
            Stretch(track.rectTransform, 0f, 4f, 0f, 4f);

            var fillArea = CreateUIObject("FillArea", go.transform);
            Stretch(fillArea.GetComponent<RectTransform>(), 1f, 5f, 1f, 5f);
            var fill = CreatePanel("Fill", fillArea.transform, new Color(Accent.r, Accent.g, Accent.b, 0.36f), Color.clear, 0f);
            Stretch(fill.rectTransform);

            var handleArea = CreateUIObject("HandleArea", go.transform);
            Stretch(handleArea.GetComponent<RectTransform>(), 4f, 0f, 4f, 0f);
            var handle = CreatePanel("Handle", handleArea.transform, Accent, WellBg, 1f, true);
            handle.rectTransform.sizeDelta = new Vector2(8f, 12f);

            var sl = go.AddComponent<Slider>();
            sl.minValue = minVal;
            sl.maxValue = maxVal;
            sl.value = Mathf.Clamp(initVal, minVal, maxVal);
            sl.fillRect = fill.rectTransform;
            sl.handleRect = handle.rectTransform;
            sl.targetGraphic = handle;
            sl.transition = Selectable.Transition.None;
            if (onChanged != null) sl.onValueChanged.AddListener(v => onChanged(v));
            return sl;
        }

        /// <summary>
        /// Creates a clipped ScrollRect with a VectorHUD 3 px floating overlay scrollbar (0 px layout shift,
        /// auto-hides when content fits inside the viewport).
        /// </summary>
        public static ScrollRect CreateOverlayScrollRect(
            string name, Transform parent, float width, float height,
            out RectTransform viewportRt, out RectTransform contentRt, out Scrollbar vBar)
        {
            var root = CreateUIObject(name, parent);
            var rootRt = root.GetComponent<RectTransform>();
            rootRt.sizeDelta = new Vector2(width, height);

            // Viewport with RectMask2D (fast, zero-stencil-issue clipping)
            var vp = CreateUIObject("Viewport", root.transform);
            viewportRt = vp.GetComponent<RectTransform>();
            Stretch(viewportRt);
            vp.AddComponent<RectMask2D>();
            var vpBg = vp.AddComponent<BPNPPanelGraphic>();
            vpBg.FillColor = new Color(0f, 0f, 0f, 0.001f);
            vpBg.BorderColor = Color.clear;
            vpBg.BorderThickness = 0f;
            vpBg.raycastTarget = true;

            var content = CreateUIObject("Content", vp.transform);
            contentRt = content.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = new Vector2(0f, height);

            // 3 px overlay vertical scrollbar pinned to right edge (0 px layout impact!)
            var sbGo = CreateUIObject("OverlayScroll", root.transform);
            var sbRt = sbGo.GetComponent<RectTransform>();
            sbRt.anchorMin = new Vector2(1f, 0f);
            sbRt.anchorMax = new Vector2(1f, 1f);
            sbRt.pivot = new Vector2(1f, 0.5f);
            sbRt.offsetMin = new Vector2(-3f, 2f);
            sbRt.offsetMax = new Vector2(0f, -2f);

            var slideArea = CreateUIObject("SlideArea", sbGo.transform);
            Stretch(slideArea.GetComponent<RectTransform>());
            var handle = CreatePanel("Handle", slideArea.transform, new Color(Accent.r, Accent.g, Accent.b, 0.45f), Color.clear, 0f, true);
            Stretch(handle.rectTransform);

            vBar = sbGo.AddComponent<Scrollbar>();
            vBar.direction = Scrollbar.Direction.BottomToTop;
            vBar.handleRect = handle.rectTransform;
            vBar.targetGraphic = handle;
            vBar.transition = Selectable.Transition.None;

            var sr = root.AddComponent<ScrollRect>();
            sr.viewport = viewportRt;
            sr.content = contentRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 22f;
            sr.verticalScrollbar = vBar;
            sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return sr;
        }

        public static void SetTopLeft(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }

        public static void Stretch(RectTransform rt, float left = 0f, float top = 0f, float right = 0f, float bottom = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }
    }
}
