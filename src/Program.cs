using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FamilySearch;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Identity / config
var serperKey = Environment.GetEnvironmentVariable("SERPER_API_KEY");
var perplexityKey = Environment.GetEnvironmentVariable("PERPLEXITY_API_KEY");
var perplexitySearchType = Environment.GetEnvironmentVariable("PERPLEXITY_SEARCH_TYPE") ?? "fast";
var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL");
var ageMirrorUrl = Environment.GetEnvironmentVariable("AGE_MIRROR_URL");
var dataDir = Path.Combine(builder.Environment.ContentRootPath, ".data");
Directory.CreateDirectory(dataDir);
var mode = (string.IsNullOrWhiteSpace(serperKey) && string.IsNullOrWhiteSpace(perplexityKey)) ? "demo" : "live";
var adminEmails = (Environment.GetEnvironmentVariable("ADMIN_EMAILS") ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(s => s.ToLowerInvariant()).ToArray();

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IHistoryStore>(sp =>
{
    if (!string.IsNullOrWhiteSpace(databaseUrl))
        return new PgHistoryStore(databaseUrl);
    return new JsonHistoryStore(Path.Combine(dataDir, "history.json"));
});
builder.Services.AddSingleton<IPreferencesStore>(sp =>
{
    if (!string.IsNullOrWhiteSpace(databaseUrl))
        return new PgPreferencesStore(databaseUrl);
    return new JsonPreferencesStore(Path.Combine(dataDir, "preferences.json"));
});
builder.Services.AddSingleton(new ModelCatalog(
    new HttpClient { Timeout = TimeSpan.FromSeconds(20) },
    Path.Combine(dataDir, "catalog-cache.json")));
builder.Services.AddSingleton(new AgeMirror(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, ageMirrorUrl));
builder.Services.AddSingleton<ISearchProvider>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return string.IsNullOrWhiteSpace(serperKey)
        ? new DemoProvider("demo-serper", 1.0, false)
        : new SerperProvider(factory.CreateClient("serper"), serperKey!);
});
builder.Services.AddSingleton<ISearchProvider>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return string.IsNullOrWhiteSpace(perplexityKey)
        ? new DemoProvider("demo-perplexity", 1.1, true)
        : new PerplexityProvider(factory.CreateClient("perplexity"), perplexityKey!, perplexitySearchType);
});
builder.Services.AddSingleton<AppConfig>(new AppConfig(mode, serperKey, perplexityKey, perplexitySearchType, databaseUrl, ageMirrorUrl, adminEmails, dataDir));

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var effectiveProviders = new[]
{
    string.IsNullOrWhiteSpace(serperKey) ? "demo-serper" : "serper",
    string.IsNullOrWhiteSpace(perplexityKey) ? "demo-perplexity" : "perplexity"
};

app.MapGet("/api/health", async ([FromServices] ModelCatalog catalog, [FromServices] AppConfig cfg) =>
{
    CatalogResponse cat;
    try { cat = await catalog.GetTop10Async(forceRefresh: false); }
    catch { cat = new CatalogResponse { UpdatedAt = "", Source = "unavailable" }; }
    return Results.Ok(new
    {
        ok = true,
        mode = cfg.Mode,
        providers = effectiveProviders,
        catalogUpdatedAt = cat.UpdatedAt,
        storage = cfg.DatabaseUrl is not null ? "postgres" : "json",
        ageMirror = cfg.AgeMirrorUrl is not null
    });
});

app.MapGet("/api/models", async ([FromServices] ModelCatalog catalog) =>
{
    var resp = await catalog.GetTop10Async(forceRefresh: false);
    return Results.Ok(resp);
});

