using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Hangfire;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Scheduling;

public class FundingRoundSchedulerService(
    ILogger<FundingRoundSchedulerService> logger,
    IServiceProvider serviceProvider,
    IAppTime appTime,
    IBackgroundJobClient backgroundJobs
    )
{
    /// <summary>
    /// Replaces the funding round's existing Hangfire jobs with jobs scheduled for its current dates.
    /// </summary>
    /// <param name="fundingRound">The round whose start and end jobs should be scheduled.</param>
    public void ScheduleFundingRoundJobs(FundingRound fundingRound)
    {
        // Cancel existing jobs if any
        CancelFundingRoundJobs(fundingRound);

        ScheduleNewFundingRoundJobs(fundingRound);
    }

    /// <summary>
    /// Schedules new start and end Hangfire jobs for a funding round without cancelling any existing jobs,
    /// updating the round's recorded job IDs.
    /// </summary>
    /// <param name="fundingRound">The round whose start and end jobs should be scheduled.</param>
    /// <returns>The newly created Hangfire start and end job IDs.</returns>
    public (string StartJobId, string EndJobId) ScheduleNewFundingRoundJobs(FundingRound fundingRound)
    {
        // Schedule allocation job at start date
        var startJobId = backgroundJobs.Schedule(
            () => ProcessFundingRoundStart(fundingRound.ID),
            fundingRound.StartDateUtc);

        string endJobId;
        try
        {
            // Schedule end job at end date
            endJobId = backgroundJobs.Schedule(
                () => ProcessFundingRoundEnd(fundingRound.ID),
                fundingRound.EndDateUtc);
        }
        catch
        {
            TryCancelJobIds(fundingRound.ID, fundingRound.CloudID, startJobId, null);
            throw;
        }

        // Update the funding round with job IDs
        fundingRound.StartJobId = startJobId;
        fundingRound.EndJobId = endJobId;

        logger.LogInformation(
            "Funding round (ID {FundingRoundId}: cloud ID {CloudId}) scheduled allocation job {StartJobId} for {StartDate} and end job {EndJobId} for {EndDate}",
            fundingRound.ID, fundingRound.CloudID, startJobId, fundingRound.StartDateUtc, endJobId, fundingRound.EndDateUtc);

        return (startJobId, endJobId);
    }

    /// <summary>
    /// Cancels any scheduled start and end jobs recorded on a funding round, preventing stale
    /// Hangfire jobs from running after its schedule is replaced or the round is deleted.
    /// </summary>
    /// <param name="fundingRound">The round containing the Hangfire job IDs.</param>
    public void CancelFundingRoundJobs(FundingRound fundingRound)
    {
        if (!string.IsNullOrEmpty(fundingRound.StartJobId))
        {
            logger.LogInformation(
                "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) cancelling allocation job {JobId}",
                fundingRound.ID, fundingRound.CloudID, fundingRound.StartJobId);
            backgroundJobs.Delete(fundingRound.StartJobId);
        }
        if (!string.IsNullOrEmpty(fundingRound.EndJobId))
        {
            logger.LogInformation(
                "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) cancelling end job {JobId}",
                fundingRound.ID, fundingRound.CloudID, fundingRound.EndJobId);
            backgroundJobs.Delete(fundingRound.EndJobId);
        }
    }

    /// <summary>
    /// Best-effort cancellation of Hangfire start and end job IDs after a database commit or rollback.
    /// Logs and suppresses individual deletion errors so one failed cleanup does not mask the primary outcome.
    /// </summary>
    public void TryCancelJobIds(int fundingRoundId, int cloudId, string? startJobId, string? endJobId)
    {
        if (!string.IsNullOrEmpty(startJobId))
        {
            try
            {
                logger.LogInformation(
                    "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) cancelling allocation job {JobId}",
                    fundingRoundId, cloudId, startJobId);
                backgroundJobs.Delete(startJobId);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) failed to cancel allocation job {JobId}",
                    fundingRoundId, cloudId, startJobId);
            }
        }

        if (!string.IsNullOrEmpty(endJobId))
        {
            try
            {
                logger.LogInformation(
                    "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) cancelling end job {JobId}",
                    fundingRoundId, cloudId, endJobId);
                backgroundJobs.Delete(endJobId);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Funding round (ID {FundingRoundId}: Cloud ID {CloudId}) failed to cancel end job {JobId}",
                    fundingRoundId, cloudId, endJobId);
            }
        }
    }

    /// <summary>
    /// Starts an eligible round by settling earlier ended rounds, then allocating its per-user funds and
    /// activating ready dreams if the cloud has enough funds. Settlement and allocation share a transaction
    /// so old balances and spending are reconciled before the new allocation; insufficient funds leave
    /// the round unstarted and are logged.
    /// </summary>
    [DisableConcurrentExecution(300)] // Prevent overlapping executions for the same funding round
    [AutomaticRetry(Attempts = 3)]
    public async Task ProcessFundingRoundStart(int fundingRoundId)
    {
        logger.LogInformation("Funding round (ID {FundingRoundId}): Started processing start sequence", fundingRoundId);

        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var fundingRound = await GetFundingRoundForAllocationAsync(context, fundingRoundId);

        if (fundingRound == null)
        {
            logger.LogWarning("Funding round (ID {FundingRoundId}): Not found. Stopping..", fundingRoundId);
            return;
        }

        await LockCloudForFundingAsync(context, fundingRound);
        var utcNow = appTime.UtcNow;
        if (fundingRound.StartedAtUtc != null || fundingRound.ProcessedDateUtc != null ||
            utcNow < fundingRound.StartDateUtc || utcNow >= fundingRound.EndDateUtc)
            return;

        var cloud = fundingRound.Cloud;
        var precedingRounds = await context.FundingRound
            .Where(round => round.CloudID == cloud.ID && round.EndDateUtc < fundingRound.StartDateUtc &&
                            round.ProcessedDateUtc == null)
            .OrderBy(round => round.EndDateUtc)
            .ToListAsync();

        var walletOwnerId = await GetWalletOwnerId(context, cloud.ID);
        foreach (var precedingRound in precedingRounds)
            await SettleRound(context, precedingRound, walletOwnerId, utcNow);

        var wallets = await GetCloudWalletsAsync(context, cloud.ID);
        var totalAllocation = wallets.Count * fundingRound.AllocationPerUser;
        if (fundingRound.AllocationPerUser > 0 && !HasFundsForAllocation(cloud, totalAllocation))
        {
            logger.LogWarning(
                "Funding round {FundingRoundId} in Cloud {CloudId} needs {Required} to allocate but only {Remaining} remains",
                fundingRound.ID, cloud.ID, totalAllocation, cloud.TotalFundsAvailable - cloud.TotalFundsSpent);
        }
        else
        {
            SetWalletBalances(wallets, fundingRound.AllocationPerUser);
            fundingRound.TotalFundsAllocated = totalAllocation;
            fundingRound.StartedAtUtc = utcNow;
            await ActivateReadyDreamsAsync(context, cloud.ID);
        }

        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        if (fundingRound.StartedAtUtc != null)
            logger.LogInformation("Funding round {FundingRoundId} started with {TotalAllocation} allocated",
                fundingRound.ID, fundingRound.TotalFundsAllocated);
    }

    /// <summary>
    /// Settles an unprocessed round after its end time, recording its actual spending and clearing its
    /// wallet balance if it still owns it. A last round also finalizes active dreams; the transaction
    /// keeps these updates consistent, even when no later round starts.
    /// </summary>
    [AutomaticRetry(Attempts = 3)]
    [DisableConcurrentExecution(300)]
    public async Task ProcessFundingRoundEnd(int fundingRoundId)
    {
        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var fundingRound = await GetFundingRoundForAllocationAsync(context, fundingRoundId);
        if (fundingRound != null)
            await LockCloudForFundingAsync(context, fundingRound);
        var utcNow = appTime.UtcNow;
        if (fundingRound == null || fundingRound.ProcessedDateUtc != null || utcNow < fundingRound.EndDateUtc)
            return;

        var walletOwnerId = await GetWalletOwnerId(context, fundingRound.CloudID);
        await SettleRound(context, fundingRound, walletOwnerId, utcNow);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        logger.LogInformation("Funding round {FundingRoundId} closed", fundingRound.ID);
    }

    /// <summary>
    /// Finds which started round currently owns the cloud's shared wallet balances, so settlement
    /// only clears balances belonging to that round.
    /// </summary>
    /// <returns>The owning round ID, or <see langword="null"/> if no round has started.</returns>
    private static Task<int?> GetWalletOwnerId(ApplicationDbContext context, int cloudId) =>
        FundingRoundService.WalletOwningRoundQuery(context, cloudId)
            .Select(round => (int?)round.ID)
            .FirstOrDefaultAsync();

    /// <summary>
    /// Records a round's settlement: clears its wallet allocation if it still owns the
    /// wallets, records actual contributions as spent, and finalizes dreams when this is the last round.
    /// </summary>
    private static async Task SettleRound(
        ApplicationDbContext context, FundingRound round, int? walletOwnerId, DateTime utcNow)
    {
        if (round.ID == walletOwnerId)
            SetWalletBalances(await GetCloudWalletsAsync(context, round.CloudID), 0);

        round.Cloud.TotalFundsSpent += await GetTotalSpentAsync(context, round.ID);
        round.ProcessedDateUtc = utcNow;

        if (round.IsLastRound)
            await FinalizeActiveDreamsAsync(context, round.CloudID);
    }

    private static async Task<FundingRound?> GetFundingRoundForAllocationAsync(
        ApplicationDbContext context, int fundingRoundId)
    {
        await DatabaseRowLocks.LockFundingRoundAsync(context, fundingRoundId);

        return await context.FundingRound
            .Include(round => round.Cloud)
            .SingleOrDefaultAsync(round => round.ID == fundingRoundId);
    }

    private static async Task LockCloudForFundingAsync(ApplicationDbContext context, FundingRound fundingRound)
    {
        if (context.Database.IsNpgsql())
        {
            await DatabaseRowLocks.LockCloudAsync(context, fundingRound.CloudID);
            await context.Entry(fundingRound.Cloud).ReloadAsync();
        }
    }

    private static Task<List<Wallet>> GetCloudWalletsAsync(ApplicationDbContext context, int cloudId)
    {
        return context.Wallet
            .Where(wallet => wallet.CloudID == cloudId)
            .ToListAsync();
    }

    /// <summary>
    /// Checks that the cloud's available funds cover the complete allocation.
    /// </summary>
    /// <returns><see langword="true"/> if the cloud can cover the allocation.</returns>
    private static bool HasFundsForAllocation(Cloud cloud, decimal totalAllocation)
    {
        return cloud.TotalFundsAvailable - cloud.TotalFundsSpent >= totalAllocation;
    }

    private static async Task ActivateReadyDreamsAsync(ApplicationDbContext context, int cloudId)
    {
        var dreams = await context.Dream
            .Where(dream => dream.CloudID == cloudId && dream.Status == DreamStatus.ReadyForFunding)
            .ToListAsync();

        foreach (var dream in dreams)
            dream.Status = DreamStatus.Active;
    }

    private static void SetWalletBalances(IEnumerable<Wallet> wallets, decimal balance)
    {
        foreach (var wallet in wallets)
            wallet.Balance = balance;
    }

    /// <summary>
    /// Totals contributions recorded against one round (funds actually spent).
    /// </summary>
    /// <returns>The total contributed amount for the round.</returns>
    private static Task<decimal> GetTotalSpentAsync(ApplicationDbContext context, int fundingRoundId)
    {
        return context.Fund
            .Where(fund => fund.FundingRoundID == fundingRoundId)
            .SumAsync(fund => fund.Amount);
    }

    /// <summary>
    /// Ends the funding lifecycle for active dreams after the last round, classifying each by its
    /// total funding across rounds and its minimum requested budget.
    /// </summary>
    private static async Task FinalizeActiveDreamsAsync(
        ApplicationDbContext context,
        int cloudId)
    {
        var activeDreams = await context.Dream
            .Include(dream => dream.BudgetItems)
            .Include(dream => dream.Funds)
            .Where(dream => dream.CloudID == cloudId && dream.Status == DreamStatus.Active)
            .ToListAsync();

        foreach (var dream in activeDreams)
        {
            var totalFunded = dream.Funds.Sum(fund => fund.Amount);
            var minimumGoal = dream.BudgetItems
                .Where(item => item.Type == BudgetItemType.Requesting)
                .Sum(item => item.MinAmount);

            if (totalFunded <= 0)
                dream.Status = DreamStatus.Canceled;
            else if (totalFunded >= minimumGoal)
                dream.Status = DreamStatus.FullyFunded;
            else
                dream.Status = DreamStatus.PartiallyFunded;
        }
    }
}
