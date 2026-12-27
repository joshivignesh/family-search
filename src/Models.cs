namespace FamilySearch;

public sealed class SearchHit
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Snippet { get; set; } = "";
    public string SnippetExpanded { get; set; } = "";
    public string? Date { get; set; }
    public string Domain { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> SeenIn { get; set; } = new();
    public int SourceRank { get; set; }
    public double Score { get; set; }
    public ScoreParts Parts { get; set; } = new();
    public List<string> MatchedTerms { get; set; } = new();
    public string Why { get; set; } = "";
    public string SnippetKind { get; set; } = ""; // Google snippet | Query-extracted | Demo snippet
    public double? RerankScore { get; set; }
    public string RerankReason { get; set; } = "";
}

public sealed class RelatedQuestion
{
    public string Question { get; set; } = "";
    public string Snippet { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class InstantAnswer
{
    public string Kind { get; set; } = "answerBox"; // answerBox | knowledgeGraph
    public string Title { get; set; } = "";
    public string Snippet { get; set; } = "";
    public string Url { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class SearchSummary
{
    public string Text { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Status { get; set; } = ""; // generated | unavailable | rejected
    public string Message { get; set; } = "";
}

public sealed class ScoreParts
{
    public double Source { get; set; }
    public double Text { get; set; }
    public double Recency { get; set; }
    public double Preference { get; set; }
}

public sealed class ProviderTiming
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public long Ms { get; set; }
    public string Error { get; set; } = "";
}

public sealed class SearchResponse
{
    public string Query { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Intent { get; set; } = "web";
    public string Lens { get; set; } = "general";
    public RateLimitInfo? RateLimit { get; set; }
    public long ElapsedMs { get; set; }
    public string EventId { get; set; } = "";
    public List<SearchHit> Results { get; set; } = new();
    public int TotalCandidates { get; set; }
    public List<ProviderTiming> Providers { get; set; } = new();
    public InstantAnswer? InstantAnswer { get; set; }
    public SearchSummary? Summary { get; set; }
    public List<string> RelatedSearches { get; set; } = new();
    public List<RelatedQuestion> RelatedQuestions { get; set; } = new();
}

public sealed class RateLimitInfo
{
    public int Limit { get; set; }
    public int Remaining { get; set; }
    public int RetryAfterSeconds { get; set; }
}

public sealed class PrefRule
{
    public string Domain { get; set; } = "";
    public string Action { get; set; } = "boost"; // boost | demote | pin | block
    public double Weight { get; set; } = 1.0;
}

public sealed class HistoryEvent
{
    public string EventId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Query { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Topics { get; set; } = new();
    public string ClickedUrl { get; set; } = "";
    public int ResultCount { get; set; }
    public List<string> Providers { get; set; } = new();
    public string Mode { get; set; } = "web";
    public string Lens { get; set; } = "general";
    public string ModelId { get; set; } = "";
    public string Notes { get; set; } = "";
    public int Rating { get; set; }
    public List<SearchHit> Results { get; set; } = new();
}

public sealed class Identity
{
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "member";
    public string DisplayName { get; set; } = "";
}

public sealed class ModelEntry
{
    public string Id { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Label { get; set; } = "";
    public double CostInput { get; set; }
    public double CostOutput { get; set; }
    public string ReleasedAt { get; set; } = "";
    public List<string> Badges { get; set; } = new();
    public bool Available { get; set; } = true;
    public double Score { get; set; }
    public string Source { get; set; } = "";
    public double Capability { get; set; }
}

public sealed class CatalogResponse
{
    public List<ModelEntry> Top10 { get; set; } = new();
    public List<ModelEntry> All { get; set; } = new();
    public string UpdatedAt { get; set; } = "";
    public string Source { get; set; } = "";
}
