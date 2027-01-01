using UnityEngine;
using UnityEngine.UI;

namespace BestPartIsNoPart.UI
{
    /// <summary>
    /// Zero-GC analytical anti-aliasing vector primitives for BestPartIsNoPart ScreenSpaceOverlay UI.
    /// Matches VectorHUD / VectorAeroLab pure-vector rendering quality with zero external dependencies.
    /// </summary>
    internal static class BPNPVectorAA
    {
        public static float GetAaWidth(MaskableGraphic g, float pixelFactor = 1.15f)
        {
            float s = g != null ? Mathf.Abs(g.rectTransform.lossyScale.x) : 1f;
            float px = s > 0.05f ? (1f / s) : 1f;
            return Mathf.Clamp(px * pixelFactor, 0.25f, 3.0f);
        }

        public static void AddQuad(VertexHelper vh, float x0, float y0, float x1, float y1, Color col)
        {
            if (col.a <= 0.001f || x1 <= x0 || y1 <= y0) return;
            int idx = vh.currentVertCount;
            Color32 c = col;
            vh.AddVert(new Vector3(x0, y0, 0f), c, Vector2.zero);
            vh.AddVert(new Vector3(x0, y1, 0f), c, Vector2.zero);
            vh.AddVert(new Vector3(x1, y1, 0f), c, Vector2.zero);
            vh.AddVert(new Vector3(x1, y0, 0f), c, Vector2.zero);
            vh.AddTriangle(idx, idx + 1, idx + 2);
            vh.AddTriangle(idx, idx + 2, idx + 3);
        }

