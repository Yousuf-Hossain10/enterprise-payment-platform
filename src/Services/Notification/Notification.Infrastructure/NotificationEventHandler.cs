using BuildingBlocks.Messaging;
using Notification.Application;

namespace Notification.Infrastructure;

/// <summary>
/// Adapter between RabbitMqConsumerBackgroundService's transport-shaped
/// IEventHandler (messageId/type/payload strings) and Notification's own
/// ProcessEventCommandHandler - keeps BuildingBlocks.Messaging out of the
/// Application layer entirely (docs/Coding-Standards.md), same boundary Wallet and
/// Payment already draw around their own repository interfaces.
/// </summary>
public class NotificationEventHandler : IEventHandler
{
    private readonly ProcessEventCommandHandler _processEventHandler;

    public NotificationEventHandler(ProcessEventCommandHandler processEventHandler) =>
        _processEventHandler = processEventHandler;

    public async Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
    {
        await _processEventHandler.HandleAsync(new ProcessEventCommand(messageId, type, payload), cancellationToken);
    }
}
