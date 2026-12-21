using System.Text.Encodings.Web;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Mappers;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Ganss.Xss;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class EmailContentSanitizationTests
{
    [Fact]
    public async Task SendDreamWelcomeAsync_HtmlEncodesDreamNameInBody_AndLeavesSubjectPlainText()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();
        const string dreamName = """<img src=x onerror=alert(1)> & "Dream" """;

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud",
                SendDreamWelcomeEmail = true,
                DreamWelcomeEmailSubject = "Welcome to {DreamName}",
                DreamWelcomeEmailBody = "<p>Welcome to <strong>{DreamName}</strong>!</p>"
            });
            context.Users.Add(new User { Id = "u1", UserName = "dreamer", Email = "dreamer@example.com" });
            context.Dream.Add(new Dream
            {
                ID = 1,
                CloudID = 1,
                Name = dreamName,
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = "u1", IsMainDreamer = true }]
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EmailSendingService>();
            await service.SendDreamWelcomeAsync(1);
        }

        var batch = Assert.Single(fixture.EmailSender.SentBatches);
        Assert.Equal("dream-welcome", batch.Tag);
        var message = Assert.Single(batch.Emails);
        Assert.Equal("dreamer@example.com", message.To);
        Assert.Equal($"Welcome to {dreamName}", message.Subject);

        var encodedDreamName = HtmlEncoder.Default.Encode(dreamName);
        Assert.Equal($"<p>Welcome to <strong>{encodedDreamName}</strong>!</p>", message.HtmlBody);
        Assert.DoesNotContain("<img", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendDreamWelcomeAsync_SanitizesPreExistingUnsafeWelcomeBody()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud",
                SendDreamWelcomeEmail = true,
                DreamWelcomeEmailSubject = "Welcome to {DreamName}",
                DreamWelcomeEmailBody = """<p>Hello {DreamName}</p><script>alert(1)</script><a href="javascript:alert(1)">click</a>"""
            });
            context.Users.Add(new User { Id = "u1", UserName = "dreamer", Email = "dreamer@example.com" });
            context.Dream.Add(new Dream
            {
                ID = 1,
                CloudID = 1,
                Name = "Safe Dream",
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = "u1", IsMainDreamer = true }]
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EmailSendingService>();
            await service.SendDreamWelcomeAsync(1);
        }

        var batch = Assert.Single(fixture.EmailSender.SentBatches);
        var message = Assert.Single(batch.Emails);
        Assert.NotNull(message.HtmlBody);
        Assert.Contains("<p>Hello Safe Dream</p>", message.HtmlBody);
        Assert.DoesNotContain("<script", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alert(1)", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendDreamWelcomeAsync_SkipsSending_WhenSanitizedBodyIsEmpty()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud",
                SendDreamWelcomeEmail = true,
                DreamWelcomeEmailSubject = "Welcome",
                DreamWelcomeEmailBody = "<script>alert(1)</script>"
            });
            context.Users.Add(new User { Id = "u1", UserName = "dreamer", Email = "dreamer@example.com" });
            context.Dream.Add(new Dream
            {
                ID = 1,
                CloudID = 1,
                Name = "Safe Dream",
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = "u1", IsMainDreamer = true }]
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EmailSendingService>();
            await service.SendDreamWelcomeAsync(1);
        }

        Assert.Empty(fixture.EmailSender.SentBatches);
    }

    [Fact]
    public async Task SendEmailAsync_HtmlEncodesBodyAndDreamNames_AndConvertsLineBreaks()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();
        const string subject = "Update: A & B <C>";
        const string line1 = """Line 1 <script>alert(1)</script> & "quotes" """;
        const string line2 = "Line 2 <b>bold</b>";
        const string dreamName = "<b>Evil</b> & <img src=x onerror=alert(1)>";

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud"
            });
            context.Users.Add(new User { Id = "u1", UserName = "dreamer", Email = "dreamer@example.com" });
            context.Dream.Add(new Dream
            {
                ID = 1,
                CloudID = 1,
                Name = dreamName,
                Status = DreamStatus.ReadyForFunding,
                Dreamers = [new Dreamer { UserID = "u1", IsMainDreamer = true }]
            });
            context.Email.Add(new Email
            {
                ID = 10,
                CloudID = 1,
                Subject = subject,
                Body = $"{line1}\r\n{line2}\r\n",
                Audience = EmailAudience.AllDreams,
                SelectedDreamIds = "[]",
                Status = EmailStatus.Scheduled
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<EmailSendingService>();
            await service.SendEmailAsync(10);
        }

        var batch = Assert.Single(fixture.EmailSender.SentBatches);
        Assert.Equal("on-demand", batch.Tag);
        var message = Assert.Single(batch.Emails);
        Assert.Equal("dreamer@example.com", message.To);
        Assert.Equal(subject, message.Subject);
        Assert.NotNull(message.HtmlBody);

        var expectedHtml = string.Join(
            "<br />",
            HtmlEncoder.Default.Encode(line1),
            HtmlEncoder.Default.Encode(line2),
            string.Empty,
            "Related dreams:",
            $"- {HtmlEncoder.Default.Encode(dreamName)}");

        Assert.Equal(expectedHtml, message.HtmlBody);
        Assert.DoesNotContain("<script>", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\r", message.HtmlBody);
        Assert.DoesNotContain("\n", message.HtmlBody);
    }

    [Fact]
    public async Task SaveDreamWelcomeEmailAsync_SanitizesBodyWithHtmlSanitizer()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud"
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IEmailManagementService>();
            var result = await service.SaveDreamWelcomeEmailAsync(new DreamWelcomeEmailViewModel
            {
                Enabled = true,
                Subject = "Welcome to {DreamName} & friends",
                Body = "<p>Hello {DreamName}</p><script>alert(1)</script><img src=x onerror=alert(1)>"
            });

            Assert.Equal(EmailManagementStatus.Success, result.Status);
        }

        await using (var verifyScope = fixture.CreateScope())
        {
            var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cloud = await context.Cloud.AsNoTracking().SingleAsync(item => item.ID == 1);
            Assert.True(cloud.SendDreamWelcomeEmail);
            Assert.Equal("Welcome to {DreamName} & friends", cloud.DreamWelcomeEmailSubject);
            Assert.NotNull(cloud.DreamWelcomeEmailBody);
            Assert.Contains("<p>Hello {DreamName}</p>", cloud.DreamWelcomeEmailBody);
            Assert.DoesNotContain("<script", cloud.DreamWelcomeEmailBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("alert(1)", cloud.DreamWelcomeEmailBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("onerror", cloud.DreamWelcomeEmailBody, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task SaveDreamWelcomeEmailAsync_AllowsNullBody()
    {
        await using var fixture = await EmailTestFixture.CreateAsync();

        await using (var seedScope = fixture.CreateScope())
        {
            var context = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Cloud.Add(new Cloud
            {
                ID = 1,
                Name = "Test Cloud",
                Slug = "test-cloud",
                DreamWelcomeEmailBody = "<p>Old</p>"
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = fixture.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IEmailManagementService>();
            var result = await service.SaveDreamWelcomeEmailAsync(new DreamWelcomeEmailViewModel
            {
                Enabled = false,
                Subject = "Hi",
                Body = null
            });

            Assert.Equal(EmailManagementStatus.Success, result.Status);
        }

        await using (var verifyScope = fixture.CreateScope())
        {
            var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cloud = await context.Cloud.AsNoTracking().SingleAsync(item => item.ID == 1);
            Assert.False(cloud.SendDreamWelcomeEmail);
            Assert.Equal("Hi", cloud.DreamWelcomeEmailSubject);
            Assert.Null(cloud.DreamWelcomeEmailBody);
        }
    }

    private sealed class EmailTestFixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dreams-email-tests-");
        private readonly ServiceProvider services;

        public RecordingEmailSender EmailSender { get; } = new();

        private EmailTestFixture()
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddHttpContextAccessor();
            registrations.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            registrations.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(directory.FullName, "dreams.db")};Pooling=False"));
            registrations.AddSingleton<IAppTime>(new FundingTestDatabase.TestClock());
            registrations.AddSingleton<IEmailSenderService>(EmailSender);
            registrations.AddSingleton<IBackgroundJobClient>(new UnusedBackgroundJobClient());
            registrations.AddScoped<ICloudNameResolver, CloudNameResolver>();
            registrations.AddSingleton<HtmlSanitizer>();
            registrations.AddScoped<IMapperFacade, MapperFacade>();
            registrations.AddScoped<EmailSendingService>();
            registrations.AddScoped<IEmailManagementService, EmailManagementService>();
            services = registrations.BuildServiceProvider();
        }

        public static async Task<EmailTestFixture> CreateAsync()
        {
            var fixture = new EmailTestFixture();
            await using var scope = fixture.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();
            return fixture;
        }

        public AsyncServiceScope CreateScope(int cloudId = 1)
        {
            var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ICloudNameResolver>().CloudID = cloudId;
            return scope;
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed record SentBatch(IReadOnlyList<OutboundEmail> Emails, string? Tag);

    private sealed class RecordingEmailSender : IEmailSenderService
    {
        public List<SentBatch> SentBatches { get; } = [];

        public Task SendEmailAsync(string to, string subject, string htmlBody, string? tag = null)
        {
            SentBatches.Add(new SentBatch([new OutboundEmail(to, subject, htmlBody)], tag));
            return Task.CompletedTask;
        }

        public Task SendEmailInBatchesAsync(IReadOnlyCollection<OutboundEmail> emails, string? tag = null)
        {
            SentBatches.Add(new SentBatch(emails.ToArray(), tag));
            return Task.CompletedTask;
        }

        public bool CanSendEmail() => true;
    }

    private sealed class UnusedBackgroundJobClient : IBackgroundJobClient
    {
        public string Create(Hangfire.Common.Job job, Hangfire.States.IState state) =>
            throw new InvalidOperationException("Unexpected Hangfire job.");

        public bool ChangeState(string jobId, Hangfire.States.IState state, string expectedState) =>
            throw new InvalidOperationException("Unexpected Hangfire state change.");
    }
}
