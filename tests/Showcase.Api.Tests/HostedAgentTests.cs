using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Showcase.Api;
using Xunit;

namespace Showcase.Api.Tests;

public sealed class HostedAgentTests
{
    private const string Project = "https://foundry.test/api/projects/showcase";

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void DefinitionCarriesPinAndTraceSettingsOnlyWhenEnabled(bool pinned, bool traced)
    {
        var pin = pinned ? new FoundryManagedSkillsPin("toolbox", "4", "skill", "2") : null;

        var definition = HostedAgentService.Definition(Options(traced ? "" : "hosted-tracing"), pin);

        var environment = definition["environment_variables"]!.AsObject();
        Assert.Equal("hosted", definition["kind"]!.GetValue<string>());
        Assert.Equal("policy", definition["rai_config"]!["rai_policy_name"]!.GetValue<string>());
        Assert.Equal("chat", environment["AZURE_AI_MODEL_DEPLOYMENT_NAME"]!.GetValue<string>());
        Assert.Equal(traced ? "InstrumentationKey=x" : null, environment["SHOWCASE_TRACE_CONNECTION_STRING"]?.GetValue<string>());
        Assert.Equal(pinned ? "4" : null, environment["SHOWCASE_TOOLBOX_VERSION"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(false, "/agents", true)]
    [InlineData(true, "/agents/showcase-hosted/versions", false)]
    public async Task EnsureCreatesAgentOrVersionAndWaitsUntilActive(bool exists, string createPath, bool sendsName)
    {
        using var code = new CodeDirectory();
        string? agentName = null, zipHash = null;
        var handler = new FakeFoundry(request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/projects/showcase/agents/showcase-hosted") => exists ? Json(new JsonObject()) : NotFound(),
            ("POST", var path) when path == $"/api/projects/showcase{createPath}" => Capture(request),
            ("GET", "/api/projects/showcase/agents/showcase-hosted/versions/3") => Json(new JsonObject { ["status"] = "active" }),
            ("POST", "/api/projects/showcase/agents/showcase-hosted/endpoint/sessions") => Json(new JsonObject { ["agent_session_id"] = "s1" }),
            ("POST", "/api/projects/showcase/agents/showcase-hosted/endpoint/protocols/openai/conversations") => Json(new JsonObject { ["id"] = "c1" }),
            _ => throw new InvalidOperationException($"Unexpected {request.Method} {request.RequestUri}")
        });
        var hosted = Service(handler, Options(directory: code.Path));

        await hosted.EnsureAsync(CancellationToken.None);

        Assert.Equal(sendsName ? "showcase-hosted" : null, agentName);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(HostedAgentService.Package(code.Path))), zipHash);
        Assert.Equal(new ManagedConversation("c1", "s1"), await hosted.CreateConversationAsync(CancellationToken.None));

