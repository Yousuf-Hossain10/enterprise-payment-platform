using System.ComponentModel.DataAnnotations;
using Audit.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Audit.Infrastructure;

public class AuditAnchorOptions
{
    /// <summary>How often the current chain head is published to the log. Default five minutes.</summary>
    [Range(typeof(TimeSpan), "00:00:05", "1.00:00:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Periodically publishes the current chain head (sequence + hash) as a structured log event. The hash
/// chain proves the log is internally consistent, but someone able to rewrite every row from some point
/// forward can recompute valid hashes. Publishing the head somewhere that person cannot rewrite closes
/// that gap: logs leave this process via stdout to the log pipeline (Loki, with its own retention and
/// access), a separate store from the audit database. Later, GET /api/v1/audit/verify?anchorSequence=&amp;anchorHash=
/// proves the anchored entry still carries exactly the hash that was published.
///
/// This is the strongest anchor available without an external service; a real deployment would add a
/// write-once target (object-lock storage, a transparency log, a notary). Anchoring is best-effort
/// observability and never affects recording events: failures are logged and retried next interval.
/// </summary>
public sealed class AuditAnchorBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AuditAnchorOptions _options;
    private readonly ILogger<AuditAnchorBackgroundService> _logger;

    public AuditAnchorBackgroundService(
        IServiceScopeFactory scopeFactory,
        IOptions<AuditAnchorOptions> options,
        ILogger<AuditAnchorBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.Interval);
        do
        {
            await AnchorOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Publishes the current head once. Returns the anchor, or null if the log is empty or the read failed.</summary>
    public async Task<AuditAnchor?> AnchorOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var entries = scope.ServiceProvider.GetRequiredService<IAuditQueryRepository>();
            var head = await entries.QueryAsync(
                new AuditEntryFilter(null, null, null, null, null, null, 1, AuditOrder.NewestFirst), cancellationToken);

            if (head.Count == 0)
                return null;

            var anchor = new AuditAnchor(head[0].Sequence, head[0].Hash);
            _logger.LogInformation(
                "Audit chain anchor: sequence {AnchorSequence} hash {AnchorHash}", anchor.Sequence, anchor.Hash);
            return anchor;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to read the audit chain head for anchoring; will retry next interval.");
            return null;
        }
    }
}
