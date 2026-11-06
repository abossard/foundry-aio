namespace Showcase.Api;

public sealed class ConversationService(IVisitorStore visitors, IFoundryGateway foundry)
{
    public async Task<ConversationResult> HistoryAsync(string visitorId, string capabilityId, CancellationToken cancellationToken)
    {
        var references = await visitors.ReadAsync(visitorId, capabilityId, cancellationToken);
        return references is null ? new([]) : new(await foundry.HistoryAsync(references, cancellationToken));
    }

    public async Task<ConversationResult> SendAsync(string visitorId, string capabilityId, string message,
        CancellationToken cancellationToken)
    {
        var references = await visitors.ReadAsync(visitorId, capabilityId, cancellationToken);
        if (references is null)
        {
            var managed = await foundry.CreateConversationAsync(capabilityId, cancellationToken);
            references = await visitors.CreateAsync(
                new(capabilityId, visitorId, managed.ConversationId, managed.HostedSessionId), cancellationToken);
        }
        var response = await foundry.RespondAsync(references, message, cancellationToken);
        return new(await foundry.HistoryAsync(references, cancellationToken), response.Id, response.Tools);
    }

    public async Task<HostedNote> ReadNoteAsync(string visitorId, string capabilityId, CancellationToken cancellationToken)
    {
        var references = await visitors.ReadAsync(visitorId, capabilityId, cancellationToken);
        return references is null ? new(false) : await foundry.ReadNoteAsync(references, cancellationToken);
    }
}
