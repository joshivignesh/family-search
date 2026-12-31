using System.Diagnostics;
using System.Globalization;
using System.Text;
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
var openrouterKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
var fireworksKey = Environment.GetEnvironmentVariable("FIREWORKS_API_KEY");
var allowLocalAdmin = (Environment.GetEnvironmentVariable("ALLOW_LOCAL_ADMIN") ?? "").Equals("true", StringComparison.OrdinalIgnoreCase);
var catalogScope = Environment.GetEnvironmentVariable("MODEL_SUBSCRIPTIONS") ?? "openrouter,fireworks-ai";
var appBaseUrl = Environment.GetEnvironmentVariable("APP_BASE_URL");
var llmBaseUrl = Environment.GetEnvironmentVariable("LLM_BASE_URL");
var serperBaseUrl = Environment.GetEnvironmentVariable("SERPER_BASE_URL");
var perplexityBaseUrl = Environment.GetEnvironmentVariable("PERPLEXITY_BASE_URL");
var dataDir = Path.Combine(builder.Environment.ContentRootPath, ".data");
Directory.CreateDirectory(dataDir);
var mode = (string.IsNullOrWhiteSpace(serperKey) && string.IsNullOrWhiteSpace(perplexityKey)) ? "demo" : "live";
var adminEmails = (Environment.GetEnvironmentVariable("ADMIN_EMAILS") ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(s => s.ToLowerInvariant()).ToArray();

var policyPath = Environment.GetEnvironmentVariable("FAMILY_POLICY_PATH");
if (string.IsNullOrWhiteSpace(policyPath)) policyPath = Path.Combine(builder.Environment.ContentRootPath, "config", "family-policy.json");
var policy = FamilyPolicy.Load(policyPath, demoMode: mode == "demo", builder.Environment.ContentRootPath);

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
var catalogInstance = new ModelCatalog(
    new HttpClient { Timeout = TimeSpan.FromSeconds(20) },
    Path.Combine(dataDir, "catalog-cache.json"));
builder.Services.AddSingleton(catalogInstance);
builder.Services.AddSingleton(new AgeMirror(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, ageMirrorUrl));
builder.Services.AddSingleton<ISearchProvider>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    if (mode == "demo") return new DemoProvider("demo-serper", 1.0, false);
    return string.IsNullOrWhiteSpace(serperKey)
        ? new UnconfiguredProvider("serper", 1.0, "SERPER_API_KEY")
        : new SerperProvider(factory.CreateClient("serper"), serperKey!, serperBaseUrl);
});
builder.Services.AddSingleton<ISearchProvider>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    if (mode == "demo") return new DemoProvider("demo-perplexity", 1.1, true);
    return string.IsNullOrWhiteSpace(perplexityKey)
        ? new UnconfiguredProvider("perplexity", 1.1, "PERPLEXITY_API_KEY")
        : new PerplexityProvider(factory.CreateClient("perplexity"), perplexityKey!, perplexitySearchType, perplexityBaseUrl);
});
builder.Services.AddSingleton<AppConfig>(new AppConfig(mode, serperKey, perplexityKey, perplexitySearchType, databaseUrl, ageMirrorUrl, appBaseUrl, adminEmails, dataDir));
builder.Services.AddSingleton(new Summarizer(
    new HttpClient { Timeout = TimeSpan.FromSeconds(45) },
    catalogInstance,
    openrouterKey, fireworksKey, llmBaseUrl));
builder.Services.AddSingleton<WebAgent>(sp => new WebAgent(
    new HttpClient { Timeout = TimeSpan.FromSeconds(60) },
    catalogInstance,
    sp.GetRequiredService<Summarizer>(),
    sp.GetServices<ISearchProvider>()));
builder.Services.AddSingleton<RateLimiter>();
builder.Services.AddKeyedSingleton("llm", new RateLimiter { Limit = 10 });
builder.Services.AddSingleton<FamilyPolicy>(_ => policy);
builder.Services.AddSingleton(new PolicyHolder(policy));

var app = builder.Build();

// Security headers on every response (including static files and errors)
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'";
    var proto = ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? ctx.Request.Scheme;
    if (string.Equals(proto, "https", StringComparison.OrdinalIgnoreCase))
        ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    await next();
});

// Fail-closed gate for /api/* (except /api/health) when no policy file exists in live mode
app.Use(async (ctx, next) =>
{
    if (policy.FailClosed
        && ctx.Request.Path.StartsWithSegments("/api")
        && !ctx.Request.Path.StartsWithSegments("/api/health"))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync("{\"error\":\"forbidden\"}");
        return;
    }
    await next();
});

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.Value is "/" or "/index.html" || ctx.Request.Path.StartsWithSegments("/app.js") || ctx.Request.Path.StartsWithSegments("/style.css"))
        ctx.Response.Headers["Cache-Control"] = "no-cache, must-revalidate";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

