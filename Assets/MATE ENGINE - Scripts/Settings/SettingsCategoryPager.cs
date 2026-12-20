using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class SettingsCategoryPager : MonoBehaviour
{
    [Serializable]
    public class Category
    {
        public string title;
        public Button button;
        public TMP_Text label;
        public TMP_Text labelSource;
        public List<CanvasGroup> groups = new List<CanvasGroup>();
        public float top;
        public float bottom;
    }

    [Header("References")]
    public ScrollRect scrollRect;
    public VerticalLayoutGroup contentLayout;
    public RectTransform menuPanel;
    public Transform pageRoot;
    public GameObject fixedGroup;

    [Header("Look")]
    public Material normalMaterial;
    public Material selectedMaterial;
    public float margin = 10f;

    [Header("Pages")]
    public int defaultIndex;
    public List<Category> categories = new List<Category>();
    public List<CanvasGroup> alwaysHidden = new List<CanvasGroup>();

    int current = -1;

    void Awake()
    {
        for (int i = 0; i < categories.Count; i++)
        {
            int index = i;
            if (categories[i].button != null) categories[i].button.onClick.AddListener(() => Select(index));
        }
    }

    void OnEnable()
    {
        Select(current < 0 ? defaultIndex : current);
    }

    void LateUpdate()
    {
        if (fixedGroup != null && pageRoot != null)
        {
            bool on = pageRoot.gameObject.activeSelf;
            if (fixedGroup.activeSelf != on) fixedGroup.SetActive(on);
        }

        for (int i = 0; i < categories.Count; i++)
        {
            var c = categories[i];
            if (c.label != null && c.labelSource != null && c.label.text != c.labelSource.text) c.label.text = c.labelSource.text;
        }
    }

    public void Select(int index)
    {
        if (categories.Count == 0 || scrollRect == null || contentLayout == null || menuPanel == null || pageRoot == null) return;

        index = Mathf.Clamp(index, 0, categories.Count - 1);
        current = index;

        for (int i = 0; i < alwaysHidden.Count; i++) SetVisible(alwaysHidden[i], false);

        for (int i = 0; i < categories.Count; i++)
        {
            bool on = i == index;
            var c = categories[i];
            for (int g = 0; g < c.groups.Count; g++) SetVisible(c.groups[g], on);
            if (c.button != null && c.button.image != null && normalMaterial != null)
                c.button.image.material = on && selectedMaterial != null ? selectedMaterial : normalMaterial;
        }

        var cat = categories[index];
        float panelCenter = contentLayout.padding.top + menuPanel.rect.height * 0.5f;
        Vector3 p = pageRoot.localPosition;
        p.y = panelCenter - margin - cat.top;
        pageRoot.localPosition = p;

        float height = margin * 2f + (cat.top - cat.bottom);
        contentLayout.padding.bottom = Mathf.Max(0, Mathf.CeilToInt(height - contentLayout.padding.top - menuPanel.rect.height));
        LayoutRebuilder.MarkLayoutForRebuild(contentLayout.transform as RectTransform);

        scrollRect.velocity = Vector2.zero;
        scrollRect.verticalNormalizedPosition = 1f;
    }

    static void SetVisible(CanvasGroup group, bool on)
    {
        if (group == null) return;
        group.alpha = on ? 1f : 0f;
        group.interactable = on;
        group.blocksRaycasts = on;
    }
}
