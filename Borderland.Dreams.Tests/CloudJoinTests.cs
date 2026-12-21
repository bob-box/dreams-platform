using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Mappers;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Ganss.Xss;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Borderland.Dreams.Tests;

public class CloudJoinTests
{
    [Fact]
    public async Task Join_PersistsWalletAndClaimBeforeRefreshingSignIn()
    {
        var walletVisibleAtRefresh = false;
        var claimVisibleAtRefresh = false;

        await using var db = new CloudJoinTestDatabase();
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        db.SignInTracker.OnRefreshSignInAsync = async refreshedUser =>
        {
            await using var verifyScope = db.CreateScope(cloud.ID);
            var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();

            walletVisibleAtRefresh = await verifyContext.Wallet
                .AsNoTracking()
                .AnyAsync(w => w.UserID == refreshedUser.Id && w.CloudID == cloud.ID);

            var claims = await verifyUserManager.GetClaimsAsync(refreshedUser);
            claimVisibleAtRefresh = claims.Any(c =>
                c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString());
        };

        await using var scope = db.CreateScope(cloud.ID);
        var cloudService = scope.ServiceProvider.GetRequiredService<ICloudService>();

        var result = await cloudService.Join(cloud.ID, user.Id);

        Assert.Equal(JoinCloudStatus.Success, result.Status);
        Assert.Equal(1, db.SignInTracker.RefreshCallCount);
        Assert.True(walletVisibleAtRefresh, "Wallet must be committed before RefreshSignInAsync is called.");
        Assert.True(claimVisibleAtRefresh, "JoinedCloud claim must be committed before RefreshSignInAsync is called.");
    }

