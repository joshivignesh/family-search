using System.Text.Json;

namespace FamilySearch;

public sealed class ModelCatalog
{
    private readonly HttpClient _http;
    private readonly string _cacheFile;
    private readonly object _lock = new();
    private Cache? _cache;

    public ModelCatalog(HttpClient http, string cacheFile)
    {
        _http = http;
        _cacheFile = cacheFile;
        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
        LoadDiskCache();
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

        if (models.Count == 0)
        {
            // Offline curated fallback — clearly labelled, never presented as live
            models = CuratedFallback();
            sources.Add("curated-fallback");
        }

        // Dedupe by label (same model listed under many providers collapses to its best entry)
        models = models
            .GroupBy(m => DedupKey(m.Label))
            .Select(g => g.OrderByDescending(m => m.Capability).ThenBy(m => m.CostInput).First())
            .ToList();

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

    // Top 10 = guaranteed badge archetypes + top-by-score fill (subset of all).
    private static List<ModelEntry> SelectTop10(List<ModelEntry> models)
    {
        var availableAll = models.Where(m => m.Available).ToList();
        var best = availableAll.OrderByDescending(m => m.Score).ThenBy(m => m.Id).FirstOrDefault();
        var cheapest = availableAll.OrderBy(m => m.CostInput).ThenByDescending(m => m.Capability).ThenBy(m => m.Id).FirstOrDefault();
        var newest = availableAll.Where(m => !string.IsNullOrWhiteSpace(m.ReleasedAt))
            .OrderByDescending(m => m.ReleasedAt).ThenByDescending(m => m.Score).FirstOrDefault();
        var premium = availableAll.Where(m => m.CostInput > 0)
            .OrderByDescending(m => m.CostInput).ThenByDescending(m => m.Capability).FirstOrDefault();

        var top10 = new List<ModelEntry>();
        void AddFeatured(ModelEntry? pick)
        {
            if (pick is null || top10.Any(x => x.Id == pick.Id && x.Provider == pick.Provider)) return;
            top10.Add(pick);
        }
        AddFeatured(best);
        AddFeatured(cheapest);
        AddFeatured(newest);
        AddFeatured(premium);

        foreach (var m in availableAll.OrderByDescending(m => m.Score).ThenBy(m => m.Id))
        {
            if (top10.Count >= 10) break;
            if (!top10.Any(x => x.Id == m.Id && x.Provider == m.Provider)) top10.Add(m);
        }
        top10 = top10.OrderByDescending(m => m.Score).ThenBy(m => m.Id).ToList();

        foreach (var m in top10) m.Badges.Clear();
        best?.Badges.Add("Best value");
        cheapest?.Badges.Add("Cheapest");
        newest?.Badges.Add("Newest");
        premium?.Badges.Add("Premium");
        return top10;
    }

    private static string DedupKey(string label)
    {
        var key = new string(label.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray());
        var parts = key.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToArray();
        return string.Join(" ", parts);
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

    private static List<ModelEntry> CuratedFallback()
    {
        // Clearly labelled offline curated list (source: curated-fallback). Not live data; update on next refresh.
        return new List<ModelEntry>
        {
            new() { Id = "anthropic/claude-3-5-sonnet", Provider = "anthropic", Label = "Claude 3.5 Sonnet (curated)", CostInput = 3.0, CostOutput = 15.0, ReleasedAt = "2024-10-22", Available = true, Capability = 0.9, Source = "curated-fallback" },
            new() { Id = "openai/gpt-4o", Provider = "openai", Label = "GPT-4o (curated)", CostInput = 2.5, CostOutput = 10.0, ReleasedAt = "2024-05-13", Available = true, Capability = 0.7, Source = "curated-fallback" },
            new() { Id = "openai/gpt-4o-mini", Provider = "openai", Label = "GPT-4o mini (curated)", CostInput = 0.15, CostOutput = 0.6, ReleasedAt = "2024-07-18", Available = true, Capability = 0.5, Source = "curated-fallback" },
            new() { Id = "ollama/llama3.1", Provider = "ollama", Label = "Llama 3.1 (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2024-07-23", Available = true, Capability = 0.6, Source = "curated-fallback" },
            new() { Id = "ollama/mistral-small", Provider = "ollama", Label = "Mistral Small (curated)", CostInput = 0, CostOutput = 0, ReleasedAt = "2024-02-05", Available = true, Capability = 0.6, Source = "curated-fallback" }
        };
    }
}
