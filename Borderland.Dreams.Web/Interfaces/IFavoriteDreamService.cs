using System.Security.Claims;
using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Interfaces;

public enum FavoriteDreamServiceStatus
{
    Success,
    NotFound,
    NotAllowed
}

public record FavoriteDreamServiceResult(FavoriteDreamServiceStatus Status);

/// <summary>
/// Manages private per-user favorite dreams.
/// </summary>
public interface IFavoriteDreamService
{
    Task<bool> IsFavoritedAsync(int dreamId, string userId);

    Task<FavoriteDreamServiceResult> SetFavoriteAsync(
        int cloudId,
        int dreamId,
        string userId,
        ClaimsPrincipal user,
        bool isFavorite);

    Task<bool> RemoveFavoriteAsync(int dreamId, string userId);

    Task<IReadOnlyList<FavoriteDreamViewModel>> GetFavoritesForUserAsync(string userId, bool isAdmin);
}
