using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Borderland.Dreams.Tests;

[Collection("WebApplicationFactory")]
public class CommentRequestTests
{
    private const string RateLimitMessage = "Please wait a minute before posting another comment.";

    [Fact]
    public async Task DeleteUsesSignedInRoleAndShowsControlsToNonMemberAdmin()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@dreams.com");
            var member = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var dream = await db.Dream.Include(dream => dream.Cloud).SingleAsync();
            db.UserClaims.RemoveRange(db.UserClaims
                .Where(claim => claim.UserId == admin.Id && claim.ClaimType == Constants.JOINED_CLOUD_CLAIM));
            var comment = new Comment { DreamID = dream.ID, AuthorID = admin.Id, Body = "Admin comment" };
            var reply = new Comment { DreamID = dream.ID, AuthorID = member.Id, Body = "Member reply", ParentComment = comment };
            db.Comment.AddRange(comment, reply);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var dreamPath = $"/{dream.Cloud.Slug}/dream/details/{dream.ID}";
            var commentsPath = $"/{dream.Cloud.Slug}/dream/comments/{dream.ID}";
            var deletePath = $"/{dream.Cloud.Slug}/comment/delete";

            using var regularClient = await LogInAsync(app, member.Email!);
            var regularPage = await regularClient.GetStringAsync(dreamPath);
            Assert.Contains($"data-comments-url=\"{commentsPath}\"", regularPage);
            Assert.DoesNotContain("Admin comment", regularPage);
            var regularComments = await regularClient.GetStringAsync(commentsPath);
            Assert.Equal([reply.ID], DeleteControlIds(regularComments, deletePath));
            using var forbidden = await DeleteAsync(regularClient, deletePath, regularComments, dream.ID, comment.ID);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal("Admin comment", await db.Comment.Where(c => c.ID == comment.ID).Select(c => c.Body).SingleAsync());