        public static void AddLine(VertexHelper vh, Vector2 a, Vector2 b, float width, Color col, float aa)
        {
            if (col.a <= 0.001f || width <= 0.001f) return;
            Vector2 delta = b - a;
            float len = delta.magnitude;
            if (len < 0.001f) return;

            Vector2 dir = delta / len;
            Vector2 n = new Vector2(-dir.y, dir.x);
            float halfAa = aa * 0.5f;
            float capIn = Mathf.Min(len * 0.5f, halfAa);
            Vector2 aIn = a + dir * capIn;
            Vector2 bIn = b - dir * capIn;
            Vector2 aOut = a - dir * halfAa;
            Vector2 bOut = b + dir * halfAa;

            int idx = vh.currentVertCount;
            if (width > aa)
            {
                float hc = (width - aa) * 0.5f;
                float ho = (width + aa) * 0.5f;
                Color32 c = col;
                Color32 c0 = new Color32(c.r, c.g, c.b, 0);

                vh.AddVert(new Vector3(aIn.x - n.x * hc, aIn.y - n.y * hc, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(aIn.x + n.x * hc, aIn.y + n.y * hc, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(bIn.x + n.x * hc, bIn.y + n.y * hc, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(bIn.x - n.x * hc, bIn.y - n.y * hc, 0f), c, Vector2.zero);

                vh.AddVert(new Vector3(aOut.x - n.x * ho, aOut.y - n.y * ho, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(aOut.x + n.x * ho, aOut.y + n.y * ho, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(bOut.x + n.x * ho, bOut.y + n.y * ho, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(bOut.x - n.x * ho, bOut.y - n.y * ho, 0f), c0, Vector2.zero);

                vh.AddTriangle(idx + 0, idx + 1, idx + 2); vh.AddTriangle(idx + 0, idx + 2, idx + 3);
                vh.AddTriangle(idx + 4, idx + 5, idx + 1); vh.AddTriangle(idx + 4, idx + 1, idx + 0);
                vh.AddTriangle(idx + 1, idx + 5, idx + 6); vh.AddTriangle(idx + 1, idx + 6, idx + 2);
                vh.AddTriangle(idx + 2, idx + 6, idx + 7); vh.AddTriangle(idx + 2, idx + 7, idx + 3);
                vh.AddTriangle(idx + 3, idx + 7, idx + 4); vh.AddTriangle(idx + 3, idx + 4, idx + 0);
            }
            else
            {
                Color32 c = new Color(col.r, col.g, col.b, col.a * Mathf.Clamp01(width / aa));
                Color32 c0 = new Color32(c.r, c.g, c.b, 0);

                vh.AddVert(new Vector3(aIn.x, aIn.y, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(bIn.x, bIn.y, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(aOut.x - n.x * aa, aOut.y - n.y * aa, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(aOut.x + n.x * aa, aOut.y + n.y * aa, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(bOut.x + n.x * aa, bOut.y + n.y * aa, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(bOut.x - n.x * aa, bOut.y - n.y * aa, 0f), c0, Vector2.zero);

                vh.AddTriangle(idx + 2, idx + 3, idx + 0); vh.AddTriangle(idx + 0, idx + 3, idx + 4);
                vh.AddTriangle(idx + 0, idx + 4, idx + 1); vh.AddTriangle(idx + 1, idx + 4, idx + 5);
                vh.AddTriangle(idx + 1, idx + 5, idx + 2); vh.AddTriangle(idx + 1, idx + 2, idx + 0);
            }
        }

        public static void AddCircleFilled(VertexHelper vh, Vector2 c, float r, int segs, Color col, float aa)
        {
            if (r <= 0.05f || col.a <= 0.001f) return;
            float rIn = Mathf.Max(0.1f, r - aa * 0.5f);
            float rOut = r + aa * 0.5f;
            Color32 c32 = col;
            Color32 c0 = new Color32(c32.r, c32.g, c32.b, 0);

            int centerIdx = vh.currentVertCount;
            vh.AddVert(new Vector3(c.x, c.y, 0f), c32, Vector2.zero);
            for (int i = 0; i < segs; i++)
            {
                float a = i * (Mathf.PI * 2f / segs);
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                vh.AddVert(new Vector3(c.x + ca * rIn, c.y + sa * rIn, 0f), c32, Vector2.zero);
                vh.AddVert(new Vector3(c.x + ca * rOut, c.y + sa * rOut, 0f), c0, Vector2.zero);
            }
            for (int i = 0; i < segs; i++)
            {
                int i0 = centerIdx + 1 + i * 2;
                int j0 = centerIdx + 1 + ((i + 1) % segs) * 2;
                vh.AddTriangle(centerIdx, i0, j0);
                vh.AddTriangle(i0, i0 + 1, j0 + 1);
                vh.AddTriangle(i0, j0 + 1, j0);
            }
        }

        public static void AddCircleOutline(VertexHelper vh, Vector2 c, float r, int segs, float width, Color col, float aa)
        {
            if (r <= 0.1f || col.a <= 0.001f) return;
            float hw = Mathf.Max(0.5f, width * 0.5f);
            float r0 = Mathf.Max(0.1f, r - hw - aa * 0.5f);
            float r1 = Mathf.Max(0.1f, r - hw + aa * 0.5f);
            float r2 = r + hw - aa * 0.5f;
            float r3 = r + hw + aa * 0.5f;
            Color32 cc = col;
            Color32 c0 = new Color32(cc.r, cc.g, cc.b, 0);

            int bi = vh.currentVertCount;
            for (int i = 0; i < segs; i++)
            {
                float a = i * (Mathf.PI * 2f / segs);
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                vh.AddVert(new Vector3(c.x + ca * r0, c.y + sa * r0, 0f), c0, Vector2.zero);
                vh.AddVert(new Vector3(c.x + ca * r1, c.y + sa * r1, 0f), cc, Vector2.zero);
                vh.AddVert(new Vector3(c.x + ca * r2, c.y + sa * r2, 0f), cc, Vector2.zero);
                vh.AddVert(new Vector3(c.x + ca * r3, c.y + sa * r3, 0f), c0, Vector2.zero);
            }
            for (int i = 0; i < segs; i++)
            {
                int i0 = bi + i * 4;
                int j0 = bi + ((i + 1) % segs) * 4;
                vh.AddTriangle(i0 + 0, i0 + 1, j0 + 1); vh.AddTriangle(i0 + 0, j0 + 1, j0 + 0);
                vh.AddTriangle(i0 + 1, i0 + 2, j0 + 2); vh.AddTriangle(i0 + 1, j0 + 2, j0 + 1);
                vh.AddTriangle(i0 + 2, i0 + 3, j0 + 3); vh.AddTriangle(i0 + 2, j0 + 3, j0 + 2);
            }
        }
    }
}
