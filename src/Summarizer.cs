using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FamilySearch;

// Optional, explicitly-triggered synthesis using the cheap model selected in the picker.
// Grounded strictly in the stored search result snippets, with [n] citation markers.
public sealed class Summarizer
{
    private readonly HttpClient _http;
    private readonly ModelCatalog _catalog;
    private readonly string? _openRouterKey;
    private readonly string? _fireworksKey;
    private readonly string? _baseUrlOverride;

    public Summarizer(HttpClient http, ModelCatalog catalog, string? openRouterKey, string? fireworksKey, string? baseUrlOverride)
    {
        _http = http;
        _catalog = catalog;
        _openRouterKey = openRouterKey;
        _fireworksKey = fireworksKey;
        _baseUrlOverride = baseUrlOverride;
    }

    public async Task<(SearchSummary Summary, int Status)> SynthesizeAsync(
        string query, string modelId, List<SearchHit> sources, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return (Fail("Choose a model from the top-10 picker first.", "rejected"), 400);
        if (sources.Count == 0)
            return (Fail("No stored results to summarize for this search.", "rejected"), 400);

        var catalog = await _catalog.GetTop10Async(false, ct);
        var model = catalog.Top10.FirstOrDefault(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase));
        if (model is null)
            return (Fail("Selected model is not in the curated top-10 catalog.", "rejected"), 400);

        var (endpoint, key, provider) = ResolveModel(model, "OPENROUTER_API_KEY");
        if (key is null)
        {
            var needed = provider == "fireworks-ai" ? "FIREWORKS_API_KEY" : "OPENROUTER_API_KEY";
            return (Fail($"Configure {needed} to synthesize with {modelId}. Search results still work without it.", "unavailable"), 400);
        }

