using System.Data.Common;
using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Authorization.Dream;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Mappers;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Ganss.Xss;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class CommentServiceTests
{
    [Fact]
    public async Task PostRejectsUserWhoHasNotJoinedTheDreamCloud()
    {
        await using var database = await TestDatabase.Create(isMember: false);
        var service = CreateService(database);

        var result = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "A thought");

        Assert.Equal(CommentServiceStatus.NotMember, result.Status);
        Assert.Empty(await database.Context.Comment.ToListAsync());
    }

    [Fact]
    public async Task ReplyFlattensRepliesUnderTheTopLevelComment()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var topLevel = await service.Post(database.DreamId, database.UserId, user, "Top level");
        var firstReply = await service.Reply(
            database.DreamId,
            topLevel.CommentId!.Value,
            database.UserId,
            user,
            "First reply");

        var secondReply = await service.Reply(
            database.DreamId,
            firstReply.CommentId!.Value,
            database.UserId,
            user,
            "Reply to reply");
        var comments = await database.Context.Comment
            .OrderBy(comment => comment.ID)
            .ToListAsync();

        Assert.Equal(CommentServiceStatus.Success, secondReply.Status);
        Assert.Equal(topLevel.CommentId, comments[0].ID);
        Assert.Null(comments[0].ParentCommentID);
        Assert.Equal(topLevel.CommentId, comments[1].ParentCommentID);
        Assert.Equal(topLevel.CommentId, comments[2].ParentCommentID);
    }

    [Fact]
    public async Task ReplyRejectsParentFromAnotherDream()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var otherDream = new Dream
        {
            Name = "Other dream",
            Status = DreamStatus.Active,
            CloudID = database.CloudId,
            Dreamers = [new Dreamer { UserID = database.DreamerId, IsMainDreamer = true }]
        };
        database.Context.Dream.Add(otherDream);
        await database.Context.SaveChangesAsync();

        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var parent = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var result = await service.Reply(
            otherDream.ID,
            parent.CommentId!.Value,
            database.UserId,
            user,
            "Invalid reply");

        Assert.Equal(CommentServiceStatus.InvalidParent, result.Status);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    [Fact]
    public async Task ReplyRejectsNonMember()
    {
        await using var database = await TestDatabase.Create(isMember: false);
        var parent = new Comment
        {
            DreamID = database.DreamId,
            AuthorID = database.UserId,
            Body = "Parent",
            CreatedAtUtc = database.AppTime.UtcNow
        };
        database.Context.Comment.Add(parent);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database);

        var result = await service.Reply(
            database.DreamId,
            parent.ID,
            database.UserId,
            CreatePrincipal(database.UserId),
            "Reply");

        Assert.Equal(CommentServiceStatus.NotMember, result.Status);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public async Task PostRejectsInvalidBodies(string? body)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);

        var result = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), body);

        Assert.Equal(CommentServiceStatus.InvalidBody, result.Status);
        Assert.Empty(await database.Context.Comment.ToListAsync());
    }

    [Fact]
    public async Task PostRejectsBodiesLongerThan1000Characters()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);

        var result = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), new string('x', 1001));

        Assert.Equal(CommentServiceStatus.InvalidBody, result.Status);
        Assert.Empty(await database.Context.Comment.ToListAsync());
    }

    [Fact]
    public async Task PostSavesTrimmedBodyWithUtcTimestamp()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);

        var result = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "  A thought  ");
        var comment = await database.Context.Comment.SingleAsync();

        Assert.Equal(CommentServiceStatus.Success, result.Status);
        Assert.Equal(result.CommentId, comment.ID);
        Assert.Equal(database.DreamId, comment.DreamID);
        Assert.Equal(database.UserId, comment.AuthorID);
        Assert.Equal("A thought", comment.Body);
        Assert.Equal(database.AppTime.UtcNow, comment.CreatedAtUtc);
    }

    [Fact]
    public async Task EditUpdatesOwnCommentAndSetsEditedTimestamp()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");
        database.AppTime.Advance(TimeSpan.FromMinutes(1));

        var result = await service.Edit(
            database.DreamId,
            posted.CommentId!.Value,
            database.UserId,
            "  Corrected comment  ");
        var comment = await database.Context.Comment.SingleAsync();
        var viewModel = Assert.Single(await service.GetForDream(database.DreamId));

        Assert.Equal(CommentServiceStatus.Success, result.Status);
        Assert.Equal("Corrected comment", comment.Body);
        Assert.Equal(database.AppTime.UtcNow, comment.EditedUtc);
        Assert.Equal(database.AppTime.UtcNow, viewModel.EditedAt);
    }

    [Fact]
    public async Task EditAllowsAuthorToEditAReply()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var parent = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var reply = await service.Reply(
            database.DreamId,
            parent.CommentId!.Value,
            database.UserId,
            user,
            "Original reply");

        var result = await service.Edit(
            database.DreamId,
            reply.CommentId!.Value,
            database.UserId,
            "Edited reply");

        Assert.Equal(CommentServiceStatus.Success, result.Status);
        Assert.Equal("Edited reply", await database.Context.Comment
            .Where(comment => comment.ID == reply.CommentId)
            .Select(comment => comment.Body)
            .SingleAsync());
    }

    [Fact]
    public async Task EditRejectsAnotherAuthor()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");
        var otherUserId = await database.AddUserAsync("other-member-id", "Other member", isMember: true);

        var result = await service.Edit(
            database.DreamId,
            posted.CommentId!.Value,
            otherUserId,
            "Changed by someone else");
        var comment = await database.Context.Comment.SingleAsync();

        Assert.Equal(CommentServiceStatus.NotAuthor, result.Status);
        Assert.Equal("Original", comment.Body);
        Assert.Null(comment.EditedUtc);
    }

    [Fact]
    public async Task EditRejectsFormerMemberButCommentRemainsVisible()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");
        var membershipClaim = await database.Context.UserClaims.SingleAsync(claim =>
            claim.UserId == database.UserId &&
            claim.ClaimType == Constants.JOINED_CLOUD_CLAIM);
        database.Context.UserClaims.Remove(membershipClaim);
        await database.Context.SaveChangesAsync();

        var result = await service.Edit(
            database.DreamId,
            posted.CommentId!.Value,
            database.UserId,
            "Changed after leaving");
        var visibleComment = Assert.Single(await service.GetForDream(database.DreamId));

        Assert.Equal(CommentServiceStatus.NotMember, result.Status);
        Assert.Equal("Original", visibleComment.Body);
        Assert.Null(visibleComment.EditedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public async Task EditRejectsEmptyBodies(string? body)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");

        var result = await service.Edit(
            database.DreamId,
            posted.CommentId!.Value,
            database.UserId,
            body);

        Assert.Equal(CommentServiceStatus.InvalidBody, result.Status);
        Assert.Equal("Original", await database.Context.Comment
            .Where(comment => comment.ID == posted.CommentId)
            .Select(comment => comment.Body)
            .SingleAsync());
    }

    [Fact]
    public async Task EditRejectsBodiesLongerThan1000Characters()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");

        var result = await service.Edit(
            database.DreamId,
            posted.CommentId!.Value,
            database.UserId,
            new string('x', 1001));

        Assert.Equal(CommentServiceStatus.InvalidBody, result.Status);
        Assert.Equal("Original", await database.Context.Comment
            .Where(comment => comment.ID == posted.CommentId)
            .Select(comment => comment.Body)
            .SingleAsync());
    }

    [Fact]
    public async Task DeleteClearsBodyAndPreservesOriginalDeletionMetadataOnRetry()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Private text");
        var commentId = posted.CommentId!.Value;
        var deletedAt = database.AppTime.UtcNow;

        var result = await service.Delete(database.CloudId, database.DreamId, commentId, database.UserId, isAdmin: false);
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        var repeated = await service.Delete(database.CloudId, database.DreamId, commentId, database.UserId, isAdmin: false);

        Assert.Equal(CommentServiceStatus.Success, result.Status);
        Assert.Equal(CommentServiceStatus.Success, repeated.Status);
        var comment = await database.Context.Comment.AsNoTracking().SingleAsync();
        Assert.Equal(commentId, comment.ID);
        Assert.Empty(comment.Body);
        Assert.Equal(deletedAt, comment.DeletedUtc);
        Assert.Equal(database.UserId, comment.DeletedByUserId);
        var deletionAudit = await database.Context.AuditLog.SingleAsync(entry =>
            entry.EntityType == "Comment" && entry.EntityID == commentId && entry.Action == "Deleted");
        Assert.DoesNotContain("Private text", deletionAudit.Changes);
        var creationAudit = await database.Context.AuditLog.SingleAsync(entry =>
            entry.EntityType == "Comment" && entry.EntityID == commentId && entry.Action == "Created");
        Assert.Contains("Private text", creationAudit.Changes);
        Assert.Empty(await service.GetForDream(database.DreamId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdminCanDeleteAnotherUsersCommentWithoutCloudMembership(bool deleteReply)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var parent = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var target = deleteReply
            ? await service.Reply(database.DreamId, parent.CommentId!.Value, database.UserId, user, "Reply")
            : parent;
        var commentId = target.CommentId!.Value;
        var adminId = await database.AddUserAsync("admin-id", "Admin", isMember: false);
        var deletedAt = database.AppTime.UtcNow;

        var wrongCloud = await service.Delete(database.CloudId + 1, database.DreamId, commentId, adminId, isAdmin: true);
        var wrongDream = await service.Delete(database.CloudId, database.DreamId + 1, commentId, adminId, isAdmin: true);
        Assert.Equal(CommentServiceStatus.CommentNotFound, wrongCloud.Status);
        Assert.Equal(CommentServiceStatus.CommentNotFound, wrongDream.Status);
        Assert.Null(await database.Context.Comment.Where(comment => comment.ID == commentId)
            .Select(comment => comment.DeletedUtc).SingleAsync());

        var deletion = await service.Delete(database.CloudId, database.DreamId, commentId, adminId, isAdmin: true);
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        var otherAdminId = await database.AddUserAsync("second-admin-id", "Other admin", isMember: false);
        var retry = await service.Delete(database.CloudId, database.DreamId, commentId, otherAdminId, isAdmin: true);

        Assert.Equal(CommentServiceStatus.Success, deletion.Status);
        Assert.Equal(CommentServiceStatus.Success, retry.Status);
        var comment = await database.Context.Comment.AsNoTracking().SingleAsync(comment => comment.ID == commentId);
        Assert.Empty(comment.Body);
        Assert.Equal(deletedAt, comment.DeletedUtc);
        Assert.Equal(adminId, comment.DeletedByUserId);
        Assert.Single(await database.Context.AuditLog.Where(entry =>
            entry.EntityType == "Comment" && entry.EntityID == commentId && entry.Action == "Deleted").ToListAsync());
    }

    [Fact]
    public async Task DeleteAllowsFormerCloudMemberToDeleteOwnReply()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var posted = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var reply = await service.Reply(database.DreamId, posted.CommentId!.Value, database.UserId, user, "Reply");
        database.Context.UserClaims.Remove(await database.Context.UserClaims.SingleAsync());
        await database.Context.SaveChangesAsync();

        var result = await service.Delete(database.CloudId, database.DreamId, reply.CommentId!.Value, database.UserId, isAdmin: false);

        Assert.Equal(CommentServiceStatus.Success, result.Status);
        var parent = Assert.Single(await service.GetForDream(database.DreamId));
        Assert.Empty(parent.Replies);
    }

    [Fact]
    public async Task DeleteRejectsAnotherAuthorAndMismatchedDreamOrCloud()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");
        var otherUser = await database.AddUserAsync("other-id", "Other", isMember: true);
        var commentId = posted.CommentId!.Value;

        var otherAuthor = await service.Delete(database.CloudId, database.DreamId, commentId, otherUser, isAdmin: false);
        var wrongDream = await service.Delete(database.CloudId, database.DreamId + 1, commentId, database.UserId, isAdmin: false);

        var wrongCloud = await service.Delete(database.CloudId + 1, database.DreamId, commentId, database.UserId, isAdmin: false);

        Assert.Equal(CommentServiceStatus.CommentNotFound, wrongCloud.Status);
        Assert.Equal(CommentServiceStatus.NotAuthor, otherAuthor.Status);
        Assert.Equal(CommentServiceStatus.CommentNotFound, wrongDream.Status);
        var comment = await database.Context.Comment.AsNoTracking().SingleAsync();
        Assert.Equal("Original", comment.Body);
        Assert.Null(comment.DeletedUtc);
        Assert.Null(comment.DeletedByUserId);
    }

    [Fact]
    public async Task DeletedParentKeepsVisibleRepliesAndRejectsEditsAndNewReplies()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var posted = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var commentId = posted.CommentId!.Value;
        var replyAuthor = await database.AddUserAsync("reply-author", "Reply author", isMember: true);
        var reply = await service.Reply(database.DreamId, commentId, replyAuthor, CreatePrincipal(replyAuthor), "Visible reply");
        var replyId = reply.CommentId!.Value;
        var deletedReply = await service.Reply(database.DreamId, commentId, database.UserId, user, "Hidden reply");
        await service.Delete(database.CloudId, database.DreamId, deletedReply.CommentId!.Value, database.UserId, isAdmin: false);
        await service.Delete(database.CloudId, database.DreamId, commentId, database.UserId, isAdmin: false);

        var parent = Assert.Single(await service.GetForDream(database.DreamId));
        Assert.True(parent.IsDeleted);
        Assert.Empty(parent.Body);
        Assert.False(parent.IsReplyAllowed);
        var visibleReply = Assert.Single(parent.Replies);
        Assert.Equal(replyId, visibleReply.Id);
        Assert.False(visibleReply.IsReplyAllowed);

        var edit = await service.Edit(database.DreamId, commentId, database.UserId, "Restore");
        var replyToDeleted = await service.Reply(database.DreamId, commentId, database.UserId, user, "New reply");
        var replyThroughChild = await service.Reply(database.DreamId, replyId, database.UserId, user, "New reply");
        Assert.Equal(CommentServiceStatus.CommentDeleted, edit.Status);
        Assert.Equal(CommentServiceStatus.CommentDeleted, replyToDeleted.Status);
        Assert.Equal(CommentServiceStatus.CommentDeleted, replyThroughChild.Status);
        Assert.Equal(3, await database.Context.Comment.CountAsync());

        await service.Delete(database.CloudId, database.DreamId, replyId, replyAuthor, isAdmin: false);
        Assert.Empty(await service.GetForDream(database.DreamId));
    }

    [Fact]
    public async Task DeletedReplyRejectsEditsAndRepliesWhileItsParentRemainsOpen()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var parent = await service.Post(database.DreamId, database.UserId, user, "Parent");
        var parentId = parent.CommentId!.Value;
        var reply = await service.Reply(database.DreamId, parentId, database.UserId, user, "Reply to delete");
        var replyId = reply.CommentId!.Value;
        Assert.Equal(CommentServiceStatus.Success,
            (await service.Delete(database.CloudId, database.DreamId, replyId, database.UserId, isAdmin: false)).Status);

        var edit = await service.Edit(database.DreamId, replyId, database.UserId, "Restore");
        var replyToDeleted = await service.Reply(database.DreamId, replyId, database.UserId, user, "Invalid reply");
        var replyToParent = await service.Reply(database.DreamId, parentId, database.UserId, user, "New reply");

        Assert.Equal(CommentServiceStatus.CommentDeleted, edit.Status);
        Assert.Equal(CommentServiceStatus.CommentDeleted, replyToDeleted.Status);
        Assert.Equal(CommentServiceStatus.Success, replyToParent.Status);
        var visibleParent = Assert.Single(await service.GetForDream(database.DreamId));
        Assert.True(visibleParent.IsReplyAllowed);
        var visibleReply = Assert.Single(visibleParent.Replies);
        Assert.Equal(replyToParent.CommentId, visibleReply.Id);
        Assert.True(visibleReply.IsReplyAllowed);
    }

    [Fact]
    public async Task DeleteStillRejectsNonAuthorAfterCommentHasBeenDeleted()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var posted = await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "Original");
        var commentId = posted.CommentId!.Value;
        var otherUser = await database.AddUserAsync("other-id", "Other", isMember: true);
        Assert.Equal(CommentServiceStatus.Success,
            (await service.Delete(database.CloudId, database.DreamId, commentId, database.UserId, isAdmin: false)).Status);

        var result = await service.Delete(database.CloudId, database.DreamId, commentId, otherUser, isAdmin: false);

        Assert.Equal(CommentServiceStatus.NotAuthor, result.Status);
        var comment = await database.Context.Comment.AsNoTracking().SingleAsync();
        Assert.Equal(database.UserId, comment.DeletedByUserId);
    }

    [Fact]
    public async Task GetForDreamLoadsCommentsInOneQuery()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "A thought");
        database.QueryCounter.Reset();

        var comments = await service.GetForDream(database.DreamId);

        Assert.Equal(1, database.QueryCounter.ReaderQueries);
        Assert.Equal("Member", Assert.Single(comments).AuthorName);
    }

    [Fact]
    public async Task GetForDreamGroupsRepliesUnderTheirParentsInOldestFirstOrder()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        var user = CreatePrincipal(database.UserId);
        var firstTopLevel = await service.Post(database.DreamId, database.UserId, user, "First top-level");
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        var secondTopLevel = await service.Post(database.DreamId, database.UserId, user, "Second top-level");
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        await service.Reply(database.DreamId, firstTopLevel.CommentId!.Value, database.UserId, user, "First reply");
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        await service.Reply(database.DreamId, secondTopLevel.CommentId!.Value, database.UserId, user, "Other parent reply");
        database.AppTime.Advance(TimeSpan.FromMinutes(1));
        await service.Reply(database.DreamId, firstTopLevel.CommentId.Value, database.UserId, user, "Second reply");
        database.QueryCounter.Reset();

        var comments = await service.GetForDream(database.DreamId);

        Assert.Equal(1, database.QueryCounter.ReaderQueries);
        Assert.Equal(["First top-level", "Second top-level"], comments.Select(comment => comment.Body));
        Assert.Equal(["First reply", "Second reply"], comments[0].Replies.Select(reply => reply.Body));
        Assert.Equal("Other parent reply", Assert.Single(comments[1].Replies).Body);
    }

    [Fact]
    public async Task GetForDreamKeepsCommentsAndUsesDeletedUserLabelWhenAuthorIsRemoved()
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var service = CreateService(database);
        await service.Post(database.DreamId, database.UserId, CreatePrincipal(database.UserId), "A thought");

        var author = await database.Context.Users.SingleAsync(user => user.Id == database.UserId);
        database.Context.Users.Remove(author);
        await database.Context.SaveChangesAsync();

        var comments = await service.GetForDream(database.DreamId);

        Assert.Equal("[deleted user]", Assert.Single(comments).AuthorName);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    [Theory]
    [InlineData(DreamStatus.Draft)]
    [InlineData(DreamStatus.Hidden)]
    public async Task PostAndReplyRejectNonDreamerMemberOnPrivateDreams(DreamStatus status)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var privateDream = new Dream
        {
            Name = $"{status} dream",
            Status = status,
            CloudID = database.CloudId,
            Dreamers = [new Dreamer { UserID = database.DreamerId, IsMainDreamer = true }]
        };
        var seedComment = new Comment
        {
            Dream = privateDream,
            AuthorID = database.DreamerId,
            Body = "Seed",
            CreatedAtUtc = database.AppTime.UtcNow
        };
        database.Context.AddRange(privateDream, seedComment);
        await database.Context.SaveChangesAsync();

        var service = CreateService(database);
        var nonDreamer = CreatePrincipal(database.UserId);

        var postResult = await service.Post(privateDream.ID, database.UserId, nonDreamer, "Unauthorized post");
        var replyResult = await service.Reply(privateDream.ID, seedComment.ID, database.UserId, nonDreamer, "Unauthorized reply");
        var invalidBodyProbe = await service.Post(privateDream.ID, database.UserId, nonDreamer, "");
        var invalidParentProbe = await service.Reply(privateDream.ID, 999999, database.UserId, nonDreamer, "Probe");

        Assert.Equal(CommentServiceStatus.NotAllowed, postResult.Status);
        Assert.Equal(CommentServiceStatus.NotAllowed, replyResult.Status);
        Assert.Equal(CommentServiceStatus.NotAllowed, invalidBodyProbe.Status);
        Assert.Equal(CommentServiceStatus.NotAllowed, invalidParentProbe.Status);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(9999)]
    public async Task PostAndReplyRejectMismatchedOrUnresolvedCloudId(int resolverCloudId)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var seedComment = new Comment
        {
            DreamID = database.DreamId,
            AuthorID = database.DreamerId,
            Body = "Seed",
            CreatedAtUtc = database.AppTime.UtcNow
        };
        database.Context.Comment.Add(seedComment);
        await database.Context.SaveChangesAsync();

        var service = CreateService(database, cloudIdOverride: resolverCloudId);
        var user = CreatePrincipal(database.UserId);

        var postResult = await service.Post(database.DreamId, database.UserId, user, "Wrong cloud post");
        var replyResult = await service.Reply(database.DreamId, seedComment.ID, database.UserId, user, "Wrong cloud reply");

        Assert.Equal(CommentServiceStatus.DreamNotFound, postResult.Status);
        Assert.Equal(CommentServiceStatus.DreamNotFound, replyResult.Status);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    [Theory]
    [InlineData(DreamStatus.Draft)]
    [InlineData(DreamStatus.Hidden)]
    public async Task PostAndReplyAllowMainDreamerCoDreamerAndMemberAdminOnPrivateDreams(DreamStatus status)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var mainDreamerId = await database.AddUserAsync("main-dreamer-id", "Main Dreamer", isMember: true);
        var coDreamerId = await database.AddUserAsync("co-dreamer-id", "Co-dreamer", isMember: true);
        var adminId = await database.AddUserAsync("admin-member-id", "Admin Member", isMember: true);

        var privateDream = new Dream
        {
            Name = $"{status} dream",
            Status = status,
            CloudID = database.CloudId,
            Dreamers =
            [
                new Dreamer { UserID = mainDreamerId, IsMainDreamer = true },
                new Dreamer { UserID = coDreamerId, IsMainDreamer = false }
            ]
        };
        database.Context.Dream.Add(privateDream);
        await database.Context.SaveChangesAsync();

        var service = CreateService(database);
        var mainPrincipal = CreatePrincipal(mainDreamerId);
        var coPrincipal = CreatePrincipal(coDreamerId);
        var adminPrincipal = CreatePrincipal(adminId, Constants.AdminRole);

        var mainPost = await service.Post(privateDream.ID, mainDreamerId, mainPrincipal, "Main post");
        Assert.Equal(CommentServiceStatus.Success, mainPost.Status);
        var mainReply = await service.Reply(privateDream.ID, mainPost.CommentId!.Value, mainDreamerId, mainPrincipal, "Main reply");
        Assert.Equal(CommentServiceStatus.Success, mainReply.Status);

        var coPost = await service.Post(privateDream.ID, coDreamerId, coPrincipal, "Co post");
        Assert.Equal(CommentServiceStatus.Success, coPost.Status);
        var coReply = await service.Reply(privateDream.ID, mainPost.CommentId.Value, coDreamerId, coPrincipal, "Co reply");
        Assert.Equal(CommentServiceStatus.Success, coReply.Status);

        var adminPost = await service.Post(privateDream.ID, adminId, adminPrincipal, "Admin post");
        Assert.Equal(CommentServiceStatus.Success, adminPost.Status);
        var adminReply = await service.Reply(privateDream.ID, mainPost.CommentId.Value, adminId, adminPrincipal, "Admin reply");
        Assert.Equal(CommentServiceStatus.Success, adminReply.Status);

        Assert.Equal(6, await database.Context.Comment.CountAsync());
    }

    [Theory]
    [InlineData(DreamStatus.Draft)]
    [InlineData(DreamStatus.Hidden)]
    [InlineData(DreamStatus.Active)]
    public async Task PostAndReplyRejectNonMemberAdminOnAnyDreamStatus(DreamStatus status)
    {
        await using var database = await TestDatabase.Create(isMember: true);
        var nonMemberAdminId = await database.AddUserAsync("non-member-admin-id", "Non-member Admin", isMember: false);
        var dream = new Dream
        {
            Name = $"{status} dream",
            Status = status,
            CloudID = database.CloudId,
            Dreamers = [new Dreamer { UserID = database.DreamerId, IsMainDreamer = true }]
        };
        var seedComment = new Comment
        {
            Dream = dream,
            AuthorID = database.DreamerId,
            Body = "Seed",
            CreatedAtUtc = database.AppTime.UtcNow
        };
        database.Context.AddRange(dream, seedComment);
        await database.Context.SaveChangesAsync();

        var service = CreateService(database);
        var adminPrincipal = CreatePrincipal(nonMemberAdminId, Constants.AdminRole);

        var postResult = await service.Post(dream.ID, nonMemberAdminId, adminPrincipal, "Admin post");
        var replyResult = await service.Reply(dream.ID, seedComment.ID, nonMemberAdminId, adminPrincipal, "Admin reply");

        Assert.Equal(CommentServiceStatus.NotMember, postResult.Status);
        Assert.Equal(CommentServiceStatus.NotMember, replyResult.Status);
        Assert.Equal(1, await database.Context.Comment.CountAsync());
    }

    private static CommentService CreateService(TestDatabase database, int? cloudIdOverride = null) =>
        new(
            database.Context,
            new MapperFacade(database.AppTime, new HtmlSanitizer()),
            database.AppTime,
            database.AuthorizationService,
            new CloudNameResolver { CloudID = cloudIdOverride ?? database.CloudId, CloudSlug = "test-cloud", CloudName = "Test cloud" });

    private static ClaimsPrincipal CreatePrincipal(string userId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _services;

        private TestDatabase(
            SqliteConnection connection,
            ServiceProvider services,
            ApplicationDbContext context,
            IAuthorizationService authorizationService,
            FixedAppTime appTime,
            QueryCounter queryCounter,
            int cloudId,
            int dreamId,
            string dreamerId,
            string userId)
        {
            _connection = connection;
            _services = services;
            Context = context;
            AuthorizationService = authorizationService;
            AppTime = appTime;
            QueryCounter = queryCounter;
            CloudId = cloudId;
            DreamId = dreamId;
            DreamerId = dreamerId;
            UserId = userId;
        }

        public ApplicationDbContext Context { get; }
        public IAuthorizationService AuthorizationService { get; }
        public FixedAppTime AppTime { get; }
        public QueryCounter QueryCounter { get; }
        public int CloudId { get; }
        public int DreamId { get; }
        public string DreamerId { get; }
        public string UserId { get; }

        public async Task<string> AddUserAsync(string userId, string name, bool isMember)
        {
            var user = new User { Id = userId, Name = name, UserName = userId };
            Context.Users.Add(user);
            await Context.SaveChangesAsync();

            if (isMember)
            {
                Context.UserClaims.Add(new IdentityUserClaim<string>
                {
                    UserId = userId,
                    ClaimType = Constants.JOINED_CLOUD_CLAIM,
                    ClaimValue = CloudId.ToString()
                });
                await Context.SaveChangesAsync();
            }

            return userId;
        }

        public static async Task<TestDatabase> Create(bool isMember)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var queryCounter = new QueryCounter();
            var appTime = new FixedAppTime(new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc));

            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddOptions();
            registrations.AddHttpContextAccessor();
            registrations.AddAuthorizationCore();
            registrations.AddSingleton<IAppTime>(appTime);
            registrations.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite(connection).AddInterceptors(queryCounter));
            registrations.AddIdentityCore<User>()
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>();
            registrations.AddScoped<IAuthorizationHandler, UserIsMainDreamerAuthorizationHandler>();
            registrations.AddScoped<IAuthorizationHandler, UserIsCoDreamerAuthorizationHandler>();
            registrations.AddSingleton<IAuthorizationHandler, UserIsAdminAuthorizationHandler>();

            var services = registrations.BuildServiceProvider();
            var context = services.GetRequiredService<ApplicationDbContext>();
            var authorizationService = services.GetRequiredService<IAuthorizationService>();
            await context.Database.EnsureCreatedAsync();

            var cloud = new Cloud
            {
                Name = "Test cloud",
                Slug = "test-cloud",
                DreamWelcomeEmailSubject = string.Empty,
                DreamWelcomeEmailBody = string.Empty
            };
            var dreamer = new User { Id = "dreamer-id", Name = "Dreamer", UserName = "dreamer" };
            var user = new User { Id = "member-id", Name = "Member", UserName = "member" };
            var dream = new Dream
            {
                Name = "Test dream",
                Status = DreamStatus.Active,
                Cloud = cloud,
                Dreamers = [new Dreamer { User = dreamer, IsMainDreamer = true }]
            };
            context.Cloud.Add(cloud);
            context.Users.AddRange(dreamer, user);
            context.Dream.Add(dream);
            await context.SaveChangesAsync();

            if (isMember)
            {
                context.UserClaims.Add(new IdentityUserClaim<string>
                {
                    UserId = user.Id,
                    ClaimType = Constants.JOINED_CLOUD_CLAIM,
                    ClaimValue = cloud.ID.ToString()
                });
                await context.SaveChangesAsync();
            }

            return new TestDatabase(
                connection,
                services,
                context,
                authorizationService,
                appTime,
                queryCounter,
                cloud.ID,
                dream.ID,
                dreamer.Id,
                user.Id);
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class FixedAppTime(DateTime utcNow) : IAppTime
    {
        public DateTime UtcNow { get; private set; } = utcNow;
        public DateTime Now => UtcNow;
        public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
        public DateTime ToLocal(DateTime utc) => utc;
        public DateTime ToUtc(DateTime local) => local;
        public DateTime? ToLocal(DateTime? utc) => utc;
        public DateTime? ToUtc(DateTime? local) => local;
    }

    public sealed class QueryCounter : DbCommandInterceptor
    {
        public int ReaderQueries { get; private set; }

        public void Reset() => ReaderQueries = 0;

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            ReaderQueries++;
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ReaderQueries++;
            return ValueTask.FromResult(result);
        }
    }
}
