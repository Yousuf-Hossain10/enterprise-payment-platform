using BuildingBlocks.Common;
using FluentValidation;

namespace Wallet.Application;

public record FundAccountCommand(Guid AccountId, Guid CallerId, decimal Amount, string IdempotencyKey);

public class FundAccountCommandValidator : AbstractValidator<FundAccountCommand>
{
    public FundAccountCommandValidator()
    {
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.CallerId).NotEmpty();
        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .LessThanOrEqualTo(FundAccountCommandHandler.MaxAmount)
            .WithMessage($"Amount must be between 0 and {FundAccountCommandHandler.MaxAmount:0}.");
        RuleFor(x => x.IdempotencyKey).NotEmpty();
    }
}

/// <summary>
/// SIMULATION ONLY: lets an account's owner add test money to it so the platform can be exercised end to end.
/// A real wallet cannot mint value on request - funds arrive through a deposit rail (card, bank transfer)
/// that this project deliberately does not model, so this is the stand-in for one. It is capped per request,
/// requires an Idempotency-Key like every financial write, and only ever credits the caller's own account.
/// </summary>
public class FundAccountCommandHandler
{
    public const decimal MaxAmount = 1000m;
    public const string Reference = "Simulated top-up";

    private readonly IAccountRepository _accounts;
    private readonly CreditCommandHandler _credit;
    private readonly IValidator<FundAccountCommand> _validator;

    public FundAccountCommandHandler(
        IAccountRepository accounts, CreditCommandHandler credit, IValidator<FundAccountCommand> validator)
    {
        _accounts = accounts;
        _credit = credit;
        _validator = validator;
    }

    public async Task<Result<decimal>> HandleAsync(FundAccountCommand command, CancellationToken cancellationToken)
    {
        var validation = await _validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
            return Result<decimal>.Failure(string.Join("; ", validation.Errors.Select(e => e.ErrorMessage)));

        var account = await _accounts.GetByIdAsync(command.AccountId, cancellationToken);
        if (account is null || account.OwnerId != command.CallerId)
            return Result<decimal>.Failure(WalletErrors.AccountNotFound);

        return await _credit.HandleAsync(
            new CreditCommand(command.AccountId, command.Amount, command.IdempotencyKey, Reference), cancellationToken);
    }
}

public record DebitOwnedAccountCommand(Guid AccountId, Guid CallerId, decimal Amount, string IdempotencyKey, string Reference);

/// <summary>
/// The debit Payment calls when capturing a payment, forwarding the paying user's own token. Ownership is
/// enforced HERE, from the validated token's subject: a caller can only debit an account they own, so a
/// payment naming someone else's account fails at the wallet no matter what the Payment service was told.
/// </summary>
public class DebitOwnedAccountCommandHandler
{
    private readonly IAccountRepository _accounts;
    private readonly DebitCommandHandler _debit;

    public DebitOwnedAccountCommandHandler(IAccountRepository accounts, DebitCommandHandler debit)
    {
        _accounts = accounts;
        _debit = debit;
    }

    public async Task<Result<decimal>> HandleAsync(DebitOwnedAccountCommand command, CancellationToken cancellationToken)
    {
        var account = await _accounts.GetByIdAsync(command.AccountId, cancellationToken);
        if (account is null || account.OwnerId != command.CallerId)
            return Result<decimal>.Failure(WalletErrors.AccountNotFound);

        return await _debit.HandleAsync(
            new DebitCommand(command.AccountId, command.Amount, command.IdempotencyKey, command.Reference), cancellationToken);
    }
}
