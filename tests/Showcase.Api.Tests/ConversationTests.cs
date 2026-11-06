using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Showcase.Api;
using Xunit;

namespace Showcase.Api.Tests;

public sealed class ConversationTests
{
    [Theory]
    [InlineData("7f99ce7d-5019-4c12-9d82-5cf479a93a01", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("7F99CE7D-5019-4C12-9D82-5CF479A93A01", false)]
    [InlineData("7f99ce7d-5019-1c12-9d82-5cf479a93a01", false)]
    [InlineData("7f99ce7d-5019-4c12-7d82-5cf479a93a01", false)]
    [InlineData("7f99ce7d-5019-4c12-9d82-5cf479a93a01\n", false)]
    [InlineData("W7GZ_4jKgn7IM-6PCcQz5Srd1gC5OtUiCtcSYWHbNU0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void HashesOnlyLowercaseUuidV4Tokens(string? token, bool valid)
    {
        Assert.Equal(valid, VisitorIdentity.TryHash(token, out var visitorId));
        if (valid) Assert.Matches("^[0-9a-f]{64}$", visitorId);
        else Assert.Empty(visitorId);
    }

    [Theory]
    [InlineData("prompt-agent", "showcase-prompt", null)]
    [InlineData("search-rag", "showcase-prompt-search", "azure_ai_search")]
    [InlineData("mcp-tool", "showcase-prompt-mcp", "mcp")]
    [InlineData("a2a-tool", "showcase-prompt-a2a", "a2a")]
    public void BuildsAgentDefinitionAndResponseRequestPerCapability(string capabilityId, string agentName, string? toolType)
    {
        var definition = FoundryGateway.AgentDefinition(capabilityId, Options());
        Assert.Equal("prompt", definition["kind"]!.GetValue<string>());
        Assert.Equal("chat", definition["model"]!.GetValue<string>());
        Assert.Equal(toolType, definition["tools"]?[0]?["type"]?.GetValue<string>());

        var request = FoundryGateway.ResponseRequest(new(capabilityId, "visitor", "conv_1", null), "hello", "showcase-prompt");
        Assert.Equal("conv_1", request["conversation"]!.GetValue<string>());
        Assert.Equal(agentName, request["agent_reference"]!["name"]!.GetValue<string>());
        Assert.Equal(toolType is null ? null : "required", request["tool_choice"]?.GetValue<string>());
    }

    public static TheoryData<string, bool> Definitions => new()
    {
        { """{"kind":"prompt","model":"chat","instructions":"x","temperature":1,"tools":[]}""", true },
        { """{"kind":"prompt","model":"other","instructions":"x"}""", false },
        { """{"kind":"prompt","model":"chat"}""", false },
        { "null", false }
    };

    [Theory]
    [MemberData(nameof(Definitions))]
    public void ComparesOnlyConfiguredDefinitionFields(string deployed, bool matches)
    {
        var expected = new JsonObject { ["kind"] = "prompt", ["model"] = "chat", ["instructions"] = "x" };
        Assert.Equal(matches, FoundryGateway.DefinitionMatches(JsonNode.Parse(deployed), expected));
    }

    [Theory]
    [InlineData("input_text", "user")]
    [InlineData("output_text", "assistant")]
    [InlineData("refusal", "assistant")]
    public void ParsesOnlyVisibleConversationMessages(string type, string role)
    {
        var content = new JsonObject { ["type"] = type, [type == "refusal" ? "refusal" : "text"] = "visible" };
        var items = new JsonArray(
            new JsonObject { ["type"] = "mcp_call", ["arguments"] = "tool input" },
            new JsonObject { ["type"] = "message", ["role"] = role, ["content"] = new JsonArray(content) },
            new JsonObject { ["type"] = "message", ["role"] = "developer", ["content"] = new JsonArray() });
        var message = Assert.Single(ConversationItems.ParseMessages(items));
        Assert.Equal(new ChatMessage(role, "visible"), message);
    }

    [Theory]
    [InlineData("""{"type":"mcp_call","name":"catalog_lookup","status":"completed"}""", "mcp_call", "catalog_lookup", "completed")]
    [InlineData("""{"type":"azure_ai_search_call","call_id":"c1","status":"completed"}""", "azure_ai_search_call", "azure_ai_search", "completed")]
    [InlineData("""{"type":"a2a_preview_call_output","name":"catalog","status":"failed"}""", "a2a_preview_call_output", "catalog", "failed")]
    public void ExtractsToolEvidenceFromResponseOutput(string tool, string type, string name, string status)
    {
        var response = JsonNode.Parse($$"""
            {"id":"resp_1","status":"completed","output":[{{tool}},
            {"type":"message","role":"assistant","content":[{"type":"output_text","text":"done"}]}]}
            """)!.AsObject();
        var parsed = ConversationItems.ParseResponse(response);
        Assert.Equal("resp_1", parsed.Id);
        Assert.Equal(new ToolEvidence(type, name, status), Assert.Single(parsed.Tools));
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("failed")]
    public void RejectsUncompletedResponses(string status) =>
        Assert.Throws<InvalidDataException>(() => ConversationItems.ParseResponse(new JsonObject { ["id"] = "resp_1", ["status"] = status }));

    [Fact]
    public void UploadsEveryCatalogItem()
    {
        var documents = SearchService.CatalogUpload(Catalog.Items)["value"]!.AsArray();
        Assert.Equal(Catalog.Items.Select(item => item.Id), documents.Select(document => document!["id"]!.GetValue<string>()));
        Assert.All(documents, document => Assert.Equal("mergeOrUpload", document!["@search.action"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("missing", "/agents")]
    [InlineData("matching", null)]
    [InlineData("changed", "/agents/showcase-prompt/versions")]
    public async Task EnsureAgentCreatesOnlyWhenMissingOrChanged(string existing, string? postPath)
    {
        var options = Options();
        var definition = FoundryGateway.AgentDefinition("prompt-agent", options);
        if (existing == "changed") definition["instructions"] = "old";
        var handler = new FakeFoundry(request => request.Method == HttpMethod.Get
            ? existing == "missing"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Json(new JsonObject { ["versions"] = new JsonObject { ["latest"] = new JsonObject { ["version"] = "1", ["definition"] = definition } } })
            : Json(new JsonObject { ["version"] = "2", ["versions"] = new JsonObject { ["latest"] = new JsonObject { ["version"] = "2" } } }));
        var gateway = Gateway(handler, options);

        await gateway.EnsureAgentAsync("prompt-agent", CancellationToken.None);

        var post = handler.Requests.SingleOrDefault(request => request.Method == HttpMethod.Post);
        Assert.Equal(postPath is null ? null : $"/api/projects/showcase{postPath}", post.Uri?.AbsolutePath);
    }

    [Fact]
    public async Task ReadsAllHistoryPages()
    {
        var handler = new FakeFoundry(request => Json(JsonNode.Parse(request.RequestUri!.Query.Contains("after=item_1")
            ? """{"data":[{"id":"item_2","type":"message","role":"assistant","content":[{"type":"output_text","text":"second"}]}],"has_more":false}"""
            : """{"data":[{"id":"item_1","type":"message","role":"user","content":[{"type":"input_text","text":"first"}]}],"has_more":true}""")!));

        var history = await Gateway(handler, Options()).HistoryAsync(new("prompt-agent", "visitor", "conv_1", null), CancellationToken.None);

        Assert.Equal(new[] { "first", "second" }, history.Select(message => message.Content));
        Assert.All(handler.Requests, request => Assert.Equal("/api/projects/showcase/openai/v1/conversations/conv_1/items", request.Uri.AbsolutePath));
    }

    [Theory]
    [InlineData(false, false, "conv_new")]
    [InlineData(false, true, "conv_raced")]
    [InlineData(true, false, "conv_stored")]
    public async Task SendUsesStoredConversationOrCreatesOne(bool stored, bool raced, string expectedConversation)
    {
        var store = new FakeStore(stored ? new("prompt-agent", "visitor", "conv_stored", null) : null,
            raced ? new("prompt-agent", "visitor", "conv_raced", null) : null);
        var foundry = new FakeGateway();

        var result = await new ConversationService(store, foundry).SendAsync("visitor", "prompt-agent", "hello", CancellationToken.None);

        Assert.Equal(stored ? 0 : 1, foundry.Created);
        Assert.Equal(expectedConversation, foundry.RespondedTo);
        Assert.Equal("resp_1", result.ResponseId);
        Assert.Equal(new[] { new ChatMessage("assistant", expectedConversation) }, result.Messages);
    }

    private static ShowcaseOptions Options() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["FOUNDRY_PROJECT_ENDPOINT"] = "https://foundry.test/api/projects/showcase",
        ["SEARCH_CONNECTION_ID"] = "search-connection",
        ["MCP_ENDPOINT"] = "https://mcp.test/mcp",
        ["MCP_CONNECTION_ID"] = "mcp-connection",
        ["A2A_ENDPOINT"] = "https://a2a.test",
        ["A2A_CONNECTION_ID"] = "a2a-connection"
    }).Build());

    private static FoundryGateway Gateway(FakeFoundry handler, ShowcaseOptions options)
    {
        var rest = new AzureRest(new HttpClient(handler), new TestCredential());
        return new(rest, options, new HostedAgentService(rest, options, new FoundrySkillsService(rest, options)));
    }

    private static HttpResponseMessage Json(JsonNode body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class FakeFoundry(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!));
            return Task.FromResult(respond(request));
        }
    }

    // Holds `stored` when present; `existing` simulates a concurrent request that created the document first.
    private sealed class FakeStore(VisitorReferences? stored, VisitorReferences? existing) : IVisitorStore
    {
        public Task EnsureAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<VisitorReferences?> ReadAsync(string visitorId, string capabilityId, CancellationToken cancellationToken) =>
            Task.FromResult(stored);
        public Task<VisitorReferences> CreateAsync(VisitorReferences references, CancellationToken cancellationToken) =>
            Task.FromResult(existing ?? references);
    }

    private sealed class FakeGateway : IFoundryGateway
    {
        public int Created { get; private set; }
        public string? RespondedTo { get; private set; }

        public Task<ManagedConversation> CreateConversationAsync(string capabilityId, CancellationToken cancellationToken)
        {
            Created++;
            return Task.FromResult(new ManagedConversation("conv_new"));
        }

        public Task<ManagedResponse> RespondAsync(VisitorReferences references, string message, CancellationToken cancellationToken)
        {
            RespondedTo = references.ConversationId;
            return Task.FromResult(new ManagedResponse("resp_1", []));
        }

        public Task<IReadOnlyList<ChatMessage>> HistoryAsync(VisitorReferences references, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChatMessage>>([new("assistant", references.ConversationId)]);

        public Task<HostedNote> ReadNoteAsync(VisitorReferences references, CancellationToken cancellationToken) =>
            Task.FromResult(new HostedNote(false));
    }
}
