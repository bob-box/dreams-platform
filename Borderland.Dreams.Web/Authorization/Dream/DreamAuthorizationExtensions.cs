using System.Security.Claims;
using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Authorization.Dream;

public static class DreamAuthorizationExtensions
{
    public static async Task<DreamServiceStatus> AuthorizeDreamReadAsync(
        this IAuthorizationService authorizationService,
        ApplicationDbContext context,
        ClaimsPrincipal user,
        int cloudId,
        int dreamId)
    {
        if (cloudId <= 0)
            return DreamServiceStatus.NotFound;

        var dream = await context.Dream
            .AsNoTracking()
            .Where(d => d.ID == dreamId && d.CloudID == cloudId && !d.Cloud.IsDeleted)
            .Select(d => new DreamViewModel
            {
                ID = d.ID,
                CloudID = d.CloudID,
                Status = d.Status,
                Dreamers = d.Dreamers.Select(dreamer => new DreamerViewModel
                {
                    ID = dreamer.ID,
                    DreamID = dreamer.DreamID,
                    UserID = dreamer.UserID,
                    IsMainDreamer = dreamer.IsMainDreamer,
                    Name = string.Empty
                }).ToList()
            })
            .SingleOrDefaultAsync();

        if (dream == null)
            return DreamServiceStatus.NotFound;

        var authResult = await authorizationService.AuthorizeAsync(user, dream, Operations.Read);
        return authResult.Succeeded ? DreamServiceStatus.Success : DreamServiceStatus.NotAllowed;
    }
}
