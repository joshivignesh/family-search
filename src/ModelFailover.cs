namespace FamilySearch;

// Ranked, cheap + high-quality failover chain for opt-in model actions.
// A failed / slow / reasoning-only / hallucination-prone selected model is retried
// with the next candidate; the response always reports the model that actually answered.
public static class ModelFailover
{
    public static readonly string[] Chain =
    {
        "thinkingmachines/inkling-2-mini",
        "nvidia/nemotron-3-super-120b-a12b",
        "deepseek/deepseek-v4.1-flash-1214",
        "qwen/qwen4-35b-a3b",
        "nvidia/nemotron-3.5-super-vl:free",
        "nvidia/nemotron-3.5-lightning:free"
    };

    public const int MaxAttempts = 4;

    public static List<string> Candidates(string? selected, IReadOnlyCollection<string>? allowed = null)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(selected) && (allowed is null || allowed.Count == 0 || allowed.Contains(selected, StringComparer.OrdinalIgnoreCase)))
            list.Add(selected);
        foreach (var id in Chain)
        {
            if (list.Any(x => x.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            if (allowed is not null && allowed.Count > 0 && !allowed.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            list.Add(id);
        }
        return list;
    }

    public static string FailoverNote(int attempts, string actualModel, string selected)
    {
        if (attempts <= 1) return "";
        return $"Failover: {attempts} models tried; answered by {actualModel}.";
    }
}
