using System.Collections.Concurrent;
using Borderland.Dreams.Interfaces;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

public sealed class FakeMembershipCheckService : IMembershipCheckService
{
    private readonly ConcurrentDictionary<string, bool> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public bool DefaultIsActiveMember { get; set; } = true;

    public void SetActiveMember(string email, bool isActive)
    {
        _overrides[email] = isActive;
    }

    public void Clear()
    {
        _overrides.Clear();
    }

    public Task<bool> IsActiveMember(string email)
    {
        var isActive = _overrides.TryGetValue(email, out var configured)
            ? configured
            : DefaultIsActiveMember;

        return Task.FromResult(isActive);
    }
}
