using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Showcase.Api;
using Xunit;

namespace Showcase.Api.Tests;

public sealed class ToolEndpointTests
{
    private static readonly string McpKey = new('b', 64);
    private static readonly string AccessKey = new('a', 64);

    [Theory]
    [InlineData("Bearer correct", "correct", true)]
    [InlineData("Bearer wrong", "correct", false)]
    [InlineData("Basic correct", "correct", false)]
    [InlineData(null, "correct", false)]
    [InlineData("Bearer ", "", false)]
    public void AuthorizedRequiresExactBearer(string? header, string key, bool expected) =>
        Assert.Equal(expected, McpServer.Authorized(header, key));

    [Theory]
    [InlineData("POST", "/mcp", null)]
    [InlineData("POST", "/mcp", "Bearer wrong")]
    [InlineData("POST", "/a2a", null)]
    [InlineData("GET", "/.well-known/agent-card.json", "Bearer wrong")]
    public async Task ToolEndpointsRejectMissingOrWrongBearer(string method, string path, string? authorization)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}") };
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("wrong", HttpStatusCode.Unauthorized)]
    [InlineData("valid", HttpStatusCode.OK)]
    public async Task ApiRequiresAccessKey(string? key, HttpStatusCode expected)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        if (key is not null) client.DefaultRequestHeaders.Add(ApiAccess.HeaderName, key == "valid" ? AccessKey : key);
        using var response = await client.GetAsync("/api/ping");
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("", 3)]
    [InlineData("FLASK", 1)]
    [InlineData("nonexistent", 0)]
    public async Task McpCatalogLookupReturnsMatches(string query, int expected)
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", McpKey);
        await using var transport = new HttpClientTransport(new()
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp
        }, http, ownsHttpClient: false);
        await using var client = await McpClient.CreateAsync(transport);
        Assert.Equal("catalog_lookup", Assert.Single(await client.ListToolsAsync()).Name);
        var result = await client.CallToolAsync("catalog_lookup", new Dictionary<string, object?> { ["query"] = query });
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.Equal(expected, JsonNode.Parse(text)!.AsArray().Count);
    }

    [Fact]
    public async Task AgentCardAdvertisesConfiguredEndpoint()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", McpKey);
        var card = (await client.GetFromJsonAsync<JsonObject>("/.well-known/agent-card.json"))!;
        Assert.Equal(A2aEndpoint.AgentName, card["name"]!.GetValue<string>());
        Assert.Equal("https://catalog.example/a2a", card["supportedInterfaces"]![0]!["url"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{", -32700)]
    [InlineData("[]", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"GetTask","params":{}}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"SendMessage","params":{}}""", -32602)]
    public async Task A2aReturnsJsonRpcErrors(string body, int code)
    {
        var response = await PostA2aAsync(body);
        Assert.Equal(code, response["error"]!["code"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("supplied-context")]
    public async Task A2aSendMessageReturnsCatalogWithOrigin(string? contextId)
    {
        var message = new JsonObject
        {
            ["messageId"] = "m1", ["role"] = "ROLE_USER", ["parts"] = new JsonArray(new JsonObject { ["text"] = "catalog?" })
        };
        if (contextId is not null) message["contextId"] = contextId;
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = "req-1", ["method"] = "SendMessage", ["params"] = new JsonObject { ["message"] = message }
        };
        var response = await PostA2aAsync(request.ToJsonString());
        Assert.Equal("req-1", response["id"]!.GetValue<string>());
        var reply = response["result"]!["message"]!;
        Assert.Equal("ROLE_AGENT", reply["role"]!.GetValue<string>());
        if (contextId is not null) Assert.Equal(contextId, reply["contextId"]!.GetValue<string>());
        var payload = JsonNode.Parse(reply["parts"]![0]!["text"]!.GetValue<string>())!;
        Assert.Equal(A2aEndpoint.Origin, payload["origin"]!.GetValue<string>());
        Assert.Equal(Catalog.Items.Count, payload["items"]!.AsArray().Count);
    }

    private static async Task<JsonObject> PostA2aAsync(string body)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", McpKey);
        using var response = await client.PostAsync("/a2a", new StringContent(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonObject>(await response.Content.ReadAsStringAsync())!;
    }

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MCP_API_KEY"] = McpKey, ["A2A_ENDPOINT"] = "https://catalog.example", ["SHOWCASE_ACCESS_KEY"] = AccessKey
        });
        McpServer.Register(builder.Services);
        var app = builder.Build();
        var options = new ShowcaseOptions(app.Configuration);
        McpServer.Map(app, options);
        A2aEndpoint.Map(app, options);
        app.ProtectApi(app.Configuration);
        app.MapGet("/api/ping", () => "pong");
        await app.StartAsync();
        return app;
    }
}
