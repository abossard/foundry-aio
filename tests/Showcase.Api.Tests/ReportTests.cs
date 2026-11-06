using System.Text.Json.Nodes;
using Showcase.Api;
using Xunit;

namespace Showcase.Api.Tests;

public sealed class ReportTests
{
    private static readonly HostedTraceProof Proof =
        new("0f8fad5b-d9cb-469f-a165-70867728950e", "4bf92f3577b34da6a3ce929d0e0e4736", "00f067aa0ba902b7");

    [Fact]
    public void EvalDefinitionUsesFluencyGraderOnAgentOutput()
    {
        var definition = EvaluationService.EvalDefinition("chat");
        var criterion = definition["testing_criteria"]![0]!;
        Assert.Equal(EvaluationService.Name, definition["name"]!.GetValue<string>());
        Assert.Equal("builtin.fluency", criterion["evaluator_name"]!.GetValue<string>());
        Assert.Equal("chat", criterion["initialization_parameters"]!["model"]!.GetValue<string>());
        Assert.Equal("{{sample.output_text}}", criterion["data_mapping"]!["response"]!.GetValue<string>());
    }

    [Fact]
    public void RunDefinitionTargetsAgentVersionWithFixedBatch()
    {
        var source = EvaluationService.RunDefinition("run", "showcase-prompt", "3")["data_source"]!;
        Assert.Equal("azure_ai_target_completions", source["type"]!.GetValue<string>());
        Assert.Equal(EvaluationService.Queries,
            source["source"]!["content"]!.AsArray().Select(item => item!["item"]!["query"]!.GetValue<string>()));
        Assert.Equal("""{"type":"azure_ai_agent","name":"showcase-prompt","version":"3"}""", source["target"]!.ToJsonString());
    }

    [Theory]
    [InlineData("wanted", null, true)]
    [InlineData("wanted", "completed", true)]
    [InlineData("wanted", "in_progress", true)]
    [InlineData("wanted", "failed", false)]
    [InlineData("wanted", "canceled", false)]
    [InlineData("other", "completed", false)]
    public void FindByNameSkipsOtherNamesAndDeadRuns(string name, string? status, bool found)
    {
        var page = new JsonObject { ["data"] = new JsonArray(new JsonObject { ["id"] = "x", ["name"] = name, ["status"] = status }) };
        Assert.Equal(found, EvaluationService.FindByName(page, "wanted") is not null);
    }

    [Fact]
    public void EvaluationReportFollowsFixedQueryOrder()
    {
        var items = new JsonArray(EvaluationService.Queries.Reverse().Select((query, index) => JsonNode.Parse($$"""
            {"datasource_item":{"query":"{{query}}"},"sample":{"output":[{"role":"assistant","content":"answer {{index}}"}]},
             "results":[{"name":"fluency","score":{{index + 2}}}]}
            """)).ToArray());
        var report = EvaluationService.ParseReport(items, "3");
        Assert.Equal("3", report.TargetVersion);
        Assert.Equal(EvaluationService.Queries, report.Rows.Select(row => row.Query));
        Assert.Equal(["answer 2", "answer 1", "answer 0"], report.Rows.Select(row => row.Output));
        Assert.Equal([4.0, 3.0, 2.0], report.Rows.Select(row => Assert.Single(row.Scores).Value));
    }

