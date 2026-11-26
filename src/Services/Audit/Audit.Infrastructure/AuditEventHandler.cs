using Audit.Application;
using BuildingBlocks.Messaging;

namespace Audit.Infrastructure;

/// <summary>
/// Adapter between RabbitMqConsumerBackgroundService's transport-shaped IEventHandler
/// (messageId/type/payload strings) and Audit's own RecordEventCommandHandler - the same
/// boundary Notification draws, keeping BuildingBlocks.Messaging out of the Application layer.
/// </summary>
public class AuditEventHandler : IEventHandler
{
    private readonly RecordEventCommandHandler _recordEvent;

    public AuditEventHandler(RecordEventCommandHandler recordEvent) => _recordEvent = recordEvent;

    public async Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
    {
        await _recordEvent.HandleAsync(new RecordEventCommand(messageId, type, payload), cancellationToken);
    }
}
