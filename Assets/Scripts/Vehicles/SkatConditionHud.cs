using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;
using Part = Legacy.Vehicles.SkatVoxels.Part;

namespace Legacy.Vehicles
{
    // One graphic for the diagram, panel and gauges, shared by either crew role.
    // Geometry is regenerated on a damage revision, never on a speed update.
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class SkatConditionHud : MaskableGraphic
    {
        static readonly ProfilerMarker CreateMarker = new("Skat.Hud.Create");
        static readonly ProfilerMarker RefreshMarker = new("Skat.Hud.Refresh");
        static readonly ProfilerMarker PopulateMeshMarker = new("Skat.Hud.PopulateMesh");

        const float Width = 314, Height = 214;
        static readonly Color32 White = new Color32(236, 249, 255, 255);
        static readonly Color32 Blue = new Color32(147, 185, 204, 255);
        static readonly Color32 Good = new Color32(83, 227, 207, 255);
        static readonly Color32 Warn = new Color32(255, 189, 77, 255);
        static readonly Color32 Lost = new Color32(255, 104, 86, 255);
        static readonly Color32 Track = new Color32(54, 77, 94, 255);
        static readonly Color32 Ink = new Color32(10, 24, 37, 255);
        readonly TextMeshProUGUI[] labels = new TextMeshProUGUI[4], values = new TextMeshProUGUI[4];
        readonly Color32[] inks = new Color32[4];
        readonly float[] levels = new float[4];
        readonly Color32[] pods = new Color32[4];
        TextMeshProUGUI title, status;
        SkatVoxels body;
        int revision = -1;
        bool russian;
        Color32 state;
        static string T(string ru, string en) => Language.Rus ? ru : en;

        public static SkatConditionHud Create(Transform parent, TMP_FontAsset font)
        {
            using var sample = CreateMarker.Auto();
            var panel = new GameObject("Skat condition", typeof(RectTransform), typeof(SkatConditionHud));
            panel.transform.SetParent(parent, false);
            var hud = panel.GetComponent<SkatConditionHud>();
            hud.raycastTarget = false;
            var r = hud.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(22, -22);
            r.sizeDelta = new Vector2(Width, Height);
            hud.title = hud.Label("Model", font, 19, 4, 94, 23, White, false);
            hud.status = hud.Label("State", font, 105, 4, 174, 17, Good, true);
            for (int i = 0; i < 4; i++)
            {
                float y = 41 + 40 * i;
                hud.labels[i] = hud.Label("Label " + i, font, 118, y, 105, 18, White, false);
                hud.values[i] = hud.Label("Value " + i, font, 221, y, 74, 18, Good, true);
            }
            panel.SetActive(false);
            return hud;
        }

        TextMeshProUGUI Label(string id, TMP_FontAsset font, float x, float y, float w, int size, Color32 tint, bool right)
        {
            var go = new GameObject(id, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(transform, false);
            var t = go.GetComponent<TextMeshProUGUI>();
            var r = t.rectTransform;
            r.pivot = r.anchorMin = r.anchorMax = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, 32);
            t.raycastTarget = false;
            t.richText = false;
            t.font = font;
            t.fontSize = size;
            t.fontStyle = FontStyles.Normal;
            t.color = tint;
            t.alignment = right ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            return t;
        }

        public void Display(SkatVoxels current)
        {
            if (!current)
            {
                if (gameObject.activeSelf) gameObject.SetActive(false);
                body = null;
                return;
            }
            if (body == current && revision == current.DamageVersion && russian == Language.Rus) return;
            using var sample = RefreshMarker.Auto();
            body = current;
            revision = body.DamageVersion;
            russian = Language.Rus;
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            title.text = T("СКАТ", "SKAT");
            bool hurt = body.HasDamage;
            state = !body.CanDrive ? Lost : hurt ? Warn : Good;
            status.text = !body.Powered ? T("НЕТ ПИТАНИЯ", "NO POWER") :
                !body.CanDrive ? T("БЕЗ ХОДА", "GROUNDED") :
                !body.CanOperate ? T("ПОСТ ОТКЛЮЧЁН", "STATION OFFLINE") :
                hurt ? T("ПОВРЕЖДЁН", "DAMAGED") : T("ИСПРАВЕН", "ONLINE");
            status.color = state;

            for (int i = 0; i < pods.Length; i++) pods[i] = PartColor((Part)((int)Part.FrontLeft + i));
            Gauge(0, T("Рама", "Frame"), body.Integrity(Part.Frame), false);
            Gauge(1, T("Опоры", "Lift pods"), body.LiftCount * .25f, body.LiftCount < 3);
            Gauge(2, T("Питание", "Power"), body.Integrity(Part.Power), !body.Powered);
            Gauge(3, T("Турель", "Station"), Mathf.Min(body.Integrity(Part.Station),
                body.Integrity(Part.Operator)), !body.Works(Part.Station) || !body.OperatorSeat);
            SetVerticesDirty();
        }

        Color32 PartColor(Part part) => !body.Works(part) ? Lost :
            body.Integrity(part) <= .8f ? Warn : Good;

        void Gauge(int i, string name, float level, bool failed)
        {
            labels[i].text = name;
            levels[i] = level;
            bool noPower = !body.Powered && (i == 1 || i == 3) && !failed;
            inks[i] = failed ? Lost : noPower ? Blue : level <= .8f ? Warn : Good;
            values[i].color = inks[i];
            values[i].text = noPower ? "—" : i == 1 ? body.LiftCount + "/4" :
                failed ? T("ОТКЛ", "OFF") : Mathf.FloorToInt(level * 100f) + "%";
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (!body) return;
            using var sample = PopulateMeshMarker.Auto();
            var back = new Color32(8, 22, 36, 226);
            Rect(vh, 0, 0, Width, Height - 9, back);
            Quad(vh, 0, Height-9, Width, Height-9, Width-9, Height, 0, Height, back);
            Rect(vh, 0, 0, 5, 39, state);
            Rect(vh, 16, 39, Width-32, 1, Track);
            Rect(vh, 286, 16, 9, 9, state);
            Rect(vh, 102, 53, 1, 145, Track);
            for (int i = 0; i < 4; i++)
            {
                int steps = i == 1 ? 4 : 10;
                float w = 179f / steps;
                for (int j = 0; j < steps; j++)
                {
                    float x = 118 + j*w, y = 71 + 40*i;
                    float fill = Mathf.Clamp01(levels[i] * steps - j);
                    Rect(vh, x, y, w-2, 5, Track);
                    if (i == 1)
                        Rect(vh, x, y, w-2, 5, !body.Powered && body.LiftIntact(j) ? Blue : pods[j]);
                    else if (fill > 0)
                        Rect(vh, x, y, (w-2) * fill, 5, inks[i]);
                }
            }

            // Top view, nose up. Slots 0/1 are the front pair, 2/3 the rear.
            Quad(vh, 49, 58, 58, 49, 67, 58, 58, 54, White);
            var frame = levels[0] < .6f ? Warn : Blue;
            Quad(vh, 42, 72, 49, 63, 67, 63, 74, 72, frame);
            Rect(vh, 42, 72, 32, 117, frame);
            Rect(vh, 46, 79, 24, 97, Ink);
            Rect(vh, 53, 66, 10, 9, Ink);
            Rect(vh, 49, 83, 18, 9, body.Powered ? Good : Track);
            for (int i = 0; i < 2; i++)
            {
                var seat = PartColor(i == 0 ? Part.Driver : Part.Operator);
                int y = 98 + 25*i;
                Rect(vh, 50, y, 16, 17, seat);
                Rect(vh, 53, y, 10, 13, Track);
                Rect(vh, 47, y+17, 22, 3, seat);
                Rect(vh, 36 + i*40, 111, 4, 30, Blue);
            }
            Rect(vh, 50, 149, 16, 15, inks[3]);
            Rect(vh, 46, 153, 24, 6, inks[3]);
            Rect(vh, 49, 170, 18, 13, inks[2]);
            Rect(vh, 54, 173, 8, 7, Ink);
            for (int i = 0; i < 4; i++)
            {
                int x = (i & 1) == 0 ? 18 : 77;
                int y = i < 2 ? 68 : 151;
                var pod = !body.Powered && body.LiftIntact(i) ? Blue : pods[i];
                Rect(vh, x, y+3, 21, 38, pod);
                Rect(vh, x+3, y, 15, 44, pod);
                Rect(vh, x+3, y+6, 15, 32, Ink);
                if (body.LiftIntact(i))
                {
                    int n = Mathf.CeilToInt(5 * body.Integrity((Part)((int)Part.FrontLeft+i)));
                    for (int line = 0; line < n; line++) Rect(vh, x+5, y+32-line*6, 11, 4, pod);
                }
                else
                {
                    Quad(vh, x+4, y+13, x+7, y+11, x+17, y+31, x+14, y+33, Lost);
                    Quad(vh, x+14, y+11, x+17, y+13, x+7, y+33, x+4, y+31, Lost);
                }
            }
        }

        static void Rect(VertexHelper vh, float x, float y, float w, float h, Color32 color) =>
            Quad(vh, x, y, x+w, y, x+w, y+h, x, y+h, color);

        static void Quad(VertexHelper vh, float ax, float ay, float bx, float by,
            float cx, float cy, float dx, float dy, Color32 color)
        {
            int n = vh.currentVertCount;
            vh.AddVert(new Vector3(ax, -ay), color, Vector2.zero);
            vh.AddVert(new Vector3(bx, -by), color, Vector2.zero);
            vh.AddVert(new Vector3(cx, -cy), color, Vector2.zero);
            vh.AddVert(new Vector3(dx, -dy), color, Vector2.zero);
            vh.AddTriangle(n, n+1, n+2);
            vh.AddTriangle(n, n+2, n+3);
        }
    }
}
