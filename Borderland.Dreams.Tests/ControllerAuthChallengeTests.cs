using System.Security.Claims;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Borderland.Dreams.Tests;

public class ControllerAuthChallengeTests
{
    [Fact]
    public async Task DreamController_GetFundingModal_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateDreamController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.GetFundingModal(dreamId: 1);

        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task DreamController_Fund_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateDreamController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.Fund(dreamId: 1, amount: 10m);

        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task CommentController_PostComment_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCommentController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.PostComment(dreamId: 1, new CommentPostViewModel { Body = "Hello" });

        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task CommentController_ReplyToComment_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCommentController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.ReplyToComment(dreamId: 1, parentCommentId: 2, new CommentPostViewModel { Body = "Reply" });

        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task CommentController_Edit_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCommentController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.Edit(dreamId: 1, commentId: 2, new CommentPostViewModel { Body = "Edited" });

        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task CommentController_Delete_WhenUserIdIsNull_ReturnsChallenge()
    {
        await using var db = new FundingTestDatabase();
        await using var scope = db.CreateScope();
        var controller = CreateCommentController(scope.ServiceProvider, new ClaimsPrincipal(new ClaimsIdentity()));

        var result = await controller.Delete(dreamId: 1, commentId: 2);

        Assert.IsType<ChallengeResult>(result);
    }

    private static DreamController CreateDreamController(IServiceProvider services, ClaimsPrincipal user)
    {
        var controller = new DreamController(
            services.GetRequiredService<UserManager<User>>(),
            services.GetRequiredService<IDreamService>(),
            new ThrowingFavoriteDreamService(),
            new ThrowingDreamFundingService(),
            new ThrowingCommentService(),
            services.GetRequiredService<ICloudService>(),
            services.GetRequiredService<ITagService>(),
            services.GetRequiredService<IDreamApplicationFieldService>(),
            services.GetRequiredService<IAppTime>(),
            services.GetRequiredService<ICloudNameResolver>(),
            services.GetRequiredService<IFundingRoundService>());

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };

        return controller;
    }

    private static CommentController CreateCommentController(IServiceProvider services, ClaimsPrincipal user)
    {
        var controller = new CommentController(
            services.GetRequiredService<UserManager<User>>(),
            new ThrowingCommentService(),
            services.GetRequiredService<ICloudNameResolver>());

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };

        return controller;
    }

    private sealed class ThrowingDreamFundingService : IDreamFundingService
    {
        public Task<FundDreamServiceResult> GetFundingModal(int dreamId, string userId) =>
            throw new InvalidOperationException("IDreamFundingService.GetFundingModal should not be called when userId is null.");

        public Task<FundDreamServiceResult> FundDream(int dreamId, decimal amount, string userId) =>
            throw new InvalidOperationException("IDreamFundingService.FundDream should not be called when userId is null.");
    }

    private sealed class ThrowingFavoriteDreamService : IFavoriteDreamService
    {
        public Task<FavoriteDreamServiceResult> SetFavoriteAsync(int cloudId, int dreamId, string userId, ClaimsPrincipal user, bool isFavorite) =>
            throw new InvalidOperationException("IFavoriteDreamService should not be called.");

        public Task<bool> IsFavoritedAsync(int dreamId, string userId) =>
            throw new InvalidOperationException("IFavoriteDreamService should not be called.");

        public Task<bool> RemoveFavoriteAsync(int dreamId, string userId) =>
            throw new InvalidOperationException("IFavoriteDreamService should not be called.");

        public Task<IReadOnlyList<FavoriteDreamViewModel>> GetFavoritesForUserAsync(string userId, bool isAdmin) =>
            throw new InvalidOperationException("IFavoriteDreamService should not be called.");
    }

    private sealed class ThrowingCommentService : ICommentService
    {
        public Task<IReadOnlyList<CommentViewModel>> GetForDream(int dreamId) =>
            throw new InvalidOperationException("ICommentService should not be called when userId is null.");

        public Task<CommentServiceResult> Post(int dreamId, string authorId, string? body) =>
            throw new InvalidOperationException("ICommentService.Post should not be called when userId is null.");

        public Task<CommentServiceResult> Reply(int dreamId, int parentCommentId, string authorId, string? body) =>
            throw new InvalidOperationException("ICommentService.Reply should not be called when userId is null.");

        public Task<CommentServiceResult> Edit(int dreamId, int commentId, string authorId, string? body) =>
            throw new InvalidOperationException("ICommentService.Edit should not be called when userId is null.");

        public Task<CommentServiceResult> Delete(int cloudId, int dreamId, int commentId, string actorId, bool isAdmin) =>
            throw new InvalidOperationException("ICommentService.Delete should not be called when userId is null.");
    }
}
