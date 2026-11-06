namespace Showcase.Api;

public sealed class ShowcaseOptions(IConfiguration configuration)
{
    public static readonly string[] SkippableSteps =
        ["search", "prompt-agent", "mcp", "a2a", "hosted-agent", "managed-skills", "hosted-tracing", "batch-evaluation", "identity-routine"];

    private readonly HashSet<string> skippedSteps = ParseSkippedSteps(configuration["SHOWCASE_SKIP_SETUP"]);

    public string ProjectEndpoint => Required("FOUNDRY_PROJECT_ENDPOINT").TrimEnd('/');
    public string ModelDeployment => configuration["MODEL_DEPLOYMENT"] ?? "chat";
    public string AgentName => configuration["SHOWCASE_AGENT_NAME"] ?? "showcase-prompt";
    public string CosmosEndpoint => Required("COSMOS_ENDPOINT");
    public string CosmosDatabase => configuration["COSMOS_DATABASE"] ?? "showcase";
    public string CosmosContainer => configuration["COSMOS_CONTAINER"] ?? "visitor-sessions";
    public string SearchEndpoint => Required("SEARCH_ENDPOINT").TrimEnd('/');
    public string SearchIndex => configuration["SEARCH_INDEX"] ?? "showcase";
    public string SearchConnectionId => Required("SEARCH_CONNECTION_ID");
    public string McpEndpoint => Required("MCP_ENDPOINT");
    public string McpConnectionId => Required("MCP_CONNECTION_ID");
    public string McpApiKey => Required("MCP_API_KEY");
    public string A2aEndpoint => Required("A2A_ENDPOINT").TrimEnd('/');
    public string A2aConnectionId => Required("A2A_CONNECTION_ID");
    public string HostedAgentName => configuration["HOSTED_AGENT_NAME"] ?? "showcase-hosted";
    public string HostedCodeDirectory => configuration["HOSTED_CODE_DIRECTORY"] ?? "/hosted";
    public string HostedRaiPolicyId => Required("HOSTED_RAI_POLICY_ID");
    public string TraceConnectionString => Required("APPLICATIONINSIGHTS_CONNECTION_STRING");
    public string TraceAppId => Required("APPLICATIONINSIGHTS_APP_ID");
    public bool Skip(string step) => skippedSteps.Contains(step);

    private static HashSet<string> ParseSkippedSteps(string? value)
    {
        var steps = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unknown = steps.Where(step => !SkippableSteps.Contains(step, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (unknown.Length > 0)
            throw new InvalidOperationException(
                $"SHOWCASE_SKIP_SETUP has unknown IDs: {string.Join(", ", unknown)}. Supported: {string.Join(", ", SkippableSteps)}.");
        return new HashSet<string>(steps, StringComparer.OrdinalIgnoreCase);
    }

    private string Required(string name) => !string.IsNullOrWhiteSpace(configuration[name])
        ? configuration[name]!
        : throw new InvalidOperationException($"Required configuration {name} is missing.");
}