            using var adminClient = await LogInAsync(app, admin.Email!);
            var adminComments = await adminClient.GetStringAsync(commentsPath);
            Assert.Equal([comment.ID, reply.ID], DeleteControlIds(adminComments, deletePath));
            using var deleted = await DeleteAsync(adminClient, deletePath, adminComments, dream.ID, reply.ID);
            Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
            var storedReply = await db.Comment.SingleAsync(c => c.ID == reply.ID);
            Assert.Empty(storedReply.Body);
            Assert.Equal(admin.Id, storedReply.DeletedByUserId);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CommentAndReplyShareTheAccountLimitAcrossCloudsAndLogins()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);

            var member = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var dream = await db.Dream.Include(dream => dream.Cloud).SingleAsync();
            var otherCloud = new Cloud { Name = "Another Cloud", Slug = "another-cloud" };
            var otherDream = new Dream
            {
                Name = "Another dream",
                Status = DreamStatus.Active,
                Cloud = otherCloud,
                Dreamers = [new Dreamer { UserID = member.Id, IsMainDreamer = true }]
            };
            var existing = new Comment { DreamID = dream.ID, AuthorID = member.Id, Body = "Existing comment" };
            db.AddRange(otherDream, existing);
            await db.SaveChangesAsync();
            Assert.True((await users.AddClaimAsync(member, new Claim(Constants.JOINED_CLOUD_CLAIM, otherCloud.ID.ToString()))).Succeeded);

            var otherMember = new User
            {
                Email = "other@dreams.com", UserName = "other@dreams.com", Name = "Other member", EmailConfirmed = true
            };
            Assert.True((await users.CreateAsync(otherMember, "password1")).Succeeded);
            Assert.True((await users.AddClaimAsync(otherMember, new Claim(Constants.JOINED_CLOUD_CLAIM, dream.CloudID.ToString()))).Succeeded);

            var dreamPath = $"/{dream.Cloud.Slug}/dream/details/{dream.ID}";
            var commentsPath = $"/{dream.Cloud.Slug}/dream/comments/{dream.ID}";
            var commentPath = $"/{dream.Cloud.Slug}/comment";
            var otherDreamPath = $"/{otherCloud.Slug}/dream/details/{otherDream.ID}";
            var otherCommentsPath = $"/{otherCloud.Slug}/dream/comments/{otherDream.ID}";
            using var client = await LogInAsync(app, member.Email!);
            using var secondLogin = await LogInAsync(app, member.Email!);
            using var otherMemberClient = await LogInAsync(app, otherMember.Email!);
            var page = await client.GetStringAsync(dreamPath);
            var secondLoginPage = await secondLogin.GetStringAsync(otherDreamPath);
            var otherMemberPage = await otherMemberClient.GetStringAsync(dreamPath);

            await EditAndDeleteAsync(client, commentPath, page, dream.ID, existing.ID);
            using var posted = await SubmitAsync(client, Form(page, "commentForm"), "First accepted comment");
            Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
            var post = await db.Comment.SingleAsync(comment => comment.Body == "First accepted comment");
            Assert.Equal($"{dreamPath}#comment-{post.ID}", posted.Headers.Location?.OriginalString);

            var commentsPage = await client.GetStringAsync(commentsPath);
            var replyForm = Form(commentsPage, $"reply-form-{post.ID}");
            using var replied = await SubmitAsync(client, replyForm, "Second accepted reply");
            Assert.Equal(HttpStatusCode.Redirect, replied.StatusCode);
            var reply = await db.Comment.SingleAsync(comment => comment.Body == "Second accepted reply");
            Assert.Equal(post.ID, reply.ParentCommentID);

            commentsPage = await client.GetStringAsync(commentsPath);
            replyForm = Form(commentsPage, $"reply-form-{reply.ID}");
            const string replyDraft = "Reply <draft & text>\nSecond line";
            using var rejectedReply = await SubmitAsync(client, replyForm, replyDraft);
            Assert.Equal(HttpStatusCode.Redirect, rejectedReply.StatusCode);
            Assert.Equal($"{dreamPath}#comment-{reply.ID}", rejectedReply.Headers.Location?.OriginalString);
            AssertNoDraft(await client.GetStringAsync(otherDreamPath));
            AssertNoDraft(await client.GetStringAsync(otherCommentsPath));
            AssertNoDraft(await client.GetStringAsync(rejectedReply.Headers.Location));
            var returnedComments = await client.GetStringAsync(commentsPath);
            AssertDraft(Form(returnedComments, $"reply-form-{reply.ID}"), replyDraft);
            Assert.Contains($"id=\"reply-form-container-{reply.ID}\" data-comment-form-container>", returnedComments);
            Assert.DoesNotContain(RateLimitMessage, Form(returnedComments, $"reply-form-{post.ID}"));
            AssertNoDraft(await client.GetStringAsync(commentsPath));

            const string commentDraft = "Other Cloud <draft & text>\nSecond line";
            using var rejectedComment = await SubmitAsync(secondLogin, Form(secondLoginPage, "commentForm"), commentDraft);
            Assert.Equal(HttpStatusCode.Redirect, rejectedComment.StatusCode);
            Assert.Equal($"{otherDreamPath}#comments", rejectedComment.Headers.Location?.OriginalString);
            AssertNoDraft(await secondLogin.GetStringAsync(dreamPath));
            AssertDraft(Form(await secondLogin.GetStringAsync(rejectedComment.Headers.Location), "commentForm"), commentDraft);
            AssertNoDraft(await secondLogin.GetStringAsync(otherDreamPath));

            using var invalidToken = await SubmitAsync(client, replyForm, "Invalid token", token: "invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidToken.StatusCode);
            await EditAndDeleteAsync(client, commentPath, page, dream.ID, reply.ID);

            using var otherMemberPost = await SubmitAsync(otherMemberClient, Form(otherMemberPage, "commentForm"), "Independent post");
            Assert.Equal(HttpStatusCode.Redirect, otherMemberPost.StatusCode);
            Assert.True(await db.Comment.AnyAsync(comment => comment.AuthorID == otherMember.Id && comment.Body == "Independent post"));
            Assert.False(await db.Comment.AnyAsync(comment => comment.Body == replyDraft || comment.Body == commentDraft || comment.Body == "Invalid token"));
            Assert.True(await db.Comment.AnyAsync(comment => comment.ID == reply.ID && comment.EditedUtc != null && comment.DeletedUtc != null));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AdminPostingIsUnlimitedAndStillRequiresSignInAndMembership()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@dreams.com");
            var dream = await db.Dream.Include(dream => dream.Cloud).SingleAsync();
            var dreamPath = $"/{dream.Cloud.Slug}/dream/details/{dream.ID}";

            using var joinedAdmin = await LogInAsync(app, admin.Email!);
            var form = Form(await joinedAdmin.GetStringAsync(dreamPath), "commentForm");
            for (var i = 0; i < 3; i++)
            {
                using var posted = await SubmitAsync(joinedAdmin, form, $"Admin comment {i}");
                Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
            }
            Assert.Equal(3, await db.Comment.CountAsync(comment => comment.AuthorID == admin.Id));

            using var anonymous = CreateClient(app);
            using var challenged = await SubmitAsync(anonymous, form, "Anonymous comment");
            Assert.Equal(HttpStatusCode.Redirect, challenged.StatusCode);
            Assert.Equal("/Identity/Account/Login", challenged.Headers.Location?.AbsolutePath, ignoreCase: true);

            db.UserClaims.RemoveRange(db.UserClaims
                .Where(claim => claim.UserId == admin.Id && claim.ClaimType == Constants.JOINED_CLOUD_CLAIM));
            await db.SaveChangesAsync();
            using var nonmemberAdmin = await LogInAsync(app, admin.Email!);
            var token = AntiforgeryToken(await nonmemberAdmin.GetStringAsync(dreamPath));
            using var forbidden = await SubmitAsync(nonmemberAdmin, form, "Nonmember admin comment", token);
            Assert.Equal(HttpStatusCode.Redirect, forbidden.StatusCode);
            Assert.Equal("/Identity/Account/AccessDenied", forbidden.Headers.Location?.AbsolutePath, ignoreCase: true);
            Assert.Equal(3, await db.Comment.CountAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DetailsLazyLoadsCommentsAndCommentsEndpointEnforcesVisibilityAndCloudScope()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);

            var admin = await db.Users.SingleAsync(user => user.Email == "admin@dreams.com");
            var member = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var otherUser = await CreateCommentTestUserAsync(users, Constants.MemberRole, "other-member@dreams.com", "Other Member");
            var dream = await db.Dream.Include(d => d.Cloud).SingleAsync();
            Assert.True((await users.AddClaimAsync(otherUser, new Claim(Constants.JOINED_CLOUD_CLAIM, dream.CloudID.ToString()))).Succeeded);

            var otherCloud = new Cloud { Name = "Other Cloud", Slug = "other-cloud" };
            var draftDream = new Dream
            {
                CloudID = dream.CloudID,
                Name = "Draft Dream",
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = member.Id, IsMainDreamer = true }]
            };
            db.Cloud.Add(otherCloud);
            db.Dream.Add(draftDream);
            db.Comment.AddRange(
                new Comment { DreamID = dream.ID, AuthorID = member.Id, Body = "Active dream lazy comment" },
                new Comment { Dream = draftDream, AuthorID = member.Id, Body = "Draft dream secret comment" });
            await db.SaveChangesAsync();

            var activeDetailsPath = $"/{dream.Cloud.Slug}/dream/details/{dream.ID}";
            var activeCommentsPath = $"/{dream.Cloud.Slug}/dream/comments/{dream.ID}";
            var draftCommentsPath = $"/{dream.Cloud.Slug}/dream/comments/{draftDream.ID}";

            using var anonymous = CreateClient(app);
            var detailsHtml = await anonymous.GetStringAsync(activeDetailsPath);
            Assert.Contains("id=\"commentsContainer\"", detailsHtml);
            Assert.Contains($"data-comments-url=\"{activeCommentsPath}\"", detailsHtml);
            Assert.DoesNotContain("Active dream lazy comment", detailsHtml);

            var activeCommentsHtml = await anonymous.GetStringAsync(activeCommentsPath);
            Assert.Contains("Active dream lazy comment", activeCommentsHtml);

            using var anonDraftResp = await anonymous.GetAsync(draftCommentsPath);
            Assert.Equal(HttpStatusCode.Redirect, anonDraftResp.StatusCode);
            Assert.Equal("/Identity/Account/AccessDenied", anonDraftResp.Headers.Location?.AbsolutePath, ignoreCase: true);

            using var otherClient = await LogInAsync(app, otherUser.Email!);
            using var otherDraftResp = await otherClient.GetAsync(draftCommentsPath);
            Assert.Equal(HttpStatusCode.Redirect, otherDraftResp.StatusCode);
            Assert.Equal("/Identity/Account/AccessDenied", otherDraftResp.Headers.Location?.AbsolutePath, ignoreCase: true);

            using var dreamerClient = await LogInAsync(app, member.Email!);
            var dreamerDraftHtml = await dreamerClient.GetStringAsync(draftCommentsPath);
            Assert.Contains("Draft dream secret comment", dreamerDraftHtml);

            using var adminClient = await LogInAsync(app, admin.Email!);
            var adminDraftHtml = await adminClient.GetStringAsync(draftCommentsPath);
            Assert.Contains("Draft dream secret comment", adminDraftHtml);

            using var wrongCloudResp = await anonymous.GetAsync($"/{otherCloud.Slug}/dream/comments/{dream.ID}");
            Assert.Equal(HttpStatusCode.NotFound, wrongCloudResp.StatusCode);

            using var missingDreamResp = await anonymous.GetAsync($"/{dream.Cloud.Slug}/dream/comments/999999");
            Assert.Equal(HttpStatusCode.NotFound, missingDreamResp.StatusCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PostAndReplyRejectNonDreamerMemberOnDraftAndHiddenDreams()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);

            var member = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var draftOutsider = await CreateCommentTestUserAsync(users, Constants.MemberRole, "draft-outsider@dreams.com", "Draft Outsider");
            var hiddenOutsider = await CreateCommentTestUserAsync(users, Constants.MemberRole, "hidden-outsider@dreams.com", "Hidden Outsider");
            var activeDream = await db.Dream.Include(d => d.Cloud).SingleAsync();
            Assert.True((await users.AddClaimAsync(draftOutsider, new Claim(Constants.JOINED_CLOUD_CLAIM, activeDream.CloudID.ToString()))).Succeeded);
            Assert.True((await users.AddClaimAsync(hiddenOutsider, new Claim(Constants.JOINED_CLOUD_CLAIM, activeDream.CloudID.ToString()))).Succeeded);

            var draftDream = new Dream
            {
                CloudID = activeDream.CloudID,
                Name = "Private Draft Dream",
                Status = DreamStatus.Draft,
                Dreamers = [new Dreamer { UserID = member.Id, IsMainDreamer = true }]
            };
            var hiddenDream = new Dream
            {
                CloudID = activeDream.CloudID,
                Name = "Private Hidden Dream",
                Status = DreamStatus.Hidden,
                Dreamers = [new Dreamer { UserID = member.Id, IsMainDreamer = true }]
            };
            var draftComment = new Comment { Dream = draftDream, AuthorID = member.Id, Body = "Draft seed comment" };
            var hiddenComment = new Comment { Dream = hiddenDream, AuthorID = member.Id, Body = "Hidden seed comment" };
            db.AddRange(draftDream, hiddenDream, draftComment, hiddenComment);
            await db.SaveChangesAsync();

            foreach (var (email, dreamId, parentId) in new[]
            {
                (draftOutsider.Email!, draftDream.ID, draftComment.ID),
                (hiddenOutsider.Email!, hiddenDream.ID, hiddenComment.ID)
            })
            {
                using var outsiderClient = await LogInAsync(app, email);
                var token = AntiforgeryToken(await outsiderClient.GetStringAsync($"/{activeDream.Cloud.Slug}/dream/details/{activeDream.ID}"));

                using var postResp = await outsiderClient.PostAsync(
                    $"/{activeDream.Cloud.Slug}/comment/postcomment?dreamId={dreamId}",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["Body"] = "Unauthorized IDOR post",
                        ["__RequestVerificationToken"] = token
                    }));
                Assert.Equal(HttpStatusCode.Redirect, postResp.StatusCode);
                Assert.True(postResp.Headers.Location?.IsAbsoluteUri == true, $"Expected AccessDenied redirect, got '{postResp.Headers.Location}'.");
                Assert.Equal("/Identity/Account/AccessDenied", postResp.Headers.Location!.AbsolutePath, ignoreCase: true);

                using var replyResp = await outsiderClient.PostAsync(
                    $"/{activeDream.Cloud.Slug}/comment/replytocomment?dreamId={dreamId}&parentCommentId={parentId}",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["Body"] = "Unauthorized IDOR reply",
                        ["__RequestVerificationToken"] = token
                    }));
                Assert.Equal(HttpStatusCode.Redirect, replyResp.StatusCode);
                Assert.True(replyResp.Headers.Location?.IsAbsoluteUri == true, $"Expected AccessDenied redirect, got '{replyResp.Headers.Location}'.");
                Assert.Equal("/Identity/Account/AccessDenied", replyResp.Headers.Location!.AbsolutePath, ignoreCase: true);
            }

            Assert.Equal(2, await db.Comment.CountAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PostAndReplyRejectCrossCloudDreamId()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);

            var member = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var activeDream = await db.Dream.Include(d => d.Cloud).SingleAsync();
            var otherCloud = new Cloud { Name = "Other Cloud", Slug = "other-cloud" };
            var existingComment = new Comment { DreamID = activeDream.ID, AuthorID = member.Id, Body = "Seed comment" };
            db.Cloud.Add(otherCloud);
            db.Comment.Add(existingComment);
            await db.SaveChangesAsync();
            Assert.True((await users.AddClaimAsync(member, new Claim(Constants.JOINED_CLOUD_CLAIM, otherCloud.ID.ToString()))).Succeeded);

            using var memberClient = await LogInAsync(app, member.Email!);
            var token = AntiforgeryToken(await memberClient.GetStringAsync($"/{activeDream.Cloud.Slug}/dream/details/{activeDream.ID}"));

            using var crossCloudPost = await memberClient.PostAsync(
                $"/{otherCloud.Slug}/comment/postcomment?dreamId={activeDream.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Cross-cloud post",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.NotFound, crossCloudPost.StatusCode);

            using var crossCloudReply = await memberClient.PostAsync(
                $"/{otherCloud.Slug}/comment/replytocomment?dreamId={activeDream.ID}&parentCommentId={existingComment.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Cross-cloud reply",
                    ["__RequestVerificationToken"] = token
                }));
            Assert.Equal(HttpStatusCode.NotFound, crossCloudReply.StatusCode);

            Assert.Equal(1, await db.Comment.CountAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PostAndReplyAllowMainDreamerCoDreamerAndMemberAdminOnDraftAndHiddenDreams()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-comment-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<CommentController>();
            await using var app = WithIsolatedStorage(factory, directory);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            await db.Database.EnsureCreatedAsync();
            await SeedCommentTestDataAsync(scope.ServiceProvider);

            var admin = await db.Users.SingleAsync(user => user.Email == "admin@dreams.com");
            var mainDreamer = await db.Users.SingleAsync(user => user.Email == "user@dreams.com");
            var coDreamer = await CreateCommentTestUserAsync(users, Constants.MemberRole, "codreamer@dreams.com", "Co-dreamer");
            var activeDream = await db.Dream.Include(d => d.Cloud).SingleAsync();
            Assert.True((await users.AddClaimAsync(coDreamer, new Claim(Constants.JOINED_CLOUD_CLAIM, activeDream.CloudID.ToString()))).Succeeded);

            var draftDream = new Dream
            {
                CloudID = activeDream.CloudID,
                Name = "Draft Dream",
                Status = DreamStatus.Draft,
                Dreamers =
                [
                    new Dreamer { UserID = mainDreamer.Id, IsMainDreamer = true },
                    new Dreamer { UserID = coDreamer.Id, IsMainDreamer = false }
                ]
            };
            var hiddenDream = new Dream
            {
                CloudID = activeDream.CloudID,
                Name = "Hidden Dream",
                Status = DreamStatus.Hidden,
                Dreamers =
                [
                    new Dreamer { UserID = mainDreamer.Id, IsMainDreamer = true },
                    new Dreamer { UserID = coDreamer.Id, IsMainDreamer = false }
                ]
            };
            db.Dream.AddRange(draftDream, hiddenDream);
            await db.SaveChangesAsync();

            var slug = activeDream.Cloud.Slug;
            using var mainClient = await LogInAsync(app, mainDreamer.Email!);
            using var coClient = await LogInAsync(app, coDreamer.Email!);
            using var adminClient = await LogInAsync(app, admin.Email!);

            var mainToken = AntiforgeryToken(await mainClient.GetStringAsync($"/{slug}/dream/details/{draftDream.ID}"));
            var coToken = AntiforgeryToken(await coClient.GetStringAsync($"/{slug}/dream/details/{hiddenDream.ID}"));
            var adminToken = AntiforgeryToken(await adminClient.GetStringAsync($"/{slug}/dream/details/{draftDream.ID}"));

            // Main dreamer posts on Draft; Co-dreamer posts on Hidden.
            using var mainDraftPost = await mainClient.PostAsync(
                $"/{slug}/comment/postcomment?dreamId={draftDream.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Main dreamer draft post",
                    ["__RequestVerificationToken"] = mainToken
                }));
            Assert.Equal(HttpStatusCode.Redirect, mainDraftPost.StatusCode);
            var draftParent = await db.Comment.SingleAsync(c => c.Body == "Main dreamer draft post");
            Assert.Equal($"/{slug}/dream/details/{draftDream.ID}#comment-{draftParent.ID}", mainDraftPost.Headers.Location?.OriginalString);

            using var coHiddenPost = await coClient.PostAsync(
                $"/{slug}/comment/postcomment?dreamId={hiddenDream.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Co-dreamer hidden post",
                    ["__RequestVerificationToken"] = coToken
                }));
            Assert.Equal(HttpStatusCode.Redirect, coHiddenPost.StatusCode);
            var hiddenParent = await db.Comment.SingleAsync(c => c.Body == "Co-dreamer hidden post");
            Assert.Equal($"/{slug}/dream/details/{hiddenDream.ID}#comment-{hiddenParent.ID}", coHiddenPost.Headers.Location?.OriginalString);

            // Co-dreamer replies on Draft; Main dreamer replies on Hidden.
            using var coDraftReply = await coClient.PostAsync(
                $"/{slug}/comment/replytocomment?dreamId={draftDream.ID}&parentCommentId={draftParent.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Co-dreamer draft reply",
                    ["__RequestVerificationToken"] = coToken
                }));
            Assert.Equal(HttpStatusCode.Redirect, coDraftReply.StatusCode);

            using var mainHiddenReply = await mainClient.PostAsync(
                $"/{slug}/comment/replytocomment?dreamId={hiddenDream.ID}&parentCommentId={hiddenParent.ID}",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Body"] = "Main dreamer hidden reply",
                    ["__RequestVerificationToken"] = mainToken
                }));
            Assert.Equal(HttpStatusCode.Redirect, mainHiddenReply.StatusCode);

            // Cloud-member Admin posts and replies on both Draft and Hidden dreams.
            foreach (var (dreamId, parentId, label) in new[]
            {
                (draftDream.ID, draftParent.ID, "draft"),
                (hiddenDream.ID, hiddenParent.ID, "hidden")
            })
            {
                using var adminPost = await adminClient.PostAsync(
                    $"/{slug}/comment/postcomment?dreamId={dreamId}",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["Body"] = $"Admin {label} post",
                        ["__RequestVerificationToken"] = adminToken
                    }));
                Assert.Equal(HttpStatusCode.Redirect, adminPost.StatusCode);

                using var adminReply = await adminClient.PostAsync(
                    $"/{slug}/comment/replytocomment?dreamId={dreamId}&parentCommentId={parentId}",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["Body"] = $"Admin {label} reply",
                        ["__RequestVerificationToken"] = adminToken
                    }));
                Assert.Equal(HttpStatusCode.Redirect, adminReply.StatusCode);
            }

            Assert.Equal(8, await db.Comment.CountAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task SeedCommentTestDataAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

        foreach (var roleName in new[] { Constants.AdminRole, Constants.MemberRole })
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole(roleName));
            Assert.True(roleResult.Succeeded, string.Join("; ", roleResult.Errors.Select(error => error.Description)));
        }

        var admin = await CreateCommentTestUserAsync(userManager, roleName: Constants.AdminRole,
            email: "admin@dreams.com", name: "Admin User");
        var member = await CreateCommentTestUserAsync(userManager, roleName: Constants.MemberRole,
            email: "user@dreams.com", name: "Test User");

        var tag = new Tag { Title = "test tag 1" };
        var descriptionField = new DreamApplicationField
        {
            Title = "Description",
            MaxCharacters = 10000,
            DisplayOrder = 0
        };
        var cloud = new Cloud
        {
            Name = "test",
            Slug = "test",
            TotalFundsAvailable = 1000m,
            DreamApplicationFields = [descriptionField],
            Tags = [tag]
        };
        db.Cloud.Add(cloud);
        await db.SaveChangesAsync();

        var dream = new Dream
        {
            CloudID = cloud.ID,
            Name = "Test Dream",
            Status = DreamStatus.Active,
            Tags = [tag],
            ApplicationAnswers =
            [
                new DreamApplicationAnswer
                {
                    FieldID = descriptionField.ID,
                    Value = "This is a test dream used for comment request tests."
                }
            ],
            Dreamers = [new Dreamer { UserID = member.Id, IsMainDreamer = true }]
        };
        db.Dream.Add(dream);
        await db.SaveChangesAsync();

        foreach (var user in new[] { admin, member })
        {
            var claimResult = await userManager.AddClaimAsync(
                user, new Claim(Constants.JOINED_CLOUD_CLAIM, cloud.ID.ToString()));
            Assert.True(claimResult.Succeeded, string.Join("; ", claimResult.Errors.Select(error => error.Description)));
        }

        db.Wallet.AddRange(
            new Wallet { UserID = admin.Id, CloudID = cloud.ID },
            new Wallet { UserID = member.Id, CloudID = cloud.ID });
        await db.SaveChangesAsync();
    }

    private static async Task<User> CreateCommentTestUserAsync(
        UserManager<User> userManager, string roleName, string email, string name)
    {
        var user = new User
        {
            UserName = email,
            Email = email,
            Name = name,
            EmailConfirmed = true
        };
        var createResult = await userManager.CreateAsync(user, "password1");
        Assert.True(createResult.Succeeded, string.Join("; ", createResult.Errors.Select(error => error.Description)));

        var roleResult = await userManager.AddToRoleAsync(user, roleName);
        Assert.True(roleResult.Succeeded, string.Join("; ", roleResult.Errors.Select(error => error.Description)));
        return user;
    }

    private static WebApplicationFactory<CommentController> WithIsolatedStorage(
        WebApplicationFactory<CommentController> factory, DirectoryInfo directory) => factory.WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(directory.FullName, "dreams.db")};Pooling=False"));
        });
    });

    private static HttpClient CreateClient(WebApplicationFactory<CommentController> app) => app.CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task<HttpClient> LogInAsync(WebApplicationFactory<CommentController> app, string email)
    {
        var client = CreateClient(app);
        const string path = "/Identity/Account/Login";
        var page = await client.GetStringAsync(path);
        using var login = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = "password1",
            ["__RequestVerificationToken"] = AntiforgeryToken(page)
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private static async Task EditAndDeleteAsync(HttpClient client, string commentPath, string page, int dreamId, int commentId)
    {
        using var edited = await client.PostAsync($"{commentPath}/edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["dreamId"] = dreamId.ToString(),
            ["commentId"] = commentId.ToString(),
            ["Body"] = "Edited comment",
            ["__RequestVerificationToken"] = AntiforgeryToken(page)
        }));
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        using var deleted = await DeleteAsync(client, $"{commentPath}/delete", page, dreamId, commentId);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, string form, string body, string? token = null)
    {
        var action = Regex.Match(form, """\baction="([^"]+)\x22""");
        Assert.True(action.Success, "Expected a form action.");
        return client.PostAsync(WebUtility.HtmlDecode(action.Groups[1].Value), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Body"] = body,
            ["__RequestVerificationToken"] = token ?? AntiforgeryToken(form)
        }));
    }

    private static string Form(string page, string id)
    {
        var form = Regex.Match(page, $$"""<form\b[^>]*\bid="{{Regex.Escape(id)}}"[^>]*>.*?</form>""", RegexOptions.Singleline);
        Assert.True(form.Success, $"Expected form {id}.");
        return form.Value;
    }

    private static void AssertDraft(string form, string draft)
    {
        Assert.Contains(RateLimitMessage, form);
        Assert.Contains("&lt;draft &amp; text&gt;", form);
        var textarea = Regex.Match(form, """<textarea\b[^>]*>(.*?)</textarea>""", RegexOptions.Singleline);
        Assert.True(textarea.Success, "Expected a draft textarea.");
        Assert.Equal(draft, WebUtility.HtmlDecode(textarea.Groups[1].Value).TrimStart('\r', '\n'));
    }

    private static void AssertNoDraft(string page)
    {
        Assert.DoesNotContain(RateLimitMessage, page);
        Assert.DoesNotContain("&lt;draft &amp; text&gt;", page);
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, string path, string page, int dreamId, int commentId) =>
        client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["dreamId"] = dreamId.ToString(),
            ["commentId"] = commentId.ToString(),
            ["__RequestVerificationToken"] = AntiforgeryToken(page)
        }));

    private static string AntiforgeryToken(string page)
    {
        var input = Regex.Match(page, """name="__RequestVerificationToken"[^>]*value="([^"]+)\x22""");
        Assert.True(input.Success, "Expected an antiforgery token in the page.");
        return WebUtility.HtmlDecode(input.Groups[1].Value);
    }

    private static int[] DeleteControlIds(string page, string path) =>
        Regex.Matches(page, $$"""<form\b[^>]*\baction="{{Regex.Escape(path)}}(?:[/?][^"]*)?"[^>]*>(?:(?!</form>).)*?name="commentId"\s+value="(\d+)\x22""",
                RegexOptions.Singleline)
            .Select(form => int.Parse(form.Groups[1].Value))
            .ToArray();
}
