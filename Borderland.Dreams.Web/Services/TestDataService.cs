using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.Scheduling;
using Borderland.Dreams.Utils;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Identity;

namespace Borderland.Dreams.Services;

public sealed class TestDataService(
    ApplicationDbContext context,
    UserManager<User> userManager,
    RoleManager<IdentityRole> roleManager,
    FundingRoundSchedulerService schedulerService,
    IAppTime appTime)
{
    private static readonly string[] UserNames =
    [
        "Alex Garden",
        "Bailey Builder",
        "Casey Creator",
        "Drew Designer",
        "Elliot Organizer"
    ];

    public async Task<TestDataRunViewModel> CreateAsync(
        TestDataRunViewModel settings,
        CancellationToken cancellationToken = default)
    {
        if (settings.FundingRoundStartInMinutes < 1 ||
            settings.FirstFundingRoundLengthInMinutes < 1 ||
            settings.BreakBetweenFundingRoundsInMinutes < 1 ||
            settings.SecondFundingRoundLengthInMinutes < 1 ||
            settings.AllocationPerUser < 0 ||
            settings.CloudFundsAvailable < 0)
        {
            throw new InvalidOperationException("Test data settings must define two valid funding rounds with a break and positive funding amounts.");
        }

        await EnsureMemberRoleAsync();

        var runId = Guid.NewGuid().ToString("N")[..8];
        var now = appTime.UtcNow.AddSeconds(-appTime.UtcNow.Second); // to get to 00 seconds
        var cloudName = $"Playground {runId}";
        var cloud = new Cloud
        {
            Name = cloudName,
            Slug = CloudSlugGenerator.Generate(cloudName),
            TotalFundsAvailable = settings.CloudFundsAvailable,
            TotalFundsSpent = 0m,
            DreamCreatePeriodStartUtc = now,
            DreamCreatePeriodEndUtc = now.AddMinutes(1),
            DreamEditDeadlineUtc = now.AddMinutes(1).AddSeconds(1),
            SendDreamWelcomeEmail = false,
            DreamApplicationFields =
            [
                new DreamApplicationField
                {
                    Title = "Description",
                    MaxCharacters = 10000,
                    DisplayOrder = 0
                },
                new DreamApplicationField
                {
                    Title = "Community impact",
                    HelpText = "Explain who will benefit from this dream.",
                    MaxCharacters = 1000,
                    DisplayOrder = 1
                },
                new DreamApplicationField
                {
                    Title = "Use of funds",
                    HelpText = "Describe what the requested funding will pay for.",
                    MaxCharacters = 1000,
                    DisplayOrder = 2
                }
            ]
        };

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync(cancellationToken);

        var password = "password1";
        var users = new List<User>();

        for (var index = 0; index < UserNames.Length; index++)
        {
            var email = $"test.{runId}.{index + 1}@example.test";
            var user = new User
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                Name = UserNames[index]
            };

            EnsureIdentitySuccess(await userManager.CreateAsync(user, password), "create test user");
            EnsureIdentitySuccess(await userManager.AddToRoleAsync(user, Constants.MemberRole), "assign test user role");
            EnsureIdentitySuccess(
                await userManager.AddClaimAsync(user, new Claim(Constants.JOINED_CLOUD_CLAIM, cloud.ID.ToString())),
                "add test user to cloud");

            users.Add(user);
            context.Wallet.Add(new Wallet { UserID = user.Id, CloudID = cloud.ID });
        }

        var tags = new[]
        {
            new Tag { CloudID = cloud.ID, Title = "Community" },
            new Tag { CloudID = cloud.ID, Title = "Creative" },
            new Tag { CloudID = cloud.ID, Title = "Outdoors" }
        };
        context.Tag.AddRange(tags);

        var applicationFields = cloud.DreamApplicationFields
            .OrderBy(field => field.DisplayOrder)
            .ToArray();
        var dreams = CreateDreams(cloud.ID, cloudName, users, tags, applicationFields);
        context.Dream.AddRange(dreams);

        var firstRound = new FundingRound
        {
            CloudID = cloud.ID,
            StartDateUtc = now.AddMinutes(settings.FundingRoundStartInMinutes),
            EndDateUtc = now.AddMinutes(settings.FundingRoundStartInMinutes + settings.FirstFundingRoundLengthInMinutes),
            AllocationPerUser = settings.AllocationPerUser,
            MaxPercentagePerDream = 50m
        };
        var secondRound = new FundingRound
        {
            CloudID = cloud.ID,
            StartDateUtc = firstRound.EndDateUtc.AddMinutes(settings.BreakBetweenFundingRoundsInMinutes),
            EndDateUtc = firstRound.EndDateUtc
                .AddMinutes(settings.BreakBetweenFundingRoundsInMinutes + settings.SecondFundingRoundLengthInMinutes),
            AllocationPerUser = settings.AllocationPerUser,
            MaxPercentagePerDream = 50m,
            IsLastRound = true
        };
        context.FundingRound.AddRange(firstRound, secondRound);

        await context.SaveChangesAsync(cancellationToken);
        schedulerService.ScheduleFundingRoundJobs(firstRound);
        schedulerService.ScheduleFundingRoundJobs(secondRound);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new TestDataRunViewModel
        {
            CloudName = cloud.Name,
            CloudSlug = cloud.Slug,
            FundingRoundStartInMinutes = settings.FundingRoundStartInMinutes,
            FirstFundingRoundLengthInMinutes = settings.FirstFundingRoundLengthInMinutes,
            BreakBetweenFundingRoundsInMinutes = settings.BreakBetweenFundingRoundsInMinutes,
            SecondFundingRoundLengthInMinutes = settings.SecondFundingRoundLengthInMinutes,
            AllocationPerUser = settings.AllocationPerUser,
            CloudFundsAvailable = settings.CloudFundsAvailable,
            TemporaryPassword = password,
            FundingRounds =
            [
                new TestDataFundingRoundViewModel
                {
                    StartDate = firstRound.StartDateUtc.ToLocalTime(),
                    EndDate = firstRound.EndDateUtc.ToLocalTime()
                },
                new TestDataFundingRoundViewModel
                {
                    StartDate = secondRound.StartDateUtc.ToLocalTime(),
                    EndDate = secondRound.EndDateUtc.ToLocalTime()
                }
            ],
            Accounts = users.Select(user => new TestDataAccountViewModel
            {
                Name = user.Name,
                Email = user.Email!
            }).ToList()
        };
    }

    private async Task EnsureMemberRoleAsync()
    {
        if (await roleManager.RoleExistsAsync(Constants.MemberRole))
            return;

        EnsureIdentitySuccess(
            await roleManager.CreateAsync(new IdentityRole(Constants.MemberRole)),
            "create member role");
    }

    private static List<Dream> CreateDreams(
        int cloudId,
        string cloudName,
        IReadOnlyList<User> users,
        Tag[] tags,
        IReadOnlyList<DreamApplicationField> applicationFields)
    {
        var descriptionField = applicationFields.Single(field => field.DisplayOrder == 0);
        var communityImpactField = applicationFields.Single(field => field.DisplayOrder == 1);
        var useOfFundsField = applicationFields.Single(field => field.DisplayOrder == 2);

        return
        [
            new Dream
            {
                CloudID = cloudId,
                Name = $"{cloudName} Community Garden",
                ApplicationAnswers =
                [
                    Answer(descriptionField, "<p>A shared garden with space for <strong>neighborhood food growing</strong>.</p>"),
                    Answer(communityImpactField, "<p>Neighbors of all ages can learn, meet, and grow fresh food together.</p>"),
                    Answer(useOfFundsField, "<ul><li>Raised beds and accessible paths</li><li>Soil, seeds, and shared tools</li></ul>")
                ],
                Status = DreamStatus.ReadyForFunding,
                Tags = [tags[0], tags[2]],
                Dreamers = [MainDreamer(users[0]), CoDreamer(users[1])],
                BudgetItems = [Request("Raised beds", 900m, 1400m), Existing("Garden tools", 0m)]
            },
            new Dream
            {
                CloudID = cloudId,
                Name = $"{cloudName} Community Kitchen",
                ApplicationAnswers =
                [
                    Answer(descriptionField, "<p>A practical kitchen where neighbors can cook and learn together.</p>"),
                    Answer(communityImpactField, "<p>Workshops will help residents share recipes and build <em>everyday cooking skills</em>.</p>"),
                    Answer(useOfFundsField, "<ul><li>Cooking equipment</li><li>Food-safe storage</li></ul>")
                ],
                Status = DreamStatus.ReadyForFunding,
                Tags = [tags[0]],
                Dreamers = [MainDreamer(users[1])],
                BudgetItems = [Request("Cooking equipment", 1200m, 1800m), Existing("Kitchen tables", 250m)]
            },
            new Dream
            {
                CloudID = cloudId,
                Name = $"{cloudName} Art Studio",
                ApplicationAnswers =
                [
                    Answer(descriptionField, "<p>A welcoming space for workshops, painting, and making.</p>"),
                    Answer(communityImpactField, "<p>Local artists and families can collaborate through <strong>hands-on workshops</strong>.</p>"),
                    Answer(useOfFundsField, "<ul><li>Workshop materials</li><li>Storage and work surfaces</li></ul>")
                ],
                Status = DreamStatus.ReadyForFunding,
                Tags = [tags[1], tags[0]],
                Dreamers = [MainDreamer(users[2]), CoDreamer(users[3])],
                BudgetItems = [Request("Stuff", 100m, 200m), Existing("Art supplies", 150m)]
            },
            new Dream
            {
                CloudID = cloudId,
                Name = $"{cloudName} Bike Workshop",
                ApplicationAnswers =
                [
                    Answer(descriptionField, "<p>Tools and a safe work area for community bike repair sessions.</p>"),
                    Answer(communityImpactField, "<p>Residents can keep their bikes running and learn simple repairs.</p>"),
                    Answer(useOfFundsField, "<ul><li>Repair stands and tools</li><li>Safety equipment</li></ul>")
                ],
                Status = DreamStatus.Hidden,
                Tags = [tags[1]],
                Dreamers = [MainDreamer(users[3])],
                BudgetItems = [Request("Repair stands", 1000m, 1600m), Existing("Hand tools", 0m)]
            },
            new Dream
            {
                CloudID = cloudId,
                Name = $"{cloudName} Youth Hub",
                ApplicationAnswers =
                [
                    Answer(descriptionField, "<p>A flexible after-school room for young people to meet and create.</p>"),
                    Answer(communityImpactField, "<p>Young people can find a welcoming place to <em>learn, relax, and connect</em>.</p>"),
                    Answer(useOfFundsField, "<ul><li>Seating and storage</li><li>Creative activities and games</li></ul>")
                ],
                Status = DreamStatus.Draft,
                Tags = [tags[0], tags[1]],
                Dreamers = [MainDreamer(users[4]), CoDreamer(users[0])],
                BudgetItems = [Request("Seating and storage", 600m, 1000m), Existing("Board games", 0m)]
            }
        ];
    }

    private static Dreamer MainDreamer(User user) => new() { UserID = user.Id, IsMainDreamer = true };
    private static Dreamer CoDreamer(User user) => new() { UserID = user.Id, IsMainDreamer = false };
    private static DreamApplicationAnswer Answer(DreamApplicationField field, string value) =>
        new() { FieldID = field.ID, Value = value };

    private static BudgetItem Request(string name, decimal amount, decimal? maxAmount) => new()
    {
        Name = name,
        Type = BudgetItemType.Requesting,
        MinAmount = amount,
        MaxAmount = maxAmount
    };

    private static BudgetItem Existing(string name, decimal amount) => new()
    {
        Name = name,
        Type = BudgetItemType.Existing,
        MinAmount = amount
    };

    private static void EnsureIdentitySuccess(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(error => error.Description));
            throw new InvalidOperationException($"Could not {operation}: {errors}");
        }
    }
}