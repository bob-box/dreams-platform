using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Borderland.Dreams.Utils;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

public sealed class E2ESeedBuilder
{
    public const string DefaultPassword = "password1";

    private readonly E2EWebApplicationFactory _factory;
    private readonly List<CloudSeedSpec> _clouds = [];
    private readonly List<UserSeedSpec> _users = [];
    private readonly List<MembershipSeedSpec> _memberships = [];
    private readonly List<TagSeedSpec> _tags = [];
    private readonly List<ApplicationFieldSeedSpec> _applicationFields = [];
    private readonly List<DreamSeedSpec> _dreams = [];
    private readonly List<FundingRoundSeedSpec> _fundingRounds = [];
    private readonly List<FavoriteSeedSpec> _favorites = [];

    public E2ESeedBuilder(E2EWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public E2ESeedBuilder WithCloud(
        string name,
        string? slug = null,
        decimal totalFundsAvailable = 0m,
        string? infoHtml = null,
        DateTime? dreamCreatePeriodStartUtc = null,
        DateTime? dreamCreatePeriodEndUtc = null,
        DateTime? dreamEditDeadlineUtc = null)
    {
        var resolvedSlug = string.IsNullOrWhiteSpace(slug)
            ? CloudSlugGenerator.Generate(name)
            : slug;

        _clouds.Add(new CloudSeedSpec(
            name,
            resolvedSlug,
            totalFundsAvailable,
            infoHtml,
            dreamCreatePeriodStartUtc,
            dreamCreatePeriodEndUtc,
            dreamEditDeadlineUtc));
        return this;
    }

    public E2ESeedBuilder WithUser(
        string email,
        string name,
        string password = DefaultPassword,
        bool emailConfirmed = true,
        params string[] roles)
    {
        _users.Add(new UserSeedSpec(email, name, password, emailConfirmed, roles));
        return this;
    }

    public E2ESeedBuilder WithMembership(
        string userEmail,
        string cloudSlug,
        decimal walletBalance = 0m,
        bool addJoinedCloudClaim = true,
        bool createWallet = true)
    {
        _memberships.Add(new MembershipSeedSpec(userEmail, cloudSlug, walletBalance, addJoinedCloudClaim, createWallet));
        return this;
    }

    public E2ESeedBuilder WithTag(string cloudSlug, string title)
    {
        _tags.Add(new TagSeedSpec(cloudSlug, title));
        return this;
    }

    public E2ESeedBuilder WithApplicationField(
        string cloudSlug,
        string title,
        int maxCharacters = 500,
        int displayOrder = 0,
        string? helpText = null)
    {
        _applicationFields.Add(new ApplicationFieldSeedSpec(cloudSlug, title, maxCharacters, displayOrder, helpText));
        return this;
    }

    public E2ESeedBuilder WithDream(
        string cloudSlug,
        string name,
        string mainDreamerEmail,
        DreamStatus status = DreamStatus.Active,
        IEnumerable<string>? coDreamerEmails = null,
        IEnumerable<string>? tagTitles = null,
        IReadOnlyDictionary<string, string>? applicationAnswersByFieldTitle = null,
        IEnumerable<BudgetItemSeedSpec>? budgetItems = null)
    {
        _dreams.Add(new DreamSeedSpec(
            cloudSlug,
            name,
            mainDreamerEmail,
            status,
            coDreamerEmails?.ToArray() ?? [],
            tagTitles?.ToArray() ?? [],
            applicationAnswersByFieldTitle ?? new Dictionary<string, string>(),
            budgetItems?.ToArray() ?? []));
        return this;
    }

    public E2ESeedBuilder WithFundingRound(
        string cloudSlug,
        DateTime startDateUtc,
        DateTime endDateUtc,
        decimal allocationPerUser = 100m,
        decimal maxPercentagePerDream = 100m,
        bool isLastRound = false,
        DateTime? startedAtUtc = null,
        DateTime? processedDateUtc = null)
    {
        _fundingRounds.Add(new FundingRoundSeedSpec(
            cloudSlug,
            startDateUtc,
            endDateUtc,
            allocationPerUser,
            maxPercentagePerDream,
            isLastRound,
            startedAtUtc,
            processedDateUtc));
        return this;
    }

    public E2ESeedBuilder WithFavorite(string userEmail, string cloudSlug, string dreamName)
    {
        _favorites.Add(new FavoriteSeedSpec(userEmail, cloudSlug, dreamName));
        return this;
    }

    public E2ESeedBuilder WithFavorite(string userEmail, string dreamName)
    {
        _favorites.Add(new FavoriteSeedSpec(userEmail, CloudSlug: null, dreamName));
        return this;
    }

    public async Task<E2ESeedResult> SaveAsync()
    {
        await using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        await EnsureRolesAsync(roleManager, _users.SelectMany(u => u.Roles));

        var cloudsBySlug = await SeedCloudsAsync(db);
        var usersByEmail = await SeedUsersAsync(userManager);
        await SeedMembershipsAsync(db, userManager, cloudsBySlug, usersByEmail);
        var (tagsByKey, fieldsByKey) = await SeedTagsAndApplicationFieldsAsync(db, cloudsBySlug);
        var dreamsByKey = SeedDreams(db, cloudsBySlug, usersByEmail, tagsByKey, fieldsByKey);
        var fundingRounds = SeedFundingRounds(db, cloudsBySlug);
        await db.SaveChangesAsync();

        await SeedFavoritesAsync(db, usersByEmail, dreamsByKey);

        return new E2ESeedResult(
            cloudsBySlug,
            usersByEmail,
            dreamsByKey,
            tagsByKey.Values.ToArray(),
            fieldsByKey.Values.ToArray(),
            fundingRounds);
    }

    private async Task<Dictionary<string, Cloud>> SeedCloudsAsync(ApplicationDbContext db)
    {
        var cloudsBySlug = new Dictionary<string, Cloud>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in _clouds)
        {
            var cloud = new Cloud
            {
                Name = spec.Name,
                Slug = spec.Slug,
                TotalFundsAvailable = spec.TotalFundsAvailable,
                DreamCreatePeriodStartUtc = spec.DreamCreatePeriodStartUtc,
                DreamCreatePeriodEndUtc = spec.DreamCreatePeriodEndUtc,
                DreamEditDeadlineUtc = spec.DreamEditDeadlineUtc,
                Info = spec.InfoHtml is not null
                    ? new CloudInfo { Content = spec.InfoHtml }
                    : null
            };

            if (!cloudsBySlug.TryAdd(spec.Slug, cloud))
            {
                throw new InvalidOperationException($"Duplicate cloud slug '{spec.Slug}' in seed builder.");
            }

            db.Cloud.Add(cloud);
        }

        await db.SaveChangesAsync();
        return cloudsBySlug;
    }

