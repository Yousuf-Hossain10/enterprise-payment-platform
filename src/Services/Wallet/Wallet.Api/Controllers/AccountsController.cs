using BuildingBlocks.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application;

namespace Wallet.Api.Controllers;

/// <summary>
/// The wallet's HTTP surface. Every route requires a valid JWT, and every account operation is scoped to
/// the account's owner: the caller's identity comes from the validated token's subject, never from the
/// request, and someone else's account is indistinguishable from a missing one (404).
///
/// Two audiences use this controller. The frontend (via the gateway) may open, list, read and fund the
/// caller's own accounts. The Payment service calls <c>debit</c> directly, forwarding the paying user's own
/// token, so the debit is authorised as that user. The gateway does NOT route debit - there is no public
/// way to remove money from an account except by capturing a payment.
/// </summary>
[ApiController]
[Route("api/v1/accounts")]
[Authorize]
public class AccountsController : ControllerBase
{
    private readonly OpenAccountCommandHandler _open;
    private readonly GetAccountsQueryHandler _list;
    private readonly GetAccountQueryHandler _get;
    private readonly FundAccountCommandHandler _fund;
    private readonly DebitOwnedAccountCommandHandler _debit;

    public AccountsController(
        OpenAccountCommandHandler open,
        GetAccountsQueryHandler list,
        GetAccountQueryHandler get,
        FundAccountCommandHandler fund,
        DebitOwnedAccountCommandHandler debit)
    {
        _open = open;
        _list = list;
        _get = get;
        _fund = fund;
        _debit = debit;
    }

    /// <summary>
    /// Opens the caller's account in a currency. Idempotent: if they already have one it is returned
    /// (200) rather than a second being created (201).
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Open([FromBody] OpenAccountRequest request, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var result = await _open.HandleAsync(new OpenAccountCommand(callerId, request.Currency), cancellationToken);
        if (!result.IsSuccess)
            return BadRequestProblem("Could not open account", result.Error!);

        var response = AccountResponse.From(result.Value!.Account);
        return result.Value.Created
            ? CreatedAtAction(nameof(GetById), new { id = response.Id }, response)
            : Ok(response);
    }

    /// <summary>The caller's accounts with current balances.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AccountResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var accounts = await _list.HandleAsync(new GetAccountsQuery(callerId), cancellationToken);
        return Ok(accounts.Select(AccountResponse.From).ToList());
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var result = await _get.HandleAsync(new GetAccountQuery(id, callerId), cancellationToken);
        return result.IsSuccess ? Ok(AccountResponse.From(result.Value!)) : NotFoundProblem(result.Error!);
    }

    /// <summary>
    /// SIMULATION ONLY: adds test money to the caller's own account (capped per request). Stands in for the
    /// deposit rail a real wallet would have. Requires an Idempotency-Key.
    /// </summary>
    [HttpPost("{id:guid}/fund")]
    [ProducesResponseType(typeof(BalanceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Fund(
        Guid id,
        [FromBody] FundRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();
        if (MissingIdempotencyKey(idempotencyKey) is { } missing)
            return missing;

        var result = await _fund.HandleAsync(
            new FundAccountCommand(id, callerId, request.Amount, idempotencyKey!), cancellationToken);
        return ToBalanceResult(result, "Could not add funds");
    }

    /// <summary>
    /// Debits the caller's own account. Called by the Payment service with the paying user's forwarded
    /// token; not routed by the gateway. Requires an Idempotency-Key. Insufficient funds is a 422 - the
    /// request was well-formed, the business rule said no.
    /// </summary>
    [HttpPost("{id:guid}/debit")]
    [ProducesResponseType(typeof(BalanceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Debit(
        Guid id,
        [FromBody] DebitRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();
        if (MissingIdempotencyKey(idempotencyKey) is { } missing)
            return missing;

        var result = await _debit.HandleAsync(
            new DebitOwnedAccountCommand(id, callerId, request.Amount, idempotencyKey!, request.Reference), cancellationToken);
        return ToBalanceResult(result, "Debit failed");
    }

    private IActionResult ToBalanceResult(BuildingBlocks.Common.Result<decimal> result, string failureTitle)
    {
        if (result.IsSuccess)
            return Ok(new BalanceResponse(result.Value));

        return result.Error switch
        {
            WalletErrors.AccountNotFound => NotFoundProblem(result.Error),
            WalletErrors.InsufficientFunds => Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Insufficient balance",
                detail: result.Error,
                instance: HttpContext.Request.Path),
            _ => BadRequestProblem(failureTitle, result.Error!)
        };
    }

    private IActionResult? MissingIdempotencyKey(string? idempotencyKey)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            return null;

        ModelState.AddModelError("Idempotency-Key", "The Idempotency-Key header is required.");
        return ValidationProblem(ModelState);
    }

    private IActionResult BadRequestProblem(string title, string detail) => Problem(
        statusCode: StatusCodes.Status400BadRequest, title: title, detail: detail, instance: HttpContext.Request.Path);

    private IActionResult NotFoundProblem(string detail) => Problem(
        statusCode: StatusCodes.Status404NotFound, title: "Account not found", detail: detail, instance: HttpContext.Request.Path);
}

public record OpenAccountRequest(string Currency);

public record FundRequest(decimal Amount);

public record DebitRequest(decimal Amount, string Reference);

public record BalanceResponse(decimal Balance);

public record AccountResponse(Guid Id, string Currency, decimal Balance, DateTime CreatedAtUtc)
{
    public static AccountResponse From(AccountSummary account) =>
        new(account.Id, account.Currency, account.Balance, account.CreatedAtUtc);
}
