using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace Showcase.Api;

public static class McpServer
{
    public static bool Authorized(string? header, string key) =>
        header is not null && header.StartsWith("Bearer ", StringComparison.Ordinal) && key.Length > 0 &&
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(header[7..])), SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public static void Register(IServiceCollection services) =>
        services.AddMcpServer(options => options.ServerInfo = new() { Name = "showcase-catalog", Version = "1.0.0" })
            .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
            .WithListToolsHandler((_, _) => ValueTask.FromResult(new ListToolsResult
            {
                Tools = [new Tool
                {
                    Name = "catalog_lookup",
                    Description = "Search the synthetic showcase catalog by a word or phrase. An empty query returns all entries.",
                    InputSchema = JsonSerializer.SerializeToElement(new
                    {
                        type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" }
                    }),
                    Annotations = new() { ReadOnlyHint = true }
                }]
            }))
            .WithCallToolHandler((request, _) =>
            {
                if (request.Params?.Name != "catalog_lookup" || request.Params.Arguments?.TryGetValue("query", out var query) != true ||
                    query.ValueKind != JsonValueKind.String)
                    throw new McpProtocolException("catalog_lookup requires a string query.", McpErrorCode.InvalidParams);
                return ValueTask.FromResult(new CallToolResult
                {
                    Content = [new TextContentBlock
                    {
                        Text = JsonSerializer.Serialize(Catalog.Lookup(query.GetString()!), JsonSerializerOptions.Web)
                    }]
                });
            });

    public static void Map(WebApplication app, ShowcaseOptions options)
    {
        RequireBearer(app, options.McpApiKey, "/mcp");
        app.MapMcp("/mcp");
    }

    public static void RequireBearer(WebApplication app, string key, params string[] paths) =>
        app.Use(async (context, next) =>
        {
            if (paths.Any(path => context.Request.Path.StartsWithSegments(path)) &&
                !Authorized(context.Request.Headers.Authorization.ToString(), key))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(context);
        });
}