        var top = sources.Take(6).ToList();
        var numbered = string.Join("\n", top.Select((s, i) =>
            $"[{i + 1}] {s.Title}\nURL: {s.Url}\nTEXT: {Truncate(s.Snippet, 700)}"));
        var prompt =
            "You are a concise, strictly grounded search assistant for a family. " +
            "Using ONLY the numbered sources below, answer the query in 3-5 short bullet points. " +
            "Every bullet MUST cite one or more sources with inline markers like [1] or [1][3]. " +
            "Do not invent facts, URLs, dates, or code that are not present in the sources. " +
            "If the sources do not contain enough information, say 'The returned sources do not contain enough detail.' " +
            "End with a one-line 'Sources checked:' list of the [n] numbers you used.\n\n" +
            $"QUERY: {query}\n\nSOURCES:\n{numbered}";

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = modelId,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0.1,
            max_tokens = 1800
        }), Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (Fail(FriendlyHttpError((int)resp.StatusCode), "unavailable"), 502);

            using var doc = JsonDocument.Parse(body);
            var text = ExtractContent(doc.RootElement);
            if (string.IsNullOrWhiteSpace(text))
                return (Fail("Model returned an empty answer (reasoning-only or token-capped). Try another model from the top-10 list.", "unavailable"), 502);

            return (new SearchSummary
            {
                Text = text.Trim(),
                ModelId = modelId,
                Provider = provider,
                Status = "generated",
                Message = "Grounded in the search results above; verify against the cited sources."
            }, 200);
        }
        catch (Exception ex)
        {
            return (Fail("Model provider unavailable: " + ex.Message, "unavailable"), 502);
        }
    }

    // Explicit opt-in: answer a topic from model training knowledge only, with no live web
    // retrieval and no citations. Honest fallback for conceptual questions, never masquerading
    // as a fresh, grounded search result.
    public async Task<(SearchSummary Summary, int Status)> AnswerFromKnowledgeAsync(
        string query, string modelId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return (Fail("Choose a model from the top-10 picker first.", "rejected"), 400);
        if (string.IsNullOrWhiteSpace(query) || query.Length > 500)
            return (Fail("Enter a query (up to 500 characters).", "rejected"), 400);

        var catalog = await _catalog.GetTop10Async(false, ct);
        var model = catalog.Top10.FirstOrDefault(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase));
        if (model is null)
            return (Fail("Selected model is not in the curated top-10 catalog.", "rejected"), 400);

        var (endpoint, key, provider) = ResolveModel(model, "OPENROUTER_API_KEY");
        if (key is null)
        {
            var needed = provider == "fireworks-ai" ? "FIREWORKS_API_KEY" : "OPENROUTER_API_KEY";
            return (Fail($"Configure {needed} to answer with {modelId}.", "unavailable"), 400);
        }

        var prompt =
            "You are a concise, helpful assistant answering from your own training knowledge only. " +
            "You have NO live web access and NO search results. Answer the topic in 3-5 short bullet points. " +
            "Do not invent citations, URLs, or exact post-cutoff facts. If the question is time-sensitive, " +
            "version-specific, or outside your knowledge, say so plainly and recommend enabling a search provider.\n\n" +
            $"TOPIC: {query}";

        return await CallModelAsync(prompt, modelId, provider, endpoint, key,
            "Model knowledge only — no live search and no citations; verify time-sensitive facts.", ct);
    }

    // Pointwise LLM-as-reranker: score top candidates 0-10 on query relevance with a one-line reason.
    // Opt-in only; never fakes a score when keys are absent.
    public async Task<(List<SearchHit> Hits, string Status, string Message, string Provider)> RerankAsync(
        string query, string modelId, List<SearchHit> hits, CancellationToken ct)
    {
        if (hits.Count == 0)
            return (hits, "rejected", "No results to rerank.", "");
        var catalog = await _catalog.GetTop10Async(false, ct);
        var model = catalog.Top10.FirstOrDefault(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase));
        if (model is null)
            return (hits, "rejected", "Selected model is not in the curated top-10 catalog.", "");

        var (endpoint, key, provider) = ResolveModel(model, "OPENROUTER_API_KEY");
        if (key is null)
        {
            var needed = provider == "fireworks-ai" ? "FIREWORKS_API_KEY" : "OPENROUTER_API_KEY";
            return (hits, "unavailable", $"Configure {needed} to enable smart rerank with {modelId}.", provider);
        }

        var top = hits.Take(8).ToList();
        var numbered = string.Join("\n", top.Select((s, i) =>
            $"[{i + 1}] {s.Title}\nURL: {s.Url}\nTEXT: {Truncate(s.Snippet, 400)}"));
        var prompt =
            "Score each search result for how well it answers the user's query, on a 0-10 integer scale. " +
            "Prefer authoritative official documentation, source repos and direct Q&A; penalize generic homepages and off-topic pages. " +
            "Return ONLY a JSON array of objects: [{\"index\":1,\"score\":9,\"reason\":\"short reason\"}], " +
            "one object per numbered result. No prose, no markdown fences.\n\n" +
            $"QUERY: {query}\n\nRESULTS:\n{numbered}";

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = modelId,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0,
            max_tokens = 1800
        }), Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (hits, "unavailable", FriendlyHttpError((int)resp.StatusCode), provider);
            using var doc = JsonDocument.Parse(body);
            var text = ExtractContent(doc.RootElement);
            var cleaned = text.Trim();
            if (cleaned.StartsWith("```", StringComparison.Ordinal))
            {
                var start = cleaned.IndexOf('[');
                var end = cleaned.LastIndexOf(']');
                if (start >= 0 && end > start) cleaned = cleaned[start..(end + 1)];
            }
            using var arrDoc = JsonDocument.Parse(cleaned);
            if (arrDoc.RootElement.ValueKind != JsonValueKind.Array)
                return (hits, "unavailable", "Model did not return a score array.", provider);

            foreach (var item in arrDoc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("index", out var idxEl) || !idxEl.TryGetInt32(out var idx)) continue;
                if (idx < 1 || idx > top.Count) continue;
                double score = item.TryGetProperty("score", out var scEl) && scEl.TryGetDouble(out var s) ? s : 0;
                var reason = item.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "" : "";
                top[idx - 1].RerankScore = Math.Clamp(score, 0, 10);
                top[idx - 1].RerankReason = Truncate(reason, 160);
            }
            var reordered = top.OrderByDescending(h => h.RerankScore ?? 0).ThenByDescending(h => h.Score).ToList();
            reordered.AddRange(hits.Skip(8));
            return (reordered, "reranked", $"Reranked top {top.Count} candidates with {modelId} ({provider}).", provider);
        }
        catch (Exception ex)
        {
            var friendly = ex is System.Text.Json.JsonException
                ? "Model did not return valid JSON scores (empty or reasoning-only response). Try another model."
                : "Rerank failed: " + ex.Message;
            return (hits, "unavailable", friendly, provider);
        }
    }

    private static string ExtractContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) return "";
        var msg = choices[0].GetProperty("message");
        if (msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
            return c.GetString() ?? "";
        // Never ship reasoning/reasoning_content as an answer: surface the honest
        // "reasoning-only response" error instead so the user can pick another model.
        return "";
    }

    private static string FriendlyHttpError(int status) => status switch
    {
        401 => "Model provider rejected the API key (HTTP 401). Check OPENROUTER_API_KEY / FIREWORKS_API_KEY in .env.",
        402 => "Model provider requires credits or a paid plan for this model (HTTP 402).",
        403 => "Your model key does not have access to this model (HTTP 403). Choose a different model or check provider permissions.",
        429 => "Model provider rate-limited or quota-limited this key (HTTP 429). Try a different model or wait before retrying.",
        _ => $"Model provider returned HTTP {status}."
    };

    private async Task<(SearchSummary Summary, int Status)> CallModelAsync(
        string prompt, string modelId, string provider, string endpoint, string key,
        string successMessage, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = modelId,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0.1,
            max_tokens = 1800
        }), Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (Fail(FriendlyHttpError((int)resp.StatusCode), "unavailable"), 502);

            using var doc = JsonDocument.Parse(body);
            var text = ExtractContent(doc.RootElement);
            if (string.IsNullOrWhiteSpace(text))
                return (Fail("Model returned an empty answer (reasoning-only or token-capped). Try another model from the top-10 list.", "unavailable"), 502);

            return (new SearchSummary
            {
                Text = text.Trim(),
                ModelId = modelId,
                Provider = provider,
                Status = "generated",
                Message = successMessage
            }, 200);
        }
        catch (Exception ex)
        {
            return (Fail("Model provider unavailable: " + ex.Message, "unavailable"), 502);
        }
    }

    public (string Endpoint, string? Key, string Provider) ResolveModel(ModelEntry model, string neededEnv)
    {
        var provider = model.Provider.ToLowerInvariant();
        string? key = provider switch
        {
            "openrouter" => _openRouterKey,
            "fireworks-ai" => _fireworksKey,
            _ => null
        };
        var endpoint = !string.IsNullOrWhiteSpace(_baseUrlOverride)
            ? _baseUrlOverride!
            : provider == "fireworks-ai"
                ? "https://api.fireworks.ai/inference/v1/chat/completions"
                : "https://openrouter.ai/api/v1/chat/completions";
        return (endpoint, string.IsNullOrWhiteSpace(key) ? null : key, provider);
    }

    private static SearchSummary Fail(string message, string status) => new()
    {
        Status = status,
        Message = message
    };

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
