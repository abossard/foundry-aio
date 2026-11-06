using System.Text.Json;
using System.Text.Json.Nodes;

namespace Showcase.Api;

// Minimal A2A 1.0 JSON-RPC target for Foundry's a2a tool: every SendMessage returns the synthetic catalog.
public static class A2aEndpoint
{
    // Included in every reply so the tool output shows the call reached this app.
    public const string Origin = "foundry-showcase-private-a2a-v1";
    public const string AgentName = "showcase-catalog-a2a";

    public static void Map(WebApplication app, ShowcaseOptions options)
    {
        McpServer.RequireBearer(app, options.McpApiKey, "/a2a", "/.well-known/agent-card.json");
        app.MapGet("/.well-known/agent-card.json", () => Results.Json(Card(options.A2aEndpoint)));
        app.MapPost("/a2a", async (HttpContext context) =>
        {
            try
            {
                using var request = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                return Results.Json(Handle(request.RootElement));
            }
            catch (JsonException)
            {
                return Results.Json(Error(null, -32700, "Invalid JSON."));
            }
        });
    }

    public static object Card(string endpoint) => new
    {
        name = AgentName,
        description = "Returns the fixed synthetic showcase catalog.",
        version = "1.0.0",
        supportedInterfaces = new[] { new { url = endpoint + "/a2a", protocolBinding = "JSONRPC", protocolVersion = "1.0" } },
        capabilities = new { streaming = false, pushNotifications = false },
        securitySchemes = new { bearer = new { httpAuthSecurityScheme = new { scheme = "Bearer" } } },
        securityRequirements = new[] { new { schemes = new { bearer = new { list = Array.Empty<string>() } } } },
        defaultInputModes = new[] { "text/plain" },
        defaultOutputModes = new[] { "text/plain" },
        skills = new[]
        {
            new
            {
                id = "catalog_read", name = "Read synthetic catalog",
                description = "Returns all synthetic catalog items, whatever the input text.", tags = new[] { "catalog" }
            }
        }
    };

    public static JsonObject Handle(JsonElement rpc)
    {
        if (rpc.ValueKind != JsonValueKind.Object || !rpc.TryGetProperty("method", out var method) ||
            method.ValueKind != JsonValueKind.String)
            return Error(null, -32600, "Invalid JSON-RPC request.");
        var id = rpc.TryGetProperty("id", out var value) ? JsonNode.Parse(value.GetRawText()) : null;
        if (method.GetString() != "SendMessage") return Error(id, -32601, "Method not found.");
        if (!rpc.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            return Error(id, -32602, "params.message is required.");
        var contextId = message.TryGetProperty("contextId", out var context) && context.ValueKind == JsonValueKind.String
            ? context.GetString() : Guid.NewGuid().ToString();
        var text = JsonSerializer.Serialize(new { origin = Origin, items = Catalog.Items }, JsonSerializerOptions.Web);
        return new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id,
            ["result"] = new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["messageId"] = Guid.NewGuid().ToString(), ["contextId"] = contextId, ["role"] = "ROLE_AGENT",
                    ["parts"] = new JsonArray(new JsonObject { ["text"] = text, ["mediaType"] = "text/plain" })
                }
            }
        };
    }

    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
