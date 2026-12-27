using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FamilySearch;

public interface ISearchProvider
{
    string Name { get; }
    double Weight { get; }
    Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct);
    Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct) =>
        SearchAsync(query, ct);

    // Optional direct-answer payload (Serper answerBox / knowledgeGraph).
    async Task<(List<SearchHit> Hits, InstantAnswer? Answer)> SearchWithAnswerAsync(string query, string? searchType, CancellationToken ct)
    {
        var hits = await SearchAsync(query, searchType, ct);
        return (hits, null);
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
        new() { Title = title, Url = url, Snippet = snippet, SourceRank = rank, Date = date };
}

public sealed class SerperProvider : ISearchProvider
{
    private readonly HttpClient _http;
    private readonly string _key;

    public string Name => "serper";
    public double Weight => 1.0;

    public SerperProvider(HttpClient http, string key)
    {
        _http = http;
        _key = key;
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        SearchAsync(query, null, ct);

    public async Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct)
    {
        var (hits, _) = await SearchWithAnswerAsync(query, searchType, ct);
        return hits;
    }

    public async Task<(List<SearchHit> Hits, InstantAnswer? Answer)> SearchWithAnswerAsync(string query, string? searchType, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://google.serper.dev/search");
        req.Headers.Add("X-API-KEY", _key);
        req.Content = new StringContent(JsonSerializer.Serialize(new { q = query, num = 10 }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var hits = new List<SearchHit>();
        if (doc.RootElement.TryGetProperty("organic", out var organic))
        {
            var rank = 1;
            foreach (var item in organic.EnumerateArray())
            {
                var url = Get(item, "link");
                if (string.IsNullOrWhiteSpace(url)) continue;
                hits.Add(new SearchHit
                {
                    Title = Get(item, "title"),
                    Url = url,
                    Snippet = Get(item, "snippet"),
                    Date = NullIfEmpty(Get(item, "date")),
                    SourceRank = rank++
                });
            }
        }

        InstantAnswer? answer = null;
        if (doc.RootElement.TryGetProperty("answerBox", out var box) && box.ValueKind == JsonValueKind.Object)
        {
            var snippet = Get(box, "snippet");
            if (!string.IsNullOrWhiteSpace(snippet))
            {
                var url = Get(box, "link");
                answer = new InstantAnswer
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
        if (answer is null && doc.RootElement.TryGetProperty("knowledgeGraph", out var kg) && kg.ValueKind == JsonValueKind.Object)
        {
            var snippet = Get(kg, "description");
            if (!string.IsNullOrWhiteSpace(snippet))
            {
                var url = Get(kg, "website");
                answer = new InstantAnswer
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
        return (hits, answer);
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

    public string Name => "perplexity";
    public double Weight => 1.1;

    public PerplexityProvider(HttpClient http, string key, string searchType)
    {
        _http = http;
        _key = key;
        _searchType = searchType;
    }

    public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        SearchAsync(query, null, ct);

    public async Task<List<SearchHit>> SearchAsync(string query, string? searchType, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.perplexity.ai/search");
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
                Date = NullIfEmpty(Get(item, "date")),
                SourceRank = rank++
            });
        }
        return hits;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
}
