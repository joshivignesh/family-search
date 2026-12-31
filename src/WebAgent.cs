using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace FamilySearch;

public sealed record AgentStep(string Tool, string Query, int ResultCount, int Ms);
public sealed record AgentResponse(
    string Text,
    string ModelId,
    string Provider,
    string Status,
    string Message,
    List<AgentStep> Steps,
    List<SearchHit> Sources,
    int Attempts = 1);

// Model-driven tool-use mode: the selected model decides when to call web_search,
// which executes against the configured Perplexity / Serper provider(s).
// Still bounded (max 3 tool rounds, 2 calls/round) and honest about sources.
public sealed class WebAgent
{
    private readonly HttpClient _http;
    private readonly ModelCatalog _catalog;
    private readonly Summarizer _summarizer;
    private readonly ISearchProvider[] _providers;

    public WebAgent(HttpClient http, ModelCatalog catalog, Summarizer summarizer, IEnumerable<ISearchProvider> providers)
    {
        _http = http;
        _catalog = catalog;
        _summarizer = summarizer;
        _providers = providers.ToArray();
    }

    public async Task<(AgentResponse Response, int Status)> RunAsync(string query, string modelId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return (Fail("Choose a model from the top-10 picker first.", "rejected"), 400);
        if (string.IsNullOrWhiteSpace(query) || query.Length > 500)
            return (Fail("Enter a query (up to 500 characters).", "rejected"), 400);

        var catalog = await _catalog.GetTop10Async(false, ct);
        var model = catalog.Top10.FirstOrDefault(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase));
        if (model is null)
            return (Fail("Selected model is not in the curated top-10 catalog.", "rejected"), 400);

        var (endpoint, key, provider) = _summarizer.ResolveModel(model, "OPENROUTER_API_KEY");
        if (key is null)
        {
            var needed = provider == "fireworks-ai" ? "FIREWORKS_API_KEY" : "OPENROUTER_API_KEY";
            return (Fail($"Configure {needed} to use {modelId}.", "unavailable"), 400);
        }

