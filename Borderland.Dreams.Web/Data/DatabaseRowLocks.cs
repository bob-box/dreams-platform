using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Data;

/// <summary>
/// Provides PostgreSQL row-level locks for operations that must not race with concurrent updates.
/// The locks are acquired with <c>SELECT ... FOR UPDATE</c> and remain held until the caller's
/// transaction commits or rolls back. Callers must start a transaction before acquiring a lock.
/// For non-PostgreSQL providers, these methods do nothing.
/// </summary>
/// <remarks>
/// Cloud and wallet locks coordinate funding with other funding and allocation operations.
/// Funding-round locks coordinate scheduled round processing.
/// </remarks>
internal static class DatabaseRowLocks
{
    /// <summary>
    /// Coordinates funding with round allocation and settlement, which also lock the Cloud before
    /// changing shared balances, round state, or dream statuses. A wallet lock alone is insufficient
    /// because these transitions can update multiple wallets and Cloud-wide state.
    /// </summary>
    /// <param name="context">The database context with an active transaction.</param>
    /// <param name="cloudId">The Cloud whose funding state is being changed.</param>
    public static async Task LockCloudAsync(ApplicationDbContext context, int cloudId)
    {
        if (context.Database.IsNpgsql())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"ID\" FROM \"Cloud\" WHERE \"ID\" = {cloudId} FOR UPDATE");
        }
    }

    /// <summary>
    /// Protects a specific user's Cloud wallet from concurrent balance changes, preventing
    /// simultaneous funding operations from both reading and spending the same available balance.
    /// This narrower lock also protects the wallet if another balance-changing operation does not
    /// take the Cloud lock.
    /// </summary>
    /// <param name="context">The database context with an active transaction.</param>
    /// <param name="userId">The wallet owner's user ID.</param>
    /// <param name="cloudId">The Cloud containing the wallet.</param>
    public static async Task LockWalletAsync(ApplicationDbContext context, string userId, int cloudId)
    {
        if (context.Database.IsNpgsql())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"ID\" FROM \"Wallet\" WHERE \"UserID\" = {userId} AND \"CloudID\" = {cloudId} FOR UPDATE");
        }
    }

    /// <summary>
    /// Serializes processing of a funding round so concurrent scheduled operations cannot process
    /// the same round at the same time. This protects the round's own lifecycle state (such as
    /// whether it has started or been processed), independently of the Cloud-wide state it affects.
    /// </summary>
    /// <param name="context">The database context with an active transaction.</param>
    /// <param name="fundingRoundId">The funding round being processed.</param>
    public static async Task LockFundingRoundAsync(ApplicationDbContext context, int fundingRoundId)
    {
        if (context.Database.IsNpgsql())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT \"ID\" FROM \"FundingRound\" WHERE \"ID\" = {fundingRoundId} FOR UPDATE");
        }
    }

}