static Identity? ResolveIdentity(HttpContext ctx, FamilyPolicy? pol, bool demoMode, string[] adminEmails, bool allowLocalAdmin) =>
    IdentityResolver.Resolve(ctx, pol, demoMode, adminEmails, allowLocalAdmin);

static int RetentionDays(FamilyPolicy pol, string role) => pol.RetentionDaysFor(role);

app.MapGet("/api/health", async ([FromServices] ModelCatalog catalog, [FromServices] AppConfig cfg, [FromServices] PolicyHolder holder) =>
{
    CatalogResponse cat;
    try { cat = await catalog.GetTop10Async(forceRefresh: false); }
    catch { cat = new CatalogResponse { UpdatedAt = "", Source = "unavailable" }; }
    return Results.Ok(new
    {
        ok = true,
        mode = cfg.Mode,
        providers = effectiveProviders(cfg),
        catalogUpdatedAt = cat.UpdatedAt,
        storage = string.IsNullOrWhiteSpace(cfg.DatabaseUrl) ? "json" : "postgres",
        ageMirror = !string.IsNullOrWhiteSpace(cfg.AgeMirrorUrl),
        catalogScope = catalogScope,
        searchKeysConfigured = new Dictionary<string, bool> { ["serper"] = !string.IsNullOrWhiteSpace(serperKey), ["perplexity"] = !string.IsNullOrWhiteSpace(perplexityKey) },
        subscriptionKeysConfigured = new Dictionary<string, bool> { ["openrouter"] = !string.IsNullOrWhiteSpace(openrouterKey), ["fireworks"] = !string.IsNullOrWhiteSpace(fireworksKey), ["fireworks-ai"] = !string.IsNullOrWhiteSpace(fireworksKey) },
        policy = holder.Policy.FailClosed ? "fail-closed" : (holder.Policy.LoadedFromExample ? "example" : "loaded")
    });
});

app.MapGet("/api/models", async Task<IResult> (
    [FromQuery] string? provider,
    [FromServices] ModelCatalog catalog,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromServices] RateLimiter limiter,
    HttpContext ctx) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }
    var resp = await catalog.GetTop10Async(forceRefresh: false);
    if (!string.IsNullOrWhiteSpace(provider))
    {
        var p = provider.Trim().ToLowerInvariant();
        resp.Top10 = resp.Top10.Where(m => m.Provider.Contains(p, StringComparison.OrdinalIgnoreCase) || m.Id.Contains(p, StringComparison.OrdinalIgnoreCase)).ToList();
    }
    return Results.Ok(resp);
});

app.MapPost("/api/models/refresh", async Task<IResult> (
    [FromServices] ModelCatalog catalog,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromServices] RateLimiter limiter,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }
    var resp = await catalog.RefreshAsync(force: true, ct);
    return Results.Ok(resp);
});

app.MapGet("/opensearch.xml", (HttpContext ctx, [FromServices] AppConfig cfg) =>
{
    var baseUrl = cfg.AppBaseUrl;
    if (string.IsNullOrWhiteSpace(baseUrl))
    {
        var proto = ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? ctx.Request.Scheme;
        var host = ctx.Request.Headers["X-Forwarded-Host"].FirstOrDefault() ?? ctx.Request.Host.Value;
        if (string.IsNullOrWhiteSpace(host)) host = "127.0.0.1:5080";
        if (string.IsNullOrWhiteSpace(proto)) proto = "http";
        baseUrl = $"{proto.TrimEnd(':')}://{host.TrimEnd('/')}";
    }
    else
    {
        baseUrl = baseUrl.TrimEnd('/');
    }
    var shortName = "family-search";
    var description = "Family Search — private/family search results";
    var xml = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<OpenSearchDescription xmlns=""http://a9.com/-/spec/opensearch/1.1/"">
  <ShortName>{System.Security.SecurityElement.Escape(shortName)}</ShortName>
  <Description>{System.Security.SecurityElement.Escape(description)}</Description>
  <InputEncoding>UTF-8</InputEncoding>
  <AllUrl type=""text/html"" template=""{System.Security.SecurityElement.Escape(baseUrl)}/""/>
  <Url type=""text/html"" method=""get"" template=""{System.Security.SecurityElement.Escape(baseUrl)}/?q={{searchTerms}}""/>
  <Url type=""application/opensearchdescription+xml"" rel=""self"" template=""{System.Security.SecurityElement.Escape(baseUrl)}/opensearch.xml""/>
</OpenSearchDescription>";
    return Results.Text(xml, "application/opensearchdescription+xml", Encoding.UTF8);
});

