using System.Diagnostics;
using System.Text.Json;
using OpenTelemetry;
using Xunit;

namespace Showcase.Hosted.Tests;

public sealed class TraceProbeTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("showcase-trace-").FullName;

    [Fact]
    public async Task ExportsFreshRootSpanAndSavesMatchingProof()
    {
        using var exporter = new RecordingExporter();
        using var ambient = new Activity("visitor").SetTag("visitor.note", "Never export this").Start();

        var proof = await new TraceProbe(home, exporter).Run();

        var span = Assert.Single(exporter.Activities);
        Assert.Equal(ambient, Activity.Current);
        Assert.NotEqual(ambient.TraceId, span.TraceId);
        Assert.Equal("0000000000000000", span.ParentSpanId.ToHexString());
        Assert.Equal((TraceProbe.SpanName, proof.TraceId, proof.SpanId), (span.OperationName, span.TraceId.ToHexString(), span.SpanId.ToHexString()));
        Assert.Equal(
            new (string, string?)[] { ("showcase.component", "hosted-code"), ("showcase.synthetic", "true"), ("showcase.probe_id", proof.ProbeId) },
            span.Tags.Select(tag => (tag.Key, tag.Value)));
        var saved = JsonSerializer.Deserialize<TraceProbeProof>(
            await File.ReadAllTextAsync(Path.Combine(home, TraceProbe.FileName)), JsonSerializerOptions.Web);
        Assert.Equal(proof, saved);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task FailedExportSavesNoProof(bool exportSucceeds, bool flushSucceeds)
    {
        using var exporter = new RecordingExporter(exportSucceeds, flushSucceeds);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new TraceProbe(home, exporter).Run());

        Assert.False(File.Exists(Path.Combine(home, TraceProbe.FileName)));
    }

    [Fact]
    public async Task MissingExporterIsReported()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new TraceProbe(home, null).Run());

        Assert.Contains("SHOWCASE_TRACE_CONNECTION_STRING", error.Message, StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(home, recursive: true);

    private sealed class RecordingExporter(bool exportSucceeds = true, bool flushSucceeds = true) : BaseExporter<Activity>
    {
        public List<Activity> Activities { get; } = [];

        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var activity in batch) Activities.Add(activity);
            return exportSucceeds ? ExportResult.Success : ExportResult.Failure;
        }

        protected override bool OnForceFlush(int timeoutMilliseconds) => flushSucceeds;
    }
}
