using Audit.Application;
using Audit.Domain;
using BuildingBlocks.Security;
using Microsoft.AspNetCore.Mvc;

namespace Audit.Api.Controllers;

/// <summary>
/// Read-only query API over the audit log. There is deliberately no write, update or delete
/// route: entries are created only by consuming events, and the database itself refuses to
/// let this service change them.
///
/// Requires the "audit:read" permission. Identity issues no roles on registration yet, so by
/// default nobody can read the audit log until an operator is explicitly granted the
/// permission - the fail-closed default for the most sensitive data in the platform.
/// </summary>
[ApiController]
[Route("api/v1/audit")]
[RequirePermission(Permissions.AuditRead)]
public class AuditController : ControllerBase
{
    private readonly QueryAuditEntriesQueryHandler _queryHandler;
    private readonly VerifyAuditChainQueryHandler _verifyHandler;

    public AuditController(QueryAuditEntriesQueryHandler queryHandler, VerifyAuditChainQueryHandler verifyHandler)
    {
        _queryHandler = queryHandler;
        _verifyHandler = verifyHandler;
    }

    /// <summary>
    /// Lists audit entries, newest first by default, filtered by any combination of entity,
    /// event type, correlation id and time range. Paginated with an opaque cursor
    /// (docs/API-Guidelines.md): pass the previous response's nextCursor as <c>cursor</c>;
    /// nextCursor is null on the last page.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AuditPageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Query(
        [FromQuery] string? entityId,
        [FromQuery] string? type,
        [FromQuery] string? correlationId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] string? cursor,
        [FromQuery] int limit = QueryAuditEntriesQueryHandler.DefaultLimit,
        [FromQuery] string order = "desc",
        CancellationToken cancellationToken = default)
    {
        if (!TryParseOrder(order, out var parsedOrder))
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid audit query",
                detail: "order must be 'asc' or 'desc'.",
                instance: HttpContext.Request.Path);
        }

        var result = await _queryHandler.HandleAsync(
            new QueryAuditEntriesQuery(entityId, type, correlationId, from, to, cursor, limit, parsedOrder),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid audit query",
                detail: result.Error,
                instance: HttpContext.Request.Path);
        }

        return Ok(AuditPageResponse.From(result.Value!));
    }

    /// <summary>
    /// Walks the hash chain and reports whether it is intact - the tamper-evidence check. An
    /// edited row is reported as a hash mismatch; a removed, inserted or reordered row as a
    /// broken link, each with the sequence where the chain first stops being valid. Read-only,
    /// but scans the log, so it is O(entries): intended for operators and scheduled checks, not
    /// for every request. <c>fromSequence</c> verifies from a later point (the link into it is
    /// still checked). Supply <c>anchorSequence</c> and <c>anchorHash</c> - a head the service
    /// previously logged (see the "Audit chain anchor" log events) - to also prove history was not
    /// rewritten wholesale: the entry at that sequence must still carry exactly that hash. The
    /// response's <c>headSequence</c>/<c>headHash</c> are the next anchor to record.
    /// </summary>
    [HttpGet("verify")]
    [ProducesResponseType(typeof(ChainVerificationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Verify(
        [FromQuery] long? fromSequence,
        [FromQuery] long? anchorSequence,
        [FromQuery] string? anchorHash,
        CancellationToken cancellationToken)
    {
        if (anchorSequence.HasValue != !string.IsNullOrWhiteSpace(anchorHash))
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid verification request",
                detail: "anchorSequence and anchorHash must be supplied together.",
                instance: HttpContext.Request.Path);
        }

        var anchor = anchorSequence is { } sequence ? new AuditAnchor(sequence, anchorHash!) : null;
        var result = await _verifyHandler.HandleAsync(new VerifyAuditChainQuery(fromSequence, anchor), cancellationToken);

        if (!result.IsSuccess)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid verification request",
                detail: result.Error,
                instance: HttpContext.Request.Path);
        }

        return Ok(ChainVerificationResponse.From(result.Value!));
    }

    private static bool TryParseOrder(string value, out AuditOrder order)
    {
        switch (value.ToLowerInvariant())
        {
            case "desc":
                order = AuditOrder.NewestFirst;
                return true;
            case "asc":
                order = AuditOrder.OldestFirst;
                return true;
            default:
                order = default;
                return false;
        }
    }
}

public static class Permissions
{
    public const string AuditRead = "audit:read";
}

public record AuditEntryResponse(
    Guid Id,
    long Sequence,
    Guid EventMessageId,
    string EventType,
    string EntityId,
    string? CorrelationId,
    DateTime OccurredAtUtc,
    DateTime RecordedAtUtc,
    string Payload,
    string? PreviousHash,
    string Hash)
{
    public static AuditEntryResponse From(AuditEntry e) => new(
        e.Id, e.Sequence, e.EventMessageId, e.EventType, e.EntityId, e.CorrelationId,
        e.OccurredAtUtc, e.RecordedAtUtc, e.Payload, e.PreviousHash, e.Hash);
}

public record AuditPageResponse(IReadOnlyList<AuditEntryResponse> Items, string? NextCursor)
{
    public static AuditPageResponse From(AuditPage page) =>
        new(page.Items.Select(AuditEntryResponse.From).ToList(), page.NextCursor);
}

public record ChainVerificationResponse(
    bool IsValid,
    long EntriesChecked,
    long? LastCheckedSequence,
    long? BrokenAtSequence,
    string? Reason,
    long? HeadSequence,
    string? HeadHash)
{
    public static ChainVerificationResponse From(AuditChainReport report) => new(
        report.Verification.IsValid, report.EntriesChecked, report.LastCheckedSequence,
        report.Verification.BrokenAtSequence, report.Verification.Reason,
        report.HeadSequence, report.HeadHash);
}
