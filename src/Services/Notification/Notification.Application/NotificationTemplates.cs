using System.Text.Json;
using Notification.Domain;

namespace Notification.Application;

public record RenderedNotification(string Channel, string Subject, string Body);

/// <summary>
/// Mock email/SMS bodies (docs/Enterprise_Payment_Platform_Tutorial.md Phase 8 -
/// "no real delivery provider is required"). Plain string interpolation per event
/// type rather than a templating library (Scriban/Razor, the tutorial's suggested
/// examples) - four fixed, simple templates don't earn a new dependency; that's a
/// call worth revisiting if template count/complexity grows enough that hand-written
/// interpolation stops being the readable option.
/// </summary>
public static class NotificationTemplates
{
    public static RenderedNotification? TryRender(string eventType, string payloadJson)
    {
        // These strings are the publisher's own event type names (Wallet's
        // nameof(WalletDebited), Payment's nameof(PaymentCaptured), etc.) - the
        // actual OutboxMessage.Type / RabbitMQ routing key each service publishes
        // under (Wallet Day 26, Payment Day 35) - not this project's locally-named
        // WalletDebitedEvent/PaymentCapturedEvent DTOs, which exist only to avoid
        // this project's own type-name collisions (see PublishedEventContracts.cs).
        return eventType switch
        {
            "WalletDebited" => RenderWalletDebited(payloadJson),
            "WalletCredited" => RenderWalletCredited(payloadJson),
            "PaymentCaptured" => RenderPaymentCaptured(payloadJson),
            "PaymentFailed" => RenderPaymentFailed(payloadJson),
            _ => null
        };
    }

    private static RenderedNotification RenderWalletDebited(string payloadJson)
    {
        var evt = JsonSerializer.Deserialize<WalletDebitedEvent>(payloadJson)!;
        return new RenderedNotification(
            Channel: "Email",
            Subject: "Your account was debited",
            Body: $"Account {evt.AccountId} was debited {evt.Amount:C} ({evt.Reference}).");
    }

    private static RenderedNotification RenderWalletCredited(string payloadJson)
    {
        var evt = JsonSerializer.Deserialize<WalletCreditedEvent>(payloadJson)!;
        return new RenderedNotification(
            Channel: "Email",
            Subject: "Your account was credited",
            Body: $"Account {evt.AccountId} was credited {evt.Amount:C} ({evt.Reference}).");
    }

    private static RenderedNotification RenderPaymentCaptured(string payloadJson)
    {
        var evt = JsonSerializer.Deserialize<PaymentCapturedEvent>(payloadJson)!;
        return new RenderedNotification(
            Channel: "Email",
            Subject: "Payment successful",
            Body: $"Payment {evt.PaymentId} for {evt.Amount:C} ({evt.Reference}) was captured successfully.");
    }

    private static RenderedNotification RenderPaymentFailed(string payloadJson)
    {
        var evt = JsonSerializer.Deserialize<PaymentFailedEvent>(payloadJson)!;
        return new RenderedNotification(
            Channel: "Email",
            Subject: "Payment failed",
            Body: $"Payment {evt.PaymentId} for {evt.Amount:C} ({evt.Reference}) failed: {evt.FailureReason}");
    }
}