    [Theory]
    [InlineData("completed", "completed", true)]
    [InlineData("queued", "completed", false)]
    [InlineData("failed", "completed", false)]
    [InlineData("completed", "in_progress", false)]
    [InlineData(null, null, false)]
    public void RoutineReportNeedsCompletedRunAndReply(string? runPhase, string? replyStatus, bool ready)
    {
        var definition = RoutineService.Definition("showcase-prompt", "conv_1", new(2026, 11, 5, 10, 0, 0, TimeSpan.FromHours(1)));
        var runs = new JsonObject
        {
            ["data"] = runPhase is null ? new JsonArray() : new JsonArray(new JsonObject
            {
                ["id"] = "run_1", ["phase"] = runPhase, ["response_id"] = "resp_1"
            })
        };
        var items = JsonNode.Parse($$"""
            {"data":{{(replyStatus is null ? "[]" : $$"""
                [{"type":"message","role":"assistant","status":"{{replyStatus}}","content":[{"type":"output_text","text":"Ran."}]}]
                """)}}}
            """)!.AsObject();
        var report = RoutineService.ParseReport(definition, runs, items, "3");
        Assert.Equal(ready, report is not null);
        if (report is null) return;
        Assert.Equal(new RoutineReport("verified", "showcase-prompt", "3", new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero),
            "run_1", "resp_1", true, "Ran."), report);
        Assert.Equal(TimeSpan.Zero, report.ScheduledAtUtc.Offset);
    }

    [Theory]
    [InlineData("""{"probeId":"0f8fad5b-d9cb-469f-a165-70867728950e","traceId":"4bf92f3577b34da6a3ce929d0e0e4736","spanId":"00f067aa0ba902b7","spanName":"showcase.hosted.trace-probe"}""", true)]
    [InlineData("""{"probeId":"x' or 1==1 //","traceId":"4bf92f3577b34da6a3ce929d0e0e4736","spanId":"00f067aa0ba902b7"}""", false)]
    [InlineData("""{"probeId":"0f8fad5b-d9cb-469f-a165-70867728950e","traceId":"4BF92F3577B34DA6A3CE929D0E0E4736","spanId":"00f067aa0ba902b7"}""", false)]
    [InlineData("""{"probeId":"0f8fad5b-d9cb-469f-a165-70867728950e","traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}""", false)]
    public void ParseProofAcceptsOnlyGeneratedIds(string json, bool valid)
    {
        var error = Record.Exception(() => HostedTracingService.ParseProof(json));
        Assert.Equal(valid, error is null);
        if (valid) Assert.Equal(Proof, HostedTracingService.ParseProof(json));
    }

    [Fact]
    public void QueryFiltersOnProbeSpan()
    {
        var query = HostedTracingService.BuildQuery(Proof);
        Assert.StartsWith("dependencies", query);
        Assert.Contains($"operation_Id == '{Proof.TraceId}' and id == '{Proof.SpanId}'", query);
        Assert.Contains($"customDimensions['showcase.probe_id']) == '{Proof.ProbeId}'", query);
    }

    [Theory]
    [InlineData("[]", false)]
    [InlineData("""[["2026-11-05T09:00:00Z"]]""", true)]
    public void QueryResultBecomesReportOnceSpanIsIngested(string rows, bool ingested)
    {
        var result = JsonNode.Parse($$"""{"tables":[{"name":"PrimaryResult","columns":[{"name":"timestamp","type":"datetime"}],"rows":{{rows}}}]}""")!;
        var observed = new DateTimeOffset(2026, 11, 5, 9, 3, 0, TimeSpan.Zero);
        var report = HostedTracingService.ParseQueryResult(result.AsObject(), Proof, observed);
        Assert.Equal(ingested, report is not null);
        if (report is null) return;
        Assert.Equal(new HostedTraceReport("ingested", "hosted-code", Proof.ProbeId, Proof.TraceId, Proof.SpanId,
            HostedTracingService.SpanName, new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero), observed), report);
    }

    [Theory]
    [InlineData("1767225600")]
    [InlineData("\"2026-01-01T00:00:00.0000000Z\"")]
    public void ParsesRoutineTimerAsUnixSecondsOrIsoString(string at) =>
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), RoutineService.ParseTimer(JsonNode.Parse(at)!));

    [Theory]
    [InlineData("[]", "The run returned no result for this query.")]
    [InlineData("""[{"datasource_item":{"query":"QUERY"},"sample":{"output":[{"role":"assistant","content":[{"type":"text","text":"ok"}]}]},"results":[{"name":"fluency","score":null}]}]""", "The fluency grader returned no score.")]
    public void ReportsUnscoredRowsInsteadOfFailing(string items, string error)
    {
        var report = EvaluationService.ParseReport(JsonNode.Parse(items.Replace("QUERY", EvaluationService.Queries[0]))!.AsArray(), "1");
        Assert.Equal(error, report.Rows[0].Error);
        Assert.Empty(report.Rows[0].Scores);
    }

    [Theory]
    [InlineData("\"plain\"", "plain")]
    [InlineData("""[{"type":"output_text","text":"parts"}]""", "parts")]
    [InlineData("\"[{\\\"annotations\\\": [], \\\"text\\\": \\\"serialized\\\"}]\"", "serialized")]
    public void ReadsEvaluationSampleText(string content, string expected) =>
        Assert.Equal(expected, EvaluationService.SampleText(JsonNode.Parse(content)));

    [Theory]
    [InlineData("""{"data":[{"phase":"failed"},{"phase":"completed"}]}""", true)]
    [InlineData("""{"data":[{"phase":"queued"},{"phase":"failed"}]}""", false)]
    [InlineData("""{"data":[]}""", false)]
    public void DetectsFailedLatestRoutineRun(string runs, bool failed) =>
        Assert.Equal(failed, RoutineService.LatestRunFailed(JsonNode.Parse(runs)!.AsObject()));
}
