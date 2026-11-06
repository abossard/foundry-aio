using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Showcase.Api;

public static partial class VisitorIdentity
{
    // Accepts the browser's crypto.randomUUID() token and stores only its hash.
    public static bool TryHash(string? token, out string visitorId)
    {
        visitorId = token is not null && UuidV4().IsMatch(token)
            ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)))
            : "";
        return visitorId.Length > 0;
    }

    [GeneratedRegex(@"\A[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UuidV4();
}
