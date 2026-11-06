using System.Security.Cryptography;
using System.Text;

namespace Showcase.Api;

public static class ApiAccess
{
    public const string HeaderName = "X-Showcase-Access-Key";

    public static void ProtectApi(this WebApplication app, IConfiguration configuration)
    {
        var key = configuration["SHOWCASE_ACCESS_KEY"];
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Required configuration SHOWCASE_ACCESS_KEY is missing.");
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
                !CryptographicOperations.FixedTimeEquals(expected,
                    SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Headers[HeaderName].ToString()))))
            {
                await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Showcase access key required.")
                    .ExecuteAsync(context);
                return;
            }
            await next(context);
        });
    }
}
