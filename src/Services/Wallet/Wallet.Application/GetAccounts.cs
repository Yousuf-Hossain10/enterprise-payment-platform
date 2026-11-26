using BuildingBlocks.Common;

namespace Wallet.Application;

public record GetAccountsQuery(Guid OwnerId);

/// <summary>The caller's own accounts with their current balances, oldest first.</summary>
public class GetAccountsQueryHandler
{
    private readonly IAccountRepository _accounts;

    public GetAccountsQueryHandler(IAccountRepository accounts) => _accounts = accounts;

    public async Task<IReadOnlyList<AccountSummary>> HandleAsync(GetAccountsQuery query, CancellationToken cancellationToken)
    {
        var accounts = await _accounts.GetByOwnerAsync(query.OwnerId, cancellationToken);

        var summaries = new List<AccountSummary>(accounts.Count);
        foreach (var account in accounts)
        {
            var balance = await _accounts.GetBalanceAsync(account.Id, cancellationToken);
            summaries.Add(new AccountSummary(account.Id, account.Currency, balance, account.CreatedAtUtc));
        }

        return summaries;
    }
}

public record GetAccountQuery(Guid AccountId, Guid CallerId);

public class GetAccountQueryHandler
{
    private readonly IAccountRepository _accounts;

    public GetAccountQueryHandler(IAccountRepository accounts) => _accounts = accounts;

    public async Task<Result<AccountSummary>> HandleAsync(GetAccountQuery query, CancellationToken cancellationToken)
    {
        var account = await _accounts.GetByIdAsync(query.AccountId, cancellationToken);

        // Someone else's account is reported exactly like a missing one (see WalletErrors.AccountNotFound).
        if (account is null || account.OwnerId != query.CallerId)
            return Result<AccountSummary>.Failure(WalletErrors.AccountNotFound);

        var balance = await _accounts.GetBalanceAsync(account.Id, cancellationToken);
        return Result<AccountSummary>.Success(new AccountSummary(account.Id, account.Currency, balance, account.CreatedAtUtc));
    }
}
