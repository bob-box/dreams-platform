using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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
        var resolvedSlug = string.IsNullOrWhiteSpace(slug) ? Slugify(name) : slug;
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

    public E2ESeedBuilder WithFavorite(string userEmail, string dreamName)
    {
        _favorites.Add(new FavoriteSeedSpec(userEmail, dreamName));
        return this;
    }

    public async Task<E2ESeedResult> SaveAsync()
    {
        await using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        await EnsureRolesAsync(roleManager, _users.SelectMany(u => u.Roles));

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
            db.Cloud.Add(cloud);
            cloudsBySlug[spec.Slug] = cloud;
        }
        await db.SaveChangesAsync();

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

            usersByEmail[spec.Email] = user;
        }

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

        var tagsByCloudAndTitle = new Dictionary<(string CloudSlug, string Title), Tag>();
        foreach (var spec in _tags)
        {
            var cloud = RequireCloud(cloudsBySlug, spec.CloudSlug);
            var tag = new Tag
            {
                CloudID = cloud.ID,
                Title = spec.Title
            };
            db.Tag.Add(tag);
            tagsByCloudAndTitle[(spec.CloudSlug.ToLowerInvariant(), spec.Title.ToLowerInvariant())] = tag;
        }

        var fieldsByCloudAndTitle = new Dictionary<(string CloudSlug, string Title), DreamApplicationField>();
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
            db.DreamApplicationField.Add(field);
            fieldsByCloudAndTitle[(spec.CloudSlug.ToLowerInvariant(), spec.Title.ToLowerInvariant())] = field;
        }
        await db.SaveChangesAsync();

        var dreamsByName = new Dictionary<string, Dream>(StringComparer.OrdinalIgnoreCase);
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
                if (!tagsByCloudAndTitle.TryGetValue((spec.CloudSlug.ToLowerInvariant(), tagTitle.ToLowerInvariant()), out var tag))
                {
                    throw new InvalidOperationException(
                        $"Tag '{tagTitle}' was not seeded for cloud '{spec.CloudSlug}'.");
                }
                tags.Add(tag);
            }

            var answers = new List<DreamApplicationAnswer>();
            foreach (var (fieldTitle, value) in spec.ApplicationAnswersByFieldTitle)
            {
                if (!fieldsByCloudAndTitle.TryGetValue((spec.CloudSlug.ToLowerInvariant(), fieldTitle.ToLowerInvariant()), out var field))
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

            db.Dream.Add(dream);
            dreamsByName[spec.Name] = dream;
        }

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
        await db.SaveChangesAsync();

        foreach (var spec in _favorites)
        {
            var user = RequireUser(usersByEmail, spec.UserEmail);
            if (!dreamsByName.TryGetValue(spec.DreamName, out var dream))
            {
                throw new InvalidOperationException($"Dream '{spec.DreamName}' was not seeded.");
            }

            db.FavoriteDream.Add(new FavoriteDream
            {
                UserID = user.Id,
                DreamID = dream.ID
            });
        }
        await db.SaveChangesAsync();

        return new E2ESeedResult(
            cloudsBySlug,
            usersByEmail,
            dreamsByName,
            tagsByCloudAndTitle.Values.ToArray(),
            fieldsByCloudAndTitle.Values.ToArray(),
            fundingRounds);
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

    private static string Slugify(string name) =>
        string.Join(
            '-',
            name.ToLowerInvariant()
                .Split([' ', '_', '/'], StringSplitOptions.RemoveEmptyEntries));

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

    private sealed record FavoriteSeedSpec(string UserEmail, string DreamName);
}

public sealed record BudgetItemSeedSpec(
    string Name,
    decimal MinAmount,
    decimal? MaxAmount = null,
    BudgetItemType Type = BudgetItemType.Requesting);

public sealed record E2ESeedResult(
    IReadOnlyDictionary<string, Cloud> Clouds,
    IReadOnlyDictionary<string, User> Users,
    IReadOnlyDictionary<string, Dream> Dreams,
    IReadOnlyList<Tag> Tags,
    IReadOnlyList<DreamApplicationField> ApplicationFields,
    IReadOnlyList<FundingRound> FundingRounds);
