using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FamilySearch;

public sealed class ProviderPayload
{
    public List<SearchHit> Hits { get; set; } = new();
    public InstantAnswer? Answer { get; set; }
    public List<string> RelatedSearches { get; set; } = new();
    public List<RelatedQuestion> RelatedQuestions { get; set; } = new();
}

public interface ISearchProvider
{
    string Name { get; }
    double Weight { get; }
    Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct);
    Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct) =>
        SearchAsync(query, ct);

    // Full provider payload: hits + optional direct answer / related searches (Serper).
    async Task<ProviderPayload> FetchAsync(string query, string? searchType, CancellationToken ct)
    {
        var hits = await SearchAsync(query, searchType, ct);
        return new ProviderPayload { Hits = hits };
    }
}

// Deterministic fixtures. NEVER presented as live results: Mode=demo in every response.
public sealed class DemoProvider : ISearchProvider
{
    private readonly bool _perplexityFlavour;

    public string Name { get; }
    public double Weight { get; }

    public DemoProvider(string name, double weight, bool perplexityFlavour)
    {
        Name = name;
        Weight = weight;
        _perplexityFlavour = perplexityFlavour;
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        SearchAsync(query, null, ct);

    public Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct)
    {
        var q = query.Trim();
        var hits = new List<SearchHit>();

        // Synthetic, query-specific fixtures for the demo query so the UI shows realistic
        // result richness. Still explicitly labelled DEMO FIXTURES everywhere.
        if (q.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
        {
            if (!_perplexityFlavour)
            {
                hits.Add(Hit("Rate limiting middleware in ASP.NET Core | Microsoft Learn",
                    "https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit",
                    "Configure RateLimiterOptions with fixed window, sliding window, token bucket, concurrency and queue policies; examples for UseRateLimiter and named policies.", 1, "2026-11-18"));
                hits.Add(Hit("System.Threading.RateLimiting | dotnet/runtime",
                    "https://github.com/dotnet/runtime/tree/main/src/libraries/System.Threading.RateLimiting",
                    "Core rate-limiting primitives (ConcurrencyLimiter, TokenBucketRateLimiter, SlidingWindowRateLimiter) and .NET 10 runtime implementation.", 2, "2026-12-12"));
                hits.Add(Hit("Implement rate limiting in .NET 10 APIs — Stack Overflow",
                    "https://stackoverflow.com/questions/tagged/asp.net-core-rate-limiting",
                    "Community answers with code examples for IP-based limits, 429 responses, Retry-After headers and distributed limits.", 3, "2026-10-05"));
            }
            else
            {
                hits.Add(Hit("Rate limiting middleware in ASP.NET Core | Microsoft Learn",
                    "https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit",
                    "Official guide: AddRateLimiter, MapRateLimit, partition keys by client IP, and return 429 with Retry-After when a lease cannot be acquired.", 1, "2026-11-18"));
                hits.Add(Hit("What's new in ASP.NET Core 10 — rate limiting",
                    "https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-10",
                    "Release notes covering .NET 10 rate limiting updates, middleware defaults and configuration APIs.", 2, "2026-11-10"));
                hits.Add(Hit("System.Threading.RateLimiting | dotnet/runtime",
                    "https://github.com/dotnet/runtime/tree/main/src/libraries/System.Threading.RateLimiting",
                    "Source and tests for rate limiter algorithms used by ASP.NET Core rate limiting middleware in .NET 10.", 3, "2026-12-12"));
                hits.Add(Hit("Perplexity Search API quickstart",
                    "https://docs.perplexity.ai/docs/search/quickstart",
                    "POST /search returns ranked web results as JSON with query-relevant page text.", 4, "2026-11-20"));
            }
            return Task.FromResult(hits);
        }

        if (!_perplexityFlavour)
        {
            // simulated Google-style SERP ordering
            hits.Add(Hit(".NET documentation | Microsoft Learn", "https://learn.microsoft.com/en-us/dotnet/", $"Official documentation and tutorials for {q}.", 1));
            hits.Add(Hit("Stack Overflow - .NET questions", "https://stackoverflow.com/questions/tagged/dotnet", $"Community Q&A about {q}, with code examples and accepted answers.", 2));
            hits.Add(Hit("dotnet/runtime - GitHub", "https://github.com/dotnet/runtime", $"Source code and issues for the .NET runtime, related to {q}.", 3));
        }
        else
        {
            // simulated Perplexity Search API ordering: overlapping URLs, extra row, extracted text
            hits.Add(Hit("dotnet/runtime - GitHub", "https://github.com/dotnet/runtime", $"The runtime repository contains the implementation of {q}, including the CLR and base libraries.", 1, "2026-11-02"));
            hits.Add(Hit(".NET documentation | Microsoft Learn", "https://learn.microsoft.com/en-us/dotnet/", $"Guides, API reference and samples for {q}, maintained by Microsoft.", 2, "2026-12-10"));
            hits.Add(Hit("Perplexity Search API quickstart", "https://docs.perplexity.ai/docs/search/quickstart", "POST /search returns ranked web results as JSON with query-relevant page text.", 3, "2026-11-20"));
            hits.Add(Hit("Stack Overflow - .NET questions", "https://stackoverflow.com/questions/tagged/dotnet", $"Discussions of {q} from developers, with voting and edits.", 4));
        }

        return Task.FromResult(hits);
    }

    private static SearchHit Hit(string title, string url, string snippet, int rank, string? date = null) =>
        new() { Title = title, Url = url, Snippet = snippet, SourceRank = rank, Date = date, SnippetKind = "Demo snippet" };
}

public sealed class SerperProvider : ISearchProvider
{
    private readonly HttpClient _http;
    private readonly string _key;
    private readonly string _endpoint;

