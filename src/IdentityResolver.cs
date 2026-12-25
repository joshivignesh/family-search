using System.Security.Cryptography;
using System.Text;
using FamilySearch;

namespace FamilySearch;

public static class IdentityResolver
{
    public const string DemoEmail = "demo@family.local";

    public static string HashUserId(string email)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email)))[..12].ToLowerInvariant();
        return "u_" + hash;
    }

    /// <summary>
    /// Returns an Identity, or null when the caller must be denied (403).
    /// </summary>
    public static Identity? Resolve(HttpContext ctx, FamilyPolicy? policy, bool demoMode, string[] adminEmails)
    {
        if (policy is null || policy.FailClosed) return null;

        var header = ctx.Request.Headers["X-Forwarded-Email"].FirstOrDefault();
        string email;
        if (string.IsNullOrWhiteSpace(header))
        {
            // Header absent: only allowed in demo mode -> demo@family.local (admin)
            if (!demoMode) return null;
            email = DemoEmail;
        }
        else
        {
            email = header.Trim().ToLowerInvariant();
        }

        var entry = policy.FindAllowed(email);
        if (entry is null)
        {
            // Demo-mode fallback: demo@family.local is admin even if not in the allowlist
            if (demoMode && email.Equals(DemoEmail, StringComparison.OrdinalIgnoreCase))
            {
                return new Identity
                {
                    UserId = HashUserId(email),
                    Email = email,
                    Role = "admin",
                    DisplayName = "Demo User"
                };
            }
            return null;
        }

        var role = adminEmails.Contains(email, StringComparer.OrdinalIgnoreCase) ? "admin" : entry.Role;
        if (string.IsNullOrWhiteSpace(role)) role = "member";
        return new Identity
        {
            UserId = HashUserId(email),
            Email = email,
            Role = role.ToLowerInvariant(),
            DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? email : entry.DisplayName
        };
    }
}
