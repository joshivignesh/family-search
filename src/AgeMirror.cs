using System.Net.Http.Json;
using System.Text.Json;

namespace FamilySearch;

public sealed class AgeMirror
{
    private readonly HttpClient _http;
    private readonly string? _baseUrl;

    public AgeMirror(HttpClient http, string? baseUrl)
    {
        _http = http;
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/');
    }

    public bool Enabled => _baseUrl is not null;

    public async Task MirrorSearchEventAsync(string userId, HistoryEvent ev, CancellationToken ct)
    {
        if (!Enabled) return;
        try
        {
            var payload = new
            {
                scope = $"family-search/u/{userId}",
                source_type = "search-event",
                eventData = new
                {
                    eventId = ev.EventId,
                    query = ev.Query,
                    createdAt = ev.CreatedAt,
                    topics = ev.Topics,
                    resultCount = ev.ResultCount,
                    providers = ev.Providers,
                    modelId = ev.ModelId
                }
            };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var resp = await _http.PostAsJsonAsync($"{_baseUrl}/memories", payload, cts.Token);
            if (!resp.IsSuccessStatusCode)
                Console.Error.WriteLine($"AGE mirror POST /memories failed: {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"AGE mirror skipped: {ex.Message}");
        }
    }
}
