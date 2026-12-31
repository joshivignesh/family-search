using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FamilySearch;

public sealed class ModelCatalog
{
    private readonly HttpClient _http;
    private readonly string _cacheFile;
    private readonly string _probeFile;
    private readonly object _lock = new();
    private Cache? _cache;
    private Dictionary<string, string> _probes = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _probesAt = DateTimeOffset.MinValue;

    public ModelCatalog(HttpClient http, string cacheFile)
    {
        _http = http;
        _cacheFile = cacheFile;
        _probeFile = Path.Combine(Path.GetDirectoryName(cacheFile)!, "model-probes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        LoadDiskCache();
        LoadProbes();
    }

    private sealed class ProbeCache
    {
        public DateTimeOffset UpdatedAt { get; set; }
        public Dictionary<string, string> Results { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private void LoadProbes()
    {
        if (!File.Exists(_probeFile)) return;
        try
        {
            var c = JsonSerializer.Deserialize<ProbeCache>(File.ReadAllText(_probeFile));
            if (c is not null && (DateTimeOffset.UtcNow - c.UpdatedAt).TotalHours < 6)
            {
                _probes = c.Results;
                _probesAt = c.UpdatedAt;
            }
        }
        catch { /* ignore */ }
    }

    private void SaveProbes(Dictionary<string, string> results)
    {
        try
        {
            _probes = results;
            _probesAt = DateTimeOffset.UtcNow;
            File.WriteAllText(_probeFile, JsonSerializer.Serialize(new ProbeCache { UpdatedAt = _probesAt, Results = results }));
            FileModes.Set(_probeFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { /* ignore */ }
    }

    public interface IRefreshable { Task<CatalogResponse> RefreshAsync(bool force, CancellationToken ct); }

    private sealed class Cache
    {
        public DateTimeOffset UpdatedAt { get; set; }
        public List<ModelEntry> Models { get; set; } = new();
        public string Source { get; set; } = "";
    }

    private void LoadDiskCache()
    {
        if (!File.Exists(_cacheFile)) return;
        try
        {
            _cache = JsonSerializer.Deserialize<Cache>(File.ReadAllText(_cacheFile));
        }
        catch { /* ignore */ }
    }

    private void SaveDiskCache(Cache c)
    {
        try
        {
            var dir = Path.GetDirectoryName(_cacheFile);
            if (dir != null)
            {
                Directory.CreateDirectory(dir);
                FileModes.Set(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            File.WriteAllText(_cacheFile, JsonSerializer.Serialize(c));
            FileModes.Set(_cacheFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { /* ignore */ }
    }

    public async Task<CatalogResponse> GetTop10Async(bool forceRefresh = false, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!forceRefresh && _cache is not null && (DateTimeOffset.UtcNow - _cache.UpdatedAt).TotalHours < 24)
                return Build(_cache);
        }
        return await RefreshAsync(forceRefresh, ct);
    }

    public async Task<CatalogResponse> RefreshAsync(bool force, CancellationToken ct)
    {
        var models = new List<ModelEntry>();
        var sources = new List<string>();
        var lastError = "";

        // 1) models.dev (primary, availability + cost + recency + capability hints)
        try
        {
            var json = await _http.GetStringAsync("https://models.dev/api.json", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var providerProp in doc.RootElement.EnumerateObject())
            {
                if (!providerProp.Value.TryGetProperty("models", out var modelsObj) || modelsObj.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var modelProp in modelsObj.EnumerateObject())
                {
                    var m = modelProp.Value;
                    var id = m.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var name = m.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var release = m.TryGetProperty("release_date", out var rEl) ? rEl.GetString() ?? "" : "";
                    double costIn = 0, costOut = 0;
                    if (m.TryGetProperty("cost", out var costEl))
                    {
                        if (costEl.TryGetProperty("input", out var ci)) costIn = ci.GetDouble();
                        if (costEl.TryGetProperty("output", out var co)) costOut = co.GetDouble();
                    }
                    var reasoning = m.TryGetProperty("reasoning", out var rr) && rr.ValueKind == JsonValueKind.True;
                    var toolCall = m.TryGetProperty("tool_call", out var tc) && tc.ValueKind == JsonValueKind.True;
                    var openWeights = m.TryGetProperty("open_weights", out var ow) && ow.ValueKind == JsonValueKind.True;
                    var capability = Math.Min(1.0, 0.3 + (reasoning ? 0.4 : 0) + (toolCall ? 0.2 : 0) + (openWeights ? 0.1 : 0));
                    models.Add(new ModelEntry
                    {
                        Id = id,
                        Provider = providerProp.Name,
                        Label = string.IsNullOrWhiteSpace(name) ? id : name,
                        CostInput = costIn,
                        CostOutput = costOut,
                        ReleasedAt = release,
                        Available = true,
                        Capability = capability,
                        Source = "models.dev"
                    });
                }
            }
            if (models.Count > 0) sources.Add("models.dev");
        }
        catch (Exception ex) { lastError = ex.Message; }

        // 2) ollama.com tags (availability of locally-runnable models)
        try
        {
            var json = await _http.GetStringAsync("https://ollama.com/api/tags", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("models", out var modelsArr))
            {
                foreach (var m in modelsArr.EnumerateArray())
                {
                    var name = m.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var modified = m.TryGetProperty("modified_at", out var mo) ? mo.GetString() ?? "" : "";
                    var caps = 0;
                    if (m.TryGetProperty("capabilities", out var capEl) && capEl.ValueKind == JsonValueKind.Array) caps = capEl.GetArrayLength();
                    var capability = Math.Min(1.0, 0.3 + caps * 0.15);
                    models.Add(new ModelEntry
                    {
                        Id = name,
                        Provider = "ollama",
                        Label = name,
                        CostInput = 0,
                        CostOutput = 0,
                        ReleasedAt = modified,
                        Available = true,
                        Capability = capability,
                        Source = "ollama.com"
                    });
                }
                sources.Add("ollama.com");
            }
        }
        catch (Exception ex) { lastError = lastError + (lastError.Length > 0 ? "; " : "") + ex.Message; }

        // 3) retirement alias map: mark deprecated IDs and remap aliases
        var aliases = RetirementAliases();
        var replaced = new List<ModelEntry>();
        foreach (var model in models)
        {
            if (aliases.TryGetValue(model.Id, out var newId))
            {
                model.Available = false; // retired: keep for visibility, mark unavailable
                model.Label = model.Label + " (retired)";
            }
            replaced.Add(model);
        }
        models = replaced;

        // Subscription-scoped catalog: defaults to the user's OpenRouter + Fireworks subscriptions.
        var subscriptionsEnv = Environment.GetEnvironmentVariable("MODEL_SUBSCRIPTIONS") ?? "openrouter,fireworks-ai";
        var subscriptions = subscriptionsEnv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant()).ToArray();
        if (subscriptions.Length > 0)
            models = models.Where(m => subscriptions.Contains(m.Provider, StringComparer.OrdinalIgnoreCase)).ToList();

        if (models.Count == 0)
        {
            // Offline curated fallback — clearly labelled, never presented as live
            models = CuratedFallback();
            sources.Add("curated-fallback");
        }

        // Dedupe by canonical model ID (same model listed under many providers collapses to its best entry)
        models = models
            .GroupBy(m => DedupKey(m.Id))
            .Select(g => g.OrderByDescending(m => m.Capability).ThenBy(m => m.CostInput).First())
            .ToList();

        // Verify free models actually answer text prompts (many :free entries are audio-only,
        // tool-only, reasoning-only or upstream rate-limited). Unusable ones are marked unavailable.
        await ProbeFreeModelsAsync(models, force, ct);

        // Score + badge + top 10
        foreach (var m in models)
        {
            m.Score = Score(m);
        }

        // Store the full deduplicated available list (sorted by score desc, cap 2000).
        var sorted = models
            .OrderByDescending(m => m.Score).ThenBy(m => m.Id)
            .Take(2000)
            .ToList();

        var topSource = sources.Count > 0 ? string.Join("+", sources.Distinct()) : "curated-fallback";
        var cache = new Cache
        {
            UpdatedAt = DateTimeOffset.UtcNow,
            Models = sorted,
            Source = topSource
        };
        lock (_lock)
        {
            _cache = cache;
            SaveDiskCache(cache);
        }
        return Build(cache);
    }

    private static CatalogResponse Build(Cache c)
    {
        var all = c.Models.Select(CloneModel).ToList();
        var top10 = SelectTop10(all);
        return new CatalogResponse
        {
            Top10 = top10,
            All = all,
            UpdatedAt = c.UpdatedAt.ToString("o"),
            Source = c.Source
        };
    }

    private static ModelEntry CloneModel(ModelEntry m) => new ModelEntry
    {
        Id = m.Id,
        Provider = m.Provider,
        Label = m.Label,
        CostInput = m.CostInput,
        CostOutput = m.CostOutput,
        ReleasedAt = m.ReleasedAt,
        Badges = m.Badges.ToList(),
        Available = m.Available,
        Score = m.Score,
        Source = m.Source,
        Capability = m.Capability
    };

    // Curated top 10 only: recent (<=90d), cheap + efficient, with 4 free recent models.
    private static List<ModelEntry> SelectTop10(List<ModelEntry> models)
    {
        const int MaxAgeDays = 90;
        const double MaxCheapInputPer1M = 1.0;
        const double MaxCheapOutputPer1M = 4.0;
        var now = DateTime.UtcNow;

        var recent = models.Where(m => m.Available && WithinDays(m.ReleasedAt, now, MaxAgeDays)).ToList();
        if (recent.Count < 10)
            recent = models.Where(m => m.Available).OrderByDescending(m => m.ReleasedAt).Take(10).ToList();

        var freePool = recent
            .Where(m => m.CostInput <= 0 && m.CostOutput <= 0)
            .ToList();
        if (freePool.Count < 4)
        {
            // Verified free models can be slightly older than 90d; include up to 365d rather than
            // filling the picker with broken new :free entries.
            foreach (var m in models.Where(m => m.Available && WithinDays(m.ReleasedAt, now, 365) && m.CostInput <= 0 && m.CostOutput <= 0))
                if (!freePool.Any(x => x.Id == m.Id)) freePool.Add(m);
        }
        var free = freePool
            .OrderByDescending(m => m.ReleasedAt).ThenByDescending(m => m.Capability).ThenBy(m => m.Id)
            .Take(4).ToList();

        var paid = models
            .Where(m => m.Available && WithinDays(m.ReleasedAt, now, 365)
                && m.CostInput > 0 && m.CostInput <= MaxCheapInputPer1M && m.CostOutput <= MaxCheapOutputPer1M)
            .Select(m => (Model: m, Eff: Efficiency(m, now, MaxAgeDays)))
            .OrderByDescending(x => x.Eff).ThenBy(x => x.Model.CostInput).ThenBy(x => x.Model.Id)
            .Take(4).Select(x => x.Model).ToList();
        // Pin proven cheap high-quality models (Inkling + Nemotron 120B + DeepSeek Flash)
        foreach (var pin in new[] { "thinkingmachines/inkling-2-mini", "nvidia/nemotron-3-super-120b-a12b", "deepseek/deepseek-v4.1-flash-1214" })
        {
            var m = models.FirstOrDefault(x => x.Id.Equals(pin, StringComparison.OrdinalIgnoreCase)
                && x.Available && x.CostInput > 0 && x.CostInput <= MaxCheapInputPer1M && x.CostOutput <= MaxCheapOutputPer1M);
            if (m is not null && !paid.Any(p => p.Id.Equals(pin, StringComparison.OrdinalIgnoreCase))) paid.Add(m);
        }
        paid = paid.OrderByDescending(m => Efficiency(m, now, MaxAgeDays)).ThenBy(m => m.CostInput).Take(6).ToList();

        // Free models first (newest/most capable within free), then cheap efficient paid.
        // User requirement: "free models first and then the rest" — never interleave by recency.
        var top10 = free.Concat(paid).ToList();
        if (top10.Count < 10)
        {
            foreach (var m in recent.OrderBy(m => m.CostInput).ThenByDescending(m => m.Capability))
            {
                if (top10.Count >= 10) break;
                if (!top10.Any(x => x.Id == m.Id && x.Provider == m.Provider)) top10.Add(m);
            }
        }
        top10 = free
            .Concat(top10.Where(m => m.CostInput > 0))
            .OrderBy(m => m.CostInput > 0 ? 1 : 0)
            .ThenByDescending(m => m.CostInput > 0 ? Efficiency(m, now, MaxAgeDays) : RecentScore(m.ReleasedAt, now, MaxAgeDays))
            .ThenBy(m => m.CostInput)
            .ThenBy(m => m.Id)
            .Take(10).ToList();

        foreach (var m in top10)
        {
            m.Badges.Clear();
            if (m.CostInput <= 0 && m.CostOutput <= 0) m.Badges.Add("Free");
        }
        var best = top10.OrderByDescending(m => m.Score).FirstOrDefault();
        var cheapest = top10.OrderBy(m => m.CostInput).ThenByDescending(m => m.Capability).FirstOrDefault();
        var newest = top10.OrderByDescending(m => m.ReleasedAt).FirstOrDefault();
        best?.Badges.Add("Best value");
        cheapest?.Badges.Add("Cheapest");
        newest?.Badges.Add("Newest");
        paid.OrderByDescending(m => Efficiency(m, now, MaxAgeDays)).FirstOrDefault()?.Badges.Add("Most efficient");
        return top10;
    }

    private static bool WithinDays(string? releasedAt, DateTime now, int days) =>
        DateTime.TryParse(releasedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var dt)
        && dt <= now.AddDays(1) && (now - dt).TotalDays <= days;

    private static double RecentScore(string? releasedAt, DateTime now, int days)
    {
        if (!DateTime.TryParse(releasedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var dt)) return 0;
        return Math.Clamp(1.0 - (now - dt).TotalDays / days, 0, 1);
    }

    private static readonly string[] PreferredCheapHighQuality =
    {
        "thinkingmachines/inkling-2-mini",
        "nvidia/nemotron-3-super-120b-a12b",
        "deepseek/deepseek-v4.1-flash-1214",
        "qwen/qwen4-35b-a3b",
        "accounts/fireworks/routers/deepseek-v4p1-flash-1214-flex-spot"
    };

    private static double Efficiency(ModelEntry m, DateTime now, int days)
    {
        var recency = RecentScore(m.ReleasedAt, now, days);
        var cheapness = 1.0 / (1.0 + m.CostInput * 10.0);
        var capability = Math.Clamp(m.Capability, 0, 1);
        // Quality + cheapness lead; recency is a tie-breaker, not a gate against proven cheap models.
        var proven = PreferredCheapHighQuality.Contains(m.Id, StringComparer.OrdinalIgnoreCase) ? 0.10 : 0.0;
        return 0.45 * capability + 0.35 * cheapness + 0.20 * recency + proven;
    }

    private static string DedupKey(string id)
    {
        var key = id.ToLowerInvariant();
        var slash = key.LastIndexOf('/');
        if (slash >= 0) key = key[(slash + 1)..];
        var colon = key.IndexOf(':');
        if (colon > 0) key = key[..colon];
        foreach (var brand in new[] { "kimi-", "tencent-", "z-ai-", "deepseek-", "qwen-", "mistral-", "google-" })
            if (key.StartsWith(brand, StringComparison.Ordinal)) { key = key[brand.Length..]; break; }
        return new string(key.Where(c => char.IsLetterOrDigit(c)).ToArray());
    }

    private static double Score(ModelEntry m)
    {
        var availability = m.Available ? 1.0 : 0.0;
        var recency = RecencyScore(m.ReleasedAt);
        var value = m.CostInput <= 0 ? 1.0 : 1.0 / (1.0 + m.CostInput);
        var capability = Math.Clamp(m.Capability, 0, 1);
        return Math.Round(0.30 * availability + 0.30 * recency + 0.20 * value + 0.20 * capability, 4);
    }

    private static double RecencyScore(string? releasedAt)
    {
        if (string.IsNullOrWhiteSpace(releasedAt)) return 0.5;
        if (!DateTime.TryParse(releasedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
            return 0.5;
        var days = (DateTime.UtcNow - parsed).TotalDays;
        if (days < 0) days = 0;
        return Math.Clamp(1.0 - days / 730.0, 0.0, 1.0);
    }

    private static Dictionary<string, string> RetirementAliases() => new()
    {
        // Known retirements: alias -> successor (keep as informational; old IDs are kept but marked unavailable)
        { "openai/gpt-3.5-turbo", "openai/gpt-4o-mini" },
        { "openai/gpt-4-turbo", "openai/gpt-4o" },
        { "openai/gpt-4-turbo-2024-04-09", "openai/gpt-4o" },
        { "openai/gpt-4-turbo-2024-04-09-preview", "openai/gpt-4o" },
        { "openai/gpt-4o-2024-05-13", "openai/gpt-4o" },
        { "anthropic/claude-3-haiku-20240307", "anthropic/claude-3-5-haiku-latest" },
        { "anthropic/claude-3-sonnet-20240229", "anthropic/claude-3-5-sonnet-latest" },
        { "anthropic/claude-3-opus-20240229", "anthropic/claude-3-5-sonnet-latest" }
    };

    private async Task ProbeFreeModelsAsync(List<ModelEntry> models, bool force, CancellationToken ct)
    {
        var key = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
        if (string.IsNullOrWhiteSpace(key)) return;

        // Metadata gate: exclude audio/image-output models and tool-call-only routers.
        var meta = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var resp = await _http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var el in arr.EnumerateArray())
                        if (el.TryGetProperty("id", out var idEl) && idEl.GetString() is { Length: > 0 } id)
                            meta[id] = el.Clone();
            }
        }
        catch { /* metadata is best-effort; direct probes are authoritative */ }

        var results = new Dictionary<string, string>(_probes, StringComparer.OrdinalIgnoreCase);
        if (force || (DateTimeOffset.UtcNow - _probesAt).TotalHours >= 6) results.Clear();

        var now = DateTime.UtcNow;
        var freeModels = models
            .Where(m => m.Provider.Equals("openrouter", StringComparison.OrdinalIgnoreCase) && m.CostInput <= 0 && m.CostOutput <= 0)
            .ToList();

        // Metadata gate applies to every free model: exclude audio/image-output models and
        // tool-call-only routers from the picker even when they are not probed.
        foreach (var m in freeModels)
        {
            if (!meta.TryGetValue(m.Id, out var el)) continue;
            var outputs = el.TryGetProperty("architecture", out var arch) && arch.TryGetProperty("output_modalities", out var om) && om.ValueKind == JsonValueKind.Array
                ? om.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();
            if (!outputs.Contains("text", StringComparer.OrdinalIgnoreCase)) { m.Available = false; continue; }
            var ps = el.TryGetProperty("supported_parameters", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();
            if (ps.Contains("tools") && !ps.Contains("max_tokens") && !ps.Contains("max_completion_tokens"))
                m.Available = false;
        }

        var candidates = freeModels
            .Where(m => m.Available && WithinDays(m.ReleasedAt, now, 365))
            .OrderByDescending(m => m.ReleasedAt).ThenByDescending(m => m.Capability)
            .Take(16).ToList();

        var toProbe = candidates.Where(m => !results.ContainsKey(m.Id)).ToList();
        if (toProbe.Count > 0)
        {
            var tasks = toProbe.Select(async m =>
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                string reason = "";
                try
                {
                    var prompt =
                        "You are a concise, helpful assistant answering from your own training knowledge only. " +
                        "You have NO live web access and NO search results. Answer the topic in 3-5 short bullet points. " +
                        "Do not invent citations, URLs, or exact post-cutoff facts. If the question is time-sensitive, " +
                        "version-specific, or outside your knowledge, say so plainly and recommend enabling a search provider.\n\n" +
                        "TOPIC: give me latest details on dotnet and versions";
                    var body = JsonSerializer.Serialize(new
                    {
                        model = m.Id,
                        messages = new[] { new { role = "user", content = prompt } },
                        temperature = 0,
                        max_tokens = 1800
                    });
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://openrouter.ai/api/v1/chat/completions")
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    using var resp = await _http.SendAsync(req, cts.Token);
                    var text = await resp.Content.ReadAsStringAsync(cts.Token);
                    if (!resp.IsSuccessStatusCode)
                    {
                        reason = $"HTTP {(int)resp.StatusCode}";
                        try
                        {
                            using var err = JsonDocument.Parse(text);
                            if (err.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("metadata", out var md) && md.TryGetProperty("raw", out var raw))
                                reason += ": " + (raw.GetString() ?? "")[..Math.Min(90, (raw.GetString() ?? "").Length)];
                        }
                        catch { /* ignore */ }
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(text);
                        var ch = doc.RootElement.GetProperty("choices")[0];
                        var finish = ch.TryGetProperty("finish_reason", out var f) ? f.GetString() ?? "" : "";
                        var content = ch.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                        if (content.Trim().Length < 20 || finish == "length" || finish == "tool_calls")
                            reason = "empty/reasoning-only or token-capped response";
                    }
                }
                catch (Exception ex) { reason = ex.GetType().Name; }
                return (m.Id, reason);
            });
            foreach (var (id, reason) in await Task.WhenAll(tasks))
            {
                if (string.IsNullOrEmpty(reason)) results.Remove(id);
                else results[id] = reason;
            }
            SaveProbes(results);
        }

        var failed = candidates.Where(m => results.TryGetValue(m.Id, out var r) && !string.IsNullOrEmpty(r)).ToList();
        foreach (var m in failed) m.Available = false;
        var passing = candidates.Count - failed.Count;
        Console.Error.WriteLine($"MODEL-PROBE free passing={passing}/{candidates.Count} failed={string.Join(", ", failed.Select(m => m.Id + "(" + results[m.Id] + ")").Take(8))}");
    }

    private static List<ModelEntry> CuratedFallback()
    {
        // Offline curated top 10 following the same policy: 4 free + 6 cheap recent efficient,
        // scoped to openrouter + fireworks-ai (no ollama/nano-gpt/chutes).
        return new List<ModelEntry>
        {
            new() { Id = "z-ai/glm-5.4-uncensored:free", Provider = "openrouter", Label = "GLM 5.4 Uncensored (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2026-12-26", Available = true, Capability = 0.9, Source = "curated-fallback" },
            new() { Id = "hy4-flash", Provider = "fireworks-ai", Label = "Hy4 Flash (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2026-12-24", Available = true, Capability = 0.9, Source = "curated-fallback" },
            new() { Id = "k3.2-flash", Provider = "openrouter", Label = "K3.2 Flash (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2026-12-22", Available = true, Capability = 0.85, Source = "curated-fallback" },
            new() { Id = "kimi-k3.2-flash", Provider = "fireworks-ai", Label = "Kimi K3.2 Flash (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2026-12-22", Available = true, Capability = 0.85, Source = "curated-fallback" },
            new() { Id = "tencent/hy4.1-flash", Provider = "fireworks-ai", Label = "Tencent Hy4.1 Flash (curated)", CostInput = 0.035, CostOutput = 0.1405, ReleasedAt = "2026-12-24", Available = true, Capability = 0.95, Source = "curated-fallback" },
            new() { Id = "accounts/fireworks/models/hy4p1-flash", Provider = "fireworks-ai", Label = "Fireworks Hy4.1 Flash (curated)", CostInput = 0.07, CostOutput = 0.281, ReleasedAt = "2026-12-24", Available = true, Capability = 0.95, Source = "curated-fallback" },
            new() { Id = "sn120/SN120-I-9B-TEE", Provider = "openrouter", Label = "SN120-I-9B-TEE (curated)", CostInput = 0.0306, CostOutput = 0.1223, ReleasedAt = "2026-12-18", Available = true, Capability = 0.9, Source = "curated-fallback" },
            new() { Id = "mistral-5-nano", Provider = "openrouter", Label = "Mistral 5 Nano (curated)", CostInput = 0.042, CostOutput = 0.12, ReleasedAt = "2026-12-17", Available = true, Capability = 0.85, Source = "curated-fallback" },
            new() { Id = "qwen/qwen4-35b-a3b", Provider = "openrouter", Label = "Qwen4 35B A3B (curated)", CostInput = 0.0225, CostOutput = 0.15, ReleasedAt = "2026-12-04", Available = true, Capability = 0.95, Source = "curated-fallback" },
            new() { Id = "deepseek/deepseek-v4.1-flash", Provider = "openrouter", Label = "DeepSeek V4.1 Flash (curated)", CostInput = 0.05, CostOutput = 0.2, ReleasedAt = "2026-12-14", Available = true, Capability = 0.9, Source = "curated-fallback" }
        };
    }
}
