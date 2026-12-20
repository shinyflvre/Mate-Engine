using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization.Components;

public class SettingsHandlerAIProvider : MonoBehaviour
{
    [Header("Controls")]
    public TMP_Dropdown providerDropdown;
    public TMP_InputField apiKeyInput;
    public TMP_Dropdown modelDropdown;

    [Header("Rows (stacked top to bottom inside the AI section)")]
    public RectTransform layoutSpace;
    public RectTransform providerRow;
    public RectTransform contextLengthRow;
    public RectTransform apiKeyRow;
    public RectTransform modelRow;
    public RectTransform systemPromptRow;
    public float rowGap = 30f;

    [Header("Credit Line")]
    public TMP_Text creditText;
    public LocalizeStringEvent creditLocalizer;

    [Header("Local Model")]
    public LLMUnity.LLM localLlm;
    public LLMUnitySamples.ChatBot chatBot;

    [Header("Layout")]
    public SettingsCategoryLayout categoryLayout;

    static readonly string[] ProviderLabels = { "LOCAL AI", "GROQ API", "OPENAI API", "CLAUDE API" };

    readonly List<CloudModelInfo> models = new List<CloudModelInfo>();
    Coroutine fetchRoutine;
    string originalCredit;
    bool creditCaptured;
    bool localizerWasEnabled;
    AIProviderType modelsProvider = AIProviderType.Local;
    string modelsKey = "";
    bool initialized;

    AIProviderType Provider => AIProviderConfig.Current;

    void Start()
    {
        Init();
        LoadSettings();
    }

    void Init()
    {
        if (initialized) return;
        initialized = true;

        if (providerDropdown != null)
        {
            providerDropdown.ClearOptions();
            providerDropdown.AddOptions(new List<string>(ProviderLabels));
            providerDropdown.onValueChanged.AddListener(OnProviderChanged);
        }
        if (apiKeyInput != null)
        {
            apiKeyInput.contentType = TMP_InputField.ContentType.Password;
            apiKeyInput.lineType = TMP_InputField.LineType.SingleLine;
            apiKeyInput.onEndEdit.AddListener(OnApiKeyEdited);
        }
        if (modelDropdown != null) modelDropdown.onValueChanged.AddListener(OnModelChanged);
    }

    public void LoadSettings()
    {
        Init();
        AIProviderType provider = Provider;
        providerDropdown?.SetValueWithoutNotify((int)provider);
        apiKeyInput?.SetTextWithoutNotify(AIProviderConfig.GetApiKey(provider));
        RefreshProviderUI();
        GateLocalModel();
        if (provider != AIProviderType.Local) RefreshModels(false);
    }

    void OnProviderChanged(int index)
    {
        var provider = (AIProviderType)Mathf.Clamp(index, 0, ProviderLabels.Length - 1);
        AIProviderConfig.SetProvider(provider);
        apiKeyInput?.SetTextWithoutNotify(AIProviderConfig.GetApiKey(provider));
        RefreshProviderUI();
        GateLocalModel();
        if (chatBot != null) chatBot.OnProviderChanged();
        if (provider != AIProviderType.Local) RefreshModels(true);
    }

    void OnApiKeyEdited(string value)
    {
        AIProviderType provider = Provider;
        if (provider == AIProviderType.Local) return;
        string trimmed = (value ?? "").Trim();
        if (trimmed == AIProviderConfig.GetApiKey(provider)) return;
        AIProviderConfig.SetApiKey(provider, trimmed);
        RefreshModels(true);
    }

    void OnModelChanged(int index)
    {
        if (index < 0 || index >= models.Count) return;
        AIProviderConfig.SetModel(Provider, models[index].id);
    }

    void RefreshProviderUI()
    {
        bool cloud = Provider != AIProviderType.Local;
        if (contextLengthRow != null) contextLengthRow.gameObject.SetActive(!cloud);
        if (apiKeyRow != null) apiKeyRow.gameObject.SetActive(cloud);
        if (modelRow != null) modelRow.gameObject.SetActive(cloud);
        RefreshCredit();
        ApplyRowLayout();
    }

