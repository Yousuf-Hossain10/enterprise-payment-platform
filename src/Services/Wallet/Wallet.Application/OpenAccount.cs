using BuildingBlocks.Common;
using FluentValidation;
using Wallet.Domain;

namespace Wallet.Application;

public record OpenAccountCommand(Guid OwnerId, string Currency);

public record OpenAccountResult(AccountSummary Account, bool Created);

public class OpenAccountCommandValidator : AbstractValidator<OpenAccountCommand>
{
    public OpenAccountCommandValidator()
    {
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.Currency)
            .NotEmpty()
            .Matches("^[A-Z]{3}$").WithMessage("Currency must be a three-letter uppercase code such as USD.");
    }
}

/// <summary>
/// Opens an account for its owner in one currency. Idempotent by nature: an owner has at most one account
/// per currency, so opening again (a double click, a retry, two tabs) returns the existing account instead
/// of creating a second - the unique index on (OwnerId, Currency) is the real guarantee, the lookup first
/// just avoids racing toward it.
/// </summary>
public class OpenAccountCommandHandler
{
    private readonly IAccountRepository _accounts;
    private readonly IValidator<OpenAccountCommand> _validator;

    public OpenAccountCommandHandler(IAccountRepository accounts, IValidator<OpenAccountCommand> validator)
    {
        _accounts = accounts;
        _validator = validator;
    }

    public async Task<Result<OpenAccountResult>> HandleAsync(OpenAccountCommand command, CancellationToken cancellationToken)
    {
        var validation = await _validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
            return Result<OpenAccountResult>.Failure(string.Join("; ", validation.Errors.Select(e => e.ErrorMessage)));

        var existing = await _accounts.GetByOwnerAndCurrencyAsync(command.OwnerId, command.Currency, cancellationToken);
        if (existing is not null)
            return await ExistingAsync(existing, cancellationToken);

        var now = DateTime.UtcNow;
        var account = new Account
        {
            Id = Guid.NewGuid(),
            OwnerId = command.OwnerId,
            Currency = command.Currency,
            CreatedAtUtc = now,
            LastModifiedAtUtc = now
        };

        _accounts.AddAccount(account);
        try
        {
            await _accounts.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateAccountException)
        {
            // Lost a race with a concurrent open of the same account: theirs won, return it.
            var winner = await _accounts.GetByOwnerAndCurrencyAsync(command.OwnerId, command.Currency, cancellationToken);
            return await ExistingAsync(winner!, cancellationToken);
        }

        return Result<OpenAccountResult>.Success(new OpenAccountResult(
            new AccountSummary(account.Id, account.Currency, 0m, account.CreatedAtUtc), Created: true));
    }

    private async Task<Result<OpenAccountResult>> ExistingAsync(Account account, CancellationToken cancellationToken)
    {
        var balance = await _accounts.GetBalanceAsync(account.Id, cancellationToken);
        return Result<OpenAccountResult>.Success(new OpenAccountResult(
            new AccountSummary(account.Id, account.Currency, balance, account.CreatedAtUtc), Created: false));
    }
}
