namespace Notification.Domain;

/// <summary>
/// A mock notification "sent" (docs/Enterprise_Payment_Platform_Tutorial.md Phase 8 -
/// "no real delivery provider is required unless you want to wire one"). Recorded
/// so a rendered notification can actually be inspected/verified, not just claimed
/// to have happened.
/// </summary>
public class SentNotification
{
    public Guid Id { get; set; }
    public Guid EventMessageId { get; set; }
    public string EventType { get; set; } = default!;
    public string Channel { get; set; } = default!;
    public string Subject { get; set; } = default!;
    public string Body { get; set; } = default!;
    public DateTime SentAtUtc { get; set; }
}
