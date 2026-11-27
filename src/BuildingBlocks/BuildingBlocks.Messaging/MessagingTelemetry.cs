using System.Diagnostics;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Carries the W3C trace context across the message bus, so a trace that starts at the gateway does not stop at the
/// publisher: HTTP propagates <c>traceparent</c> by itself, but a message sits in the outbox table and is dispatched later by
/// a background loop, then delivered to a consumer in another process - nothing carries the context across that gap unless it
/// is stored and re-sent. The path is:
/// <list type="number">
///   <item>the request's <c>traceparent</c> is captured when the event is enqueued (<see cref="CurrentTraceParent"/>) and
///   stored on the <see cref="OutboxMessage"/>, like the correlation id;</item>
///   <item>when the dispatcher publishes it, a producer span is started as a child of that stored context and the new
///   context is sent as the AMQP <c>traceparent</c> header;</item>
///   <item>the consumer reads the header and runs the handler inside a consumer span that is a child of it - so the handler's
///   own spans (database calls, further events) are part of the same trace.</item>
/// </list>
/// Span names and attributes follow the OpenTelemetry messaging conventions.
/// </summary>
public static class MessagingTelemetry
{
    /// <summary>The ActivitySource name; the observability setup subscribes to it by this name.</summary>
    public const string SourceName = "BuildingBlocks.Messaging";

    public const string TraceParentHeader = "traceparent";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>The W3C traceparent of the activity running right now (null outside any, or in a non-W3C id format).</summary>
    public static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;

    internal static Activity? StartPublish(string exchange, string type, Guid messageId, string? storedTraceParent)
    {
        var activity = Source.StartActivity($"publish {type}", ActivityKind.Producer, ParseOrDefault(storedTraceParent));
        if (activity is null)
            return null;

        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation", "publish");
        activity.SetTag("messaging.destination.name", exchange);
        activity.SetTag("messaging.rabbitmq.destination.routing_key", type);
        activity.SetTag("messaging.message.id", messageId.ToString());
        return activity;
    }

    internal static Activity? StartProcess(string queue, string type, Guid messageId, string? traceParent)
    {
        var activity = Source.StartActivity($"process {type}", ActivityKind.Consumer, ParseOrDefault(traceParent));
        if (activity is null)
            return null;

        activity.SetTag("messaging.system", "rabbitmq");
        activity.SetTag("messaging.operation", "process");
        activity.SetTag("messaging.destination.name", queue);
        activity.SetTag("messaging.rabbitmq.destination.routing_key", type);
        activity.SetTag("messaging.message.id", messageId.ToString());
        return activity;
    }

    /// <summary>An AMQP header value (RabbitMQ.Client hands strings back as bytes) as text, or null.</summary>
    internal static string? HeaderAsString(object? value) => value switch
    {
        byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes),
        string text => text,
        _ => null
    };

    private static ActivityContext ParseOrDefault(string? traceParent) =>
        ActivityContext.TryParse(traceParent, null, out var context) ? context : default;
}
