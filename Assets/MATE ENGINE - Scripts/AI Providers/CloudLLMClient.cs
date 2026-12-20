using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

public class CloudModelInfo
{
    public string id;
    public string displayName;
    public int maxOutputTokens;
    public bool supportsLowEffort;
    public long created;

    public string Label => string.IsNullOrEmpty(displayName) ? id : displayName;
}

public struct CloudChatMessage
{
    public string role;
    public string content;

    public CloudChatMessage(string role, string content)
    {
        this.role = role;
        this.content = content;
    }
}

public static class CloudLLMClient
{
    const string GroqBase = "https://api.groq.com/openai/v1";
    const string OpenAIBase = "https://api.openai.com/v1";
    const string ClaudeBase = "https://api.anthropic.com/v1";
    const string ClaudeVersion = "2026-10-21";
    const string ClaudeFallbackBeta = "server-side-fallback-2026-07-01";
    public const string DefaultClaudeModel = "claude-opus-5-5";

    static readonly string[] ClaudeFallbackModels = { "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-2", "claude-fable-5-1" };
    static readonly string[] OpenAIExcluded = { "audio", "realtime", "tts", "transcribe", "search", "image", "embedding", "moderation", "instruct", "codex", "computer-use", "deep-research" };
    static readonly string[] GroqExcluded = { "whisper", "tts", "guard", "playai", "orpheus" };

    static readonly Dictionary<string, CloudModelInfo> claudeModels = new Dictionary<string, CloudModelInfo>();
    static UnityWebRequest activeChat;
    static bool activeChatCancelled;

    class StreamState
    {
        public readonly StringBuilder text = new StringBuilder();
        public bool refused;
        public string error;
    }

    class SseDownloadHandler : DownloadHandlerScript
    {
        readonly Decoder decoder = Encoding.UTF8.GetDecoder();
        readonly StringBuilder line = new StringBuilder();
        readonly StringBuilder raw = new StringBuilder();
        readonly Action<string> onData;
        char[] chars = new char[8192];

        public string RawText => raw.ToString();

        public SseDownloadHandler(Action<string> onData) : base(new byte[8192])
        {
            this.onData = onData;
        }

        protected override bool ReceiveData(byte[] data, int dataLength)
        {
            if (data == null || dataLength <= 0) return true;
            if (chars.Length < dataLength + 4) chars = new char[dataLength + 4];
            int count = decoder.GetChars(data, 0, dataLength, chars, 0);
            if (raw.Length < 65536) raw.Append(chars, 0, Math.Min(count, 65536 - raw.Length));
            for (int i = 0; i < count; i++)
            {
                char c = chars[i];
                if (c == '\n') Emit();
                else if (c != '\r') line.Append(c);
            }
            return true;
        }

        protected override void CompleteContent()
        {
            if (line.Length > 0) Emit();
        }

        void Emit()
        {
            string l = line.ToString();
            line.Length = 0;
            if (l.StartsWith("data:", StringComparison.Ordinal)) onData?.Invoke(l.Substring(5).TrimStart());
        }
    }

    public static bool IsBusy => activeChat != null;

    public static void CancelActive()
    {
        if (activeChat == null) return;
        activeChatCancelled = true;
        activeChat.Abort();
    }

    public static IEnumerator ListModels(AIProviderType provider, string apiKey, Action<List<CloudModelInfo>> onSuccess, Action<string> onError)
    {
        if (provider == AIProviderType.Local) yield break;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            onError?.Invoke("ENTER API KEY");
            yield break;
        }

