using System.Collections.Concurrent;

namespace Showcase.Api;

public sealed record SetupStep(string Status, string? Error = null);
public sealed record Capability(string Id, string Name, string Description, bool Preview, string Status, string? Error);

public sealed class SetupState(ShowcaseOptions options)
{
    private static readonly string[] Steps = ["metadata", .. ShowcaseOptions.SkippableSteps];
    private readonly ConcurrentDictionary<string, SetupStep> steps = new();

    public bool Ready => Steps.All(id => Get(id).Status is "ready" or "disabled");
    public IReadOnlyDictionary<string, SetupStep> All => Steps.ToDictionary(id => id, Get);

    public SetupStep Get(string id) => steps.GetValueOrDefault(id) ??
        (options.Skip(id) ? new("disabled", $"Setup '{id}' is disabled by SHOWCASE_SKIP_SETUP.") : new("starting"));

    public void Set(string id, SetupStep step) => steps[id] = step;

    public IReadOnlyList<Capability> Capabilities() =>
    [
        Available("prompt-agent", "Prompt agent", "A Foundry-managed prompt agent with managed conversation history.", false, "metadata", "prompt-agent"),
        Available("search-rag", "Search grounded answers", "A Foundry agent queries Azure AI Search through a project connection over a synthetic catalog.", false, "metadata", "search"),
        Available("mcp-tool", "MCP catalog tool", "A Foundry agent calls the authenticated catalog_lookup MCP tool.", true, "metadata", "mcp"),
        Available("a2a-tool", "Agent-to-agent catalog", "A Foundry agent calls a synthetic catalog agent over A2A.", true, "metadata", "a2a"),
        Available("hosted-agent", "Hosted agent with Skills and Toolbox", "Custom agent code hosted by Foundry, using a managed Skill and Toolbox when enabled.", true, "metadata", "hosted-agent"),
        Available("hosted-session", "Hosted session and files", "Ask the hosted agent to write or read its note. Files live in the Foundry session, separate from conversation history.", true, "metadata", "hosted-agent"),
        Available("batch-evaluation", "Batch evaluation", "A fixed synthetic batch evaluates the prompt agent's answers for fluency.", true, "batch-evaluation"),
        Available("identity-routine", "One-shot agent routine", "A nonrecurring routine runs the prompt agent once and records its output.", true, "identity-routine"),
        Available("hosted-tracing", "Hosted-code tracing", "A span emitted by hosted agent code, read back from Application Insights.", true, "hosted-tracing")
    ];

    private Capability Available(string id, string name, string description, bool preview, params string[] dependencies)
    {
        var blocking = dependencies.Select(Get).FirstOrDefault(step => step.Status != "ready");
        return new(id, name, description, preview, blocking?.Status ?? "ready", blocking?.Error);
    }
}

// Creates or updates every Foundry artifact at startup, retrying failed steps until all are ready.
public sealed class SetupService(SetupState state, ShowcaseOptions options, IVisitorStore visitors, FoundryGateway foundry,
    SearchService search, FoundrySkillsService skills, HostedAgentService hosted, EvaluationService evaluation,
    RoutineService routine, HostedTracingService tracing, ILogger<SetupService> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await RunStepAsync("metadata", visitors.EnsureAsync, cancellationToken);
        if (state.Get("metadata").Status != "ready") return;
        var promptAgent = RunStepAsync("prompt-agent", token => foundry.EnsureAgentAsync("prompt-agent", token), cancellationToken);
        var hostedAgent = RunAfterAsync(RunStepAsync("managed-skills", skills.EnsureAsync, cancellationToken),
            "hosted-agent", "managed-skills", hosted.EnsureAsync, cancellationToken, optionalDependency: true);
        await Task.WhenAll(
            RunStepAsync("search", async token =>
            {
                await search.EnsureAsync(token);
                await foundry.EnsureAgentAsync("search-rag", token);
            }, cancellationToken),
            RunStepAsync("mcp", token => foundry.EnsureAgentAsync("mcp-tool", token), cancellationToken),
            RunStepAsync("a2a", token => foundry.EnsureAgentAsync("a2a-tool", token), cancellationToken),
            RunAfterAsync(promptAgent, "batch-evaluation", "prompt-agent", evaluation.EnsureAsync, cancellationToken),
            RunAfterAsync(promptAgent, "identity-routine", "prompt-agent", routine.EnsureAsync, cancellationToken),
            RunAfterAsync(hostedAgent, "hosted-tracing", "hosted-agent", tracing.EnsureAsync, cancellationToken));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            await RunOnceAsync(stoppingToken);
            if (state.Ready) return;
            await Task.Delay(RetryDelay, stoppingToken);
        }
    }

    private async Task RunAfterAsync(Task dependencyStep, string id, string dependency, Func<CancellationToken, Task> action,
        CancellationToken cancellationToken, bool optionalDependency = false)
    {
        await dependencyStep;
        var status = state.Get(dependency).Status;
        if (status == "ready" || optionalDependency && status == "disabled") await RunStepAsync(id, action, cancellationToken);
        else if (options.Skip(id)) return;
        else if (status == "disabled") state.Set(id, new("disabled", $"Setup '{id}' is disabled because '{dependency}' is disabled."));
        else state.Set(id, new("starting", $"Waiting for setup '{dependency}'."));
    }

    private async Task RunStepAsync(string id, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (state.Get(id).Status is "ready" or "disabled") return;
        try
        {
            await action(cancellationToken);
            state.Set(id, new("ready"));
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Setup step {Step} failed", id);
            state.Set(id, new("error", $"Setup '{id}' failed: {error.Message}"));
        }
    }
}
