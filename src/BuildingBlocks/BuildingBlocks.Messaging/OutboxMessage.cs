namespace BuildingBlocks.Messaging;

/// <summary>
/// Written to the same database transaction as the business change it describes
/// (see docs/Architecture.md's "Asynchronous (RabbitMQ)" section) - never
/// constructed and published directly, only ever persisted via the owning
/// service's DbContext and picked up by <see cref="OutboxDispatcherBackgroundService"/>.
/// </summary>
public class OutboxMessage
{
    public Guid Id { get; set; }
    public string Type { get; set; } = default!;
    public string Payload { get; set; } = default!;

    /// <summary>
    /// The correlation id of the request that caused this event (BuildingBlocks.Common.CorrelationContext
    /// at the moment it was enqueued), or null when it was raised outside any request. Stored with the
    /// message so it survives the gap between the business transaction and the asynchronous dispatch.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>
    /// The W3C traceparent of the activity that enqueued this event (<see cref="MessagingTelemetry.CurrentTraceParent"/>), so
    /// the trace survives the gap between the business transaction and the asynchronous dispatch and carries on through
    /// RabbitMQ to the consumers. Null when the event was raised outside any traced request.
    /// </summary>
    public string? TraceParent { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
}