app.MapPost("/api/search", async Task<IResult> (
    [FromBody] SearchRequest req,
    [FromServices] IEnumerable<ISearchProvider> providers,
    [FromServices] IPreferencesStore preferences,
    [FromServices] IHistoryStore history,
    [FromServices] ModelCatalog catalog,
    [FromServices] AgeMirror ageMirror,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromServices] RateLimiter limiter,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var policy2 = holder.Policy;

    // Input validation
    if (string.IsNullOrWhiteSpace(req?.Query))
        return Results.BadRequest(new { error = "query is required" });
    if (req.Query.Length > 500)
        return Results.BadRequest(new { error = "query must be <= 500 chars" });
    if (req.Note is not null && req.Note.Length > 1000)
        return Results.BadRequest(new { error = "note must be <= 1000 chars" });
    if (req.Topics is not null && req.Topics.Count > 50)
        return Results.BadRequest(new { error = "topics must be <= 50" });

    // Per-user rate limit: 30 searches / minute
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }

    // Child role restriction: reject disallowed providers with 400
    if (identity.Role == "child" && policy2.ChildAllowedProviders.Count > 0)
    {
        var requested = req.ProviderIds is { Count: > 0 } ? req.ProviderIds : new List<string> { "serper", "perplexity" };
        var disallowed = requested
            .Select(p => BareProviderId(p))
            .Where(id => !policy2.ChildAllowedProviders.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Distinct().ToList();
        if (disallowed.Count > 0)
            return Results.BadRequest(new { error = $"provider(s) not allowed for child role: {string.Join(", ", disallowed)}" });
    }

    // UI aliases: serper, perplexity-fast, perplexity-standard -> registered providers + Perplexity search_type.
    var requested2 = req.ProviderIds is { Count: > 0 } ? req.ProviderIds : new List<string> { "serper", "perplexity" };
    var selections = new List<(ISearchProvider Provider, string? SearchType)>();
    foreach (var rawId in requested2.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        var id = rawId.ToLowerInvariant();
        var canonical = CanonicalProviderId(rawId, cfg);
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

    // Retention sweep before AddAsync
    await history.PurgeAsync(identity.UserId, identity.Email, identity.Role, RetentionDays(policy2, identity.Role), ct);

    var intent = NormaliseIntent(req.Mode);
    var lens = NormaliseLens(req.Lens);
    var overall = Stopwatch.StartNew();
    var calls = selections.Select(async sel =>
    {
        var provider = sel.Provider;
        var sw = Stopwatch.StartNew();
        try
        {
            var payload = await provider.FetchAsync(req.Query.Trim(), sel.SearchType, ct);
            return (Name: provider.Name, Weight: provider.Weight, Payload: payload, Ms: sw.ElapsedMilliseconds, Error: "");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"provider {provider.Name} error: {ex}");
            return (Name: provider.Name, Weight: provider.Weight, Payload: new ProviderPayload(), Ms: sw.ElapsedMilliseconds, Error: ex.Message.Length > 120 ? ex.Message[..120] : ex.Message);
        }
    });
    var responses = await Task.WhenAll(calls);

    foreach (var resp in responses)
    {
        foreach (var hit in resp.Payload.Hits)
        {
            hit.Url = SafeUrl(hit.Url);
            if (IsEnglishQuery(req.Query)) hit.Url = PreferEnglishDocsUrl(hit.Url);
            var (excerpt, expanded) = SnippetComposer.Compose(hit.Snippet, hit.Title, req.Query);
            if (hit.Snippet.Length > SnippetComposer.DefaultMaxChars && !string.IsNullOrWhiteSpace(hit.SnippetKind))
                hit.SnippetKind += " · excerpt";
            hit.Snippet = excerpt;
            hit.SnippetExpanded = expanded;
        }
        if (resp.Payload.Answer is not null)
        {
            resp.Payload.Answer.Url = SafeUrl(resp.Payload.Answer.Url);
            resp.Payload.Answer.Snippet = SnippetComposer.Compose(resp.Payload.Answer.Snippet, resp.Payload.Answer.Title, req.Query).Excerpt;
        }
        foreach (var q in resp.Payload.RelatedQuestions)
        {
            q.Url = SafeUrl(q.Url);
            q.Snippet = SnippetComposer.Compose(q.Snippet, q.Question, req.Query).Excerpt;
        }
    }

    var rules = await preferences.GetAllAsync(identity.UserId, identity.Email, identity.Role, ct);
    var results = Ranker.Merge(req.Query, responses.Select(r => (r.Name, r.Weight, r.Payload.Hits)), rules, intent, lens);
    var totalCandidates = results.Count;
    var displayCap = intent switch { "docs" => 8, "research" => 10, _ => 6 };
    var displayResults = results.Take(displayCap).ToList();
    var instantAnswer = responses.Select(r => r.Payload.Answer).FirstOrDefault(a => a is not null);
    var relatedSearches = responses.SelectMany(r => r.Payload.RelatedSearches).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
    var relatedQuestions = responses.SelectMany(r => r.Payload.RelatedQuestions).Take(4).ToList();

    var topics = req.Topics is { Count: > 0 } ? req.Topics : DeriveTopics(req.Query);
    var eventId = Guid.NewGuid().ToString();
    var ev = new HistoryEvent
    {
        EventId = eventId,
        UserId = identity.UserId,
        Query = req.Query,
        CreatedAt = DateTimeOffset.UtcNow,
        Topics = topics,
        ResultCount = displayResults.Count,
        Providers = responses.Select(r => r.Name).ToList(),
        Mode = intent,
        Lens = lens,
        ModelId = req.ModelId ?? "",
        Notes = req.Note ?? "",
        Rating = 0,
        Results = results.Take(10).Select(r => new SearchHit
        {
            Title = r.Title, Url = r.Url, Snippet = r.Snippet, SnippetExpanded = "",
            Date = r.Date, Domain = r.Domain, Source = r.Source, SeenIn = r.SeenIn,
            SourceRank = r.SourceRank, Score = r.Score, Parts = r.Parts,
            MatchedTerms = r.MatchedTerms, Why = r.Why, SnippetKind = r.SnippetKind,
            RerankScore = r.RerankScore, RerankReason = r.RerankReason
        }).ToList()
    };
    await history.AddAsync(ev, identity.Email, identity.Role, ct);

    // AGE memory mirror (best-effort, scope per user)
    _ = ageMirror.MirrorSearchEventAsync(identity.UserId, ev, ct);

    var response = new SearchResponse
    {
        Query = req.Query,
        Mode = cfg.Mode,
        Intent = intent,
        Lens = lens,
        RateLimit = new RateLimitInfo { Limit = rl.Limit, Remaining = rl.Remaining, RetryAfterSeconds = rl.RetryAfterSeconds },
        ElapsedMs = overall.ElapsedMilliseconds,
        EventId = eventId,
        Results = displayResults,
        TotalCandidates = totalCandidates,
        Providers = responses.Select(r => new ProviderTiming { Name = r.Name, Count = r.Payload.Hits.Count, Ms = r.Ms, Error = r.Error }).ToList(),
        InstantAnswer = instantAnswer,
        RelatedSearches = relatedSearches,
        RelatedQuestions = relatedQuestions
    };
    return Results.Ok(response);
});

