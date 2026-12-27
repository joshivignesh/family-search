using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FamilySearch;

public sealed class AllowEntry
{
    public string Email { get; set; } = "";
    public string Role { get; set; } = "member";
    public string DisplayName { get; set; } = "";
}

public sealed class RolePolicy
{
    public int? HistoryRetentionDays { get; set; }
}

public sealed class FamilyPolicy
{
    public bool FailClosed { get; set; }
    public bool LoadedFromExample { get; set; }
    public string? FilePath { get; set; }
    public List<AllowEntry> EmailAllowlist { get; set; } = new();
    public Dictionary<string, RolePolicy> Roles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ChildAllowedProviders { get; set; } = new();
    public List<string> ChildAllowedModels { get; set; } = new();
    public Dictionary<string, int> RetentionPerRole { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static FamilyPolicy FailClosedPolicy(string? path) => new FamilyPolicy { FailClosed = true, FilePath = path };

    public static FamilyPolicy Load(string? path, bool demoMode, string contentRoot)
    {
        var examplePath = Path.Combine(contentRoot, "config", "family-policy.example.json");
        var chosen = path;

        if (string.IsNullOrWhiteSpace(chosen) || !File.Exists(chosen))
        {
            if (demoMode && File.Exists(examplePath))
            {
                chosen = examplePath;
                var loaded = Parse(chosen);
                loaded.LoadedFromExample = true;
                loaded.FilePath = chosen;
                return loaded;
            }
            return FailClosedPolicy(chosen);
        }

        var policy = Parse(chosen);
        policy.FilePath = chosen;
        return policy;
    }

    private static FamilyPolicy Parse(string path)
    {
        var policy = new FamilyPolicy { FilePath = path };
        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("email_allowlist", out var allow) && allow.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in allow.EnumerateArray())
                {
                    var email = item.TryGetProperty("email", out var e) ? e.GetString() : null;
                    if (string.IsNullOrWhiteSpace(email)) continue;
                    policy.EmailAllowlist.Add(new AllowEntry
                    {
                        Email = email.Trim().ToLowerInvariant(),
                        Role = (item.TryGetProperty("role", out var r) ? r.GetString() : null)?.Trim().ToLowerInvariant() ?? "member",
                        DisplayName = item.TryGetProperty("display_name", out var d) ? d.GetString() ?? "" : ""
                    });
                }
            }

            if (root.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Object)
            {
                foreach (var roleProp in roles.EnumerateObject())
                {
                    var rp = new RolePolicy();
                    if (roleProp.Value.TryGetProperty("history_retention_days", out var daysEl) && daysEl.ValueKind == JsonValueKind.Number && daysEl.TryGetInt32(out var days))
                        rp.HistoryRetentionDays = days;
                    policy.Roles[roleProp.Name] = rp;
                }
            }

            if (root.TryGetProperty("providers", out var providers) && providers.ValueKind == JsonValueKind.Object)
            {
                if (providers.TryGetProperty("child_allowed", out var ca) && ca.ValueKind == JsonValueKind.Array)
                {
                    policy.ChildAllowedProviders = ca.EnumerateArray().Select(v => v.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim().ToLowerInvariant()).ToList();
                }
            }

            if (root.TryGetProperty("models", out var modelsNode) && modelsNode.ValueKind == JsonValueKind.Object)
            {
                if (modelsNode.TryGetProperty("child_allowed", out var cm) && cm.ValueKind == JsonValueKind.Array)
                {
                    policy.ChildAllowedModels = cm.EnumerateArray().Select(v => v.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim().ToLowerInvariant()).ToList();
                }
            }

            if (root.TryGetProperty("retention", out var retention) && retention.ValueKind == JsonValueKind.Object)
            {
                if (retention.TryGetProperty("per_role_days", out var per) && per.ValueKind == JsonValueKind.Object)
                {
                    foreach (var roleProp in per.EnumerateObject())
                    {
                        if (roleProp.Value.ValueKind == JsonValueKind.Number && roleProp.Value.TryGetInt32(out var d))
                            policy.RetentionPerRole[roleProp.Name.ToLowerInvariant()] = d;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Fail closed on malformed policy
            Console.Error.WriteLine($"family policy load failed ({path}): {ex.Message}");
            return FailClosedPolicy(path);
        }
        return policy;
    }

    public int RetentionDaysFor(string role)
    {
        if (RetentionPerRole.TryGetValue(role.ToLowerInvariant(), out var perRole) && perRole > 0)
            return perRole;
        if (Roles.TryGetValue(role.ToLowerInvariant(), out var rp) && rp.HistoryRetentionDays is int days && days > 0)
            return days;
        return 180;
    }

    public AllowEntry? FindAllowed(string email)
    {
        var norm = email.Trim().ToLowerInvariant();
        return EmailAllowlist.FirstOrDefault(e => e.Email.Equals(norm, StringComparison.OrdinalIgnoreCase));
    }
}
