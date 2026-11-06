using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Agents.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Showcase.Hosted;

public sealed record ToolboxPin(string ProjectEndpoint, string ToolboxName, string ToolboxVersion, string SkillName);

// Loads the managed Skill from the version-pinned Toolbox MCP endpoint and exposes it to the agent.
public static class ToolboxSkills
{
    private const string IndexUri = "skill://index.json";

    // Null when the backend deployed without managed skills.
    public static ToolboxPin? ReadPin(string projectEndpoint, Func<string, string?> environment) =>
        environment("SHOWCASE_TOOLBOX_NAME") is { Length: > 0 } toolbox
            ? new(projectEndpoint, toolbox,
                environment("SHOWCASE_TOOLBOX_VERSION") ?? throw new InvalidOperationException("SHOWCASE_TOOLBOX_VERSION is required."),
                environment("SHOWCASE_SKILL_NAME") ?? throw new InvalidOperationException("SHOWCASE_SKILL_NAME is required."))
            : null;

    public static Uri Endpoint(ToolboxPin pin) => new(
        $"{pin.ProjectEndpoint.TrimEnd('/')}/toolboxes/{Uri.EscapeDataString(pin.ToolboxName)}/versions/{Uri.EscapeDataString(pin.ToolboxVersion)}/mcp?api-version=v1");

    public static async Task<AgentSkillsProvider> LoadAsync(ToolboxPin pin, TokenCredential credential,
        CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient(new BearerHandler(credential) { InnerHandler = new HttpClientHandler() });
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = Endpoint(pin), TransportMode = HttpTransportMode.StreamableHttp }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        var index = await ReadTextAsync(client, IndexUri, cancellationToken);
        var markdown = await ReadTextAsync(client, FindSkillUri(index, pin.SkillName), cancellationToken);
        var (description, instructions) = ParseSkill(markdown);
        return new AgentSkillsProviderBuilder()
            .UseSkill(new AgentInlineSkill(new AgentSkillFrontmatter(pin.SkillName, description), instructions))
            .UseOptions(options => options.DisableLoadSkillApproval = true)
            .Build();
    }

    // The index lists {"skills":[{"name","url",...}]}; the url is the MCP resource holding SKILL.md.
    public static string FindSkillUri(string indexJson, string skillName) =>
        (JsonNode.Parse(indexJson)?["skills"] as JsonArray ?? new JsonArray())
        .FirstOrDefault(entry => entry?["name"]?.GetValue<string>() == skillName)?["url"]?.GetValue<string>()
        ?? throw new InvalidDataException($"The toolbox does not list skill {skillName}.");

    // SKILL.md is YAML frontmatter (name, description) followed by the instruction body.
    public static (string Description, string Instructions) ParseSkill(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var end = lines[0] == "---" ? Array.IndexOf(lines, "---", 1) : -1;
        if (end < 0) throw new InvalidDataException("The skill has no frontmatter.");
        const string prefix = "description: ";
        var description = lines[1..end].FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..]
            ?? throw new InvalidDataException("The skill has no description.");
        var instructions = string.Join('\n', lines[(end + 1)..]).Trim();
        return instructions.Length > 0 ? (description, instructions) : throw new InvalidDataException("The skill has no instructions.");
    }

    private static async Task<string> ReadTextAsync(McpClient client, string uri, CancellationToken cancellationToken)
    {
        var result = await client.ReadResourceAsync(uri, cancellationToken: cancellationToken);
        return result.Contents.OfType<TextResourceContents>().FirstOrDefault()?.Text
            ?? throw new InvalidDataException($"The toolbox resource {uri} has no text.");
    }

    private sealed class BearerHandler(TokenCredential credential) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext(["https://ai.azure.com/.default"]), cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