app.MapPost("/api/summarize", async Task<IResult> (
    [FromBody] SummarizeRequest req,
    [FromServices] Summarizer summarizer,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromKeyedServices("llm")] RateLimiter limiter,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }
    if (req?.KnowledgeOnly == true)
    {
        var modelForKnowledge = req.ModelId ?? "";
        if (identity.Role == "child" && (holder.Policy.ChildAllowedModels.Count == 0 ||
            !holder.Policy.ChildAllowedModels.Contains(modelForKnowledge.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)))
            return Results.Json(new SearchSummary { Status = "rejected", Message = "Model calls are not allowed for the child role." }, statusCode: 403);
        using var kBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        kBudget.CancelAfter(TimeSpan.FromSeconds(60));
        var allowedK = identity.Role == "child" ? holder.Policy.ChildAllowedModels : null;
        var kCandidates = ModelFailover.Candidates(modelForKnowledge, allowedK);
        SearchSummary? kBest = null; var kBestStatus = 502;
        var kMax = Math.Min(kCandidates.Count, ModelFailover.MaxAttempts);
        for (var i = 0; i < kMax; i++)
        {
            try
            {
                var (knowledge, kStatus) = await summarizer.AnswerFromKnowledgeAsync(req.Query ?? "", kCandidates[i], kBudget.Token);
                if (knowledge.Status == "generated")
                {
                    var note = ModelFailover.FailoverNote(i + 1, knowledge.ModelId, modelForKnowledge);
                    if (note != "") knowledge.Message = (knowledge.Message != "" ? knowledge.Message + " " : "") + note;
                    return Results.Json(knowledge, statusCode: kStatus);
                }
                kBest = knowledge; kBestStatus = kStatus;
            }
            catch (Exception ex)
            {
                kBest = new SearchSummary { Status = "unavailable", ModelId = kCandidates[i], Message = $"Model {kCandidates[i]} failed ({ex.GetType().Name})." };
                kBestStatus = 502;
                if (kBudget.IsCancellationRequested) break;
            }
        }
        return Results.Json(kBest ?? new SearchSummary { Status = "unavailable", Message = "All model fallbacks failed." }, statusCode: kBestStatus);
    }

    if (string.IsNullOrWhiteSpace(req?.EventId) || !Guid.TryParse(req.EventId, out _))
        return Results.BadRequest(new { error = "eventId must be a valid GUID" });
    var events = await history.ListAsync(identity.UserId, identity.Email, identity.Role, null, null, null, null, 200, ct);
    var ev = events.FirstOrDefault(e => e.EventId.Equals(req!.EventId, StringComparison.OrdinalIgnoreCase));
    if (ev is null) return Results.NotFound(new { error = "event not found" });

    var modelForSynth = req!.ModelId ?? ev.ModelId ?? "";
    if (identity.Role == "child" && (holder.Policy.ChildAllowedModels.Count == 0 ||
        !holder.Policy.ChildAllowedModels.Contains(modelForSynth.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)))
        return Results.Json(new SearchSummary { Status = "rejected", Message = "Model calls are not allowed for the child role." }, statusCode: 403);

    using var sBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
    sBudget.CancelAfter(TimeSpan.FromSeconds(60));
    var allowedSynth = identity.Role == "child" ? holder.Policy.ChildAllowedModels : null;
    var sCandidates = ModelFailover.Candidates(modelForSynth, allowedSynth);
    SearchSummary? sBest = null; var sBestStatus = 502;
    var sMax = Math.Min(sCandidates.Count, ModelFailover.MaxAttempts);
    for (var i = 0; i < sMax; i++)
    {
        try
        {
            var (summary, status) = await summarizer.SynthesizeAsync(ev.Query, sCandidates[i], ev.Results, sBudget.Token);
            if (summary.Status == "generated")
            {
                var note = ModelFailover.FailoverNote(i + 1, summary.ModelId, modelForSynth);
                if (note != "") summary.Message = (summary.Message != "" ? summary.Message + " " : "") + note;
                return Results.Json(summary, statusCode: status);
            }
            sBest = summary; sBestStatus = status;
        }
        catch (Exception ex)
        {
            sBest = new SearchSummary { Status = "unavailable", ModelId = sCandidates[i], Message = $"Model {sCandidates[i]} failed ({ex.GetType().Name})." };
            sBestStatus = 502;
            if (sBudget.IsCancellationRequested) break;
        }
    }
    return Results.Json(sBest ?? new SearchSummary { Status = "unavailable", Message = "All model fallbacks failed." }, statusCode: sBestStatus);
});