        HttpResponseMessage Capture(HttpRequestMessage request)
        {
            agentName = request.Headers.TryGetValues("x-ms-agent-name", out var names) ? names.Single() : null;
            zipHash = request.Headers.GetValues("x-ms-code-zip-sha256").Single();
            return Json(new JsonObject { ["versions"] = new JsonObject { ["latest"] = new JsonObject { ["version"] = "3" } } });
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task ReadsNoteFromSessionFiles(HttpStatusCode status, bool exists)
    {
        var handler = new FakeFoundry(request =>
        {
            Assert.Equal("/api/projects/showcase/agents/showcase-hosted/endpoint/sessions/s1/files/content", request.RequestUri!.AbsolutePath);
            Assert.Contains("path=notes.txt", request.RequestUri.Query);
            return new(status) { Content = new StringContent(exists ? "violet telescope" : "{}") };
        });

        var note = await Service(handler, Options()).ReadNoteAsync(new("hosted-session", "v", "c1", "s1"), CancellationToken.None);

        Assert.Equal(new HostedNote(exists, exists ? "violet telescope" : null), note);
    }

    public static TheoryData<string, string?> Responses => new()
    {
        { """{"id":"r1","status":"completed","output":[{"type":"function_call","name":"WriteNote","status":"completed"},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Saved."}]}]}""", "function_call:WriteNote" },
        { """{"id":"r1","status":"completed","output":[]}""", "" },
        { """{"id":"r1","status":"failed","error":{"code":"x"},"output":[]}""", null },
        { """{"id":"r1","status":"completed"}""", "" }
    };

    [Theory]
    [MemberData(nameof(Responses))]
    public void ParsesCompletedResponsesOnly(string json, string? tools)
    {
        var response = JsonNode.Parse(json)!.AsObject();

        if (tools is null) Assert.Throws<InvalidDataException>(() => ConversationItems.ParseResponse(response));
        else Assert.Equal(tools, string.Join(",", ConversationItems.ParseResponse(response).Tools.Select(tool => $"{tool.Type}:{tool.Name}")));
    }

    [Theory]
    [InlineData("""[{"type":"message","role":"user","content":[{"type":"input_text","text":"Hi"}]}]""", "user:Hi")]
    [InlineData("""[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"a"},{"type":"refusal","refusal":"b"}]}]""", "assistant:a\nb")]
    [InlineData("""[{"type":"function_call","name":"ReadNote"},{"type":"message","role":"system","content":[]}]""", "")]
    public void ParsesUserAndAssistantMessages(string items, string expected) =>
        Assert.Equal(expected, string.Join("|", ConversationItems.ParseMessages(JsonNode.Parse(items)!.AsArray())
            .Select(message => $"{message.Role}:{message.Content}")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackageHashChangesOnlyWithContent(bool changeContent)
    {
        using var code = new CodeDirectory();
        var first = SHA256.HashData(HostedAgentService.Package(code.Path));
        var file = System.IO.Path.Combine(code.Path, "Showcase.Hosted.dll");
        if (changeContent) File.WriteAllText(file, "changed");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(1));

        Assert.Equal(changeContent, !first.SequenceEqual(SHA256.HashData(HostedAgentService.Package(code.Path))));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 2)]
    public async Task SkillsReuseMatchingDefaultsOrCreateVersions(bool matching, int creates)
    {
        var posts = 0;
        var handler = new FakeFoundry(request =>
        {
            Assert.Equal("Skills=V1Preview", request.Headers.GetValues("Foundry-Features").Single());
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                return Json(new JsonObject { ["version"] = "1" });
            }
            if (!matching) return NotFound();
            if (path.EndsWith("/skills/showcase-answer-style/versions/1")) return Json(new JsonObject { ["description"] = FoundrySkillsService.SkillDescription });
            if (path.EndsWith("/toolboxes/showcase-synthetic-tools/versions/1")) return Json(FoundrySkillsService.ToolboxBody("1"));
            return Json(new JsonObject { ["default_version"] = "1" });
        });
        var skills = new FoundrySkillsService(new AzureRest(new HttpClient(handler), new TestCredential()), Options());

        await skills.EnsureAsync(CancellationToken.None);

        Assert.Equal(creates, posts);
        Assert.Equal(new FoundryManagedSkillsPin("showcase-synthetic-tools", "1", "showcase-answer-style", "1"), skills.Pin);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("2", false)]
    public void ToolboxMatchesOnlyThePinnedSkillVersion(string pinned, bool matches) =>
        Assert.Equal(matches, FoundrySkillsService.ToolboxMatches(FoundrySkillsService.ToolboxBody(pinned), "1"));

    private static HostedAgentService Service(FakeFoundry handler, ShowcaseOptions options)
    {
        var rest = new AzureRest(new HttpClient(handler), new TestCredential());
        return new(rest, options, new FoundrySkillsService(rest, options));
    }

    private static ShowcaseOptions Options(string skip = "", string directory = "/hosted") => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FOUNDRY_PROJECT_ENDPOINT"] = Project,
            ["HOSTED_RAI_POLICY_ID"] = "policy",
            ["HOSTED_CODE_DIRECTORY"] = directory,
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = "InstrumentationKey=x",
            ["SHOWCASE_SKIP_SETUP"] = skip
        }).Build());

    private static HttpResponseMessage Json(JsonNode body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new JsonObject()) };

    private sealed class CodeDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("showcase-hosted-").FullName;
        public CodeDirectory() => File.WriteAllText(System.IO.Path.Combine(Path, "Showcase.Hosted.dll"), "code");
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class FakeFoundry(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
