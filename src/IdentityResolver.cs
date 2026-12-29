using System.Net;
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
    public static Identity? Resolve(HttpContext ctx, FamilyPolicy? policy, bool demoMode, string[] adminEmails, bool allowLocalAdmin = false)
    {
        if (policy is null || policy.FailClosed) return null;

        // Tailscale Serve injects Tailscale-User-Login (strips spoofed copies first) when the app
        // listens on loopback; fall back to X-Forwarded-Email for other reverse proxies.
        var header = ctx.Request.Headers["Tailscale-User-Login"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header)) header = ctx.Request.Headers["X-Forwarded-Email"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(header) && header.StartsWith("=?utf-8?q?", StringComparison.OrdinalIgnoreCase))
            header = DecodeQEncodedHeader(header);
        var remote = ctx.Connection.RemoteIpAddress;
        var trustedLocal = allowLocalAdmin || (remote is not null && IPAddress.IsLoopback(remote));
        string email;
        if (string.IsNullOrWhiteSpace(header))
        {
            // Header absent: allow the default local admin only on loopback (or explicit ALLOW_LOCAL_ADMIN=true)
            if (!demoMode && !trustedLocal) return null;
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

    // Tailscale RFC 2047 Q-encoding for non-ASCII login names: =?utf-8?q?Ferris_B=C3=BCller?=
    private static string DecodeQEncodedHeader(string raw)
    {
        try
        {
            var q = raw.Trim();
            var start = q.IndexOf("?q?", StringComparison.OrdinalIgnoreCase);
            var end = q.LastIndexOf("?=", StringComparison.Ordinal);
            if (start < 0 || end <= start + 3) return raw;
            var body = q[(start + 3)..end].Replace('_', ' ');
            var bytes = new List<byte>();
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '=' && i + 2 < body.Length && Uri.IsHexDigit(body[i + 1]) && Uri.IsHexDigit(body[i + 2]))
                {
                    bytes.Add(Convert.ToByte(body.Substring(i + 1, 2), 16));
                    i += 2;
                }
                else bytes.AddRange(Encoding.UTF8.GetBytes(body[i].ToString()));
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
        catch { return raw; }
    }
}
