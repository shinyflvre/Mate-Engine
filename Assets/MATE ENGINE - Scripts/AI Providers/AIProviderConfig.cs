using System;

public enum AIProviderType
{
    Local = 0,
    Groq = 1,
    OpenAI = 2,
    Claude = 3
}

public static class AIProviderConfig
{
    public static event Action<AIProviderType> ProviderChanged;

    static SaveLoadHandler.SettingsData Data => SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data : null;

    public static AIProviderType Current
    {
        get
        {
            var data = Data;
            if (data == null) return AIProviderType.Local;
            return Enum.IsDefined(typeof(AIProviderType), data.aiProvider) ? (AIProviderType)data.aiProvider : AIProviderType.Local;
        }
    }

    public static bool IsCloud => Current != AIProviderType.Local;

    public static void SetProvider(AIProviderType provider)
    {
        var data = Data;
        if (data == null || data.aiProvider == (int)provider) return;
        data.aiProvider = (int)provider;
        SaveLoadHandler.Instance.SaveToDisk();
        ProviderChanged?.Invoke(provider);
    }

    public static string GetApiKey(AIProviderType provider)
    {
        var data = Data;
        if (data == null) return "";
        switch (provider)
        {
            case AIProviderType.Groq: return SecretProtector.Unprotect(data.groqApiKey);
            case AIProviderType.OpenAI: return SecretProtector.Unprotect(data.openAIApiKey);
            case AIProviderType.Claude: return SecretProtector.Unprotect(data.claudeApiKey);
            default: return "";
        }
    }

    public static void SetApiKey(AIProviderType provider, string key)
    {
        var data = Data;
        if (data == null) return;
        string stored = SecretProtector.Protect((key ?? "").Trim());
        switch (provider)
        {
            case AIProviderType.Groq: data.groqApiKey = stored; break;
            case AIProviderType.OpenAI: data.openAIApiKey = stored; break;
            case AIProviderType.Claude: data.claudeApiKey = stored; break;
            default: return;
        }
        SaveLoadHandler.Instance.SaveToDisk();
    }

    public static string GetModel(AIProviderType provider)
    {
        var data = Data;
        if (data == null) return "";
        switch (provider)
        {
            case AIProviderType.Groq: return data.groqModel ?? "";
            case AIProviderType.OpenAI: return data.openAIModel ?? "";
            case AIProviderType.Claude: return data.claudeModel ?? "";
            default: return "";
        }
    }

    public static void SetModel(AIProviderType provider, string model)
    {
        var data = Data;
        if (data == null) return;
        switch (provider)
        {
            case AIProviderType.Groq: data.groqModel = model ?? ""; break;
            case AIProviderType.OpenAI: data.openAIModel = model ?? ""; break;
            case AIProviderType.Claude: data.claudeModel = model ?? ""; break;
            default: return;
        }
        SaveLoadHandler.Instance.SaveToDisk();
    }

    public static string DisplayName(AIProviderType provider)
    {
        switch (provider)
        {
            case AIProviderType.Groq: return "Groq";
            case AIProviderType.OpenAI: return "OpenAI";
            case AIProviderType.Claude: return "Claude";
            default: return "Local AI";
        }
    }

    public static string CreditLine(AIProviderType provider)
    {
        switch (provider)
        {
            case AIProviderType.Groq: return "Powered by the Groq API with your own API key.\nNot affiliated with Groq, Inc.";
            case AIProviderType.OpenAI: return "Powered by the OpenAI API with your own API key.\nNot affiliated with OpenAI.";
            case AIProviderType.Claude: return "Powered by the Claude API with your own API key.\nNot affiliated with Anthropic.";
            default: return "";
        }
    }
}
