using System.Text.Json;
using NSubstitute;
using Notification.Application;
using Notification.Domain;

namespace Notification.Tests;

public class ProcessEventCommandHandlerTests
{
    private static ProcessEventCommandHandler CreateSut(out INotificationRepository notifications)
    {
        notifications = Substitute.For<INotificationRepository>();
        return new ProcessEventCommandHandler(notifications);
    }

    [Fact]
    public async Task Succeeds_AndRecordsASentNotification_ForARecognizedEventType()
    {
        var messageId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-1", DateTime.UtcNow));
        var sut = CreateSut(out var notifications);
        notifications.IsProcessedAsync(messageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.HandleAsync(
            new ProcessEventCommand(messageId, "PaymentCaptured", payload), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
        notifications.Received(1).AddSentNotification(Arg.Is<SentNotification>(n =>
            n.EventMessageId == messageId && n.EventType == "PaymentCaptured"));
        notifications.Received(1).MarkProcessed(messageId);
        await notifications.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IsIdempotent_AndDoesNothing_WhenTheMessageWasAlreadyProcessed()
    {
        var messageId = Guid.NewGuid();
        var sut = CreateSut(out var notifications);
        notifications.IsProcessedAsync(messageId, Arg.Any<CancellationToken>()).Returns(true);

        var result = await sut.HandleAsync(
            new ProcessEventCommand(messageId, "PaymentCaptured", "{}"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value);
        notifications.DidNotReceiveWithAnyArgs().AddSentNotification(default!);
        notifications.DidNotReceiveWithAnyArgs().MarkProcessed(default);
        await notifications.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task MarksProcessed_ButDoesNotSendANotification_ForAnUnrecognizedEventType()
    {
        // This service is bound to routing keys it might not have a template for
        // yet - "processed" means "looked at and decided," not "necessarily sent
        // something" (see ProcessEvent.cs's remarks).
        var messageId = Guid.NewGuid();
        var sut = CreateSut(out var notifications);
        notifications.IsProcessedAsync(messageId, Arg.Any<CancellationToken>()).Returns(false);

        var result = await sut.HandleAsync(
            new ProcessEventCommand(messageId, "SomeUnknownEvent", "{}"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value);
        notifications.DidNotReceiveWithAnyArgs().AddSentNotification(default!);
        notifications.Received(1).MarkProcessed(messageId);
        await notifications.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
