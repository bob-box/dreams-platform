using System.Security.Claims;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.Scheduling;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Ganss.Xss;
using Hangfire;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class DreamApplicationFieldTests
{
    [Fact]
    public async Task HelpTextIsOptionalInApplicationFields()
    {
        var metadataServiceCollection = new ServiceCollection();
        metadataServiceCollection.AddLogging();
        metadataServiceCollection.AddControllersWithViews();
        using var metadataServices = metadataServiceCollection.BuildServiceProvider();
        var metadataProvider = metadataServices.GetRequiredService<IModelMetadataProvider>();
        Assert.False(metadataProvider
            .GetMetadataForProperty(typeof(DreamApplicationFieldViewModel), nameof(DreamApplicationFieldViewModel.HelpText))
            .IsRequired);

        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Cloud", Slug = "cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        context.DreamApplicationField.Add(new DreamApplicationField
        {
            CloudID = cloud.ID,
            Title = "Project details",
            HelpText = null,
            MaxCharacters = 100
        });
        await context.SaveChangesAsync();

        Assert.Null(await context.DreamApplicationField
            .Select(field => field.HelpText)
            .SingleAsync());
    }

    [Fact]
    public async Task FieldsAreCloudScopedOrderedAndDeletedWithTheirAnswers()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var firstCloud = new Cloud { Name = "First cloud", Slug = "first-cloud" };
        var secondCloud = new Cloud { Name = "Second cloud", Slug = "second-cloud" };
        context.Cloud.AddRange(firstCloud, secondCloud);
        await context.SaveChangesAsync();

        var service = scope.ServiceProvider.GetRequiredService<IDreamApplicationFieldService>();
        await service.Create(new DreamApplicationFieldViewModel
        {
            Title = "First field",
            MaxCharacters = 100
        });
        await service.Create(new DreamApplicationFieldViewModel
        {
            Title = "Second field",
            MaxCharacters = 200
        });

        var fields = await service.GetAll();
        Assert.Equal(["First field", "Second field"], fields.Select(field => field.Title));

        var firstFieldId = fields[0].ID;
        var secondFieldId = fields[1].ID;
        Assert.True(await service.Move(secondFieldId, -1));
        Assert.Equal(
            ["Second field", "First field"],
            (await service.GetAll()).Select(field => field.Title));

        context.Dream.Add(new Dream
        {
            CloudID = firstCloud.ID,
            Name = "Dream with an answer",
            ApplicationAnswers =
            [
                new DreamApplicationAnswer
                {
                    FieldID = firstFieldId,
                    Value = "Existing answer"
                }
            ]
        });
        await context.SaveChangesAsync();

        Assert.True(await service.Delete(firstFieldId));
        Assert.Empty(await context.DreamApplicationAnswer.ToListAsync());

        await using var otherCloudScope = database.CreateScope(secondCloud.ID);
        var otherCloudService = otherCloudScope.ServiceProvider.GetRequiredService<IDreamApplicationFieldService>();
        Assert.Empty(await otherCloudService.GetAll());
        Assert.Null(await otherCloudService.GetById(secondFieldId));
    }

    [Fact]
    public async Task DreamIndexSearchMatchesApplicationAnswersWithinCurrentCloud()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var currentCloud = new Cloud { Name = "Current cloud", Slug = "current-cloud" };
        var otherCloud = new Cloud { Name = "Other cloud", Slug = "other-cloud" };
        context.Cloud.AddRange(currentCloud, otherCloud);
        await context.SaveChangesAsync();

        var field = new DreamApplicationField
        {
            CloudID = currentCloud.ID,
            Title = "Project details",
            MaxCharacters = 1000
        };
        var otherCloudField = new DreamApplicationField
        {
            CloudID = otherCloud.ID,
            Title = "Project details",
            MaxCharacters = 1000
        };
        context.DreamApplicationField.AddRange(field, otherCloudField);
        await context.SaveChangesAsync();

        context.Dream.AddRange(
            new Dream
            {
                CloudID = currentCloud.ID,
                Name = "A dream",
                Status = DreamStatus.Active,
                ApplicationAnswers =
                [
                    new DreamApplicationAnswer
                    {
                        FieldID = field.ID,
                        Value = "A searchable answer"
                    }
                ]
            },
            new Dream
            {
                CloudID = otherCloud.ID,
                Name = "Another dream",
                Status = DreamStatus.Active,
                ApplicationAnswers =
                [
                    new DreamApplicationAnswer
                    {
                        FieldID = otherCloudField.ID,
                        Value = "A searchable answer"
                    }
                ]
            });
        await context.SaveChangesAsync();

        var dreamService = scope.ServiceProvider.GetRequiredService<IDreamService>();
        var result = await dreamService.BuildDreamFilterViewModel(
            "searchable answer",
            null,
            null,
            DreamSortOrder.NameAsc,
            null,
            isAdmin: true);

        var dream = Assert.Single(result.Dreams);
        Assert.Equal("A dream", dream.Name);
    }

    [Fact]
    public async Task DreamAnswersAreValidatedAgainstConfiguredMaximum()
    {
        await using var database = new FundingTestDatabase();
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Cloud", Slug = "cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var field = new DreamApplicationField
        {
            CloudID = cloud.ID,
            Title = "Short answer",
            MaxCharacters = 3
        };
        context.DreamApplicationField.Add(field);
        await context.SaveChangesAsync();

        var dreamService = scope.ServiceProvider.GetRequiredService<IDreamService>();
        await Assert.ThrowsAsync<DreamApplicationAnswerValidationException>(() =>
            dreamService.Create(new DreamViewModel
            {
                Name = "Invalid dream",
                ApplicationAnswers =
                [
                    new DreamApplicationAnswerViewModel
                    {
                        FieldID = field.ID,
                        Value = "four"
                    }
                ]
            }));

        Assert.Empty(await context.Dream.ToListAsync());
    }

    [Fact]
    public async Task DreamCreationPersistsAnswersForConfiguredFields()
    {
        await using var database = new FundingTestDatabase(new NoOpBackgroundJobClient());
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Cloud", Slug = "cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var field = new DreamApplicationField
        {
            CloudID = cloud.ID,
            Title = "Project details",
            MaxCharacters = 100
        };
        context.DreamApplicationField.Add(field);
        await context.SaveChangesAsync();

        var dreamService = scope.ServiceProvider.GetRequiredService<IDreamService>();
        var dreamId = await dreamService.Create(new DreamViewModel
        {
            Name = "A dream",
            ApplicationAnswers =
            [
                new DreamApplicationAnswerViewModel
                {
                    FieldID = field.ID,
                    Value = "A saved answer"
                }
            ]
        });

        var answer = await context.DreamApplicationAnswer.SingleAsync();
        Assert.Equal(dreamId, answer.DreamID);
        Assert.Equal(field.ID, answer.FieldID);
        Assert.Equal("A saved answer", answer.Value);
    }

    [Fact]
    public async Task DreamCreationSanitizesApplicationAnswersBeforeSaving()
    {
        await using var database = new FundingTestDatabase(new NoOpBackgroundJobClient());
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Cloud", Slug = "cloud" };
        context.Cloud.Add(cloud);
        await context.SaveChangesAsync();

        var field = new DreamApplicationField
        {
            CloudID = cloud.ID,
            Title = "Project details",
            MaxCharacters = 100
        };
        context.DreamApplicationField.Add(field);
        await context.SaveChangesAsync();

        var dreamService = scope.ServiceProvider.GetRequiredService<IDreamService>();
        await dreamService.Create(new DreamViewModel
        {
            Name = "A dream",
            ApplicationAnswers =
            [
                new DreamApplicationAnswerViewModel
                {
                    FieldID = field.ID,
                    Value = "<img src=x onerror=alert(1)>A safe answer"
                }
            ]
        });

        var answer = await context.DreamApplicationAnswer.SingleAsync();
        Assert.DoesNotContain("onerror", answer.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("A safe answer", answer.Value);
    }

    [Fact]
    public async Task TestDataGeneratorCreatesThreeFieldsWithSafeRichTextAnswers()
    {
        await using var database = new FundingTestDatabase(new NoOpBackgroundJobClient());
        await using var scope = database.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var generator = new TestDataService(
            context,
            services.GetRequiredService<UserManager<User>>(),
            services.GetRequiredService<RoleManager<IdentityRole>>(),
            services.GetRequiredService<FundingRoundSchedulerService>(),
            database.Clock);
        var result = await generator.CreateAsync(new TestDataRunViewModel());

        var cloud = await context.Cloud
            .Include(item => item.DreamApplicationFields)
            .SingleAsync(item => item.Slug == result.CloudSlug);
        var fields = cloud.DreamApplicationFields.OrderBy(field => field.DisplayOrder).ToList();
        Assert.True(fields.Count >= 3);

        var fieldIds = fields.Select(field => field.ID).OrderBy(id => id).ToList();
        var dreams = await context.Dream
            .Where(dream => dream.CloudID == cloud.ID)
            .Include(dream => dream.ApplicationAnswers)
            .ToListAsync();
        Assert.NotEmpty(dreams);
        Assert.All(dreams, dream =>
            Assert.Equal(fieldIds, dream.ApplicationAnswers.Select(answer => answer.FieldID).OrderBy(id => id).ToList()));

        var sanitizer = services.GetRequiredService<HtmlSanitizer>();
        var answers = dreams.SelectMany(dream => dream.ApplicationAnswers).ToList();
        Assert.Contains(answers, answer => answer.Value.Contains("<strong>", StringComparison.Ordinal));
        Assert.Contains(answers, answer => answer.Value.Contains("<ul>", StringComparison.Ordinal));
        Assert.All(answers, answer => Assert.Equal(answer.Value, sanitizer.Sanitize(answer.Value)));
    }

    [Fact]
    public async Task ApplicationAnswersAreOptionalOnCreationButRequiredForPublishing()
    {
        await using var database = new FundingTestDatabase(new NoOpBackgroundJobClient());
        await using var scope = database.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await context.Database.EnsureCreatedAsync();

        var cloud = new Cloud { Name = "Cloud", Slug = "cloud" };
        var user = new User { Id = "main", UserName = "main", Email = "main@example.invalid" };
        context.AddRange(cloud, user);
        await context.SaveChangesAsync();

        var field = new DreamApplicationField
        {
            CloudID = cloud.ID,
            Title = "Project details",
            MaxCharacters = 100
        };
        context.DreamApplicationField.Add(field);
        await context.SaveChangesAsync();

        var dreamService = scope.ServiceProvider.GetRequiredService<IDreamService>();
        var dreamId = await dreamService.Create(new DreamViewModel
        {
            Name = "A dream",
            ApplicationAnswers =
            [
                new DreamApplicationAnswerViewModel
                {
                    FieldID = field.ID,
                    Value = string.Empty
                }
            ]
        });
        Assert.Empty(await context.DreamApplicationAnswer.ToListAsync());

        context.Dreamer.Add(new Dreamer
        {
            DreamID = dreamId,
            UserID = user.Id,
            IsMainDreamer = true
        });
        context.BudgetItem.Add(new BudgetItem
        {
            DreamID = dreamId,
            Name = "Supplies",
            Type = BudgetItemType.Requesting,
            MinAmount = 10m
        });
        await context.SaveChangesAsync();

        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user.Id)],
                "Test"))
        };

        var result = await dreamService.Publish(dreamId);
        Assert.Equal(DreamServiceStatus.MissingApplicationAnswers, result.Status);
        Assert.Equal(DreamStatus.Draft, await context.Dream.Where(dream => dream.ID == dreamId)
            .Select(dream => dream.Status).SingleAsync());

        context.DreamApplicationAnswer.Add(new DreamApplicationAnswer
        {
            DreamID = dreamId,
            FieldID = field.ID,
            Value = "Project details"
        });
        await context.SaveChangesAsync();

        result = await dreamService.Publish(dreamId);

        Assert.Equal(DreamServiceStatus.Success, result.Status);
        Assert.Equal(DreamStatus.ReadyForFunding, await context.Dream.Where(dream => dream.ID == dreamId)
            .Select(dream => dream.Status).SingleAsync());
    }

    private sealed class NoOpBackgroundJobClient : IBackgroundJobClient
    {
        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state) => "test-job";

        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) => true;
    }
}
