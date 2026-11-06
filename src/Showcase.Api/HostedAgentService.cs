using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Showcase.Api;

// Deploys Showcase.Hosted as a Foundry hosted agent and talks to it through hosted sessions and conversations.
public sealed class HostedAgentService(AzureRest rest, ShowcaseOptions options, FoundrySkillsService skills)
{
    private const string Scope = AzureRest.FoundryScope;
    private const int ActivationPolls = 60;
    private static readonly TimeSpan ActivationDelay = TimeSpan.FromSeconds(10);
    private string? version;

    private string AgentUri => $"{options.ProjectEndpoint}/agents/{Uri.EscapeDataString(options.HostedAgentName)}";
    private string Endpoint => $"{AgentUri}/endpoint";
    private string OpenAi => $"{Endpoint}/protocols/openai";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        using var package = Package(options.HostedCodeDirectory);
        var hash = Convert.ToHexStringLower(SHA256.HashData(package));
        package.Position = 0;
        var exists = await rest.GetOrNullAsync($"{AgentUri}?api-version=v1", Scope, cancellationToken) is not null;
        var content = new MultipartFormDataContent
        {
            { JsonContent.Create(new { definition = Definition(options, skills.Pin) }), "metadata" },
            { new StreamContent(package) { Headers = { ContentType = new("application/zip") } }, "code", "showcase-hosted.zip" }
        };
        // Identical code hash and definition reuse the existing version.
        var headers = new Dictionary<string, string> { ["x-ms-code-zip-sha256"] = hash };
        if (!exists) headers["x-ms-agent-name"] = options.HostedAgentName;
        var created = await rest.SendContentAsync(HttpMethod.Post,
            exists ? $"{AgentUri}/versions?api-version=v1" : $"{options.ProjectEndpoint}/agents?api-version=v1",
            Scope, content, cancellationToken, headers);
        var createdVersion = ReadVersion(created);
        await WaitUntilActiveAsync(createdVersion, cancellationToken);
        version = createdVersion;
    }

    public static JsonObject Definition(ShowcaseOptions options, FoundryManagedSkillsPin? pin)
    {
        var environment = new JsonObject
        {
            ["FOUNDRY_PROJECT_ENDPOINT"] = options.ProjectEndpoint,
            ["AZURE_AI_MODEL_DEPLOYMENT_NAME"] = options.ModelDeployment
        };
        if (!options.Skip("hosted-tracing")) environment["SHOWCASE_TRACE_CONNECTION_STRING"] = options.TraceConnectionString;
        if (pin is not null)
        {
            environment["SHOWCASE_TOOLBOX_NAME"] = pin.ToolboxName;
            environment["SHOWCASE_TOOLBOX_VERSION"] = pin.ToolboxVersion;
            environment["SHOWCASE_SKILL_NAME"] = pin.SkillName;
        }
        return new()
        {
            ["kind"] = "hosted",
            ["protocol_versions"] = new JsonArray(new JsonObject { ["protocol"] = "responses", ["version"] = "2.0.0" }),
            ["cpu"] = "1",
            ["memory"] = "2Gi",
            ["rai_config"] = new JsonObject { ["rai_policy_name"] = options.HostedRaiPolicyId },
            ["code_configuration"] = new JsonObject
            {
                ["runtime"] = "dotnet_10",
                ["entry_point"] = new JsonArray("dotnet", "Showcase.Hosted.dll"),
                ["dependency_resolution"] = "bundled"
            },
            ["environment_variables"] = environment
        };
    }

    public async Task<ManagedConversation> CreateConversationAsync(CancellationToken cancellationToken)
    {
        var session = await rest.SendAsync(HttpMethod.Post, $"{Endpoint}/sessions?api-version=v1", Scope, new
        {
            version_indicator = new
            {
                type = "version_ref",
                agent_version = version ?? throw new InvalidOperationException("Hosted agent setup is not ready.")
            }
        }, cancellationToken);
        var conversation = await rest.SendAsync(HttpMethod.Post, $"{OpenAi}/conversations?api-version=v1", Scope, new { },
            cancellationToken);
        return new(Text(conversation["id"]) ?? throw new InvalidDataException("Foundry did not return a conversation ID."),
            Text(session["agent_session_id"]) ?? throw new InvalidDataException("Foundry did not return a hosted session ID."));
    }

    public async Task<ManagedResponse> RespondAsync(VisitorReferences references, string message, CancellationToken cancellationToken)
    {
        var response = await rest.SendAsync(HttpMethod.Post, $"{OpenAi}/responses?api-version=v1", Scope, new
        {
            conversation = references.ConversationId,
            input = message,
            store = true,
            stream = false,
            agent_session_id = SessionId(references)
        }, cancellationToken);
        return ConversationItems.ParseResponse(response);
    }

    public Task<IReadOnlyList<ChatMessage>> HistoryAsync(VisitorReferences references, CancellationToken cancellationToken) =>
        ConversationItems.ReadHistoryAsync(rest,
            $"{OpenAi}/conversations/{Uri.EscapeDataString(references.ConversationId)}/items?api-version=v1&order=asc&limit=100",
            cancellationToken);

    public async Task<HostedNote> ReadNoteAsync(VisitorReferences references, CancellationToken cancellationToken)
    {
        try
        {
            return new(true, await ReadSessionFileAsync(SessionId(references), "notes.txt", cancellationToken));
        }
        catch (UpstreamException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return new(false);
        }
    }

    public Task<string> ReadSessionFileAsync(string sessionId, string path, CancellationToken cancellationToken) =>
        rest.ReadTextAsync($"{Endpoint}/sessions/{Uri.EscapeDataString(sessionId)}/files/content?api-version=v1&path={Uri.EscapeDataString(path)}",
            Scope, cancellationToken);

    public static string ReadVersion(JsonObject response) =>
        Text(response["version"]) ?? Text(response["versions"]?["latest"]?["version"])
        ?? throw new InvalidDataException("Foundry did not return the hosted agent version.");

    public static MemoryStream Package(string directory)
    {
        if (!File.Exists(Path.Combine(directory, "Showcase.Hosted.dll")))
            throw new InvalidOperationException("HOSTED_CODE_DIRECTORY must contain the Linux publish output including Showcase.Hosted.dll.");
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Sorted entries and a fixed timestamp keep the hash stable, so unchanged code reuses its version.
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/'),
                    CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var input = File.OpenRead(path);
                using var output = entry.Open();
                input.CopyTo(output);
            }
        }
        stream.Position = 0;
        return stream;
    }

    private async Task WaitUntilActiveAsync(string agentVersion, CancellationToken cancellationToken)
    {
        for (var poll = 0; poll < ActivationPolls; poll++)
        {
            if (poll > 0) await Task.Delay(ActivationDelay, cancellationToken);
            var current = await rest.SendAsync(HttpMethod.Get,
                $"{AgentUri}/versions/{Uri.EscapeDataString(agentVersion)}?api-version=v1", Scope, null, cancellationToken);
            switch (Text(current["status"]))
            {
                case "active": return;
                case "failed": throw new InvalidOperationException($"Hosted agent version {agentVersion} failed: {current["error"]?.ToJsonString()}");
            }
        }
        throw new TimeoutException($"Hosted agent version {agentVersion} did not become active.");
    }

    private static string SessionId(VisitorReferences references) =>
        references.HostedSessionId ?? throw new InvalidDataException("The hosted conversation has no session.");

    private static string? Text(JsonNode? node) => ConversationItems.Text(node);
}
