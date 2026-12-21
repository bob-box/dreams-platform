using Borderland.Dreams.Models;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Borderland.Dreams.Tests;

internal sealed class RecordingBackgroundJobClient : IBackgroundJobClient
{
    private int nextJobNumber;

    public List<string> Events { get; } = [];
    public List<string> CreatedJobIds { get; } = [];
    public List<string> DeletedJobIds { get; } = [];

    public Func<int, Exception?>? CreateExceptionFactory { get; set; }
    public Func<string, Exception?>? DeleteExceptionFactory { get; set; }

    public string Create(Job job, IState state)
    {
        var callNumber = ++nextJobNumber;
        var exception = CreateExceptionFactory?.Invoke(callNumber);
        if (exception != null)
            throw exception;

        var jobId = $"job-{callNumber}";
        CreatedJobIds.Add(jobId);
        Events.Add($"create:{jobId}");
        return jobId;
    }

    public bool ChangeState(string jobId, IState state, string expectedState)
    {
        if (state is DeletedState)
        {
            var exception = DeleteExceptionFactory?.Invoke(jobId);
            if (exception != null)
                throw exception;

            DeletedJobIds.Add(jobId);
            Events.Add($"delete:{jobId}");
            return true;
        }

        Events.Add($"state:{jobId}:{state.Name}");
        return true;
    }
}

internal sealed class FaultInjectingSaveChangesInterceptor(List<string> events) : SaveChangesInterceptor
{
    private int saveCallCount;

    public bool Enabled { get; set; }
    public Func<int, Exception?>? FailOnSaveCall { get; set; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (Enabled && HasNonAuditChanges(eventData.Context))
        {
            var callNumber = ++saveCallCount;
            var exception = FailOnSaveCall?.Invoke(callNumber);
            if (exception != null)
            {
                events.Add($"save-failed:{callNumber}");
                throw exception;
            }

            events.Add($"save:{callNumber}");
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static bool HasNonAuditChanges(DbContext? context) =>
        context?.ChangeTracker.Entries().Any(entry =>
            entry.Entity is not AuditLogEntry &&
            entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) == true;

    public void Reset()
    {
        saveCallCount = 0;
    }
}