        var searchProvider = _providers
            .OrderByDescending(p => p.Name.Equals("perplexity", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => p.Name.Equals("serper", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(p => p.Name is not ("UnconfiguredProvider") && !p.Name.StartsWith("unconfigured", StringComparison.OrdinalIgnoreCase));
        if (searchProvider is null)
            return (Fail("Configure PERPLEXITY_API_KEY or SERPER_API_KEY so the model has a web_search tool.", "unavailable"), 400);

        var messages = new List<object>
        {
            new { role = "system", content =
                "You are a concise, accurate research assistant for a family. " +
                "Use the web_search tool whenever the question concerns current versions, dates, news, " +
                "release notes, or facts that may have changed after your training cutoff. " +
                "Cite numbered tool results inline like [1] or [1][2], using no more than 8 sources. " +
                "Format the answer as clean markdown with short ## headings and bullet lists; avoid raw page dumps. " +
                "Never invent URLs or citations. " +
                "If web_search is unavailable or returns no useful results, say so honestly." },
            new { role = "user", content = query }
        };

        var tools = new object[]
        {
            new { type = "function", function = new
            {
                name = "web_search",
                description = "Search the live web and return concise titled sources with URLs and excerpts.",
                parameters = new
                {
                    type = "object",
                    properties = new { query = new { type = "string", description = "The search query" } },
                    required = new[] { "query" }
                }
            } }
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(55));
        ct = timeout.Token;

        async Task<(HttpResponseMessage Resp, string Body)> CallModelAsync(object payload)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var resp = await _http.SendAsync(req, ct);
            return (resp, await resp.Content.ReadAsStringAsync(ct));
        }

        var steps = new List<AgentStep>();
        var sources = new List<SearchHit>();
        string? finalText = null;

        var maxRounds = modelId.Contains(":free", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        for (var round = 0; round < maxRounds; round++)
        {
            var (resp, text) = await CallModelAsync(new
            {
                model = modelId,
                messages,
                tools,
                tool_choice = "auto",
                temperature = 0.1,
                max_tokens = 1100
            });
            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                    return (Fail($"Model provider returned HTTP {(int)resp.StatusCode}. Try another model or wait.", "unavailable"), 502);

                using var doc = JsonDocument.Parse(text);
                var message = doc.RootElement.GetProperty("choices")[0].GetProperty("message");

                if (!message.TryGetProperty("tool_calls", out var calls) || calls.GetArrayLength() == 0)
                {
                    finalText = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                        ? c.GetString() : null;
                    break;
                }

                messages.Add(new
                {
                    role = "assistant",
                    content = message.TryGetProperty("content", out var ac) && ac.ValueKind == JsonValueKind.String ? ac.GetString() : "",
                    tool_calls = calls.Clone()
                });

                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var call in calls.EnumerateArray().Take(round == 0 ? 3 : 2))
                {
                    var id = call.GetProperty("id").GetString() ?? "";
                    var fn = call.GetProperty("function");
                    var argsJson = fn.GetProperty("arguments").GetString() ?? "{}";
                    string searchQuery;
                    try { searchQuery = JsonDocument.Parse(argsJson).RootElement.GetProperty("query").GetString() ?? query; }
                    catch { searchQuery = query; }
                    if (!used.Add(searchQuery.Trim().ToLowerInvariant())) continue;

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string toolContent;
                    try
                    {
                        var payload = await searchProvider.FetchAsync(searchQuery, "fast", ct);
                        var numbered = new List<object>();
                        foreach (var hit in payload.Hits.Take(8))
                        {
                            var (excerpt, _) = SnippetComposer.Compose(hit.Snippet, hit.Title, searchQuery);
                            hit.Snippet = excerpt;
                            hit.SnippetExpanded = "";
                            hit.Url = SafeUrl(hit.Url);
                            hit.Domain = Uri.TryCreate(hit.Url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
                            hit.SnippetKind = (hit.SnippetKind ?? "Web") + " · excerpt";
                            if (string.IsNullOrWhiteSpace(hit.Url)) continue;
                            if (Regex.IsMatch(hit.Title ?? "", @"showing archive results|archive results for", RegexOptions.IgnoreCase)) continue;
                            var norm = Regex.Replace((hit.Title ?? "").ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                            if (sources.Any(s => s.Url == hit.Url ||
                                (norm.Length >= 18 && Regex.Replace((s.Title ?? "").ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim() == norm)))
                                continue;
                            sources.Add(hit);
                            var sourceNo = sources.FindIndex(s => s.Url == hit.Url) + 1;
                            numbered.Add(new { n = sourceNo, title = hit.Title, url = hit.Url, date = hit.Date, snippet = excerpt });
                        }
                        toolContent = JsonSerializer.Serialize(new { query = searchQuery, results = numbered });
                        steps.Add(new AgentStep("web_search", searchQuery, numbered.Count, (int)sw.ElapsedMilliseconds));
                    }
                    catch (Exception ex)
                    {
                        toolContent = JsonSerializer.Serialize(new { query = searchQuery, error = ex.Message });
                        steps.Add(new AgentStep("web_search", searchQuery, 0, (int)sw.ElapsedMilliseconds));
                    }
                    messages.Add(new { role = "tool", tool_call_id = id, content = toolContent });
                }
            }
        }

        // Force a final answer after the bounded tool rounds instead of looping forever.
        if (string.IsNullOrWhiteSpace(finalText) && steps.Count > 0)
        {
            messages.Add(new { role = "user", content = "Stop searching now. Answer the original question using the web results already provided, citing [n] where relevant." });
            var (finalResp, finalBody) = await CallModelAsync(new
            {
                model = modelId,
                messages,
                tool_choice = "none",
                temperature = 0.1,
                max_tokens = 1500
            });
            using (finalResp)
            {
                if (finalResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(finalBody);
                    var msg = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
                    finalText = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                        ? c.GetString() : null;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(finalText))
            return (new AgentResponse("", modelId, provider, "unavailable",
                "Model returned an empty answer after web_search (reasoning-only or token-capped). Try another model.",
                steps, sources.Take(10).ToList()), 502);

        var via = searchProvider.Name.Equals("perplexity", StringComparison.OrdinalIgnoreCase) ? "Perplexity" : "Serper";
        return (new AgentResponse(
            finalText.Trim(),
            modelId,
            provider,
            "generated",
            steps.Count > 0
                ? $"Agent made {steps.Count} web_search call(s) via {via}; verify against the numbered sources."
                : "Answered without calling web_search; no live sources were fetched.",
            steps,
            sources.Take(10).ToList()), 200);
    }

    private static string SafeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return "";
        return (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u.ToString() : "";
    }

    private static AgentResponse Fail(string message, string status) =>
        new("", "", "", status, message, new List<AgentStep>(), new List<SearchHit>());
}
