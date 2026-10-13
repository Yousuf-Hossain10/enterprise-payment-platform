using System.Text.Json;
using Notification.Application;
using Notification.Domain;

namespace Notification.Tests;

public class NotificationTemplatesTests
{
    [Fact]
    public void TryRender_RendersWalletDebited()
    {
        var evt = new WalletDebitedEvent(Guid.NewGuid(), 40m, "order-1", "idem-1", DateTime.UtcNow);

        var rendered = NotificationTemplates.TryRender("WalletDebited", JsonSerializer.Serialize(evt));

        Assert.NotNull(rendered);
        Assert.Equal("Email", rendered.Channel);
        Assert.Contains(evt.AccountId.ToString(), rendered.Body);
        Assert.Contains("order-1", rendered.Body);
    }

    [Fact]
    public void TryRender_RendersWalletCredited()
    {
        var evt = new WalletCreditedEvent(Guid.NewGuid(), 40m, "order-1", "idem-1", DateTime.UtcNow);

        var rendered = NotificationTemplates.TryRender("WalletCredited", JsonSerializer.Serialize(evt));

        Assert.NotNull(rendered);
        Assert.Contains("credited", rendered.Subject, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryRender_RendersPaymentCaptured()
    {
        var evt = new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-1", DateTime.UtcNow);

        var rendered = NotificationTemplates.TryRender("PaymentCaptured", JsonSerializer.Serialize(evt));

        Assert.NotNull(rendered);
        Assert.Contains(evt.PaymentId.ToString(), rendered.Body);
        Assert.Contains("successful", rendered.Subject, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryRender_RendersPaymentFailed_IncludingTheFailureReason()
    {
        var evt = new PaymentFailedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-1", "Insufficient funds.", DateTime.UtcNow);

        var rendered = NotificationTemplates.TryRender("PaymentFailed", JsonSerializer.Serialize(evt));

        Assert.NotNull(rendered);
        Assert.Contains("Insufficient funds.", rendered.Body);
    }

    [Fact]
    public void TryRender_ReturnsNull_ForAnUnrecognizedEventType()
    {
        var rendered = NotificationTemplates.TryRender("SomeUnknownEvent", "{}");

        Assert.Null(rendered);
    }
}
