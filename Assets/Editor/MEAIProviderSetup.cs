using System.Collections.Generic;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Localization.Components;
using UnityEngine.UI;

public static class MEAIProviderSetup
{
    const string ProviderRowName = "AI Provider";
    const string ApiKeyRowName = "AI Api Key";
    const string ModelRowName = "AI Model";

    [MenuItem("MateEngine/Setup/AI Provider + Category Cards")]
    public static void RunFromMenu()
    {
        Debug.Log(Run());
    }

    public static string Run()
    {
        var log = new StringBuilder("[MEAIProviderSetup]\n");
        var scene = EditorSceneManager.GetActiveScene();
        var all = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true)).ToList();

        Transform canvas = all.FirstOrDefault(t => t.name == "SettingsMenuCanvas");
        if (canvas == null) return log.Append("SettingsMenuCanvas not found").ToString();
        var layout = canvas.GetComponentInChildren<SettingsCategoryLayout>(true);
        var card = layout != null ? layout.cards.Find(c => c.panel != null && c.panel.Find("= AI") != null) : null;
        if (card == null) return log.Append("No AI card registered in the settings layout").ToString();
        var aiInput = card.panel;
        var aiHeader = aiInput.Find("= AI") as RectTransform;
        Transform settingsRoot = all.FirstOrDefault(t => t.name == "Settings" && t.GetComponent<SaveLoadHandler>() != null);
        if (settingsRoot == null) return log.Append("Settings object with SaveLoadHandler not found").ToString();

        var contextRow = aiInput.Find("Context Length") as RectTransform;
        var promptRow = aiInput.Find("AiSystemPrompt") as RectTransform;
        var creditRow = aiInput.Find("Text (1)");
        if (contextRow == null || promptRow == null) return log.Append("Context Length or AiSystemPrompt missing").ToString();

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("MateEngine AI Provider Setup");

        Undo.RegisterFullObjectHierarchyUndo(layout.gameObject, "Settings card layout");
        var providerRow = (RectTransform)aiInput.Find(ProviderRowName) ?? CloneDropdownRow(contextRow, ProviderRowName, "AI PROVIDER", log);
        var modelRow = (RectTransform)aiInput.Find(ModelRowName) ?? CloneDropdownRow(contextRow, ModelRowName, "MODEL", log);
        var apiKeyRow = (RectTransform)aiInput.Find(ApiKeyRowName) ?? CreateApiKeyRow(contextRow, log);

        var handler = settingsRoot.GetComponent<SettingsHandlerAIProvider>();
        if (handler == null)
        {
            handler = Undo.AddComponent<SettingsHandlerAIProvider>(settingsRoot.gameObject);
            log.AppendLine("added SettingsHandlerAIProvider to Settings");
        }

        Undo.RecordObject(handler, "Wire AI provider handler");
        handler.providerDropdown = providerRow.GetComponent<TMP_Dropdown>();
        handler.modelDropdown = modelRow.GetComponent<TMP_Dropdown>();
        SetPreviewOptions(handler.providerDropdown, new List<string> { "LOCAL AI", "GROQ API", "OPENAI API", "CLAUDE API" });
        SetPreviewOptions(handler.modelDropdown, new List<string> { "ENTER API KEY" });
        handler.apiKeyInput = apiKeyRow.GetComponent<TMP_InputField>();
        handler.layoutSpace = aiInput;
        handler.providerRow = providerRow;
        handler.contextLengthRow = contextRow;
        handler.apiKeyRow = apiKeyRow;
        handler.modelRow = modelRow;
        handler.systemPromptRow = promptRow;
        if (creditRow != null)
        {
            handler.creditText = creditRow.GetComponent<TMP_Text>();
            handler.creditLocalizer = creditRow.GetComponent<LocalizeStringEvent>();
        }
        handler.localLlm = all.Select(t => t.GetComponent<LLMUnity.LLM>()).FirstOrDefault(c => c != null);
        handler.chatBot = all.Select(t => t.GetComponent<LLMUnitySamples.ChatBot>()).FirstOrDefault(c => c != null);
        UseEllipsis(modelRow);

        SetActiveRecorded(contextRow.gameObject, true);
        SetActiveRecorded(apiKeyRow.gameObject, false);
        SetActiveRecorded(modelRow.gameObject, false);
        // The layout owns geometry. Register the provider controls in reading
        // order without moving any other category or duplicating existing rows.
        handler.categoryLayout = layout;
        var fields = new[] { providerRow, contextRow, apiKeyRow, modelRow };
        card.rows.RemoveAll(row => row.first == null || fields.Contains(row.first));
        int index = card.rows.FindIndex(row => row.first == aiHeader) + 1;
        foreach (var field in fields)
        {
            field.SetSiblingIndex(index);
            card.rows.Insert(index++, new SettingsCategoryLayout.Row { first = field });
        }
        layout.Rebuild();
        EditorUtility.SetDirty(layout);
        EditorUtility.SetDirty(handler);
        EditorSceneManager.MarkSceneDirty(scene);
        Undo.CollapseUndoOperations(undoGroup);
        log.AppendLine("done. Review the settings menu, then save the scene.");
        return log.ToString();
    }

    static RectTransform CloneDropdownRow(RectTransform template, string name, string title, StringBuilder log)
    {
        var go = Object.Instantiate(template.gameObject, template.parent);
        Undo.RegisterCreatedObjectUndo(go, "Create " + name);
        go.name = name;
        go.SetActive(true);
        var titleText = go.transform.Find("Title")?.GetComponent<TMP_Text>();
        if (titleText != null) titleText.text = title;
        var dropdown = go.GetComponent<TMP_Dropdown>();
        if (dropdown != null)
        {
            ClearPersistentCalls(dropdown, "m_OnValueChanged");
            dropdown.ClearOptions();
        }
        log.AppendLine("created " + name);
        return (RectTransform)go.transform;
    }

    static RectTransform CreateApiKeyRow(RectTransform template, StringBuilder log)
    {
        var go = Object.Instantiate(template.gameObject, template.parent);
        Undo.RegisterCreatedObjectUndo(go, "Create " + ApiKeyRowName);
        go.name = ApiKeyRowName;
        go.SetActive(true);
        var root = (RectTransform)go.transform;

        var titleText = root.Find("Title")?.GetComponent<TMP_Text>();
        if (titleText != null) titleText.text = "API KEY";

        var dropdown = go.GetComponent<TMP_Dropdown>();
        if (dropdown != null) Object.DestroyImmediate(dropdown);
        foreach (var childName in new[] { "Arrow", "Template" })
        {
            var child = root.Find(childName);
            if (child != null) Object.DestroyImmediate(child.gameObject);
        }

        var label = root.Find("Label") as RectTransform;
        var textArea = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
        var areaRt = (RectTransform)textArea.transform;
        areaRt.SetParent(root, false);
        if (label != null)
        {
            areaRt.anchorMin = label.anchorMin;
            areaRt.anchorMax = label.anchorMax;
            areaRt.pivot = label.pivot;
            areaRt.anchoredPosition = label.anchoredPosition;
            areaRt.sizeDelta = label.sizeDelta;
            areaRt.localScale = label.localScale;
            areaRt.SetSiblingIndex(label.GetSiblingIndex());

            label.SetParent(areaRt, false);
            label.anchorMin = Vector2.zero;
            label.anchorMax = Vector2.one;
            label.pivot = new Vector2(0.5f, 0.5f);
            label.anchoredPosition = Vector2.zero;
            label.sizeDelta = Vector2.zero;
            label.localScale = Vector3.one;
            label.name = "Text";
        }

        var labelText = label != null ? label.GetComponent<TextMeshProUGUI>() : null;
        TextMeshProUGUI placeholder = null;
        if (labelText != null)
        {
            labelText.text = "";
            labelText.textWrappingMode = TextWrappingModes.NoWrap;
            var ph = Object.Instantiate(label.gameObject, areaRt);
            ph.name = "Placeholder";
            placeholder = ph.GetComponent<TextMeshProUGUI>();
            placeholder.text = "PASTE API KEY";
            var c = labelText.color;
            placeholder.color = new Color(c.r, c.g, c.b, c.a * 0.45f);
        }

        var input = go.AddComponent<TMP_InputField>();
        input.targetGraphic = go.GetComponent<Graphic>();
        input.textViewport = areaRt;
        input.textComponent = labelText;
        input.placeholder = placeholder;
        input.contentType = TMP_InputField.ContentType.Password;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.characterLimit = 512;
        input.asteriskChar = '*';
        if (labelText != null)
        {
            input.fontAsset = labelText.font;
            input.pointSize = labelText.fontSize;
            input.caretColor = labelText.color;
            input.customCaretColor = true;
            input.selectionColor = new Color(labelText.color.r, labelText.color.g, labelText.color.b, 0.25f);
        }
        log.AppendLine("created " + ApiKeyRowName);
        return root;
    }

    static void UseEllipsis(RectTransform row)
    {
        foreach (var text in row.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text.name == "Title") continue;
            Undo.RecordObject(text, "Ellipsis");
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
        }
    }

    static void SetPreviewOptions(TMP_Dropdown dropdown, List<string> options)
    {
        if (dropdown == null) return;
        Undo.RecordObject(dropdown, "Dropdown options");
        dropdown.ClearOptions();
        dropdown.AddOptions(options);
        dropdown.SetValueWithoutNotify(0);
        dropdown.RefreshShownValue();
        EditorUtility.SetDirty(dropdown);
        if (dropdown.captionText != null) EditorUtility.SetDirty(dropdown.captionText);
    }

    static void ClearPersistentCalls(Object target, string eventField)
    {
        var so = new SerializedObject(target);
        var calls = so.FindProperty(eventField + ".m_PersistentCalls.m_Calls");
        if (calls != null && calls.arraySize > 0)
        {
            calls.ClearArray();
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    static void SetActiveRecorded(GameObject go, bool active)
    {
        if (go.activeSelf == active) return;
        Undo.RecordObject(go, "Set active");
        go.SetActive(active);
    }
}
