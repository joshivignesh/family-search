using System.Text;
using System.Text.RegularExpressions;

namespace FamilySearch;

// Turns third-party extracted page text (Perplexity can return 10k+ chars of raw
// markdown/HTML) into a short, query-focused, human-readable excerpt.
public static partial class SnippetComposer
{
    public const int DefaultMaxChars = 320;
    public const int ExpandedMaxChars = 800;

    [GeneratedRegex(@"<br\s*/?>|</(p|div|li|h[1-6]|tr)>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BlockBreakTags();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"^\s*(#{1,6}\s*|\*\s*|-\s*|>\s*)", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex MarkdownPrefix();

    [GeneratedRegex(@"(?<=[.!?])\s+|\n+", RegexOptions.Compiled)]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"[A-Za-z0-9]{2,}", RegexOptions.Compiled)]
    private static partial Regex QueryTokens();

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "why", "how", "when", "where", "which", "who", "the", "and", "for", "with",
        "from", "that", "this", "into", "about", "latest", "news", "its", "new", "are", "was",
        "were", "has", "have", "had", "not", "but", "you", "your", "can", "will", "does", "did"
    };

    private static readonly string[] Boilerplate =
    {
        "last updated", "reactions", "post comments count", "sign in", "subscribe",
        "cookie", "all rights reserved", "advertisement", "table of contents", "see also"
    };

    [GeneratedRegex(@"^\s*(\d{1,2}(st|nd|rd|th)?\s+)?(January|February|March|April|May|June|July|August|September|October|November|December)\s+\d{4}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DateLine();

    public static (string Excerpt, string Expanded) Compose(string? raw, string? title, string? query)
    {
        var clean = Clean(raw ?? "", title ?? "");
        if (string.IsNullOrWhiteSpace(clean))
            return ("", "");

        var expanded = Truncate(clean, ExpandedMaxChars);

        if (clean.Length <= DefaultMaxChars)
            return (clean, expanded);

        var sentences = SentenceSplit().Split(clean)
            .Select(s => s.Trim())
            .Where(s => s.Length >= 18)
            .Where((s, i) => i < 60)
            .ToList();

        // Remove consecutive duplicate heading lines common in extracted page text.
        var dedup = new List<string>();
        foreach (var s in sentences)
        {
            if (dedup.Count > 0 && (dedup[^1].Equals(s, StringComparison.OrdinalIgnoreCase) ||
                                    s.StartsWith(dedup[^1] + " ", StringComparison.OrdinalIgnoreCase)))
                continue;
            dedup.Add(s);
        }
        sentences = dedup.Take(30).ToList();

        if (sentences.Count == 0)
            return (Truncate(clean, DefaultMaxChars), expanded);

        var tokens = QueryTokens().Matches(query ?? "")
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var titleWords = QueryTokens().Matches(title ?? "")
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var scores = sentences.Select((s, i) => Score(s, i, tokens, titleWords)).ToArray();
        var best = (Start: 0, Len: 1, Score: double.MinValue);
        const int maxSentences = 3;

        for (var i = 0; i < sentences.Count; i++)
        {
            var length = 0;
            var sum = 0.0;
            for (var j = i; j < Math.Min(sentences.Count, i + maxSentences); j++)
            {
                var next = sentences[j].Length + (j == i ? 0 : 1);
                if (length + next > DefaultMaxChars - 2) break;
                length += next;
                sum += scores[j];
                var value = sum - (j - i) * 0.05; // prefer tight, focused excerpts
                if (value > best.Score) best = (i, j - i + 1, value);
            }
        }

        var window = string.Join(" ", sentences.Skip(best.Start).Take(best.Len));
        var prefix = best.Start > 0 ? (sentences[best.Start].StartsWith(".") ? "… " : "…") : "";
        var suffix = best.Start + best.Len < sentences.Count || window.Length < clean.Length - 2 ? "…" : "";
        var excerpt = prefix + window + suffix;
        if (excerpt.Length > DefaultMaxChars + 2)
            excerpt = Truncate(excerpt, DefaultMaxChars);

        return (excerpt, expanded);
    }

    private static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        var slice = s[..max];
        var lastStop = slice.LastIndexOfAny(new[] { '.', '!', '?', ';' });
        if (lastStop >= max * 0.55) slice = slice[..(lastStop + 1)];
        return slice.TrimEnd() + "…";
    }

    private static double Score(string sentence, int index, string[] tokens, string[] titleWords)
    {
        var s = sentence.ToLowerInvariant();
        var distinctHits = tokens.Count(t => s.Contains(t.ToLowerInvariant(), StringComparison.Ordinal));
        var titleHits = titleWords.Count(t => s.Contains(t.ToLowerInvariant(), StringComparison.Ordinal));
        var leadBonus = 1.6 / (1.0 + index * 0.35); // extracted page text is in document order
        var summaryBonus = new[] { "introduces", "includes", "describes", "new features", "shipped",
            "announcing", "generally available", "release", "what's new" }.Any(k => s.Contains(k, StringComparison.Ordinal)) ? 1.0 : 0.0;
        var penalty = Boilerplate.Any(b => s.Contains(b, StringComparison.Ordinal)) ? 3.0 : 0.0;
        penalty += new[] { "for more information", "see what's new", "release candidate",
            "min-publish-age-hours", "the joke is gone", "support for", "min read",
            "microsoft learn", "category feed" }.Any(k => s.Contains(k, StringComparison.Ordinal)) ? 2.5 : 0.0;
        if (sentence.StartsWith("/", StringComparison.Ordinal) || Regex.IsMatch(sentence, @"\b\d{1,2}\.\s*/"))
            penalty += 3.0;
        if (Regex.Matches(s, @"what'?s new in").Count > 1) penalty += 2.5;
        return distinctHits * 1.2 + Math.Min(titleHits, 3) * 0.3 + leadBonus + summaryBonus - penalty;
    }

    private static string Clean(string raw, string title)
    {
        var s = BlockBreakTags().Replace(raw, "\n");
        s = AnyTag().Replace(s, " ");
        s = MarkdownPrefix().Replace(s, "");
        s = s.Replace("**", "").Replace("`", "").Replace("&nbsp;", " ");
        s = System.Net.WebUtility.HtmlDecode(s);

        var lines = s.Split('\n')
            .Select(l => Regex.Replace(l, @"\s*\|\s*", ", ").Trim())
            .Select(l => Regex.Replace(l, @"\s+", " ").Trim())
            .Select(l => l.TrimStart('…').Trim())
            .Where(l => l.Length > 0)
            .Where(l => !Regex.IsMatch(l, @"^[-,\s]+$"))
            .Where(l => !DateLine().IsMatch(l))
            .Where(l => !l.Equals("...", StringComparison.Ordinal) && !l.Equals("…", StringComparison.Ordinal))
            .Where(l => !Boilerplate.Any(b => l.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (lines.Count > 0 && !string.IsNullOrWhiteSpace(title))
        {
            var t = Regex.Replace(title, @"\s+", " ").Trim();
            if (lines[0].Equals(t, StringComparison.OrdinalIgnoreCase) ||
                lines[0].StartsWith(t + " |", StringComparison.OrdinalIgnoreCase) ||
                lines[0].StartsWith(t + " -", StringComparison.OrdinalIgnoreCase) ||
                lines[0].StartsWith(t + " #", StringComparison.OrdinalIgnoreCase))
                lines.RemoveAt(0);
        }

        return string.Join(" ", lines).Trim();
    }
}
