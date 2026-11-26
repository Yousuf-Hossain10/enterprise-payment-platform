using NSubstitute;
using Wallet.Application;
using Wallet.Domain;

namespace Wallet.Tests;

public class OpenAccountCommandHandlerTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    private static OpenAccountCommandHandler CreateSut(out IAccountRepository accounts)
    {
        accounts = Substitute.For<IAccountRepository>();
        return new OpenAccountCommandHandler(accounts, new OpenAccountCommandValidator());
    }

    [Fact]
    public async Task Opens_a_new_account_with_a_zero_balance_for_the_owner()
    {
        var sut = CreateSut(out var accounts);

        var result = await sut.HandleAsync(new OpenAccountCommand(Owner, "USD"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.Created);
        Assert.Equal(0m, result.Value.Account.Balance);
        Assert.Equal("USD", result.Value.Account.Currency);
        accounts.Received(1).AddAccount(Arg.Is<Account>(a => a.OwnerId == Owner && a.Currency == "USD"));
        await accounts.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Returns_the_existing_account_instead_of_creating_a_second()
    {
        var sut = CreateSut(out var accounts);
        var existing = new Account { Id = Guid.NewGuid(), OwnerId = Owner, Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByOwnerAndCurrencyAsync(Owner, "USD", Arg.Any<CancellationToken>()).Returns(existing);
        accounts.GetBalanceAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(75m);

        var result = await sut.HandleAsync(new OpenAccountCommand(Owner, "USD"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.Created);
        Assert.Equal(existing.Id, result.Value.Account.Id);
        Assert.Equal(75m, result.Value.Account.Balance);
        accounts.DidNotReceive().AddAccount(Arg.Any<Account>());
    }

    [Fact]
    public async Task Returns_the_winner_when_a_concurrent_open_wins_the_race_to_the_unique_index()
    {
        var sut = CreateSut(out var accounts);
        var winner = new Account { Id = Guid.NewGuid(), OwnerId = Owner, Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        // First lookup: nothing there yet. The save then loses the race. The second lookup finds the winner.
        accounts.GetByOwnerAndCurrencyAsync(Owner, "USD", Arg.Any<CancellationToken>()).Returns(null, winner);
        accounts.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new DuplicateAccountException("race", new Exception())));

        var result = await sut.HandleAsync(new OpenAccountCommand(Owner, "USD"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.Created);
        Assert.Equal(winner.Id, result.Value.Account.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("usd")]
    [InlineData("US")]
    [InlineData("USDD")]
    [InlineData("U5D")]
    public async Task Rejects_a_malformed_currency_code(string currency)
    {
        var sut = CreateSut(out var accounts);

        var result = await sut.HandleAsync(new OpenAccountCommand(Owner, currency), CancellationToken.None);

        Assert.False(result.IsSuccess);
        accounts.DidNotReceive().AddAccount(Arg.Any<Account>());
    }
}

public class AccountQueryHandlerTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    [Fact]
    public async Task Lists_only_the_callers_accounts_with_their_balances()
    {
        var accounts = Substitute.For<IAccountRepository>();
        var usd = new Account { Id = Guid.NewGuid(), OwnerId = Owner, Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        var eur = new Account { Id = Guid.NewGuid(), OwnerId = Owner, Currency = "EUR", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByOwnerAsync(Owner, Arg.Any<CancellationToken>()).Returns([usd, eur]);
        accounts.GetBalanceAsync(usd.Id, Arg.Any<CancellationToken>()).Returns(10m);
        accounts.GetBalanceAsync(eur.Id, Arg.Any<CancellationToken>()).Returns(20m);

        var result = await new GetAccountsQueryHandler(accounts).HandleAsync(new GetAccountsQuery(Owner), CancellationToken.None);

        Assert.Equal([("USD", 10m), ("EUR", 20m)], result.Select(a => (a.Currency, a.Balance)));
    }

    [Fact]
    public async Task Reading_someone_elses_account_is_reported_exactly_like_a_missing_one()
    {
        var accounts = Substitute.For<IAccountRepository>();
        var theirs = new Account { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid(), Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByIdAsync(theirs.Id, Arg.Any<CancellationToken>()).Returns(theirs);
        var sut = new GetAccountQueryHandler(accounts);

        var forbidden = await sut.HandleAsync(new GetAccountQuery(theirs.Id, Owner), CancellationToken.None);
        var missing = await sut.HandleAsync(new GetAccountQuery(Guid.NewGuid(), Owner), CancellationToken.None);

        Assert.False(forbidden.IsSuccess);
        Assert.Equal(WalletErrors.AccountNotFound, forbidden.Error);
        // Indistinguishable: an attacker learns nothing about which account ids exist.
        Assert.Equal(missing.Error, forbidden.Error);
    }
}

public class FundAccountCommandHandlerTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    private static (FundAccountCommandHandler Sut, IAccountRepository Accounts, Account Account) CreateSut(Guid? accountOwner = null)
    {
        var accounts = Substitute.For<IAccountRepository>();
        var account = new Account { Id = Guid.NewGuid(), OwnerId = accountOwner ?? Owner, Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByIdAsync(account.Id, Arg.Any<CancellationToken>()).Returns(account);
        accounts.GetBalanceAsync(account.Id, Arg.Any<CancellationToken>()).Returns(0m);
        var credit = new CreditCommandHandler(accounts, new CreditCommandValidator());
        return (new FundAccountCommandHandler(accounts, credit, new FundAccountCommandValidator()), accounts, account);
    }

    [Fact]
    public async Task Credits_the_callers_own_account_with_a_labelled_simulated_reference()
    {
        var (sut, accounts, account) = CreateSut();

        var result = await sut.HandleAsync(new FundAccountCommand(account.Id, Owner, 250m, "key-1"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        accounts.Received(1).AddLedgerEntry(Arg.Is<LedgerEntry>(e =>
            e.AccountId == account.Id && e.Amount == 250m && e.Reference == FundAccountCommandHandler.Reference));
    }

    [Fact]
    public async Task Refuses_to_fund_an_account_the_caller_does_not_own()
    {
        var (sut, accounts, account) = CreateSut(accountOwner: Guid.NewGuid());

        var result = await sut.HandleAsync(new FundAccountCommand(account.Id, Owner, 10m, "key-1"), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(WalletErrors.AccountNotFound, result.Error);
        accounts.DidNotReceive().AddLedgerEntry(Arg.Any<LedgerEntry>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1000.01)]
    [InlineData(1_000_000)]
    public async Task Rejects_an_amount_outside_the_per_request_limit(double amount)
    {
        var (sut, accounts, account) = CreateSut();

        var result = await sut.HandleAsync(new FundAccountCommand(account.Id, Owner, (decimal)amount, "key-1"), CancellationToken.None);

        Assert.False(result.IsSuccess);
        accounts.DidNotReceive().AddLedgerEntry(Arg.Any<LedgerEntry>());
    }

    [Fact]
    public async Task Accepts_exactly_the_maximum()
    {
        var (sut, _, account) = CreateSut();

        var result = await sut.HandleAsync(
            new FundAccountCommand(account.Id, Owner, FundAccountCommandHandler.MaxAmount, "key-1"), CancellationToken.None);

        Assert.True(result.IsSuccess);
    }
}

public class DebitOwnedAccountCommandHandlerTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    [Fact]
    public async Task Refuses_to_debit_an_account_the_caller_does_not_own_without_touching_the_ledger()
    {
        var accounts = Substitute.For<IAccountRepository>();
        var theirs = new Account { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid(), Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByIdAsync(theirs.Id, Arg.Any<CancellationToken>()).Returns(theirs);
        accounts.GetBalanceAsync(theirs.Id, Arg.Any<CancellationToken>()).Returns(1_000m);
        var sut = new DebitOwnedAccountCommandHandler(accounts, new DebitCommandHandler(accounts, new DebitCommandValidator()));

        var result = await sut.HandleAsync(new DebitOwnedAccountCommand(theirs.Id, Owner, 10m, "key", "ref"), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(WalletErrors.AccountNotFound, result.Error);
        accounts.DidNotReceive().AddLedgerEntry(Arg.Any<LedgerEntry>());
    }

    [Fact]
    public async Task Debits_the_callers_own_account()
    {
        var accounts = Substitute.For<IAccountRepository>();
        var mine = new Account { Id = Guid.NewGuid(), OwnerId = Owner, Currency = "USD", CreatedAtUtc = DateTime.UtcNow };
        accounts.GetByIdAsync(mine.Id, Arg.Any<CancellationToken>()).Returns(mine);
        accounts.GetBalanceAsync(mine.Id, Arg.Any<CancellationToken>()).Returns(100m);
        var sut = new DebitOwnedAccountCommandHandler(accounts, new DebitCommandHandler(accounts, new DebitCommandValidator()));

        var result = await sut.HandleAsync(new DebitOwnedAccountCommand(mine.Id, Owner, 30m, "key", "ref"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        accounts.Received(1).AddLedgerEntry(Arg.Is<LedgerEntry>(e => e.Amount == -30m));
    }
}
