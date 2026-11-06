using System.Net;
using Azure.Core;
using Microsoft.Azure.Cosmos;
using Newtonsoft.Json;

namespace Showcase.Api;

// One document per visitor and capability: id = capabilityId, partitioned by /visitorId.
public sealed class VisitorStore(ShowcaseOptions options, TokenCredential credential) : IVisitorStore, IDisposable
{
    private readonly Lazy<CosmosClient> client = new(() => new CosmosClient(options.CosmosEndpoint, credential,
        new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway }));

    private Container Container => client.Value.GetContainer(options.CosmosDatabase, options.CosmosContainer);

    public Task EnsureAsync(CancellationToken cancellationToken) =>
        Container.ReadContainerAsync(cancellationToken: cancellationToken);

    public async Task<VisitorReferences?> ReadAsync(string visitorId, string capabilityId, CancellationToken cancellationToken)
    {
        try
        {
            var item = await Container.ReadItemAsync<VisitorDocument>(capabilityId, new PartitionKey(visitorId),
                cancellationToken: cancellationToken);
            return item.Resource.ToReferences();
        }
        catch (CosmosException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<VisitorReferences> CreateAsync(VisitorReferences references, CancellationToken cancellationToken)
    {
        try
        {
            var item = await Container.CreateItemAsync(VisitorDocument.From(references), new PartitionKey(references.VisitorId),
                cancellationToken: cancellationToken);
            return item.Resource.ToReferences();
        }
        catch (CosmosException error) when (error.StatusCode == HttpStatusCode.Conflict)
        {
            return await ReadAsync(references.VisitorId, references.CapabilityId, cancellationToken)
                ?? throw new InvalidDataException("The conflicting visitor reference disappeared.");
        }
    }

    public void Dispose()
    {
        if (client.IsValueCreated) client.Value.Dispose();
    }

    private sealed record VisitorDocument(
        [property: JsonProperty("id")] string Id,
        [property: JsonProperty("visitorId")] string VisitorId,
        [property: JsonProperty("conversationId")] string ConversationId,
        [property: JsonProperty("hostedSessionId")] string? HostedSessionId)
    {
        public static VisitorDocument From(VisitorReferences references) =>
            new(references.CapabilityId, references.VisitorId, references.ConversationId, references.HostedSessionId);

        public VisitorReferences ToReferences() => new(Id, VisitorId, ConversationId, HostedSessionId);
    }
}
