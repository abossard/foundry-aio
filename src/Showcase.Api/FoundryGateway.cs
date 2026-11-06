using System.Text.Json.Nodes;

namespace Showcase.Api;

// Prompt and tool agents run through the project's OpenAI-compatible endpoint; hosted capabilities go to HostedAgentService.
public sealed class FoundryGateway(AzureRest rest, ShowcaseOptions options, HostedAgentService hosted) : IFoundryGateway
{
    public const string Instructions = "You are the Foundry showcase assistant. Explain clearly and distinguish real platform behavior from synthetic demo data. Never claim you executed a tool unless a tool result supports it.";
    private const string Scope = AzureRest.FoundryScope;

    private string Agents => $"{options.ProjectEndpoint}/agents";
    private string OpenAi => $"{options.ProjectEndpoint}/openai/v1";

    // Creates the agent, or posts a new version when the latest definition differs from the configured one.
    public async Task EnsureAgentAsync(string capabilityId, CancellationToken cancellationToken)
    {
        var name = AgentName(capabilityId, options.AgentName);
        var definition = AgentDefinition(capabilityId, options);
        var uri = $"{Agents}/{Uri.EscapeDataString(name)}";
        var existing = await rest.GetOrNullAsync($"{uri}?api-version=v1", Scope, cancellationToken);
        if (existing is null)
            await rest.SendAsync(HttpMethod.Post, $"{Agents}?api-version=v1", Scope,
                new JsonObject { ["name"] = name, ["definition"] = definition }, cancellationToken);
        else if (!DefinitionMatches(existing["versions"]?["latest"]?["definition"], definition))
            await rest.SendAsync(HttpMethod.Post, $"{uri}/versions?api-version=v1", Scope,
                new JsonObject { ["definition"] = definition }, cancellationToken);
    }

    public async Task<ManagedConversation> CreateConversationAsync(string capabilityId, CancellationToken cancellationToken)
    {
        if (IsHosted(capabilityId)) return await hosted.CreateConversationAsync(cancellationToken);
        var conversation = await rest.SendAsync(HttpMethod.Post, $"{OpenAi}/conversations", Scope, new JsonObject(), cancellationToken);
        return new(conversation["id"]?.GetValue<string>() ?? throw new InvalidDataException("Foundry did not return a conversation ID."));
    }

    public async Task<ManagedResponse> RespondAsync(VisitorReferences references, string message, CancellationToken cancellationToken)
    {
        if (IsHosted(references.CapabilityId)) return await hosted.RespondAsync(references, message, cancellationToken);
        var response = await rest.SendAsync(HttpMethod.Post, $"{OpenAi}/responses", Scope,
            ResponseRequest(references, message, options.AgentName), cancellationToken);
        return ConversationItems.ParseResponse(response);
    }

    public async Task<IReadOnlyList<ChatMessage>> HistoryAsync(VisitorReferences references, CancellationToken cancellationToken)
    {
        if (IsHosted(references.CapabilityId)) return await hosted.HistoryAsync(references, cancellationToken);
        return await ConversationItems.ReadHistoryAsync(rest,
            $"{OpenAi}/conversations/{Uri.EscapeDataString(references.ConversationId)}/items?order=asc&limit=100", cancellationToken);
    }

    public Task<HostedNote> ReadNoteAsync(VisitorReferences references, CancellationToken cancellationToken) =>
        IsHosted(references.CapabilityId)
            ? hosted.ReadNoteAsync(references, cancellationToken)
            : throw new InvalidOperationException("Only hosted agent sessions have notes.");

    private static bool IsHosted(string capabilityId) => capabilityId is "hosted-agent" or "hosted-session";

    public static string AgentName(string capabilityId, string baseName) => baseName + capabilityId switch
    {
        "prompt-agent" => "",
        "search-rag" => "-search",
        "mcp-tool" => "-mcp",
        "a2a-tool" => "-a2a",
        _ => throw new ArgumentOutOfRangeException(nameof(capabilityId), capabilityId, "Not a prompt or tool agent capability.")
    };

    public static JsonObject AgentDefinition(string capabilityId, ShowcaseOptions options)
    {
        var definition = new JsonObject { ["kind"] = "prompt", ["model"] = options.ModelDeployment, ["instructions"] = Instructions };
        (string Instructions, JsonObject Tool)? tool = capabilityId switch
        {
            "prompt-agent" => null,
            "search-rag" => (
                "Use Azure AI Search before answering. Restrict answers and offers to this synthetic catalog only. Ground answers in retrieved synthetic catalog entries, cite item names, and say when results do not answer the question. Do not offer web searches, real retailer searches, or external tools. These capabilities are not available in this scenario.",
                new JsonObject
                {
                    ["type"] = "azure_ai_search",
                    ["azure_ai_search"] = new JsonObject
                    {
                        ["indexes"] = new JsonArray(new JsonObject
                        {
                            ["project_connection_id"] = options.SearchConnectionId, ["index_name"] = options.SearchIndex,
                            ["query_type"] = "simple", ["top_k"] = Catalog.Items.Count
                        })
                    }
                }),
            "mcp-tool" => (
                "Use catalog_lookup to look up relevant synthetic catalog entries before answering. An empty query lists the catalog.",
                new JsonObject
                {
                    ["type"] = "mcp", ["server_label"] = "showcase_catalog", ["server_url"] = options.McpEndpoint,
                    ["project_connection_id"] = options.McpConnectionId,
                    ["allowed_tools"] = new JsonArray("catalog_lookup"), ["require_approval"] = "never"
                }),
            "a2a-tool" => (
                "Consult the synthetic catalog agent before answering. Restrict answers and offers to its synthetic catalog. Do not offer web, real retailer searches, or other external tools.",
                new JsonObject
                {
                    ["type"] = "a2a", ["a2a_version"] = "1.0", ["base_url"] = options.A2aEndpoint,
                    ["project_connection_id"] = options.A2aConnectionId, ["send_credentials_for_agent_card"] = true
                }),
            _ => throw new ArgumentOutOfRangeException(nameof(capabilityId), capabilityId, "Not a prompt or tool agent capability.")
        };
        if (tool is { } extra)
        {
            definition["instructions"] = $"{Instructions}\n{extra.Instructions}";
            definition["tools"] = new JsonArray(extra.Tool);
        }
        return definition;
    }

    // Foundry adds defaults to stored definitions, so only the configured fields are compared.
    public static bool DefinitionMatches(JsonNode? deployed, JsonObject expected) =>
        deployed is JsonObject actual && expected.All(field => JsonNode.DeepEquals(field.Value, actual[field.Key]));

    public static JsonObject ResponseRequest(VisitorReferences references, string message, string baseAgentName)
    {
        var request = new JsonObject
        {
            ["conversation"] = references.ConversationId,
            ["input"] = message,
            ["store"] = true,
            ["stream"] = false,
            ["agent_reference"] = new JsonObject
            {
                ["type"] = "agent_reference", ["name"] = AgentName(references.CapabilityId, baseAgentName)
            }
        };
        if (references.CapabilityId != "prompt-agent") request["tool_choice"] = "required";
        return request;
    }
}
