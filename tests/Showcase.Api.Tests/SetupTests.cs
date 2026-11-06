using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Showcase.Api;
using Xunit;

namespace Showcase.Api.Tests;

public sealed class SetupTests
{
    [Theory]
    [InlineData("prompt-agent", "batch-evaluation")]
    [InlineData("prompt-agent", "identity-routine")]
    [InlineData("hosted-agent", "hosted-tracing")]
    public async Task DisablesStepsWhoseDependencyIsSkipped(string skipped, string dependent)
    {
        var others = ShowcaseOptions.SkippableSteps.Where(step => step is not ("batch-evaluation" or "identity-routine" or "hosted-tracing"));
        var options = new ShowcaseOptions(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SHOWCASE_SKIP_SETUP"] = string.Join(",", others)
        }).Build());
        var state = new SetupState(options);

        await Setup(state, options).RunOnceAsync(CancellationToken.None);

        Assert.Equal("disabled", state.Get(skipped).Status);
        Assert.Equal("disabled", state.Get(dependent).Status);
        Assert.True(state.Ready);
    }

    private static SetupService Setup(SetupState state, ShowcaseOptions options)
    {
        var rest = new AzureRest(new HttpClient(new NoNetwork()), new NoCredential());
        var skills = new FoundrySkillsService(rest, options);
        var hosted = new HostedAgentService(rest, options, skills);
        return new(state, options, new ReadyStore(), new FoundryGateway(rest, options, hosted), new SearchService(rest, options),
            skills, hosted, new EvaluationService(rest, options), new RoutineService(rest, options),
            new HostedTracingService(rest, options, hosted), NullLogger<SetupService>.Instance);
    }

    private sealed class ReadyStore : IVisitorStore
    {
        public Task EnsureAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<VisitorReferences?> ReadAsync(string visitorId, string capabilityId, CancellationToken cancellationToken) =>
            Task.FromResult<VisitorReferences?>(null);
        public Task<VisitorReferences> CreateAsync(VisitorReferences references, CancellationToken cancellationToken) =>
            Task.FromResult(references);
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Skipped setup must not call Azure.");
    }

    private sealed class NoCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Skipped setup must not request tokens.");
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Skipped setup must not request tokens.");
    }
}