app.MapPost("/api/agent", async Task<IResult> (
    [FromBody] SummarizeRequest req,
    [FromServices] WebAgent agent,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromKeyedServices("llm")] RateLimiter limiter,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }
    var modelForAgent = req?.ModelId ?? "";
    var allowedAgent = identity.Role == "child" ? holder.Policy.ChildAllowedModels : null;
    if (identity.Role == "child" && (holder.Policy.ChildAllowedModels.Count == 0 ||
        !holder.Policy.ChildAllowedModels.Contains(modelForAgent.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)))
        return Results.Json(new SearchSummary { Status = "rejected", Message = "Model calls are not allowed for the child role." }, statusCode: 403);

    using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
    budget.CancelAfter(TimeSpan.FromSeconds(90));
    AgentResponse? last = null;
    var lastStatus = 502;
    var candidates = ModelFailover.Candidates(modelForAgent, allowedAgent);
    var maxAttempts = Math.Min(candidates.Count, ModelFailover.MaxAttempts);
    for (var i = 0; i < maxAttempts; i++)
    {
        var attemptModel = candidates[i];
        try
        {
            var (response, status) = await agent.RunAsync(req?.Query ?? "", attemptModel, budget.Token);
            if (status == 200 && response.Status == "generated")
            {
                var note = ModelFailover.FailoverNote(i + 1, response.ModelId, modelForAgent);
                return Results.Json(response with { Attempts = i + 1, Message = string.IsNullOrEmpty(response.Message) ? note : response.Message + (note != "" ? " " + note : "") }, statusCode: status);
            }
            last = response with { Attempts = i + 1 };
            lastStatus = status;
        }
        catch (Exception ex)
        {
            last = new AgentResponse("", attemptModel, "", "unavailable",
                $"Model {attemptModel} failed ({ex.GetType().Name}); trying next fallback.",
                new List<AgentStep>(), new List<SearchHit>(), i + 1);
            lastStatus = 502;
            if (budget.IsCancellationRequested) break;
        }
    }
    return Results.Json(last ?? new AgentResponse("", modelForAgent, "", "unavailable",
        "All model fallbacks failed. Retry or check OPENROUTER_API_KEY.",
        new List<AgentStep>(), new List<SearchHit>(), maxAttempts), statusCode: lastStatus);
});

