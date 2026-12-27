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

        var provider = model.Provider.ToLowerInvariant();
        string? key = provider switch
        {
            "openrouter" => _openRouterKey,
            "fireworks-ai" => _fireworksKey,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(key))
        {
            var needed = provider == "fireworks-ai" ? "FIREWORKS_API_KEY" : "OPENROUTER_API_KEY";
            return (Fail($"Configure {needed} to synthesize with {modelId}. Search results still work without it.", "unavailable"), 400);
        }

        var endpoint = !string.IsNullOrWhiteSpace(_baseUrlOverride)
            ? _baseUrlOverride!
            : provider == "fireworks-ai"
                ? "https://api.fireworks.ai/inference/v1/chat/completions"
                : "https://openrouter.ai/api/v1/chat/completions";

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
            max_tokens = 500
        }), Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (Fail($"Model provider returned HTTP {(int)resp.StatusCode}.", "unavailable"), 502);

            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0
                ? choices[0].GetProperty("message").GetProperty("content").GetString() ?? ""
                : "";
            if (string.IsNullOrWhiteSpace(text))
                return (Fail("Model returned an empty answer.", "unavailable"), 502);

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

    private static SearchSummary Fail(string message, string status) => new()
    {
        Status = status,
        Message = message
    };

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