    [Fact]
    public async Task Join_WhenAddClaimFails_RollsBackWalletAndDoesNotRefreshSignIn()
    {
        await using var db = new CloudJoinTestDatabase(failAddClaim: true);
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        await using var scope = db.CreateScope(cloud.ID);
        var cloudService = scope.ServiceProvider.GetRequiredService<ICloudService>();

        var result = await cloudService.Join(cloud.ID, user.Id);

        Assert.Equal(JoinCloudStatus.Failed, result.Status);
        Assert.Equal(0, db.SignInTracker.RefreshCallCount);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var persistedUser = await verifyUserManager.FindByIdAsync(user.Id);

        Assert.Equal(0, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.DoesNotContain(
            await verifyUserManager.GetClaimsAsync(persistedUser!),
            c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString());
    }

    [Fact]
    public async Task Join_WhenWalletPersistenceFails_DoesNotAddClaimOrRefreshSignIn()
    {
        var failingInterceptor = new FailingWalletSaveInterceptor();
        await using var db = new CloudJoinTestDatabase(interceptors: failingInterceptor);
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        failingInterceptor.Enabled = true;

        await using var scope = db.CreateScope(cloud.ID);
        var cloudService = scope.ServiceProvider.GetRequiredService<ICloudService>();

        await Assert.ThrowsAsync<DbUpdateException>(() => cloudService.Join(cloud.ID, user.Id));

        Assert.Equal(0, db.SignInTracker.RefreshCallCount);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var persistedUser = await verifyUserManager.FindByIdAsync(user.Id);

        Assert.Equal(0, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.DoesNotContain(
            await verifyUserManager.GetClaimsAsync(persistedUser!),
            c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString());
    }

    [Fact]
    public async Task Join_WhenAlreadyJoined_ReturnsAlreadyJoinedWithoutRefreshingSignIn()
    {
        await using var db = new CloudJoinTestDatabase();
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        await using (var firstScope = db.CreateScope(cloud.ID))
        {
            var firstResult = await firstScope.ServiceProvider.GetRequiredService<ICloudService>()
                .Join(cloud.ID, user.Id);
            Assert.Equal(JoinCloudStatus.Success, firstResult.Status);
        }

        await using (var secondScope = db.CreateScope(cloud.ID))
        {
            var secondResult = await secondScope.ServiceProvider.GetRequiredService<ICloudService>()
                .Join(cloud.ID, user.Id);
            Assert.Equal(JoinCloudStatus.AlreadyJoined, secondResult.Status);
        }

        Assert.Equal(1, db.SignInTracker.RefreshCallCount);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var persistedUser = await verifyUserManager.FindByIdAsync(user.Id);
        var joinedClaims = (await verifyUserManager.GetClaimsAsync(persistedUser!))
            .Where(c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString())
            .ToList();

        Assert.Equal(1, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.Single(joinedClaims);
    }

    [Fact]
    public async Task Join_WhenConcurrent_CreatesSingleWalletAndSingleClaimWithoutThrowing()
    {
        await using var db = new CloudJoinTestDatabase();
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            await startGate.Task;
            await using var scope = db.CreateScope(cloud.ID);
            var cloudService = scope.ServiceProvider.GetRequiredService<ICloudService>();
            return await cloudService.Join(cloud.ID, user.Id);
        }).ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(
            r.Status is JoinCloudStatus.Success or JoinCloudStatus.AlreadyJoined,
            $"Unexpected join status: {r.Status}"));
        Assert.Contains(results, r => r.Status == JoinCloudStatus.Success);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var persistedUser = await verifyUserManager.FindByIdAsync(user.Id);
        var joinedClaims = (await verifyUserManager.GetClaimsAsync(persistedUser!))
            .Where(c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString())
            .ToList();

        Assert.Equal(1, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.Single(joinedClaims);
    }

    [Fact]
    public async Task Join_WhenClaimExistsWithoutWallet_RepairsMissingWallet()
    {
        await using var db = new CloudJoinTestDatabase();
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        await using (var setupScope = db.CreateScope(cloud.ID))
        {
            var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var persistedUser = await userManager.FindByIdAsync(user.Id);
            await userManager.AddClaimAsync(persistedUser!, new Claim(Constants.JOINED_CLOUD_CLAIM, cloud.ID.ToString()));
        }

        await using (var joinScope = db.CreateScope(cloud.ID))
        {
            var cloudService = joinScope.ServiceProvider.GetRequiredService<ICloudService>();
            var result = await cloudService.Join(cloud.ID, user.Id);
            Assert.Equal(JoinCloudStatus.Success, result.Status);
        }

        Assert.Equal(1, db.SignInTracker.RefreshCallCount);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var verifiedUser = await verifyUserManager.FindByIdAsync(user.Id);
        var joinedClaims = (await verifyUserManager.GetClaimsAsync(verifiedUser!))
            .Where(c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString())
            .ToList();

        Assert.Equal(1, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.Single(joinedClaims);
    }

    [Fact]
    public async Task Join_WhenWalletExistsWithoutClaim_RepairsMissingClaim()
    {
        await using var db = new CloudJoinTestDatabase();
        var (cloud, user) = await db.SeedCloudAndUserAsync();

        await using (var setupScope = db.CreateScope(cloud.ID))
        {
            var context = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Wallet.Add(new Wallet { UserID = user.Id, CloudID = cloud.ID });
            await context.SaveChangesAsync();
        }

        await using (var joinScope = db.CreateScope(cloud.ID))
        {
            var cloudService = joinScope.ServiceProvider.GetRequiredService<ICloudService>();
            var result = await cloudService.Join(cloud.ID, user.Id);
            Assert.Equal(JoinCloudStatus.Success, result.Status);
        }

        Assert.Equal(1, db.SignInTracker.RefreshCallCount);

        await using var verifyScope = db.CreateScope(cloud.ID);
        var verifyContext = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var verifiedUser = await verifyUserManager.FindByIdAsync(user.Id);
        var joinedClaims = (await verifyUserManager.GetClaimsAsync(verifiedUser!))
            .Where(c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloud.ID.ToString())
            .ToList();

        Assert.Equal(1, await verifyContext.Wallet.CountAsync(w => w.UserID == user.Id && w.CloudID == cloud.ID));
        Assert.Single(joinedClaims);
    }

    [Fact]
    public async Task CloudController_Join_WhenFailed_ReturnsProblem500()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCloudController(scope.ServiceProvider, JoinCloudStatus.Failed, "user-1");

        var result = await controller.Join(1);

        var objectResult = Assert.IsType<ObjectResult>(result);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(StatusCodes.Status500InternalServerError, problem.Status ?? objectResult.StatusCode);
    }

    [Theory]
    [InlineData(JoinCloudStatus.Success)]
    [InlineData(JoinCloudStatus.AlreadyJoined)]
    public async Task CloudController_Join_WhenSuccessOrAlreadyJoined_RedirectsToIndex(JoinCloudStatus status)
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCloudController(scope.ServiceProvider, status, "user-1");

        var result = await controller.Join(1);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
    }

    private static CloudController CreateCloudController(
        IServiceProvider services,
        JoinCloudStatus joinStatus,
        string userId)
    {
        var controller = new CloudController(
            services.GetRequiredService<UserManager<User>>(),
            new StubCloudService(joinStatus),
            services.GetRequiredService<IDreamService>(),
            services.GetRequiredService<ICloudNameResolver>());

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "Test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };

        return controller;
    }

    private sealed class StubCloudService(JoinCloudStatus joinStatus) : ICloudService
    {
        public Task<JoinCloudResult> Join(int cloudId, string userId) =>
            Task.FromResult(new JoinCloudResult(joinStatus));

