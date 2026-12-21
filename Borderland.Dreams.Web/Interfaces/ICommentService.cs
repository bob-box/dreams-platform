using System.Security.Claims;
using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Interfaces;

public enum CommentServiceStatus
{
    Success,
    DreamNotFound,
    NotAllowed,
    NotMember,
    InvalidBody,
    InvalidParent,
    CommentNotFound,
    NotAuthor,
    CommentDeleted
}

public record CommentServiceResult(
    CommentServiceStatus Status,
    int? CommentId = null,
    string? ErrorMessage = null);

public interface ICommentService
{
    Task<IReadOnlyList<CommentViewModel>> GetForDream(int dreamId);
    Task<CommentServiceResult> Post(int dreamId, string authorId, ClaimsPrincipal user, string? body);
    Task<CommentServiceResult> Reply(int dreamId, int parentCommentId, string authorId, ClaimsPrincipal user, string? body);
    Task<CommentServiceResult> Edit(int dreamId, int commentId, string authorId, string? body);
    Task<CommentServiceResult> Delete(int cloudId, int dreamId, int commentId, string actorId, bool isAdmin);
}
