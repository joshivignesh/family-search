using System.Globalization;
using System.Text.RegularExpressions;

namespace FamilySearch;

public static class Ranker
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "how", "to", "of", "in", "on", "is", "are", "a", "an", "or", "at", "by", "from", "what", "why", "its", "it", "has", "had", "this", "that",
        "these", "those", "into", "than", "then", "them", "they", "was", "were"
    };

    private static readonly string[] AuthoritativeDocDomains =
    {
        "learn.microsoft.com", "github.com", "stackoverflow.com", "docs.microsoft.com",
        "learn.microsoft.com", "developer.mozilla.org", "docs.python.org", "wikipedia.org",
        "rfc-editor.org", "microsoft.com", "dot.net"
    };

    // Reciprocal-rank fusion + intent-aware lexical evidence + recency + domain rules.
    // Relevance gate removes off-topic pages (no query terms at all) before scoring.
    public static List<SearchHit> Merge(
        string query,
        IEnumerable<(string name, double weight, List<SearchHit> hits)> sources,
        IReadOnlyList<PrefRule> rules,
        string intent = "web",
        string lens = "general")
    {
        var byCanonicalUrl = new Dictionary<string, SearchHit>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, weight, hits) in sources)
        {
            foreach (var hit in hits)
            {
                hit.Source = name;
                hit.Domain = DomainOf(hit.Url);
                hit.Parts.Source = weight * (1.0 / (hit.SourceRank + 1));

                if (!hit.SeenIn.Contains(name, StringComparer.OrdinalIgnoreCase))
                    hit.SeenIn.Add(name);

                var key = Canonical(hit.Url);
                if (!byCanonicalUrl.TryGetValue(key, out var existing))
                {
                    byCanonicalUrl[key] = hit;
                    continue;
                }

                // Same page from another source: keep the best rank evidence and richest text.
                foreach (var source in hit.SeenIn)
                    if (!existing.SeenIn.Contains(source, StringComparer.OrdinalIgnoreCase))
                        existing.SeenIn.Add(source);

                if (hit.Parts.Source > existing.Parts.Source)
                {
                    existing.Parts.Source = hit.Parts.Source;
                    existing.Source = hit.Source;
                    existing.SourceRank = hit.SourceRank;
                }
                if (existing.Snippet.Length < hit.Snippet.Length)
                    existing.Snippet = hit.Snippet;
                if (string.IsNullOrWhiteSpace(existing.Date))
                    existing.Date = hit.Date;
            }
        }

        var intentKey = NormaliseIntent(intent);
        var lensKey = NormaliseLens(lens);
        var tokens = Regex.Matches(query.ToLowerInvariant(), @"[a-z0-9]{2,}")
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct()
            .ToList();
        var phrase = Regex.Replace(query.ToLowerInvariant(), @"\s+", " ").Trim();

        var merged = new List<SearchHit>();
        foreach (var hit in byCanonicalUrl.Values)
        {
            var rule = rules.FirstOrDefault(r => MatchesDomain(r.Domain, hit.Domain));
            if (string.Equals(rule?.Action, "block", StringComparison.OrdinalIgnoreCase))
                continue;
            var pinned = string.Equals(rule?.Action, "pin", StringComparison.OrdinalIgnoreCase);

            var lowerTitle = hit.Title.ToLowerInvariant();
            var lowerSnippet = hit.Snippet.ToLowerInvariant();
            var lowerCombined = lowerTitle + " " + lowerSnippet;
            hit.MatchedTerms = tokens.Where(t => lowerCombined.Contains(t, StringComparison.Ordinal)).ToList();

            // Relevance gate: never show a page that matches none of the query terms (unless pinned).
            var minTerms = intentKey == "docs" ? Math.Min(2, tokens.Count) : 1;
            if (!pinned && tokens.Count > 0 && hit.MatchedTerms.Count < minTerms)
                continue;

            var authority = IsAuthoritativeDoc(hit.Domain, phrase);
            var lensDelta = LensBonus(lensKey, hit.Domain);
            hit.Parts.Text = TextScore(tokens, hit.Title, hit.Snippet) * (intentKey == "docs" ? 1.3 : 1.0);
            hit.Parts.Recency = RecencyBonus(hit.Date, intentKey);
            var authorityBonus = authority && intentKey is "docs" or "web" ? 0.35 : 0.0;
            var phraseBonus = !string.IsNullOrWhiteSpace(phrase) && phrase.Length >= 6 &&
                              (lowerTitle.Contains(phrase, StringComparison.Ordinal) || lowerSnippet.Contains(phrase, StringComparison.Ordinal))
                ? 0.25 : 0.0;
            hit.Parts.Preference = PreferenceDelta(rule) + lensDelta + authorityBonus + phraseBonus;
            hit.Score = Math.Round(hit.Parts.Source + hit.Parts.Text + hit.Parts.Recency + hit.Parts.Preference, 4);
            hit.Why = BuildWhy(hit, tokens.Count, authority, pinned, hit.SeenIn.Count, phraseBonus > 0, lensKey);
            // Near-duplicate suppression: same normalized title on the same domain (e.g. an article
            // and its category feed) should not occupy two slots in the result list.
            var normTitle = Regex.Replace(hit.Title.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
            if (merged.Any(x => x.Domain.Equals(hit.Domain, StringComparison.OrdinalIgnoreCase) &&
                                normTitle.Length >= 20 &&
                                Regex.Replace(x.Title.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim() == normTitle))
                continue;
            merged.Add(hit);
        }

        var sorted = merged
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Domain diversity: at most 2 results per domain so one site cannot crowd out the page.
        var perDomain = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var diversified = new List<SearchHit>();
        foreach (var hit in sorted)
        {
            perDomain.TryGetValue(hit.Domain, out var count);
            var isPinned = hit.Parts.Preference >= 2.0;
            if (!isPinned && count >= 2) continue;
            perDomain[hit.Domain] = count + 1;
            diversified.Add(hit);
        }
        return diversified;
    }

    private static string BuildWhy(SearchHit hit, int totalTokens, bool authoritative, bool pinned, int sourceCount, bool exactPhrase, string lens)
    {
        var bits = new List<string>();
        if (totalTokens > 0) bits.Add($"{hit.MatchedTerms.Count}/{totalTokens} query terms");
        if (exactPhrase) bits.Add("exact phrase");
        if (authoritative) bits.Add("official/authoritative domain");
        if (lens != "general" && hit.Parts.Preference > 0) bits.Add($"{lens} lens");
        if (hit.Parts.Recency > 0) bits.Add("recent");
        if (sourceCount > 1) bits.Add($"{sourceCount} providers agree");
        if (pinned) bits.Add("pinned by your rule");
        else if (hit.Parts.Preference > 0) bits.Add("boosted by your rule");
        else if (hit.Parts.Preference < 0) bits.Add("demoted by your rule");
        if (bits.Count == 0) bits.Add("provider rank");
        return string.Join(" · ", bits);
    }

    private static string NormaliseIntent(string? mode) =>
        (mode ?? "web").Trim().ToLowerInvariant() switch
        {
            "docs" or "code" or "docs-code" => "docs",
            "recent" or "news" => "recent",
            "research" or "deep" => "research",
            _ => "web"
        };

    private static string NormaliseLens(string? lens) =>
        (lens ?? "general").Trim().ToLowerInvariant() switch
        {
            "docs" or "official" => "docs",
            "forums" or "community" => "forums",
            "source" or "repos" or "github" => "source",
            _ => "general"
        };

    // Kagi-style Lenses: temporary, per-search domain presets (never persisted as user rules).
    private static double LensBonus(string lens, string domain)
    {
        var d = domain.ToLowerInvariant();
        return lens switch
        {
            "docs" => IsDocDomain(d) ? 0.6 : 0.0,
            "forums" => IsForumDomain(d) ? 0.6 : (IsCommercialJunk(d) ? -0.2 : 0.0),
            "source" => IsSourceDomain(d) ? 0.6 : 0.0,
            _ => 0.0
        };
    }

    private static bool IsDocDomain(string d) =>
        d.StartsWith("docs.", StringComparison.Ordinal) || d.Contains("learn") || d.Contains("dev") || d.Contains("documentation");

    private static bool IsForumDomain(string d) =>
        d.Contains("stackoverflow") || d.Contains("reddit") || d.Contains("news.ycombinator") || d.Contains("dev.to") || d.Contains("forum");

    private static bool IsSourceDomain(string d) =>
        d.Contains("github") || d.Contains("gitlab") || d.Contains("bitbucket") || d.Contains("codeberg");

    private static bool IsCommercialJunk(string d) =>
        d.Contains("pinterest") || d.Contains("allrecipes") || d.Contains("pinterest.com");

    private static bool IsAuthoritativeDoc(string domain, string phrase)
    {
        if (AuthoritativeDocDomains.Any(d => domain.Equals(d, StringComparison.OrdinalIgnoreCase) || domain.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (domain.StartsWith("docs.", StringComparison.OrdinalIgnoreCase)) return true;
        // Technical query heuristic: official documentation / API reference domains
        return (phrase.Contains("dotnet") || phrase.Contains(".net") || phrase.Contains("api") || phrase.Contains("error")) &&
               (domain.Contains("docs") || domain.Contains("learn") || domain.Contains("dev"));
    }

    private static double PreferenceDelta(PrefRule? rule)
    {
        if (rule is null) return 0;
        var weight = rule.Weight <= 0 ? 1.0 : rule.Weight;
        return rule.Action.ToLowerInvariant() switch
        {
            "pin" => 2.0 * weight,
            "boost" => 0.5 * weight,
            "demote" => -0.5 * weight,
            _ => 0
        };
    }

    private static double TextScore(List<string> tokens, string title, string snippet)
    {
        if (tokens.Count == 0) return 0;
        var lowerTitle = title.ToLowerInvariant();
        var lowerSnippet = snippet.ToLowerInvariant();
        double total = 0;

        foreach (var token in tokens)
        {
            if (lowerTitle.Contains(token, StringComparison.Ordinal)) total += 3;
            var count = 0;
            var index = 0;
            while (count < 3 &&
                   (index = lowerSnippet.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }
            total += count;
        }
        return Math.Min(1.6, total * 0.16 / tokens.Count);
    }

    private static double RecencyBonus(string? date, string intent)
    {
        if (string.IsNullOrWhiteSpace(date)) return 0;
        if (!DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed))
            return 0;
        var years = (DateTime.UtcNow - parsed).TotalDays / 365.25;
        var scale = intent == "recent" ? 2.4 : 1.0;
        if (years <= 1) return 0.25 * scale;
        if (years <= 3) return 0.12 * scale;
        return 0;
    }

    private static bool MatchesDomain(string ruleDomain, string host)
    {
        if (string.IsNullOrWhiteSpace(ruleDomain)) return false;
        var rule = NormaliseHost(ruleDomain);
        return host.Equals(rule, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormaliseHost(string host)
    {
        var value = host.Trim().ToLowerInvariant();
        if (value.Contains("://") && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            value = uri.Host.ToLowerInvariant();
        return value.StartsWith("www.") ? value[4..] : value;
    }

    private static string DomainOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        return NormaliseHost(uri.Host);
    }

    private static string Canonical(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url.Trim().ToLowerInvariant();
        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{NormaliseHost(uri.Host)}{path}".ToLowerInvariant();
    }
}