    private async Task<Dictionary<string, User>> SeedUsersAsync(UserManager<User> userManager)
    {
        var usersByEmail = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in _users)
        {
            var user = new User
            {
                UserName = spec.Email,
                Email = spec.Email,
                Name = spec.Name,
                EmailConfirmed = spec.EmailConfirmed
            };

            var createResult = await userManager.CreateAsync(user, spec.Password);
            if (!createResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to create user '{spec.Email}': {string.Join("; ", createResult.Errors.Select(e => e.Description))}");
            }

            foreach (var role in spec.Roles.Distinct(StringComparer.Ordinal))
            {
                var roleResult = await userManager.AddToRoleAsync(user, role);
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to add user '{spec.Email}' to role '{role}': {string.Join("; ", roleResult.Errors.Select(e => e.Description))}");
                }
            }

            if (!usersByEmail.TryAdd(spec.Email, user))
            {
                throw new InvalidOperationException($"Duplicate user email '{spec.Email}' in seed builder.");
            }
        }

        return usersByEmail;
    }

    private async Task SeedMembershipsAsync(
        ApplicationDbContext db,
        UserManager<User> userManager,
        Dictionary<string, Cloud> cloudsBySlug,
        Dictionary<string, User> usersByEmail)
    {
        foreach (var spec in _memberships)
        {
            var user = RequireUser(usersByEmail, spec.UserEmail);
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);

            if (spec.AddJoinedCloudClaim)
            {
                var claimResult = await userManager.AddClaimAsync(
                    user,
                    new Claim(Constants.JOINED_CLOUD_CLAIM, cloud.ID.ToString()));
                if (!claimResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Failed to add joined-cloud claim for '{spec.UserEmail}' on '{spec.CloudSlug}': {string.Join("; ", claimResult.Errors.Select(e => e.Description))}");
                }
            }

            if (spec.CreateWallet)
            {
                db.Wallet.Add(new Wallet
                {
                    UserID = user.Id,
                    CloudID = cloud.ID,
                    Balance = spec.WalletBalance
                });
            }
        }

        await db.SaveChangesAsync();
    }

    private async Task<(Dictionary<(string CloudSlug, string Title), Tag> Tags, Dictionary<(string CloudSlug, string Title), DreamApplicationField> Fields)>
        SeedTagsAndApplicationFieldsAsync(ApplicationDbContext db, Dictionary<string, Cloud> cloudsBySlug)
    {
        var tagsByKey = new Dictionary<(string CloudSlug, string Title), Tag>();
        foreach (var spec in _tags)
        {
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);
            var tag = new Tag
            {
                CloudID = cloud.ID,
                Title = spec.Title
            };
            var key = NormalizeScopedKey(spec.CloudSlug, spec.Title);
            if (!tagsByKey.TryAdd(key, tag))
            {
                throw new InvalidOperationException($"Duplicate tag '{spec.Title}' for cloud '{spec.CloudSlug}'.");
            }

            db.Tag.Add(tag);
        }

        var fieldsByKey = new Dictionary<(string CloudSlug, string Title), DreamApplicationField>();
        foreach (var spec in _applicationFields)
        {
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);
            var field = new DreamApplicationField
            {
                CloudID = cloud.ID,
                Title = spec.Title,
                HelpText = spec.HelpText,
                MaxCharacters = spec.MaxCharacters,
                DisplayOrder = spec.DisplayOrder
            };
            var key = NormalizeScopedKey(spec.CloudSlug, spec.Title);
            if (!fieldsByKey.TryAdd(key, field))
            {
                throw new InvalidOperationException(
                    $"Duplicate application field '{spec.Title}' for cloud '{spec.CloudSlug}'.");
            }

            db.DreamApplicationField.Add(field);
        }

        await db.SaveChangesAsync();
        return (tagsByKey, fieldsByKey);
    }

    private Dictionary<(string CloudSlug, string Name), Dream> SeedDreams(
        ApplicationDbContext db,
        Dictionary<string, Cloud> cloudsBySlug,
        Dictionary<string, User> usersByEmail,
        Dictionary<(string CloudSlug, string Title), Tag> tagsByKey,
        Dictionary<(string CloudSlug, string Title), DreamApplicationField> fieldsByKey)
    {
        var dreamsByKey = new Dictionary<(string CloudSlug, string Name), Dream>();
        foreach (var spec in _dreams)
        {
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);
            var mainDreamer = RequireUser(usersByEmail, spec.MainDreamerEmail);

            var dreamers = new List<Dreamer>
            {
                new() { UserID = mainDreamer.Id, IsMainDreamer = true }
            };

            foreach (var coDreamerEmail in spec.CoDreamerEmails)
            {
                var coDreamer = RequireUser(usersByEmail, coDreamerEmail);
                dreamers.Add(new Dreamer { UserID = coDreamer.Id, IsMainDreamer = false });
            }

            var tags = new List<Tag>();
            foreach (var tagTitle in spec.TagTitles)
            {
                if (!tagsByKey.TryGetValue(NormalizeScopedKey(spec.CloudSlug, tagTitle), out var tag))
                {
                    throw new InvalidOperationException(
                        $"Tag '{tagTitle}' was not seeded for cloud '{spec.CloudSlug}'.");
                }

                tags.Add(tag);
            }

            var answers = new List<DreamApplicationAnswer>();
            foreach (var (fieldTitle, value) in spec.ApplicationAnswersByFieldTitle)
            {
                if (!fieldsByKey.TryGetValue(NormalizeScopedKey(spec.CloudSlug, fieldTitle), out var field))
                {
                    throw new InvalidOperationException(
                        $"Application field '{fieldTitle}' was not seeded for cloud '{spec.CloudSlug}'.");
                }

                answers.Add(new DreamApplicationAnswer
                {
                    FieldID = field.ID,
                    Value = value
                });
            }

            var budgetItems = spec.BudgetItems.Select(item => new BudgetItem
            {
                Name = item.Name,
                Type = item.Type,
                MinAmount = item.MinAmount,
                MaxAmount = item.MaxAmount
            }).ToList();

            var dream = new Dream
            {
                CloudID = cloud.ID,
                Name = spec.Name,
                Status = spec.Status,
                Dreamers = dreamers,
                Tags = tags,
                ApplicationAnswers = answers,
                BudgetItems = budgetItems
            };

            var key = NormalizeScopedKey(spec.CloudSlug, spec.Name);
            if (!dreamsByKey.TryAdd(key, dream))
            {
                throw new InvalidOperationException(
                    $"Duplicate dream name '{spec.Name}' in cloud '{spec.CloudSlug}'.");
            }

            db.Dream.Add(dream);
        }

        return dreamsByKey;
    }

    private List<FundingRound> SeedFundingRounds(
        ApplicationDbContext db,
        Dictionary<string, Cloud> cloudsBySlug)
    {
        var fundingRounds = new List<FundingRound>();
        foreach (var spec in _fundingRounds)
        {
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);
            var round = new FundingRound
            {
                CloudID = cloud.ID,
                StartDateUtc = spec.StartDateUtc,
                EndDateUtc = spec.EndDateUtc,
                AllocationPerUser = spec.AllocationPerUser,
                MaxPercentagePerDream = spec.MaxPercentagePerDream,
                IsLastRound = spec.IsLastRound,
                StartedAtUtc = spec.StartedAtUtc,
                ProcessedDateUtc = spec.ProcessedDateUtc
            };
            db.FundingRound.Add(round);
            fundingRounds.Add(round);
        }

        return fundingRounds;
    }

    private async Task SeedFavoritesAsync(
        ApplicationDbContext db,
        Dictionary<string, User> usersByEmail,
        Dictionary<(string CloudSlug, string Name), Dream> dreamsByKey)
    {
        foreach (var spec in _favorites)
        {
            var user = RequireUser(usersByEmail, spec.UserEmail);
            var dream = ResolveDream(dreamsByKey, spec.CloudSlug, spec.DreamName);

            db.FavoriteDream.Add(new FavoriteDream
            {
                UserID = user.Id,
                DreamID = dream.ID
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task EnsureRolesAsync(RoleManager<IdentityRole> roleManager, IEnumerable<string> requestedRoles)
    {
        var allRoles = new[] { Constants.AdminRole, Constants.MemberRole }
            .Concat(requestedRoles)
            .Distinct(StringComparer.Ordinal);

        foreach (var roleName in allRoles)
        {
            if (await roleManager.RoleExistsAsync(roleName))
                continue;

            var result = await roleManager.CreateAsync(new IdentityRole(roleName));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to create role '{roleName}': {string.Join("; ", result.Errors.Select(e => e.Description))}");
            }
        }
    }

    private static Cloud RequireCloud(Dictionary<string, Cloud> cloudsBySlug, string cloudSlug) =>
        cloudsBySlug.TryGetValue(cloudSlug, out var cloud)
            ? cloud
            : throw new InvalidOperationException($"Cloud '{cloudSlug}' was not seeded.");

    private static User RequireUser(Dictionary<string, User> usersByEmail, string userEmail) =>
        usersByEmail.TryGetValue(userEmail, out var user)
            ? user
            : throw new InvalidOperationException($"User '{userEmail}' was not seeded.");

    private static Dream ResolveDream(
        IReadOnlyDictionary<(string CloudSlug, string Name), Dream> dreamsByKey,
        string? cloudSlug,
        string dreamName)
    {
        if (!string.IsNullOrWhiteSpace(cloudSlug))
        {
            return dreamsByKey.TryGetValue(NormalizeScopedKey(cloudSlug, dreamName), out var scopedDream)
                ? scopedDream
                : throw new InvalidOperationException(
                    $"Dream '{dreamName}' was not seeded in cloud '{cloudSlug}'.");
        }

        var normalizedName = dreamName.ToLowerInvariant();
        var matches = dreamsByKey
            .Where(kvp => kvp.Key.Name == normalizedName)
            .Select(kvp => kvp.Value)
            .ToArray();

        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException($"Dream '{dreamName}' was not seeded."),
            _ => throw new InvalidOperationException(
                $"Dream '{dreamName}' exists in multiple clouds. Specify cloudSlug explicitly.")
        };
    }

    internal static (string CloudSlug, string Name) NormalizeScopedKey(string cloudSlug, string name) =>
        (cloudSlug.ToLowerInvariant(), name.ToLowerInvariant());

    private sealed record CloudSeedSpec(
        string Name,
        string Slug,
        decimal TotalFundsAvailable,
        string? InfoHtml,
        DateTime? DreamCreatePeriodStartUtc,
        DateTime? DreamCreatePeriodEndUtc,
        DateTime? DreamEditDeadlineUtc);

    private sealed record UserSeedSpec(
        string Email,
        string Name,
        string Password,
        bool EmailConfirmed,
        string[] Roles);

    private sealed record MembershipSeedSpec(
        string UserEmail,
        string CloudSlug,
        decimal WalletBalance,
        bool AddJoinedCloudClaim,
        bool CreateWallet);

    private sealed record TagSeedSpec(string CloudSlug, string Title);

    private sealed record ApplicationFieldSeedSpec(
        string CloudSlug,
        string Title,
        int MaxCharacters,
        int DisplayOrder,
        string? HelpText);

    private sealed record DreamSeedSpec(
        string CloudSlug,
        string Name,
        string MainDreamerEmail,
        DreamStatus Status,
        string[] CoDreamerEmails,
        string[] TagTitles,
        IReadOnlyDictionary<string, string> ApplicationAnswersByFieldTitle,
        BudgetItemSeedSpec[] BudgetItems);

    private sealed record FundingRoundSeedSpec(
        string CloudSlug,
        DateTime StartDateUtc,
        DateTime EndDateUtc,
        decimal AllocationPerUser,
        decimal MaxPercentagePerDream,
        bool IsLastRound,
        DateTime? StartedAtUtc,
        DateTime? ProcessedDateUtc);

    private sealed record FavoriteSeedSpec(string UserEmail, string? CloudSlug, string DreamName);
}

public sealed record BudgetItemSeedSpec(
    string Name,
    decimal MinAmount,
    decimal? MaxAmount = null,
    BudgetItemType Type = BudgetItemType.Requesting);

public sealed record E2ESeedResult(
    IReadOnlyDictionary<string, Cloud> Clouds,
    IReadOnlyDictionary<string, User> Users,
    IReadOnlyDictionary<(string CloudSlug, string Name), Dream> Dreams,
    IReadOnlyList<Tag> Tags,
    IReadOnlyList<DreamApplicationField> ApplicationFields,
    IReadOnlyList<FundingRound> FundingRounds)
{
    public Dream GetDream(string cloudSlug, string dreamName) =>
        Dreams.TryGetValue(E2ESeedBuilder.NormalizeScopedKey(cloudSlug, dreamName), out var dream)
            ? dream
            : throw new KeyNotFoundException($"Dream '{dreamName}' was not seeded in cloud '{cloudSlug}'.");
}
