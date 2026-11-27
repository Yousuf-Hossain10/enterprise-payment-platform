using BuildingBlocks.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Payment.Application;

namespace Payment.Api.Controllers;

/// <summary>
/// Every route requires a valid JWT bearer token (docs/API-Guidelines.md
/// Authentication), validated against the same signing key Identity issues with -
/// no separate permission requirement yet (BuildingBlocks.Security's
/// [RequirePermission] currently doubles Roles as permission strings platform-wide,
/// per JwtTokenService's own note, and no role scheme is defined for payments yet).
/// </summary>
[ApiController]
[Route("api/v1/payments")]
[Authorize]
public class PaymentsController : ControllerBase
{
    private readonly CreatePaymentCommandHandler _createHandler;
    private readonly GetPaymentByIdQueryHandler _getByIdHandler;
    private readonly CapturePaymentCommandHandler _captureHandler;

    public PaymentsController(
        CreatePaymentCommandHandler createHandler,
        GetPaymentByIdQueryHandler getByIdHandler,
        CapturePaymentCommandHandler captureHandler)
    {
        _createHandler = createHandler;
        _getByIdHandler = getByIdHandler;
        _captureHandler = captureHandler;
    }

    /// <summary>
    /// Creates a payment. Requires an Idempotency-Key header (docs/API-Guidelines.md
    /// Idempotency) - a missing header is itself a 400, not an implied "generate one
    /// for me". Replaying the same key returns the original payment rather than
    /// creating a second one.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(PaymentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreatePaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            ModelState.AddModelError("Idempotency-Key", "The Idempotency-Key header is required.");
            return ValidationProblem(ModelState);
        }

        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var result = await _createHandler.HandleAsync(
            new CreatePaymentCommand(request.AccountId, request.Amount, request.Reference, idempotencyKey, callerId),
            cancellationToken);

        if (!result.IsSuccess)
        {
            if (result.Error == PaymentErrors.IdempotencyKeyInUse)
            {
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Idempotency key already used",
                    detail: result.Error,
                    instance: HttpContext.Request.Path);
            }

            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Payment creation failed",
                detail: result.Error,
                instance: HttpContext.Request.Path);
        }

        var response = PaymentResponse.From(result.Value!);
        return CreatedAtAction(nameof(GetById), new { id = response.Id }, response);
    }

    /// <summary>
    /// Captures a payment: debits the payer's wallet and settles the payment. The caller's own bearer token is
    /// forwarded to the Wallet service, so the debit is authorised as the paying user - Wallet enforces that
    /// they own the account being debited. Requires an Idempotency-Key (it is the wallet debit's key, so a
    /// retried capture never debits twice); repeating a capture returns the same outcome. A wallet refusal
    /// (insufficient funds, someone else's account) is a 422 and leaves the payment Failed.
    /// </summary>
    [HttpPost("{id:guid}/capture")]
    [ProducesResponseType(typeof(PaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Capture(
        Guid id,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            ModelState.AddModelError("Idempotency-Key", "The Idempotency-Key header is required.");
            return ValidationProblem(ModelState);
        }

        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var result = await _captureHandler.HandleAsync(
            new CapturePaymentCommand(id, idempotencyKey, BearerTokenOf(Request), callerId), cancellationToken);

        if (result.IsSuccess)
            return Ok(PaymentResponse.From(result.Value!));

        if (result.Error == PaymentErrors.PaymentNotFound)
        {
            return Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Payment not found",
                detail: result.Error,
                instance: HttpContext.Request.Path);
        }

        return Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity,
            title: "Payment could not be captured",
            detail: result.Error,
            instance: HttpContext.Request.Path);
    }

    private static string? BearerTokenOf(HttpRequest request)
    {
        const string prefix = "Bearer ";
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..] : null;
    }

    /// <summary>Reads a payment by id. No idempotency key required - a plain read has no side effects.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } callerId)
            return Unauthorized();

        var result = await _getByIdHandler.HandleAsync(new GetPaymentByIdQuery(id, callerId), cancellationToken);

        if (!result.IsSuccess)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Payment not found",
                Detail = result.Error,
                Instance = HttpContext.Request.Path
            });
        }

        return Ok(PaymentResponse.From(result.Value!));
    }
}

public record CreatePaymentRequest(Guid AccountId, decimal Amount, string Reference);

public record PaymentResponse(
    Guid Id, Guid AccountId, decimal Amount, string Reference, string Status, DateTime CreatedAtUtc, string? FailureReason)
{
    public static PaymentResponse From(Payment.Domain.Payment payment) => new(
        payment.Id, payment.AccountId, payment.Amount, payment.Reference,
        payment.Status.ToString(), payment.CreatedAtUtc, payment.FailureReason);
}
