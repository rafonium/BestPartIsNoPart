using UnityEngine;
using UnityEngine.UI;

namespace BestPartIsNoPart.UI
{
    internal enum BPNPVectorGlyph
    {
        None = 0,
        CloseX = 1,
        ChevronLeft = 2,
        ChevronRight = 3,
        Dot = 4
    }

    /// <summary>
    /// Crisp pure-vector matte panel graphic with uniform 1 px structural hairline borders,
    /// optional tactile 1 px inner micro-bevel, and optional analytical vector glyphs.
    /// </summary>
    internal sealed class BPNPPanelGraphic : MaskableGraphic
    {
        public Color FillColor = BPNPVectorResources.PanelBg;
        public Color BorderColor = BPNPVectorResources.Line;
        public Color TopHighlightColor = Color.clear;
        public float BorderThickness = 1f;
        public bool BorderTop = true;
        public bool BorderBottom = true;
        public bool BorderLeft = true;
        public bool BorderRight = true;

        public BPNPVectorGlyph Glyph = BPNPVectorGlyph.None;
        public Color GlyphColor = BPNPVectorResources.Fg2;
        public float GlyphStroke = 1.4f;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (r.width <= 0.1f || r.height <= 0.1f) return;

            if (FillColor.a > 0.001f)
                BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, FillColor);

            float t = BorderThickness;
            if (TopHighlightColor.a > 0.001f && r.height > 3f)
            {
                float inset = t > 0.01f ? t : 0f;
                BPNPVectorAA.AddQuad(vh, r.xMin + inset, r.yMax - inset - 1f, r.xMax - inset, r.yMax - inset, TopHighlightColor);
            }

