using System.Security.Cryptography;
using FamilySearch;

namespace FamilySearch;

public static class IdentityResolver
{
    public const string DemoEmail = "demo@family.local";

    public static Identity Resolve(HttpContext ctx, string[] adminEmails)
    {
        var email = ctx.Request.Headers["X-Forwarded-Email"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(email)) email = DemoEmail;
        email = email.Trim().ToLowerInvariant();

        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(email)))[..12].ToLowerInvariant();
        var userId = "u_" + hash;
        var role = adminEmails.Contains(email, StringComparer.OrdinalIgnoreCase) ? "admin" : "member";
        return new Identity { UserId = userId, Email = email, Role = role };
    }
}