    void RefreshCredit()
    {
        if (creditText == null) return;
        if (!creditCaptured)
        {
            creditCaptured = true;
            originalCredit = creditText.text;
            localizerWasEnabled = creditLocalizer != null && creditLocalizer.enabled;
        }

        AIProviderType provider = Provider;
        if (provider == AIProviderType.Local)
        {
            if (localizerWasEnabled && creditLocalizer != null)
            {
                creditLocalizer.enabled = true;
                creditLocalizer.RefreshString();
            }
            else creditText.text = originalCredit;
            return;
        }
        if (creditLocalizer != null && creditLocalizer.enabled) creditLocalizer.enabled = false;
        creditText.text = AIProviderConfig.CreditLine(provider);
    }

    void GateLocalModel()
    {
        if (localLlm == null) return;
        bool local = Provider == AIProviderType.Local;
        if (local)
        {
            if (!localLlm.gameObject.activeSelf) localLlm.gameObject.SetActive(true);
        }
        else if (!localLlm.started && localLlm.gameObject.activeSelf)
        {
            localLlm.gameObject.SetActive(false);
        }
    }

    void RefreshModels(bool force)
    {
        AIProviderType provider = Provider;
        string key = AIProviderConfig.GetApiKey(provider);
        if (!force && provider == modelsProvider && key == modelsKey && models.Count > 0)
        {
            ShowModels(provider);
            return;
        }
        if (fetchRoutine != null) StopCoroutine(fetchRoutine);
        if (!isActiveAndEnabled)
        {
            SetModelMessage(string.IsNullOrWhiteSpace(key) ? "ENTER API KEY" : "OPEN SETTINGS TO LOAD");
            return;
        }
        fetchRoutine = StartCoroutine(FetchModels(provider, key));
    }

    IEnumerator FetchModels(AIProviderType provider, string key)
    {
        models.Clear();
        modelsProvider = provider;
        modelsKey = key;
        SetModelMessage(string.IsNullOrWhiteSpace(key) ? "ENTER API KEY" : "LOADING MODELS...");
        if (string.IsNullOrWhiteSpace(key))
        {
            fetchRoutine = null;
            yield break;
        }

        List<CloudModelInfo> loaded = null;
        string error = null;
        yield return CloudLLMClient.ListModels(provider, key, list => loaded = list, e => error = e);
        fetchRoutine = null;
        if (provider != Provider) yield break;

        if (loaded == null)
        {
            modelsKey = "";
            SetModelMessage(error ?? "ERROR");
            yield break;
        }
        models.AddRange(loaded);
        ShowModels(provider);
    }

    void ShowModels(AIProviderType provider)
    {
        if (modelDropdown == null) return;
        var labels = new List<string>(models.Count);
        foreach (var m in models) labels.Add(m.Label);
        modelDropdown.ClearOptions();
        modelDropdown.AddOptions(labels);
        modelDropdown.interactable = true;

        string saved = AIProviderConfig.GetModel(provider);
        int index = models.FindIndex(m => m.id == saved);
        if (index < 0)
        {
            string fallback = CloudLLMClient.PickDefaultModel(provider, models);
            index = Mathf.Max(0, models.FindIndex(m => m.id == fallback));
            AIProviderConfig.SetModel(provider, models[index].id);
        }
        modelDropdown.SetValueWithoutNotify(index);
        modelDropdown.RefreshShownValue();
    }

    void SetModelMessage(string message)
    {
        if (modelDropdown == null) return;
        modelDropdown.ClearOptions();
        modelDropdown.AddOptions(new List<string> { message });
        modelDropdown.SetValueWithoutNotify(0);
        modelDropdown.RefreshShownValue();
        modelDropdown.interactable = false;
    }

    [ContextMenu("Apply Row Layout")]
    public void ApplyRowLayout()
    {
        if (categoryLayout != null) categoryLayout.MarkDirty();
    }
}