            if (t > 0.01f && BorderColor.a > 0.001f)
            {
                if (BorderTop)    BPNPVectorAA.AddQuad(vh, r.xMin, r.yMax - t, r.xMax, r.yMax, BorderColor);
                if (BorderBottom) BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMin + t, BorderColor);
                if (BorderLeft)   BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMin + t, r.yMax, BorderColor);
                if (BorderRight)  BPNPVectorAA.AddQuad(vh, r.xMax - t, r.yMin, r.xMax, r.yMax, BorderColor);
            }

            if (Glyph != BPNPVectorGlyph.None && GlyphColor.a > 0.001f)
            {
                float aa = BPNPVectorAA.GetAaWidth(this);
                Vector2 c = r.center;
                float s = Mathf.Min(r.width, r.height) * 0.24f;
                switch (Glyph)
                {
                    case BPNPVectorGlyph.CloseX:
                        BPNPVectorAA.AddLine(vh, new Vector2(c.x - s, c.y - s), new Vector2(c.x + s, c.y + s), GlyphStroke, GlyphColor, aa);
                        BPNPVectorAA.AddLine(vh, new Vector2(c.x - s, c.y + s), new Vector2(c.x + s, c.y - s), GlyphStroke, GlyphColor, aa);
                        break;
                    case BPNPVectorGlyph.ChevronLeft:
                    {
                        float dx = s * 0.55f;
                        float dy = s * 0.95f;
                        Vector2 tip = new Vector2(c.x - dx, c.y);
                        BPNPVectorAA.AddLine(vh, new Vector2(c.x + dx, c.y + dy), tip, GlyphStroke, GlyphColor, aa);
                        BPNPVectorAA.AddLine(vh, tip, new Vector2(c.x + dx, c.y - dy), GlyphStroke, GlyphColor, aa);
                        break;
                    }
                    case BPNPVectorGlyph.ChevronRight:
                    {
                        float dx = s * 0.55f;
                        float dy = s * 0.95f;
                        Vector2 tip = new Vector2(c.x + dx, c.y);
                        BPNPVectorAA.AddLine(vh, new Vector2(c.x - dx, c.y + dy), tip, GlyphStroke, GlyphColor, aa);
                        BPNPVectorAA.AddLine(vh, tip, new Vector2(c.x - dx, c.y - dy), GlyphStroke, GlyphColor, aa);
                        break;
                    }
                    case BPNPVectorGlyph.Dot:
                        BPNPVectorAA.AddCircleFilled(vh, c, Mathf.Min(r.width, r.height) * 0.42f, 12, GlyphColor, aa);
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Pure-vector analytically anti-aliased 2D Top-Down Engine Cluster Blueprint (zero bitmap blur, 0 B/frame GC).
    /// Displays crosshair grid, parent tank rim, ring-coded nozzle circles, overlap highlights, and live Nozzle Spin ticks.
    /// </summary>
    internal sealed class BPNPClusterBlueprintGraphic : MaskableGraphic
    {
        private struct NozzleItem
        {
            public Vector2 LocalPosMeters;
            public float YawRad;
            public Color RingColor;
            public bool Overlapping;
        }

        private readonly NozzleItem[] _items = new NozzleItem[64];
        private int _count;
        private float _bellRadiusMeters = 0.5f;
        private float _parentDiamMeters = -1f;
        private float _viewRadiusMeters = 1f;

        public float SpanMeters { get; private set; }
        public float ParentDiameterMeters => _parentDiamMeters;
        public bool HasOverlap { get; private set; }

        public void SetCluster(ModuleBPNPEngineCluster ec, float parentWorldDiam)
        {
            _count = 0;
            _parentDiamMeters = parentWorldDiam;
            SpanMeters = 0f;
            HasOverlap = false;

            if (ec == null || ec.part == null)
            {
                SetVerticesDirty();
                return;
            }

            Transform modelRoot = ClusterGeometryBuilder.FindModelRoot(ec.part) ?? ec.part.transform;
            Vector3 lossy = modelRoot.lossyScale;
            float engScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.z));
            if (engScale < 0.01f) engScale = 1f;

            float worldBellDiam = Mathf.Max(0.1f, ec.AutoDiameter * engScale);
            _bellRadiusMeters = worldBellDiam * 0.5f;

            Vector2[] xz = ec.SlotLocalXZ;
            ClusterSlot[] slots = ec.LayoutSlots;
            int n = (xz != null && slots != null) ? Mathf.Min(Mathf.Min(xz.Length, slots.Length), _items.Length) : 0;

            float maxR = _bellRadiusMeters;
            for (int i = 0; i < n; i++)
            {
                Vector2 pi = xz[i] * engScale;
                float d = pi.magnitude + _bellRadiusMeters;
                if (d > maxR) maxR = d;

                Color col;
                switch (slots[i].Group)
                {
                    case EngineRingGroup.Center: col = BPNPVectorResources.Accent; break;
                    case EngineRingGroup.Inner:  col = BPNPVectorResources.Ok; break;
                    default:                     col = BPNPVectorResources.Amber; break;
                }

                float ringRot = slots[i].Group == EngineRingGroup.Center ? ec.centerRotationDeg
                    : (slots[i].Group == EngineRingGroup.Inner ? ec.innerRotationDeg : ec.outerRotationDeg);
                float ringSpin = slots[i].Group == EngineRingGroup.Center ? ec.centerNozzleSpinDeg
                    : (slots[i].Group == EngineRingGroup.Inner ? ec.innerNozzleSpinDeg : ec.outerNozzleSpinDeg);
                float yaw = ec.radialYaw
                    ? (slots[i].BaseRotationDeg + (ec.rotationDeg + ringRot) * slots[i].RotationDir + ec.engineSpinDeg + ringSpin)
                    : (ec.rotationDeg + ec.engineSpinDeg + ringSpin);

                _items[i] = new NozzleItem
                {
                    LocalPosMeters = pi,
                    YawRad = yaw * Mathf.Deg2Rad,
                    RingColor = col,
                    Overlapping = false
                };
            }

            // Detect overlaps (distance < 0.97 * bellDiam)
            float minDistSq = (worldBellDiam * 0.97f) * (worldBellDiam * 0.97f);
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if ((_items[i].LocalPosMeters - _items[j].LocalPosMeters).sqrMagnitude < minDistSq)
                    {
                        _items[i].Overlapping = true;
                        _items[j].Overlapping = true;
                        HasOverlap = true;
                    }
                }
            }

            _count = n;
            SpanMeters = maxR * 2f;
            float parentR = parentWorldDiam > 0f ? parentWorldDiam * 0.5f : 0f;
            _viewRadiusMeters = Mathf.Max(0.25f, Mathf.Max(maxR, parentR) * 1.12f);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (r.width <= 4f || r.height <= 4f) return;

            float aa = BPNPVectorAA.GetAaWidth(this);

            // Recessed matte well + uniform 1 px border
            BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, BPNPVectorResources.WellBg);
            BPNPVectorAA.AddQuad(vh, r.xMin, r.yMax - 1f, r.xMax, r.yMax, BPNPVectorResources.Line);
            BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMin + 1f, BPNPVectorResources.Line);
            BPNPVectorAA.AddQuad(vh, r.xMin, r.yMin, r.xMin + 1f, r.yMax, BPNPVectorResources.Line);
            BPNPVectorAA.AddQuad(vh, r.xMax - 1f, r.yMin, r.xMax, r.yMax, BPNPVectorResources.Line);

            Vector2 c = r.center;
            float pxPerMeter = (Mathf.Min(r.width, r.height) * 0.45f) / Mathf.Max(0.1f, _viewRadiusMeters);

            // Subtle crosshair grid
            BPNPVectorAA.AddLine(vh, new Vector2(r.xMin + 5f, c.y), new Vector2(r.xMax - 5f, c.y), 1f, BPNPVectorResources.LineSoft, aa);
            BPNPVectorAA.AddLine(vh, new Vector2(c.x, r.yMin + 5f), new Vector2(c.x, r.yMax - 5f), 1f, BPNPVectorResources.LineSoft, aa);

            // Parent tank rim outline
            if (_parentDiamMeters > 0.01f)
            {
                float pr = (_parentDiamMeters * 0.5f) * pxPerMeter;
                Color rimCol = new Color(BPNPVectorResources.Fg2.r, BPNPVectorResources.Fg2.g, BPNPVectorResources.Fg2.b, 0.42f);
                BPNPVectorAA.AddCircleOutline(vh, c, pr, 36, 1.25f, rimCol, aa);
            }

            if (_count <= 0) return;

            float drawR = Mathf.Max(3.2f, _bellRadiusMeters * pxPerMeter);
            int segs = _count > 22 ? 14 : 20;

            for (int i = 0; i < _count; i++)
            {
                NozzleItem it = _items[i];
                Color stroke = it.Overlapping ? BPNPVectorResources.Danger : it.RingColor;
                Color fill = new Color(stroke.r, stroke.g, stroke.b, it.Overlapping ? 0.24f : 0.12f);

                // In uGUI Y points UP (opposite of IMGUI), so +Z maps cleanly to +Y on screen
                Vector2 sc = new Vector2(c.x + it.LocalPosMeters.x * pxPerMeter, c.y + it.LocalPosMeters.y * pxPerMeter);
                BPNPVectorAA.AddCircleFilled(vh, sc, drawR - 0.5f, segs, fill, aa);
                BPNPVectorAA.AddCircleOutline(vh, sc, drawR, segs, 1.45f, stroke, aa);

                Vector2 tip = new Vector2(
                    sc.x + Mathf.Sin(it.YawRad) * drawR * 0.88f,
                    sc.y + Mathf.Cos(it.YawRad) * drawR * 0.88f);
                BPNPVectorAA.AddLine(vh, sc, tip, 1.25f, stroke, aa);
            }
        }
    }
}
