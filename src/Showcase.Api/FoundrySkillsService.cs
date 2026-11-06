using System.Text.Json.Nodes;

namespace Showcase.Api;

public sealed record FoundryManagedSkillsPin(string ToolboxName, string ToolboxVersion, string SkillName, string SkillVersion);

// Keeps one managed Skill and one Toolbox that pins it, creating a new version only when the default one differs.
public sealed class FoundrySkillsService(AzureRest rest, ShowcaseOptions options)
{
    public const string SkillName = "showcase-answer-style";
    public const string SkillDescription = "Applies the Foundry showcase's synthetic-answer guidance.";
    public const string SkillInstructions = "Use only the supplied synthetic showcase facts.\nState when information is unavailable instead of inventing details.\nNever claim an action occurred unless an observable result confirms it.";
    public const string ToolboxName = "showcase-synthetic-tools";
    public const string ToolboxDescription = "Version-bound toolbox carrying the showcase answer-style skill.";

    private static readonly Dictionary<string, string> PreviewHeaders = new() { ["Foundry-Features"] = "Skills=V1Preview" };

    public FoundryManagedSkillsPin? Pin { get; private set; }

    private string SkillUri => $"{options.ProjectEndpoint}/skills/{SkillName}";
    private string ToolboxUri => $"{options.ProjectEndpoint}/toolboxes/{ToolboxName}";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        var skillVersion = await EnsureVersionAsync(SkillUri, SkillBody(), SkillMatches, HttpMethod.Post, cancellationToken);
        var toolboxVersion = await EnsureVersionAsync(ToolboxUri, ToolboxBody(skillVersion),
            version => ToolboxMatches(version, skillVersion), HttpMethod.Patch, cancellationToken);
        Pin = new(ToolboxName, toolboxVersion, SkillName, skillVersion);
    }

    public static JsonObject SkillBody() => new()
    {
        ["inline_content"] = new JsonObject { ["description"] = SkillDescription, ["instructions"] = SkillInstructions }
    };

    public static JsonObject ToolboxBody(string skillVersion) => new()
    {
        ["description"] = ToolboxDescription,
        ["tools"] = new JsonArray(),
        ["skills"] = new JsonArray(new JsonObject { ["type"] = "skill_reference", ["name"] = SkillName, ["version"] = skillVersion })
    };

    // Skill content is only downloadable as a ZIP, so the description stands in for the whole definition.
    public static bool SkillMatches(JsonObject version) => Text(version["description"]) == SkillDescription;

    public static bool ToolboxMatches(JsonObject version, string skillVersion) =>
        Text(version["description"]) == ToolboxDescription &&
        version["tools"] is JsonArray { Count: 0 } &&
        version["skills"] is JsonArray { Count: 1 } skills &&
        Text(skills[0]?["type"]) == "skill_reference" && Text(skills[0]?["name"]) == SkillName &&
        Text(skills[0]?["version"]) == skillVersion;

    private async Task<string> EnsureVersionAsync(string resourceUri, JsonObject body, Func<JsonObject, bool> matches,
        HttpMethod promote, CancellationToken cancellationToken)
    {
        var resource = await GetOrNullAsync($"{resourceUri}?api-version=v1", cancellationToken);
        var current = Text(resource?["default_version"]);
        if (current is not null &&
            await GetOrNullAsync($"{resourceUri}/versions/{Uri.EscapeDataString(current)}?api-version=v1", cancellationToken) is { } existing &&
            matches(existing))
            return current;

        var created = await SendAsync(HttpMethod.Post, $"{resourceUri}/versions?api-version=v1", body, cancellationToken);
        var version = Text(created["version"]) ?? throw new InvalidDataException("Foundry did not return the created version.");
        // A first version becomes the default; later ones must be promoted so the next startup finds them.
        if (resource is not null)
            await SendAsync(promote, $"{resourceUri}?api-version=v1", new { default_version = version }, cancellationToken);
        return version;
    }

    private Task<JsonObject?> GetOrNullAsync(string uri, CancellationToken cancellationToken) =>
        rest.GetOrNullAsync(uri, AzureRest.FoundryScope, cancellationToken, PreviewHeaders);

    private Task<JsonObject> SendAsync(HttpMethod method, string uri, object body, CancellationToken cancellationToken) =>
        rest.SendAsync(method, uri, AzureRest.FoundryScope, body, cancellationToken, PreviewHeaders);

    private static string? Text(JsonNode? node) => ConversationItems.Text(node);
}
