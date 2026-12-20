using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// One owner for the scroll extent, the card rectangles and the rows inside them.
// Coordinates are in canvas units from the top left. No world-space measurements.
[ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
public sealed class SettingsCategoryLayout : MonoBehaviour
{
    [Serializable]
    public sealed class Row
    {
        public RectTransform first;
        public RectTransform second;
        public bool heading;
    }

    [Serializable]
    public sealed class Card
    {
        public RectTransform panel;
        public List<Row> rows = new List<Row>();
#if UNITY_EDITOR
        // The editor's card inspector used to inspect two separate transforms.
        public RectTransform group => panel;
        public RectTransform card => panel;
#endif
    }

    [Header("Menu")]
    public TMP_Text title;
    public RectTransform[] actions;
    public RectTransform footer;
    public List<Card> cards = new List<Card>();

    [Header("Spacing (canvas units)")]
    [Min(300)] public float cardWidth = 580;
    [Min(0)] public float padding = 24;
    [Min(0)] public float cardGap = 20;
    [Min(0)] public float rowGap = 18;
    [Min(0)] public float columnGap = 20;
    [Min(0)] public float headerGap = 20;
    [Min(0)] public float edgeMargin = 20;

    const float Icon = 40, Field = 46, Check = 30, FieldGap = 8;
    static readonly Vector2 TopLeft = new Vector2(0, 1);
    bool dirty = true;
    bool arranging;

    // Watch only controls and labels that participate in the layout. Dropdown
    // popups, slider handles and input carets must never affect the scroll height.
    readonly List<(Transform item, bool shown)> visibility = new List<(Transform, bool)>();
    readonly List<(TMP_Text label, string text)> labels = new List<(TMP_Text, string)>();

#if UNITY_EDITOR
    // Keep the existing editor diagnostics usable without a second layout pass.
    public IReadOnlyList<Card> entries => cards;
    public Transform groupsParent => transform;
    public string categoryPrefix => "Card - ";
    public float topPadding => padding;
    public float bottomPadding => padding;
    public float gap => cardGap;
    [NonSerialized] public bool captureReport, layoutRows = true;
    [NonSerialized] public int rebuildCount;
    [NonSerialized] public string lastReport;

    public string BuildReport()
    {
        if (dirty) Rebuild();
        var report = new System.Text.StringBuilder();
        foreach (var section in cards)
        {
            if (section == null || !section.panel || !Visible(section.panel)) continue;
            var panel = section.panel;
            report.AppendLine($"{panel.name} top {-panel.anchoredPosition.y:F1} height {panel.rect.height:F1}");
            if (!layoutRows) continue;
            foreach (var row in section.rows)
            {
                if (row == null) continue;
                var first = row.first && Visible(row.first) ? row.first.name : "";
                var second = row.second && Visible(row.second) ? row.second.name : "";
                if (first.Length + second.Length > 0) report.AppendLine($"  {first}  {second}");
            }
        }
        return report.ToString();
    }
#endif

    public void MarkDirty() => dirty = true;
    void OnEnable() => MarkDirty();
    void OnValidate() => MarkDirty();
    void OnRectTransformDimensionsChange() { if (!arranging) MarkDirty(); }
    void OnTransformChildrenChanged() => MarkDirty();

    void LateUpdate()
    {
        if (dirty || Changed()) Rebuild();
    }

    bool Changed()
    {
        foreach (var state in visibility)
            if (!state.item || state.item.gameObject.activeInHierarchy != state.shown) return true;
        foreach (var state in labels)
            if (!state.label || state.label.text != state.text) return true;
        return false;
    }

    bool Visible(Transform t)
    {
        if (gameObject.activeInHierarchy) return t.gameObject.activeInHierarchy;
        // Also works when the settings canvas is closed in the editor.
        for (; t && t != transform; t = t.parent)
            if (!t.gameObject.activeSelf) return false;
        return t == transform;
    }

    bool Watch(RectTransform t)
    {
        if (!t) return false;
        bool shown = Visible(t);
        visibility.Add((t, shown));
        return shown;
    }

    static RectTransform Child(RectTransform parent, string name) =>
        parent.Find(name) as RectTransform;

    float TextHeight(RectTransform t, float width)
    {
        if (!t || !t.TryGetComponent<TMP_Text>(out var label)) return 0;
        labels.Add((label, label.text));
        if (string.IsNullOrEmpty(label.text)) return 0;
        float h = label.GetPreferredValues(label.text, Mathf.Max(1, width), 0).y;
        return Mathf.Ceil(h * .5f) * 2;
    }

    // Some original dropdowns use a scaled template. Keep that scale, including
    // its popup, while positioning the outer field in the same grid as sliders.
    static void Place(RectTransform t, float x, float y, float w, float h)
    {
        var size = new Vector2(w / t.localScale.x, h / t.localScale.y);
        var pos = new Vector2(x, -y);
        if (t.anchorMin != TopLeft) t.anchorMin = TopLeft;
        if (t.anchorMax != TopLeft) t.anchorMax = TopLeft;
        if (t.pivot != TopLeft) t.pivot = TopLeft;
        if (t.sizeDelta != size) t.sizeDelta = size;
        if (t.anchoredPosition != pos) t.anchoredPosition = pos;
    }

    [ContextMenu("Rebuild Settings Layout")]
    public void Rebuild()
    {
        if (arranging || !(transform is RectTransform content)) return;
        arranging = true;
        try
        {
            visibility.Clear();
            labels.Clear();
            float width = Mathf.Min(cardWidth, Mathf.Max(1, content.rect.width - 2 * edgeMargin));
            float x = (content.rect.width - width) * .5f;
            float inner = Mathf.Max(1, width - 2 * padding);
            float y = edgeMargin;
            float right = x + width - padding;
            int actionCount = 0;
            if (actions != null)
                for (int i = actions.Length - 1; i >= 0; i--)
                    if (Watch(actions[i]))
                    {
                        right -= Icon;
                        Place(actions[i], right, y + 4, Icon, Icon);
                        right -= 16;
                        actionCount++;
                    }

            float barHeight = actionCount == 0 ? 0 : 48;
            if (title && Watch(title.rectTransform))
            {
                float titleWidth = Mathf.Max(1, right - x - padding);
                barHeight = Mathf.Max(barHeight, TextHeight(title.rectTransform, titleWidth));
                Place(title.rectTransform, x + padding, y, titleWidth, barHeight);
            }
            if (barHeight > 0) y += barHeight + cardGap;

            foreach (var card in cards)
            {
                if (card == null || !Watch(card.panel)) continue;
                float top = padding;
                bool hasRows = false, afterHeading = false;
                foreach (var row in card.rows)
                {
                    if (row == null) continue;
                    var a = Watch(row.first) ? row.first : null;
                    var b = Watch(row.second) ? row.second : null;
                    if (!a && !b) continue;
                    if (hasRows) top += afterHeading ? headerGap : rowGap;
                    if (row.heading && a) top += Heading(a, b, top, inner);
                    else if (a && b)
                    {
                        float col = (inner - columnGap) * .5f;
                        float sharedHeight = Mathf.Max(PairHeight(a, col), PairHeight(b, col));
                        float left = Cell(a, padding, top, col, sharedHeight);
                        float rightHeight = Cell(b, padding + col + columnGap, top, col, sharedHeight);
                        top += Mathf.Max(left, rightHeight);
                    }
                    else top += Cell(a ? a : b, padding, top, inner, 0);
                    afterHeading = row.heading;
                    hasRows = true;
                }
                float height = hasRows ? top + padding : 0;
                Place(card.panel, x, y, width, height);
                if (hasRows) y += height + cardGap;
            }

            if (Watch(footer)) y += Cell(footer, x + padding, y, inner, 0) + cardGap;
            float extent = Mathf.Max(0, y - cardGap + edgeMargin);
            if (!Mathf.Approximately(content.rect.height, extent))
            {
                content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, extent);
                var view = content.parent as RectTransform;
                if (view)
                {
                    Vector2 pos = content.anchoredPosition;
                    pos.y = Mathf.Clamp(pos.y, 0, Mathf.Max(0, extent - view.rect.height));
                    content.anchoredPosition = pos;
                }
            }
            dirty = false;
#if UNITY_EDITOR
            rebuildCount++;
            if (captureReport) lastReport = BuildReport();
#endif
        }
        finally { arranging = false; }
    }

    float Heading(RectTransform titleRect, RectTransform action, float y, float w)
    {
        bool field = action && action.GetComponent<TMP_Dropdown>();
        float aw = field ? Mathf.Min(206, w * .45f) : Icon;
        float ah = field ? Field : Icon;
        float tw = action ? w - columnGap - aw : w;
        float h = Mathf.Max(34, TextHeight(titleRect, tw));
        if (action)
        {
            h = Mathf.Max(h, ah);
            Place(action, padding + w - aw, y + (h - ah) * .5f, aw, ah);
        }
        Place(titleRect, padding, y, tw, h);
        return h;
    }

    float PairHeight(RectTransform t, float w)
    {
        if (t.GetComponent<Button>()) return TextHeight(Child(t, "Text (TMP)"), w - 24);
        if (!t.GetComponent<Slider>() && !t.GetComponent<TMP_Dropdown>()) return 0;
        return TextHeight(Child(t, "Text"), w);
    }

    float Cell(RectTransform t, float x, float y, float w, float caption)
    {
        if (t.GetComponent<Toggle>()) return ToggleRow(t, x, y, w);
        if (t.GetComponent<Slider>())
        {
            var label = Child(t, "Text");
            var value = Child(t, "FPS Number") ?? Child(t, "Time");
            float reserved = Watch(value) ? Mathf.Min(w * .35f, 104) : 0;
            float h = Mathf.Max(caption, TextHeight(label, w - reserved));
            Place(t, x, y + h + FieldGap, w, 20);
            if (label) Place(label, 0, -h - FieldGap, w - reserved, h);
            if (reserved > 0) Place(value, w - reserved, -h - FieldGap, reserved, h);
            return h + FieldGap + 20;
        }
        if (t.GetComponent<TMP_Dropdown>() || t.GetComponent<TMP_InputField>())
        {
            var label = Child(t, "Title");
            float scale = t.localScale.x;
            if (label)
            {
                float fieldWidth = Mathf.Floor(w * .55f);
                float tw = w - columnGap - fieldWidth;
                float h = Mathf.Max(Field, TextHeight(label, tw));
                Place(t, x + w - fieldWidth, y + (h - Field) * .5f, fieldWidth, Field);
                Place(label, -(tw + columnGap) / scale, (Field - h) * .5f / scale, tw / scale, h / scale);
                return h;
            }
            label = Child(t, "Text");
            float offset = label ? Mathf.Max(caption, TextHeight(label, w)) + FieldGap : 0;
            Place(t, x, y + offset, w, Field);
            if (label) Place(label, 0, -offset / scale, w / scale, (offset - FieldGap) / scale);
            return offset + Field;
        }
        float height;
        if (t.GetComponent<TMP_Text>()) height = TextHeight(t, w);
        else if (t.GetComponent<InputField>()) height = 220;
        else if (t.GetComponent<Button>())
            height = Mathf.Max(52, Mathf.Max(caption, TextHeight(Child(t, "Text (TMP)"), w - 24)) + 20);
        else height = t.rect.height * t.localScale.y;
        Place(t, x, y, w, height);
        return height;
    }

    float ToggleRow(RectTransform t, float x, float y, float w)
    {
        var label = Child(t, "Text");
        var note = Child(t, "INFO") ?? Child(t, "Warn");
        var accessory = Child(t, "DanceSettings") ?? Child(t, "Download Mod");
        bool icon = Watch(accessory);
        float start = Check + 14;
        float tw = w - start - (icon ? start : 0);
        float h = Mathf.Max(Check, TextHeight(label, tw));
        float noteHeight = Watch(note) ? TextHeight(note, tw) : 0;
        float total = h + (noteHeight > 0 ? noteHeight + 6 : 0);
        Place(t, x, y, w, total);
        var check = Child(t, "Background");
        if (check) Place(check, 0, (h - Check) * .5f, Check, Check);
        if (label) Place(label, start, 0, tw, h);
        if (icon) Place(accessory, w - Check, (h - Check) * .5f, Check, Check);
        if (noteHeight > 0) Place(note, start, h + 6, tw, noteHeight);
        return total;
    }
}
