using Audit.Application;
using Audit.Domain;
using Audit.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Audit.Tests;

public class AuditAnchorBackgroundServiceTests
{
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class FakeHeadRepository(IReadOnlyList<AuditEntry> head, bool fail = false) : IAuditQueryRepository
    {
        public Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditEntryFilter filter, CancellationToken cancellationToken) =>
            fail ? throw new InvalidOperationException("database down") : Task.FromResult(head);
    }

    private static AuditAnchorBackgroundService Create(IAuditQueryRepository repository, out CapturingLogger<AuditAnchorBackgroundService> logger)
    {
        logger = new CapturingLogger<AuditAnchorBackgroundService>();
        var provider = new ServiceCollection().AddSingleton(repository).BuildServiceProvider();
        return new AuditAnchorBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new AuditAnchorOptions()), logger);
    }

    private static AuditEntry NewEntry()
    {
        var entry = AuditEntry.Create(Guid.NewGuid(), "WalletDebited", "a", "{}", null, DateTime.UtcNow, DateTime.UtcNow, null);
        typeof(AuditEntry).GetProperty(nameof(AuditEntry.Sequence))!.SetValue(entry, 42L);
        return entry;
    }

    [Fact]
    public async Task Publishes_the_current_head_sequence_and_hash_to_the_log()
    {
        var head = NewEntry();
        var service = Create(new FakeHeadRepository([head]), out var logger);

        var anchor = await service.AnchorOnceAsync(CancellationToken.None);

        Assert.Equal(new AuditAnchor(42, head.Hash), anchor);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("Audit chain anchor", entry.Message);
        Assert.Contains("42", entry.Message);
        Assert.Contains(head.Hash, entry.Message);
    }

    [Fact]
    public async Task An_empty_log_publishes_nothing()
    {
        var service = Create(new FakeHeadRepository([]), out var logger);

        Assert.Null(await service.AnchorOnceAsync(CancellationToken.None));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task A_failed_read_is_logged_as_an_error_and_never_thrown()
    {
        var service = Create(new FakeHeadRepository([], fail: true), out var logger);

        Assert.Null(await service.AnchorOnceAsync(CancellationToken.None));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }
}
