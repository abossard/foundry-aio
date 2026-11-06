using System.Text.Json.Nodes;

namespace Showcase.Api;

public sealed record EvaluationScore(string Name, double Value);
public sealed record EvaluationRow(string Query, string Output, IReadOnlyList<EvaluationScore> Scores, string? Error = null);
public sealed record EvaluationReport(string Status, string TargetVersion, IReadOnlyList<EvaluationRow> Rows);

// Runs one fixed synthetic batch against the prompt agent with a fluency grader, once per agent version.
public sealed class EvaluationService(AzureRest rest, ShowcaseOptions options)
{
    public const string Name = "showcase-fluency";
    private const int PollAttempts = 18;
    private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(10);
    public static IReadOnlyList<string> Queries { get; } =
    [
        "Explain why a reusable water bottle can reduce waste in two sentences.",
        "Describe a calm morning walk in a park in two sentences.",
        "Give two practical tips for organizing a desk."
    ];
    public EvaluationReport? Report { get; private set; }
    private string Endpoint => $"{options.ProjectEndpoint}/openai/v1/evals";

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (Report is not null) return;
        var agent = await GetAsync($"{options.ProjectEndpoint}/agents/{Uri.EscapeDataString(options.AgentName)}?api-version=v1",
            cancellationToken);
        var version = agent["versions"]!["latest"]!["version"]!.GetValue<string>();
        var eval = FindByName(await GetAsync($"{Endpoint}?limit=100", cancellationToken), Name)
            ?? await rest.SendAsync(HttpMethod.Post, Endpoint, AzureRest.FoundryScope, EvalDefinition(options.ModelDeployment),
                cancellationToken);
        var runsUri = $"{Endpoint}/{Uri.EscapeDataString(eval["id"]!.GetValue<string>())}/runs";
        var runName = $"{Name}-v{version}";
        var run = FindByName(await GetAsync($"{runsUri}?limit=100", cancellationToken), runName)
            ?? await rest.SendAsync(HttpMethod.Post, runsUri, AzureRest.FoundryScope,
                RunDefinition(runName, options.AgentName, version), cancellationToken);
        var runUri = $"{runsUri}/{Uri.EscapeDataString(run["id"]!.GetValue<string>())}";
        for (var attempt = 1; Status(run) is "queued" or "in_progress"; attempt++)
        {
            if (attempt > PollAttempts) throw new InvalidOperationException("The evaluation run is still in progress.");
            await Task.Delay(PollDelay, cancellationToken);
            run = await GetAsync(runUri, cancellationToken);
        }
        if (Status(run) != "completed") throw new InvalidOperationException($"The evaluation run ended as '{Status(run)}'.");
        var items = await GetAsync($"{runUri}/output_items?limit=100", cancellationToken);
        Report = ParseReport(items["data"]!.AsArray(), version);
    }

    public static JsonObject EvalDefinition(string model) => new()
    {
        ["name"] = Name,
        ["data_source_config"] = new JsonObject
        {
            ["type"] = "custom",
            ["item_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["query"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("query")
            },
            ["include_sample_schema"] = true
        },
        ["testing_criteria"] = new JsonArray(new JsonObject
        {
            ["type"] = "azure_ai_evaluator", ["name"] = "fluency", ["evaluator_name"] = "builtin.fluency",
            ["initialization_parameters"] = new JsonObject { ["model"] = model },
            ["data_mapping"] = new JsonObject { ["query"] = "{{item.query}}", ["response"] = "{{sample.output_text}}" }
        })
    };

    public static JsonObject RunDefinition(string name, string agentName, string agentVersion) => new()
    {
        ["name"] = name,
        ["data_source"] = new JsonObject
        {
            ["type"] = "azure_ai_target_completions",
            ["source"] = new JsonObject
            {
                ["type"] = "file_content",
                ["content"] = new JsonArray(Queries.Select(query =>
                    (JsonNode)new JsonObject { ["item"] = new JsonObject { ["query"] = query } }).ToArray())
            },
            ["input_messages"] = new JsonObject
            {
                ["type"] = "template",
                ["template"] = new JsonArray(new JsonObject
                {
                    ["type"] = "message", ["role"] = "user",
                    ["content"] = new JsonObject { ["type"] = "input_text", ["text"] = "{{item.query}}" }
                })
            },
            ["target"] = new JsonObject { ["type"] = "azure_ai_agent", ["name"] = agentName, ["version"] = agentVersion }
        }
    };

    // Failed or canceled runs are skipped so the next setup attempt creates a fresh one. Evals have no status.
    public static JsonObject? FindByName(JsonObject page, string name) => page["data"]!.AsArray().OfType<JsonObject>()
        .FirstOrDefault(item => item["name"]?.GetValue<string>() == name && Status(item) is not ("failed" or "canceled"));

    // Rows the service has not scored yet show their error instead of failing the whole report.
    public static EvaluationReport ParseReport(JsonArray items, string targetVersion) => new("completed", targetVersion,
        Queries.Select(query =>
        {
            var item = items.OfType<JsonObject>().FirstOrDefault(item => item["datasource_item"]?["query"]?.GetValue<string>() == query);
            if (item is null) return new EvaluationRow(query, "", [], "The run returned no result for this query.");
            var output = string.Join("\n", (item["sample"]?["output"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(message => ConversationItems.Text(message["role"]) == "assistant")
                .Select(message => SampleText(message["content"])));
            var score = (item["results"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(result => result["name"]?.GetValue<string>() == "fluency")?["score"];
            return score is JsonValue value && value.TryGetValue<double>(out var fluency)
                ? new EvaluationRow(query, output, [new("fluency", fluency)])
                : new EvaluationRow(query, output, [], "The fluency grader returned no score.");
        }).ToArray());

    // Sample content is plain text, an array of text parts, or that array serialized as a JSON string.
    public static string SampleText(JsonNode? content)
    {
        if (ConversationItems.Text(content) is { } text)
        {
            if (!text.TrimStart().StartsWith('[')) return text;
            try { content = JsonNode.Parse(text); }
            catch (System.Text.Json.JsonException) { return text; }
        }
        return string.Join("\n", (content as JsonArray ?? []).OfType<JsonObject>()
            .Select(part => ConversationItems.Text(part["text"])).OfType<string>());
    }

    private static string? Status(JsonObject item) => item["status"]?.GetValue<string>();

    private Task<JsonObject> GetAsync(string uri, CancellationToken cancellationToken) =>
        rest.SendAsync(HttpMethod.Get, uri, AzureRest.FoundryScope, null, cancellationToken);
}
