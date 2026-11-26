using System.ComponentModel.DataAnnotations;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Per-service consumer configuration - which durable queue to declare and which
/// routing keys (event type names, since RabbitMqMessagePublisher routes on Type)
/// to bind it to on the shared topic exchange (RabbitMqOptions.ExchangeName).
/// </summary>
public class RabbitMqConsumerOptions
{
    [Required]
    public string QueueName { get; set; } = default!;

    [MinLength(1)]
    public string[] RoutingKeys { get; set; } = [];

    /// <summary>
    /// How many times a handler is invoked for one delivery before the message is
    /// dead-lettered. Retries happen in-process with exponential backoff so the
    /// queue can stay a classic queue (no x-delivery-count, which only quorum
    /// queues provide) and a poison message never blocks the consumer indefinitely.
    /// </summary>
    [Range(1, 20)]
    public int MaxHandlerAttempts { get; set; } = 3;

    /// <summary>Delay before the second attempt; doubles on each later attempt.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:05:00")]
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Dead-letter exchange the work queue routes rejected messages to.</summary>
    public string DeadLetterExchangeName(string eventExchange) => $"{eventExchange}.dlx";

    /// <summary>Queue that holds dead-lettered messages for inspection and replay.</summary>
    public string DeadLetterQueueName => $"{QueueName}.dlq";
}
