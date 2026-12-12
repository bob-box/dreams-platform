using Borderland.Dreams.Authorization;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Borderland.Dreams.Areas.Identity.Pages.Account.Manage;

public class FavoriteDreamsModel(
    IFavoriteDreamService favoriteDreamService,
    UserManager<User> userManager) : PageModel
{
    public IReadOnlyList<FavoriteDreamViewModel> Favorites { get; private set; } = [];

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return NotFound($"Unable to load user with ID '{userManager.GetUserId(User)}'.");

        Favorites = await favoriteDreamService.GetFavoritesForUserAsync(
            user.Id,
            User.IsInRole(Constants.AdminRole));
        return Page();
    }

    public async Task<IActionResult> OnPostRemoveAsync(int dreamId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return NotFound($"Unable to load user with ID '{userManager.GetUserId(User)}'.");

        if (await favoriteDreamService.RemoveFavoriteAsync(dreamId, user.Id))
        {
            StatusMessage = "Removed dream from favorites.";
        }

        return RedirectToPage();
    }
}