        var result = new List<CloudModelInfo>();
        if (provider == AIProviderType.Claude)
        {
            string afterId = null;
            for (int page = 0; page < 20; page++)
            {
                string url = ClaudeBase + "/models?limit=1000" + (afterId != null ? "&after_id=" + UnityWebRequest.EscapeURL(afterId) : "");
                using (var req = UnityWebRequest.Get(url))
                {
                    AddClaudeHeaders(req, apiKey, false);
                    req.timeout = 20;
                    yield return req.SendWebRequest();
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        onError?.Invoke(ShortError(req.responseCode));
                        yield break;
                    }
                    JObject root = TryParse(req.downloadHandler.text);
                    if (root == null)
                    {
                        onError?.Invoke("BAD RESPONSE");
                        yield break;
                    }
                    if (root["data"] is JArray data)
                    {
                        foreach (var m in data)
                        {
                            string id = (string)m["id"];
                            if (string.IsNullOrEmpty(id)) continue;
                            var info = new CloudModelInfo
                            {
                                id = id,
                                displayName = (string)m["display_name"],
                                maxOutputTokens = (int?)m["max_tokens"] ?? 0,
                                supportsLowEffort = (bool?)m.SelectToken("capabilities.effort.low.supported") ?? false
                            };
                            claudeModels[id] = info;
                            result.Add(info);
                        }
                    }
                    if ((bool?)root["has_more"] == true && root["last_id"] != null) afterId = (string)root["last_id"];
                    else break;
                }
            }
        }
        else
        {
            using (var req = UnityWebRequest.Get(BaseUrl(provider) + "/models"))
            {
                req.SetRequestHeader("Authorization", "Bearer " + apiKey.Trim());
                req.timeout = 20;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(ShortError(req.responseCode));
                    yield break;
                }
                JObject root = TryParse(req.downloadHandler.text);
                if (root == null)
                {
                    onError?.Invoke("BAD RESPONSE");
                    yield break;
                }
                if (root["data"] is JArray data)
                {
                    foreach (var m in data)
                    {
                        string id = (string)m["id"];
                        if (string.IsNullOrEmpty(id) || (bool?)m["active"] == false || !IsChatModel(provider, id)) continue;
                        result.Add(new CloudModelInfo { id = id, created = (long?)m["created"] ?? 0 });
                    }
                }
                result.Sort((a, b) => b.created != a.created ? b.created.CompareTo(a.created) : string.CompareOrdinal(a.id, b.id));
            }
        }

        if (result.Count == 0)
        {
            onError?.Invoke("NO MODELS FOUND");
            yield break;
        }
        onSuccess?.Invoke(result);
    }

    public static string PickDefaultModel(AIProviderType provider, List<CloudModelInfo> models)
    {
        if (models == null || models.Count == 0) return "";
        string[] preferred;
        switch (provider)
        {
            case AIProviderType.Claude: preferred = new[] { DefaultClaudeModel }; break;
            case AIProviderType.Groq: preferred = new[] { "llama-3.3-70b-versatile", "llama-3.1-8b-instant" }; break;
            default: preferred = new string[0]; break;
        }
        foreach (var p in preferred)
            foreach (var m in models)
                if (m.id == p) return m.id;
        if (provider == AIProviderType.OpenAI)
            foreach (var m in models)
                if (m.id.StartsWith("gpt-", StringComparison.Ordinal) && !m.id.Contains("mini") && !m.id.Contains("nano")) return m.id;
        return models[0].id;
    }

    public static IEnumerator StreamChat(AIProviderType provider, string apiKey, string model, string systemPrompt, List<CloudChatMessage> history, Action<string> onPartial, Action<string> onComplete, Action<string> onError)
    {
        string name = AIProviderConfig.DisplayName(provider);
        if (provider == AIProviderType.Local) yield break;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            onError?.Invoke($"No {name} API key set. Add it in Settings > AI.");
            yield break;
        }
        if (string.IsNullOrWhiteSpace(model))
        {
            onError?.Invoke($"No {name} model selected. Choose one in Settings > AI.");
            yield break;
        }

        var state = new StreamState();
        bool claude = provider == AIProviderType.Claude;
        string url = claude ? ClaudeBase + "/messages" : BaseUrl(provider) + "/chat/completions";
        string body = claude ? BuildClaudeBody(model, systemPrompt, history) : BuildOpenAIBody(model, systemPrompt, history);
        var handler = new SseDownloadHandler(data =>
        {
            if (claude) HandleClaudeData(data, state);
            else HandleOpenAIData(data, state);
        });

        using (var req = new UnityWebRequest(url, "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body)) { contentType = "application/json" };
            req.downloadHandler = handler;
            req.SetRequestHeader("Content-Type", "application/json");
            if (claude) AddClaudeHeaders(req, apiKey, UsesFallback(model));
            else req.SetRequestHeader("Authorization", "Bearer " + apiKey.Trim());

            activeChat = req;
            activeChatCancelled = false;
            var op = req.SendWebRequest();
            int lastLength = -1;
            while (!op.isDone)
            {
                if (state.text.Length != lastLength)
                {
                    lastLength = state.text.Length;
                    onPartial?.Invoke(state.text.ToString());
                }
                yield return null;
            }
            activeChat = null;

            string text = state.text.ToString();
            if (activeChatCancelled)
            {
                onComplete?.Invoke(text);
                yield break;
            }
            if (req.result != UnityWebRequest.Result.Success)
            {
                onError?.Invoke(LongError(name, req.responseCode, handler.RawText, req.error));
                yield break;
            }
            if (!string.IsNullOrEmpty(state.error) && text.Length == 0)
            {
                onError?.Invoke($"{name}: {state.error}");
                yield break;
            }
            if (state.refused && text.Trim().Length == 0) text = "(The model declined to answer this message.)";
            onPartial?.Invoke(text);
            onComplete?.Invoke(text);
        }
    }

    static string BaseUrl(AIProviderType provider) => provider == AIProviderType.Groq ? GroqBase : OpenAIBase;

    static bool IsChatModel(AIProviderType provider, string id)
    {
        string lower = id.ToLowerInvariant();
        if (provider == AIProviderType.Groq)
        {
            foreach (var x in GroqExcluded) if (lower.Contains(x)) return false;
            return true;
        }
        bool family = lower.StartsWith("gpt-") || lower.StartsWith("chatgpt-") || (lower.Length > 1 && lower[0] == 'o' && char.IsDigit(lower[1]));
        if (!family) return false;
        foreach (var x in OpenAIExcluded) if (lower.Contains(x)) return false;
        return true;
    }

    static bool UsesFallback(string model)
    {
        foreach (var m in ClaudeFallbackModels) if (m == model) return true;
        return false;
    }

    static void AddClaudeHeaders(UnityWebRequest req, string apiKey, bool fallbackBeta)
    {
        req.SetRequestHeader("x-api-key", apiKey.Trim());
        req.SetRequestHeader("anthropic-version", ClaudeVersion);
        if (fallbackBeta) req.SetRequestHeader("anthropic-beta", ClaudeFallbackBeta);
    }

    static List<CloudChatMessage> Normalize(List<CloudChatMessage> history)
    {
        var result = new List<CloudChatMessage>();
        if (history == null) return result;
        foreach (var m in history)
        {
            if (string.IsNullOrWhiteSpace(m.content)) continue;
            string role = m.role == "assistant" ? "assistant" : "user";
            if (result.Count == 0 && role == "assistant") continue;
            if (result.Count > 0 && result[result.Count - 1].role == role)
            {
                var last = result[result.Count - 1];
                result[result.Count - 1] = new CloudChatMessage(role, last.content + "\n\n" + m.content);
            }
            else result.Add(new CloudChatMessage(role, m.content));
        }
        return result;
    }

    static string BuildOpenAIBody(string model, string systemPrompt, List<CloudChatMessage> history)
    {
        var messages = new JArray();
        if (!string.IsNullOrWhiteSpace(systemPrompt)) messages.Add(new JObject { ["role"] = "system", ["content"] = systemPrompt });
        foreach (var m in Normalize(history)) messages.Add(new JObject { ["role"] = m.role, ["content"] = m.content });
        var body = new JObject { ["model"] = model, ["messages"] = messages, ["stream"] = true };
        return body.ToString(Formatting.None);
    }

    static string BuildClaudeBody(string model, string systemPrompt, List<CloudChatMessage> history)
    {
        var messages = new JArray();
        foreach (var m in Normalize(history)) messages.Add(new JObject { ["role"] = m.role, ["content"] = m.content });
        claudeModels.TryGetValue(model, out var info);
        int maxTokens = info != null && info.maxOutputTokens > 0 ? Math.Min(info.maxOutputTokens, 64000) : 8192;
        var body = new JObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["stream"] = true,
            ["messages"] = messages
        };
        if (!string.IsNullOrWhiteSpace(systemPrompt)) body["system"] = systemPrompt;
        if (info != null && info.supportsLowEffort) body["output_config"] = new JObject { ["effort"] = "low" };
        if (UsesFallback(model)) body["fallbacks"] = "default";
        return body.ToString(Formatting.None);
    }

    static void HandleClaudeData(string data, StreamState state)
    {
        JObject o = TryParse(data);
        if (o == null) return;
        string type = (string)o["type"];
        if (type == "content_block_delta")
        {
            var delta = o["delta"];
            if (delta != null && (string)delta["type"] == "text_delta") state.text.Append((string)delta["text"]);
        }
        else if (type == "message_delta")
        {
            if ((string)o.SelectToken("delta.stop_reason") == "refusal") state.refused = true;
        }
        else if (type == "error")
        {
            state.error = (string)o.SelectToken("error.message") ?? "error";
        }
    }

    static void HandleOpenAIData(string data, StreamState state)
    {
        if (data == "[DONE]") return;
        JObject o = TryParse(data);
        if (o == null) return;
        var error = o["error"];
        if (error != null && error.Type != JTokenType.Null)
        {
            state.error = (string)error["message"] ?? error.ToString(Formatting.None);
            return;
        }
        var content = o.SelectToken("choices[0].delta.content");
        if (content != null && content.Type == JTokenType.String) state.text.Append((string)content);
    }

    static JObject TryParse(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JObject.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static string ShortError(long code)
    {
        if (code == 401 || code == 403) return "INVALID API KEY";
        if (code == 429) return "RATE LIMITED, TRY AGAIN";
        if (code == 0) return "NO CONNECTION";
        return "ERROR " + code;
    }

    static string LongError(string provider, long code, string raw, string fallback)
    {
        string message = null;
        JObject o = TryParse(raw != null ? raw.Trim() : null);
        if (o != null) message = (string)o.SelectToken("error.message");
        if (string.IsNullOrEmpty(message)) message = fallback;
        if (code == 401 || code == 403) return $"{provider}: the API key was rejected ({code}). Check it in Settings > AI.";
        if (code == 0) return $"{provider}: no connection ({message}).";
        return $"{provider} error {code}: {message}";
    }
}
