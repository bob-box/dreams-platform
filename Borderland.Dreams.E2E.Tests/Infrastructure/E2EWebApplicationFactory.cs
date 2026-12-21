using System.Net;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

public sealed class E2EWebApplicationFactory : WebApplicationFactory<HomeController>, IAsyncLifetime
{
    private readonly DirectoryInfo _tempDirectory;
    private readonly string _dbPath;

    public E2EWebApplicationFactory()
    {
        _tempDirectory = Directory.CreateTempSubdirectory("dreams-e2e-");
        _dbPath = Path.Combine(_tempDirectory.FullName, "dreams.db");
    }

    public TestClock Clock { get; } = new();
    public FakeEmailSender EmailSender { get; } = new();
    public FakeMembershipCheckService MembershipCheck { get; } = new();

    public Uri BaseAddress { get; private set; } = null!;

    public AsyncServiceScope CreateScope() => Services.CreateAsyncScope();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={_dbPath};Pooling=False"));

            RemoveHangfireHostedServices(services);

            services.RemoveAll<IAppTime>();
            services.AddSingleton<IAppTime>(Clock);

            services.RemoveAll<IEmailSenderService>();
            services.AddSingleton<IEmailSenderService>(EmailSender);

            services.RemoveAll<IMembershipCheckService>();
            services.AddSingleton<IMembershipCheckService>(MembershipCheck);

            // Ensure the per-test SQLite schema exists before DataProtectionHostedService reads DataProtectionKeys.
            services.Insert(0, ServiceDescriptor.Singleton<IHostedService, EnsureDatabaseCreatedHostedService>());
        });
    }

    public Task InitializeAsync()
    {
        UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        StartServer();

        var server = Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            ?? addresses?.FirstOrDefault()
            ?? throw new InvalidOperationException("Kestrel server did not report a bound address.");

        BaseAddress = new Uri(address);
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await base.DisposeAsync();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            await DeleteTempDirectoryAsync();
        }
    }

    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    private static void RemoveHangfireHostedServices(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType == typeof(IHostedService) && IsHangfireDescriptor(descriptor))
            {
                services.RemoveAt(i);
            }
        }
    }

    private static bool IsHangfireDescriptor(ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true)
            return true;

        if (descriptor.ImplementationInstance?.GetType().Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true)
            return true;

        if (descriptor.ImplementationFactory?.Method.DeclaringType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) == true)
            return true;

        return false;
    }

    private async Task DeleteTempDirectoryAsync()
    {
        if (!_tempDirectory.Exists)
            return;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                _tempDirectory.Delete(recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                await Task.Delay(50);
            }
        }
    }

    private sealed class EnsureDatabaseCreatedHostedService(IServiceScopeFactory scopeFactory) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