app.MapPost("/api/rerank", async Task<IResult> (
    [FromBody] SummarizeRequest req,
    [FromServices] Summarizer summarizer,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    [FromKeyedServices("llm")] RateLimiter limiter,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (string.IsNullOrWhiteSpace(req?.EventId) || !Guid.TryParse(req.EventId, out _))
        return Results.BadRequest(new { error = "eventId must be a valid GUID" });
    var rl = limiter.Allow(identity.UserId);
    if (!rl.Allowed)
    {
        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = $"Limit {rl.Limit}/min reached. Retry in {rl.RetryAfterSeconds}s.", retryAfterSeconds = rl.RetryAfterSeconds }, statusCode: 429);
    }
    var events = await history.ListAsync(identity.UserId, identity.Email, identity.Role, null, null, null, null, 200, ct);
    var ev = events.FirstOrDefault(e => e.EventId.Equals(req!.EventId, StringComparison.OrdinalIgnoreCase));
    if (ev is null) return Results.NotFound(new { error = "event not found" });

    var modelForRerank = req!.ModelId ?? ev.ModelId ?? "";
    if (identity.Role == "child" && (holder.Policy.ChildAllowedModels.Count == 0 ||
        !holder.Policy.ChildAllowedModels.Contains(modelForRerank.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)))
        return Results.Json(new { error = "forbidden", message = "Model calls are not allowed for the child role." }, statusCode: 403);

    using var rBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
    rBudget.CancelAfter(TimeSpan.FromSeconds(60));
    var allowedR = identity.Role == "child" ? holder.Policy.ChildAllowedModels : null;
    var rCandidates = ModelFailover.Candidates(modelForRerank, allowedR);
    List<SearchHit>? rBestHits = null; var rBestStatus = "unavailable"; var rBestMsg = ""; var rBestProvider = "";
    var rMax = Math.Min(rCandidates.Count, ModelFailover.MaxAttempts);
    for (var i = 0; i < rMax; i++)
    {
        try
        {
            var (hits, status, message, provider) = await summarizer.RerankAsync(ev.Query, rCandidates[i], ev.Results, rBudget.Token);
            if (status == "reranked")
            {
                var note = ModelFailover.FailoverNote(i + 1, rCandidates[i], modelForRerank);
                return Results.Json(new { results = hits, status, message = note != "" ? message + " " + note : message, provider, modelId = rCandidates[i], attempts = i + 1 }, statusCode: 200);
            }
            rBestHits = hits; rBestStatus = status; rBestMsg = message; rBestProvider = provider;
        }
        catch (Exception ex)
        {
            rBestMsg = $"Model {rCandidates[i]} failed ({ex.GetType().Name}).";
            rBestStatus = "unavailable";
            if (rBudget.IsCancellationRequested) break;
        }
    }
    return Results.Json(new { results = rBestHits ?? ev.Results, status = rBestStatus, message = rBestMsg, provider = rBestProvider, modelId = modelForRerank, attempts = rMax }, statusCode: 400);
});

app.MapGet("/api/memory", async Task<IResult> (
    [FromQuery] string? q,
    [FromQuery] string? file,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var bundleDir = Path.Combine(cfg.DataDir, "memory-bundle");
    var manifestPath = Path.Combine(bundleDir, "manifest.json");
    if (!System.IO.File.Exists(manifestPath))
        return Results.Ok(new { installed = false, message = "Memory bundle not installed. Run install.py --with-memory-bundle.", entries = Array.Empty<object>() });
    using var doc = System.Text.Json.JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(manifestPath, ct));
    var manifest = doc.RootElement;
    var entries = new List<object>();
    foreach (var sub in new[] { "memory", "search-data" })
    {
        var dir = Path.Combine(bundleDir, sub);
        if (!Directory.Exists(dir)) continue;
        foreach (var fp in Directory.GetFiles(dir).OrderBy(x => x))
        {
            var name = Path.GetFileName(fp);
            var text = await System.IO.File.ReadAllTextAsync(fp, ct);
            if (!string.IsNullOrWhiteSpace(q) && !text.Contains(q, StringComparison.OrdinalIgnoreCase) && !name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            var includeContent = !string.IsNullOrWhiteSpace(file) && file == name;
            entries.Add(new
            {
                group = sub,
                name,
                bytes = text.Length,
                content = includeContent ? text.Length > 16000 ? text[..16000] : text : ""
            });
        }
    }
    return Results.Ok(new
    {
        installed = true,
        exportedAt = manifest.TryGetProperty("exported_at", out var ea) ? ea.GetString() : "",
        ageMemories = manifest.TryGetProperty("age_memories", out var am) ? am.GetInt32() : 0,
        entries
    });
});

app.MapGet("/api/history", async Task<IResult> (
    [FromQuery] string? userId,   // ignored on purpose: always caller-scoped
    [FromQuery] string? from,
    [FromQuery] string? to,
    [FromQuery] string? topic,
    [FromQuery] string? q,
    [FromQuery] int? limit,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    await history.PurgeAsync(identity.UserId, identity.Email, identity.Role, RetentionDays(holder.Policy, identity.Role), ct);
    DateTimeOffset? fromDt = TryParseDate(from);
    DateTimeOffset? toDt = TryParseDate(to);
    var events = await history.ListAsync(identity.UserId, identity.Email, identity.Role, fromDt, toDt, topic, q, limit ?? 50, ct);
    return Results.Ok(new { events, userId = identity.UserId });
});

