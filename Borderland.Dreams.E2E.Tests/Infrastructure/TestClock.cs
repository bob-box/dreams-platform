using Borderland.Dreams.Interfaces;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

public sealed class TestClock : IAppTime
{
    private readonly TimeZoneInfo _timeZone;
    private readonly Lock _lock = new();
    private DateTime _utcNow;

    public TestClock(DateTime? initialUtcNow = null, string timeZoneId = "Europe/Stockholm")
    {
        _timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        _utcNow = NormalizeUtc(initialUtcNow ?? new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
    }

    public DateTime UtcNow
    {
        get
        {
            lock (_lock)
            {
                return _utcNow;
            }
        }
    }

    public DateTime Now => ToLocal(UtcNow);

    public void SetUtcNow(DateTime utcNow)
    {
        lock (_lock)
        {
            _utcNow = NormalizeUtc(utcNow);
        }
    }

    public void Advance(TimeSpan delta)
    {
        lock (_lock)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    public DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(NormalizeUtc(utc), _timeZone);

    public DateTime ToUtc(DateTime local) =>
        local.Kind == DateTimeKind.Utc
            ? local
            : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _timeZone);

    public DateTime? ToLocal(DateTime? utc) => utc.HasValue ? ToLocal(utc.Value) : null;

    public DateTime? ToUtc(DateTime? local) => local.HasValue ? ToUtc(local.Value) : null;

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
