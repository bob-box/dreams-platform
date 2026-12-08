using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;

namespace Borderland.Dreams.Interfaces;

public interface IUserDataDeletionService
{
    Task<IdentityResult> DeleteAsync(User user);
}