app.MapPost("/api/search", async (
    [FromBody] SearchRequest req,
    [FromServices] IEnumerable<ISearchProvider> providers,
    [FromServices] IPreferencesStore preferences,
    [FromServices] IHistoryStore history,
    [FromServices] ModelCatalog catalog,
    [FromServices] AgeMirror ageMirror,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req?.Query))
        return Results.BadRequest(new { error = "query is required" });

    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    // UI aliases: serper, perplexity-fast, perplexity-standard -> registered providers + Perplexity search_type.
    var requested = req.ProviderIds is { Count: > 0 } ? req.ProviderIds : new List<string> { "serper", "perplexity" };
    var selections = new List<(ISearchProvider Provider, string? SearchType)>();
    foreach (var rawId in requested.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        var id = rawId.ToLowerInvariant();
        var canonical = id switch
        {
            "perplexity-fast" or "perplexity-standard" or "perplexity" =>
                string.IsNullOrWhiteSpace(perplexityKey) ? "demo-perplexity" : "perplexity",
            "serper" => string.IsNullOrWhiteSpace(serperKey) ? "demo-serper" : "serper",
            _ => id
        };
        var provider = providers.FirstOrDefault(p => p.Name.Equals(canonical, StringComparison.OrdinalIgnoreCase));
        if (provider is null) continue;
        string? searchType = id switch
        {
            "perplexity-fast" => "fast",
            "perplexity-standard" => "web",
            _ => null
        };
        if (!selections.Any(s => s.Provider.Name.Equals(provider.Name, StringComparison.OrdinalIgnoreCase)
                                 && s.SearchType == searchType))
            selections.Add((provider, searchType));
    }
    if (selections.Count == 0)
        return Results.BadRequest(new { error = "no providers matched providerIds" });

    var overall = Stopwatch.StartNew();
    var calls = selections.Select(async sel =>
    {
        var provider = sel.Provider;
        var sw = Stopwatch.StartNew();
        try
        {
            var hits = await provider.SearchAsync(req.Query.Trim(), sel.SearchType, ct);
            return (Name: provider.Name, Weight: provider.Weight, Hits: hits, Ms: sw.ElapsedMilliseconds, Error: "");
        }
        catch (Exception ex)
        {
            return (Name: provider.Name, Weight: provider.Weight, Hits: new List<SearchHit>(), Ms: sw.ElapsedMilliseconds, Error: ex.Message);
        }
    });
    var responses = await Task.WhenAll(calls);

    var rules = await preferences.GetAllAsync(identity.UserId, identity.Email, identity.Role, ct);
    var results = Ranker.Merge(req.Query, responses.Select(r => (r.Name, r.Weight, r.Hits)), rules);

    var topics = DeriveTopics(req.Query);
    var eventId = Guid.NewGuid().ToString();
    var ev = new HistoryEvent
    {
        EventId = eventId,
        UserId = identity.UserId,
        Query = req.Query,
        CreatedAt = DateTimeOffset.UtcNow,
        Topics = topics,
        ResultCount = results.Count,
        Providers = responses.Select(r => r.Name).ToList(),
        ModelId = req.ModelId ?? "",
        Notes = "",
        Rating = 0
    };
    await history.AddAsync(ev, identity.Email, identity.Role, ct);

    // AGE memory mirror (best-effort, scope per user)
    _ = ageMirror.MirrorSearchEventAsync(identity.UserId, ev, ct);

    var response = new SearchResponse
    {
        Query = req.Query,
        Mode = cfg.Mode,
        ElapsedMs = overall.ElapsedMilliseconds,
        EventId = eventId,
        Results = results,
        Providers = responses.Select(r => new ProviderTiming { Name = r.Name, Count = r.Hits.Count, Ms = r.Ms, Error = r.Error }).ToList()
    };
    return Results.Ok(response);
});

app.MapGet("/api/history", async (
    [FromQuery] string? userId,   // ignored on purpose: always caller-scoped
    [FromQuery] string? from,
    [FromQuery] string? to,
    [FromQuery] string? topic,
    [FromQuery] string? q,
    [FromQuery] int? limit,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    DateTimeOffset? fromDt = TryParseDate(from);
    DateTimeOffset? toDt = TryParseDate(to);
    var events = await history.ListAsync(identity.UserId, identity.Email, identity.Role, fromDt, toDt, topic, q, limit ?? 50, ct);
    return Results.Ok(new { events, userId = identity.UserId });
});

app.MapPatch("/api/history/{eventId}", async (
    string eventId,
    [FromBody] HistoryPatch body,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    try
    {
        var ev = await history.PatchAsync(identity.UserId, identity.Email, identity.Role, eventId,
            body.ClickedUrl, body.Note, body.Rating, body.Topics, ct);
        if (ev is null) return Results.NotFound(new { error = "event not found" });
        return Results.Ok(ev);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/api/preferences", async (
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    var rules = await preferences.GetAllAsync(identity.UserId, identity.Email, identity.Role, ct);
    return Results.Ok(new { userId = identity.UserId, rules });
});

app.MapPost("/api/preferences", async (
    [FromBody] PrefRule rule,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    try
    {
        var saved = await preferences.UpsertAsync(identity.UserId, identity.Email, identity.Role, rule, ct);
        return Results.Ok(saved);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapDelete("/api/preferences/{domain}", async (
    string domain,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    var removed = await preferences.RemoveAsync(identity.UserId, identity.Email, identity.Role, domain, ct);
    return removed ? Results.Ok(new { removed = domain }) : Results.NotFound(new { error = "no rule for that domain" });
});

app.MapDelete("/api/preferences", async (
    [FromBody] DeleteDomain body,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    var removed = await preferences.RemoveAsync(identity.UserId, identity.Email, identity.Role, body.Domain ?? "", ct);
    return removed ? Results.Ok(new { removed = body.Domain }) : Results.NotFound(new { error = "no rule for that domain" });
});

app.MapGet("/api/identity", ([FromServices] AppConfig cfg, HttpContext ctx) =>
{
    var identity = IdentityResolver.Resolve(ctx, cfg.AdminEmails);
    return Results.Ok(new { userId = identity.UserId, email = identity.Email, role = identity.Role });
});

Console.WriteLine($"family-search :: mode={mode} :: dataDir={dataDir} :: http://localhost:5080");
app.Run();

// --- helpers ---
static DateTimeOffset? TryParseDate(string? s)
{
    if (string.IsNullOrWhiteSpace(s)) return null;
    return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
}

static List<string> DeriveTopics(string query)
{
    return System.Text.RegularExpressions.Regex.Matches(query.ToLowerInvariant(), @"[a-z0-9]{3,}")
        .Select(m => m.Value).Distinct().Take(5).ToList();
}

record SearchRequest(string? Query, string? ModelId, List<string>? ProviderIds);
record HistoryPatch(string? ClickedUrl, string? Note, int? Rating, List<string>? Topics);
record DeleteDomain(string? Domain);

sealed record AppConfig(string Mode, string? SerperKey, string? PerplexityKey, string PerplexitySearchType, string? DatabaseUrl, string? AgeMirrorUrl, string[] AdminEmails, string DataDir);