    public string Name => "serper";
    public double Weight => 1.0;

    public SerperProvider(HttpClient http, string key, string? endpoint = null)
    {
        _http = http;
        _key = key;
        _endpoint = SearchEndpoint.NormaliseEndpoint(endpoint, "https://google.serper.dev/search");
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        SearchAsync(query, null, ct);

    public async Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct)
    {
        var payload = await FetchAsync(query, searchType, ct);
        return payload.Hits;
    }

    public async Task<ProviderPayload> FetchAsync(string query, string? searchType, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        req.Headers.Add("X-API-KEY", _key);
        req.Content = new StringContent(JsonSerializer.Serialize(new { q = query, num = 10 }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var payload = new ProviderPayload();

        if (doc.RootElement.TryGetProperty("organic", out var organic))
        {
            var rank = 1;
            foreach (var item in organic.EnumerateArray())
            {
                var url = Get(item, "link");
                if (string.IsNullOrWhiteSpace(url)) continue;
                payload.Hits.Add(new SearchHit
                {
                    Title = Get(item, "title"),
                    Url = url,
                    Snippet = Get(item, "snippet"),
                    Date = NullIfEmpty(Get(item, "date")),
                    SourceRank = rank++,
                    SnippetKind = "Google snippet"
                });
            }
        }

        if (doc.RootElement.TryGetProperty("answerBox", out var box) && box.ValueKind == JsonValueKind.Object)
        {
            var snippet = Get(box, "snippet");
            if (!string.IsNullOrWhiteSpace(snippet))
            {
                var url = Get(box, "link");
                payload.Answer = new InstantAnswer
                {
                    Kind = "answerBox",
                    Title = Get(box, "title"),
                    Snippet = snippet,
                    Url = url,
                    Domain = DomainOf(url),
                    Source = "Serper answerBox (Google direct answer)"
                };
            }
        }
        if (payload.Answer is null && doc.RootElement.TryGetProperty("knowledgeGraph", out var kg) && kg.ValueKind == JsonValueKind.Object)
        {
            var snippet = Get(kg, "description");
            if (!string.IsNullOrWhiteSpace(snippet))
            {
                var url = Get(kg, "website");
                payload.Answer = new InstantAnswer
                {
                    Kind = "knowledgeGraph",
                    Title = Get(kg, "title"),
                    Snippet = snippet,
                    Url = url,
                    Domain = DomainOf(url),
                    Source = "Serper knowledgeGraph"
                };
            }
        }
        if (doc.RootElement.TryGetProperty("relatedSearches", out var related) && related.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in related.EnumerateArray())
            {
                var q = Get(item, "query");
                if (!string.IsNullOrWhiteSpace(q) && payload.RelatedSearches.Count < 6)
                    payload.RelatedSearches.Add(q);
            }
        }
        if (doc.RootElement.TryGetProperty("peopleAlsoAsk", out var paa) && paa.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in paa.EnumerateArray())
            {
                var q = Get(item, "question");
                if (!string.IsNullOrWhiteSpace(q) && payload.RelatedQuestions.Count < 4)
                    payload.RelatedQuestions.Add(new RelatedQuestion
                    {
                        Question = q,
                        Snippet = Get(item, "snippet"),
                        Url = Get(item, "link")
                    });
            }
        }
        return payload;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    private static string DomainOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "";
}

public sealed class PerplexityProvider : ISearchProvider
{
    private readonly HttpClient _http;
    private readonly string _key;
    private readonly string _searchType;
    private readonly string _endpoint;

    public string Name => "perplexity";
    public double Weight => 1.1;

    public PerplexityProvider(HttpClient http, string key, string searchType, string? endpoint = null)
    {
        _http = http;
        _key = key;
        _searchType = searchType;
        _endpoint = SearchEndpoint.NormaliseEndpoint(endpoint, "https://api.perplexity.ai/search");
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        SearchAsync(query, null, ct);

    public async Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        req.Content = new StringContent(
            JsonSerializer.Serialize(new { query, max_results = 10, search_type = searchType ?? _searchType }),
            Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("results", out var results))
            return new List<SearchHit>();

        var hits = new List<SearchHit>();
        var rank = 1;
        foreach (var item in results.EnumerateArray())
        {
            var url = Get(item, "url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            hits.Add(new SearchHit
            {
                Title = Get(item, "title"),
                Url = url,
                Snippet = Get(item, "snippet"),
                Date = NullIfEmpty(Get(item, "date")) ?? NullIfEmpty(Get(item, "last_updated")),
                SourceRank = rank++,
                SnippetKind = "Query-extracted"
            });
        }
        return hits;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
}

// Live mode with a missing provider key: fail honestly, never silently substitute fixtures.
public sealed class UnconfiguredProvider : ISearchProvider
{
    public string Name { get; }
    public double Weight { get; }
    private readonly string _envName;

    public UnconfiguredProvider(string name, double weight, string envName)
    {
        Name = name;
        Weight = weight;
        _envName = envName;
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        throw new InvalidOperationException(_envName + " not configured in .env");

    public Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct) =>
        SearchAsync(query, ct);
}

internal static class SearchEndpoint
{
    // Accepts either a full endpoint (…/search) or a base URL (https://api.perplexity.ai/v1)
    // and normalizes it so a custom PERPLEXITY_BASE_URL / SERPER_BASE_URL actually works.
    public static string NormaliseEndpoint(string? endpoint, string defaultUrl)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return defaultUrl;
        var value = endpoint.Trim().TrimEnd('/');
        return value.EndsWith("/search", StringComparison.OrdinalIgnoreCase)
            ? value
            : value + "/search";
    }
}