        public Task<CloudServiceStatus> Create(CloudViewModel viewModel) => throw new NotImplementedException();
        public Task<CloudServiceStatus> Update(CloudViewModel viewModel) => throw new NotImplementedException();
        public Task<CloudServiceStatus> Delete(int id) => throw new NotImplementedException();
        public Task<CloudViewModel> GetById(int id) => throw new NotImplementedException();
        public Task<List<CloudViewModel>> GetAll() => throw new NotImplementedException();
        public Task<CloudInfoViewModel> GetInfo(int cloudId) => throw new NotImplementedException();
        public Task UpdateInfo(int cloudId, CloudInfoViewModel viewModel) => throw new NotImplementedException();
        public Task<bool> UserHasJoinedCloud(string userId) => throw new NotImplementedException();
        public Task<bool> UserHasJoinedCloud(ClaimsPrincipal user) => throw new NotImplementedException();
        public Task<bool> UserHasJoinedCloud(User user) => throw new NotImplementedException();
        public Task<bool> IsDreamingPeriodActive(int cloudID) => throw new NotImplementedException();
    }

    private sealed class SignInRefreshTracker
    {
        private int refreshCallCount;

        public int RefreshCallCount => Volatile.Read(ref refreshCallCount);
        public Func<User, Task>? OnRefreshSignInAsync { get; set; }

        public async Task RecordRefreshAsync(User user)
        {
            Interlocked.Increment(ref refreshCallCount);
            if (OnRefreshSignInAsync != null)
                await OnRefreshSignInAsync(user);
        }
    }

    private sealed class RecordingSignInManager(
        UserManager<User> userManager,
        IHttpContextAccessor contextAccessor,
        IUserClaimsPrincipalFactory<User> claimsFactory,
        IOptions<IdentityOptions> optionsAccessor,
        ILogger<SignInManager<User>> logger,
        IAuthenticationSchemeProvider schemes,
        IUserConfirmation<User> confirmation,
        SignInRefreshTracker tracker
    ) : SignInManager<User>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
    {
        public override Task RefreshSignInAsync(User user) => tracker.RecordRefreshAsync(user);
    }

    private sealed class FailingAddClaimUserManager(
        IUserStore<User> store,
        IOptions<IdentityOptions> optionsAccessor,
        IPasswordHasher<User> passwordHasher,
        IEnumerable<IUserValidator<User>> userValidators,
        IEnumerable<IPasswordValidator<User>> passwordValidators,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<User>> logger
    ) : UserManager<User>(
        store,
        optionsAccessor,
        passwordHasher,
        userValidators,
        passwordValidators,
        keyNormalizer,
        errors,
        services,
        logger)
    {
        public override Task<IdentityResult> AddClaimAsync(User user, Claim claim) =>
            Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "SimulatedClaimFailure",
                Description = "Simulated claim persistence failure."
            }));
    }

    private sealed class FailingWalletSaveInterceptor : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context?.ChangeTracker.Entries<Wallet>()
                    .Any(e => e.State == EntityState.Added) == true)
            {
                throw new DbUpdateException("Simulated wallet save failure.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class CloudJoinTestDatabase : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dreams-join-test-");
        private readonly ServiceProvider services;

        public SignInRefreshTracker SignInTracker { get; } = new();

        public CloudJoinTestDatabase(bool failAddClaim = false, params IInterceptor[] interceptors)
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddOptions();
            registrations.AddHttpContextAccessor();
            registrations.AddAuthorizationCore();
            registrations.AddAuthentication();

            registrations.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(directory.FullName, "dreams.db")};Pooling=False")
                    .AddInterceptors(interceptors));

            var identityBuilder = registrations.AddIdentityCore<User>(options =>
                {
                    options.Password.RequireDigit = false;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireNonAlphanumeric = false;
                    options.Password.RequireUppercase = false;
                    options.Password.RequiredLength = 6;
                    options.Password.RequiredUniqueChars = 1;
                })
                .AddRoles<IdentityRole>()
                .AddSignInManager<RecordingSignInManager>()
                .AddEntityFrameworkStores<ApplicationDbContext>();

            if (failAddClaim)
                identityBuilder.AddUserManager<FailingAddClaimUserManager>();

            registrations.AddSingleton(SignInTracker);
            registrations.AddSingleton<IAppTime>(new FundingTestDatabase.TestClock());
            registrations.AddScoped<ICloudNameResolver, CloudNameResolver>();
            registrations.AddMemoryCache();
            registrations.AddSingleton<ICloudCache, CloudCache>();
            registrations.AddSingleton<HtmlSanitizer>();
            registrations.AddScoped<IMapperFacade, MapperFacade>();
            registrations.AddScoped<ICloudService, CloudService>();

            services = registrations.BuildServiceProvider();
        }

        public AsyncServiceScope CreateScope(int cloudId = 1)
        {
            var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ICloudNameResolver>().CloudID = cloudId;
            return scope;
        }

        public async Task<(Cloud Cloud, User User)> SeedCloudAndUserAsync()
        {
            await using var scope = CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud { Name = "Test Cloud", Slug = "test-cloud" };
            var user = new User { Id = "user-1", UserName = "user1@dreams.com", Email = "user1@dreams.com", Name = "Dreamer" };

            context.Cloud.Add(cloud);
            context.Users.Add(user);
            await context.SaveChangesAsync();

            return (cloud, user);
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }
}