app.MapDelete("/api/history/{eventId}", async Task<IResult> (
    string eventId,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!Guid.TryParse(eventId, out _)) return Results.NotFound(new { error = "event not found" });
    var isAdmin = identity.Role == "admin";
    var deleted = await history.DeleteAsync(identity.UserId, identity.Email, identity.Role, eventId, isAdmin, ct);
    if (!deleted) return Results.NotFound(new { error = "event not found" });
    return Results.Ok(new { deleted = eventId });
});

app.MapPatch("/api/history/{eventId}", async Task<IResult> (
    string eventId,
    [FromBody] HistoryPatch body,
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!Guid.TryParse(eventId, out _))
        return Results.BadRequest(new { error = "eventId must be a valid GUID" });
    if (body?.Rating is int r && (r < 0 || r > 5))
        return Results.BadRequest(new { error = "rating must be 0..5" });
    if (body?.Note is not null && body.Note.Length > 1000)
        return Results.BadRequest(new { error = "note must be <= 1000 chars" });
    if (body?.ClickedUrl is { Length: > 0 } url)
    {
        if (url.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return Results.BadRequest(new { error = "clickedUrl must be an http(s) URL <= 2048 chars" });
    }
    if (body?.Topics is not null && body.Topics.Count > 50)
        return Results.BadRequest(new { error = "topics must be <= 50" });
    try
    {
        var ev = await history.PatchAsync(identity.UserId, identity.Email, identity.Role, eventId,
            body?.ClickedUrl, body?.Note, body?.Rating, body?.Topics, ct);
        if (ev is null) return Results.NotFound(new { error = "event not found" });
        return Results.Ok(ev);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/api/admin/aggregates", async Task<IResult> (
    [FromServices] IHistoryStore history,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (identity.Role != "admin") return Results.StatusCode(StatusCodes.Status403Forbidden);

    var events = await history.ListAllAsync(identity.UserId, identity.Email, identity.Role, ct);
    var byUser = events.GroupBy(e => e.UserId).Select(g => new { userId = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
    var byTopic = events.SelectMany(e => e.Topics.Distinct()).GroupBy(t => t).Select(g => new { topic = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(50).ToList();
    var byProvider = events.SelectMany(e => e.Providers.Distinct()).GroupBy(p => p).Select(g => new { provider = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
    var retentionDays = RetentionDays(holder.Policy, "admin");
    return Results.Ok(new { byUser, byTopic, byProvider, retentionDays });
});

app.MapGet("/api/preferences", async Task<IResult> (
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var rules = await preferences.GetAllAsync(identity.UserId, identity.Email, identity.Role, ct);
    return Results.Ok(new { userId = identity.UserId, rules });
});

app.MapPost("/api/preferences", async Task<IResult> (
    [FromBody] PrefRule rule,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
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

app.MapDelete("/api/preferences/{domain}", async Task<IResult> (
    string domain,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var removed = await preferences.RemoveAsync(identity.UserId, identity.Email, identity.Role, domain, ct);
    return removed ? Results.Ok(new { removed = domain }) : Results.NotFound(new { error = "no rule for that domain" });
});

app.MapDelete("/api/preferences", async Task<IResult> (
    [FromBody] DeleteDomain body,
    [FromServices] IPreferencesStore preferences,
    [FromServices] AppConfig cfg,
    [FromServices] PolicyHolder holder,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var removed = await preferences.RemoveAsync(identity.UserId, identity.Email, identity.Role, body?.Domain ?? "", ct);
    return removed ? Results.Ok(new { removed = body?.Domain }) : Results.NotFound(new { error = "no rule for that domain" });
});

app.MapGet("/api/identity", IResult ([FromServices] AppConfig cfg, [FromServices] PolicyHolder holder, HttpContext ctx) =>
{
    var identity = ResolveIdentity(ctx, holder.Policy, cfg.Mode == "demo", cfg.AdminEmails, allowLocalAdmin);
    if (identity is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return Results.Ok(new { userId = identity.UserId, email = identity.Email, role = identity.Role, displayName = identity.DisplayName });
});

// Startup retention sweep (best-effort): purge expired events for allowlisted users
foreach (var entry in policy.EmailAllowlist)
{
    var uid = IdentityResolver.HashUserId(entry.Email);
    var days = policy.RetentionDaysFor(entry.Role);
    try
    {
        var store = app.Services.GetRequiredService<IHistoryStore>();
        await store.PurgeAsync(uid, entry.Email, entry.Role, days, CancellationToken.None);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"startup retention sweep skipped for {entry.Email}: {ex.Message}");
    }
}

Console.WriteLine($"family-search :: mode={mode} :: dataDir={dataDir} :: http://localhost:5080");
app.Run();

// --- helpers ---
static List<string> DeriveTopics(string query)
{
    return System.Text.RegularExpressions.Regex.Matches(query.ToLowerInvariant(), @"[a-z0-9]{3,}")
        .Select(m => m.Value).Distinct().Take(5).ToList();
}

static DateTimeOffset? TryParseDate(string? s)
{
    if (string.IsNullOrWhiteSpace(s)) return null;
    return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
}

static string BareProviderId(string rawId)
{
    var id = rawId.ToLowerInvariant();
    return id switch
    {
        "serper" => "serper",
        "perplexity-fast" or "perplexity-standard" or "perplexity" => "perplexity",
        _ => id
    };
}

static string CanonicalProviderId(string rawId, AppConfig cfg)
{
    var id = rawId.ToLowerInvariant();
    if (cfg.Mode == "demo") return id switch
    {
        "perplexity-fast" or "perplexity-standard" or "perplexity" => "demo-perplexity",
        "serper" => "demo-serper",
        _ => id
    };
    return id switch
    {
        "perplexity-fast" or "perplexity-standard" or "perplexity" => "perplexity",
        "serper" => "serper",
        _ => id
    };
}

static string[] effectiveProviders(AppConfig cfg) => cfg.Mode == "demo"
    ? new[] { "demo-serper", "demo-perplexity" }
    : new[] { "serper", "perplexity" };

static string NormaliseIntent(string? mode) =>
    (mode ?? "web").Trim().ToLowerInvariant() switch
    {
        "docs" or "code" or "docs-code" => "docs",
        "recent" or "news" => "recent",
        "research" or "deep" => "research",
        _ => "web"
    };

static string SafeUrl(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw)) return "";
    if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)) return "";
    return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.ToString() : "";
}

static bool IsEnglishQuery(string q) => !q.Any(c => char.IsLetter(c) && (c < 'a' || c > 'z') && (c < 'A' || c > 'Z')) &&
    !System.Text.RegularExpressions.Regex.IsMatch(q, @"\b(de|fr|es|nl|da|sv|no|it|pt|pl|ja|zh|ko)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

static string PreferEnglishDocsUrl(string url)
{
    if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
    if (!u.Host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase)) return url;
    var m = System.Text.RegularExpressions.Regex.Match(u.AbsolutePath, @"^/([a-z]{2}-[a-z]{2})(/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    if (!m.Success || m.Groups[1].Value.Equals("en-us", StringComparison.OrdinalIgnoreCase)) return url;
    return "https://learn.microsoft.com/en-us" + u.AbsolutePath.Substring(m.Groups[1].Value.Length + 1) + u.Query + u.Fragment;
}

static string NormaliseLens(string? lens) =>
    (lens ?? "general").Trim().ToLowerInvariant() switch
    {
        "docs" or "official" => "docs",
        "forums" or "community" => "forums",
        "source" or "repos" or "github" => "source",
        _ => "general"
    };

record SearchRequest(string? Query, string? ModelId, List<string>? ProviderIds, string? Note, List<string>? Topics, string? Mode, string? Lens);
record SummarizeRequest(string? EventId, string? ModelId, string? Query = null, bool? KnowledgeOnly = null);
record HistoryPatch(string? ClickedUrl, string? Note, int? Rating, List<string>? Topics);
record DeleteDomain(string? Domain);
sealed record AppConfig(string Mode, string? SerperKey, string? PerplexityKey, string PerplexitySearchType, string? DatabaseUrl, string? AgeMirrorUrl, string? AppBaseUrl, string[] AdminEmails, string DataDir);
sealed class PolicyHolder
{
    public PolicyHolder(FamilyPolicy policy) => Policy = policy;
    public FamilyPolicy Policy { get; }
}

// Per-user sliding-window rate limiter (30 searches/min)
public sealed class RateLimiter
{
    private readonly Dictionary<string, Queue<DateTimeOffset>> _hits = new();
    private readonly object _lock = new();
    public int Limit { get; init; } = 30;
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(1);

    public (bool Allowed, int RetryAfterSeconds, int Limit, int Remaining) Allow(string userId)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (!_hits.TryGetValue(userId, out var q)) { q = new Queue<DateTimeOffset>(); _hits[userId] = q; }
            while (q.Count > 0 && now - q.Peek() > Window) q.Dequeue();
            if (q.Count >= Limit)
            {
                var retryAfter = (int)Math.Ceiling((Window - (now - q.Peek())).TotalSeconds);
                return (false, Math.Max(1, retryAfter), Limit, 0);
            }
            q.Enqueue(now);
            return (true, 0, Limit, Limit - q.Count);
        }
    }
}
