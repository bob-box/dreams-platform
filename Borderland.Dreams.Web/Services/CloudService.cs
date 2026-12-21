using System.Security.Claims;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Borderland.Dreams.Utils;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Services;

public class CloudService(
    ApplicationDbContext context,
    ICloudNameResolver cloudNameService,
    UserManager<User> userManager,
    SignInManager<User> signInManager,
    ICloudCache cloudCache,
    IMapperFacade mapper,
    IAppTime appTime
    ) : ICloudService
{
     public async Task<CloudServiceStatus> Create(CloudViewModel viewModel)
    {
        var cloud = mapper.ToModel(viewModel);
        cloud.Slug = CloudSlugGenerator.Generate(cloud.Name);
        if (await context.Cloud.IgnoreQueryFilters().AnyAsync(x => x.Slug == cloud.Slug))
            return CloudServiceStatus.SlugAlreadyInUse;

        context.Add(cloud);
        await context.SaveChangesAsync();
        return CloudServiceStatus.Success;
    }

    public async Task<CloudServiceStatus> Update(CloudViewModel viewModel)
    {
        var cloud = await context.Cloud.FindAsync(viewModel.ID);
        if (cloud == null)
            return CloudServiceStatus.NotFound;

        var oldName = cloud.Name;
        // map all fields from viewModel to the tracked entity
        var updated = mapper.ToModel(viewModel);
        // Since the welcome email stuff is set elsewhere we need to make sure it not accidentally removed during update.
        updated.SendDreamWelcomeEmail = cloud.SendDreamWelcomeEmail;
        updated.DreamWelcomeEmailSubject = cloud.DreamWelcomeEmailSubject;
        updated.DreamWelcomeEmailBody = cloud.DreamWelcomeEmailBody;
        // ensure we keep the tracked entity's key (and any EF tracking info)
        updated.ID = cloud.ID;
        updated.Slug = cloud.Slug;
        context.Entry(cloud).CurrentValues.SetValues(updated);

        try
        {
            await context.SaveChangesAsync();

            if (!oldName.Equals(cloud.Name, StringComparison.Ordinal))
                cloudCache.Remove(cloud.Slug);

        }
        catch (DbUpdateConcurrencyException)
        {
            if (!await context.Cloud.AnyAsync(e => e.ID == viewModel.ID))
                return CloudServiceStatus.NotFound;
            throw;
        }

        return CloudServiceStatus.Success;
    }

    public async Task<CloudServiceStatus> Delete(int id)
    {
        var cloud = await context.Cloud.FindAsync(id);
        if (cloud == null)
            return CloudServiceStatus.NotFound;
  
        cloud.IsDeleted = true;
        cloudCache.Remove(cloud.Slug);
        await context.SaveChangesAsync();

        return CloudServiceStatus.Success;
    }
    public async Task<CloudViewModel> GetById(int id)
    {
        var cloud = await context.Cloud.FindAsync(id) ?? throw new KeyNotFoundException($"Cloud with ID {id} not found.");
        return mapper.ToViewModel(cloud);
    }

    public async Task<CloudInfoViewModel> GetInfo(int cloudId)
    {
        var cloudInfo = await context.CloudInfo
            .AsNoTracking()
            .SingleOrDefaultAsync(info => info.CloudID == cloudId);

        return cloudInfo == null
            ? new CloudInfoViewModel()
            : mapper.ToViewModel(cloudInfo);
    }

    public async Task UpdateInfo(int cloudId, CloudInfoViewModel viewModel)
    {
        var cloudInfo = await context.CloudInfo
            .SingleOrDefaultAsync(info => info.CloudID == cloudId);
        var updatedInfo = mapper.ToModel(viewModel);

        if (cloudInfo == null)
        {
            updatedInfo.CloudID = cloudId;
            context.CloudInfo.Add(updatedInfo);
        }
        else
        {
            cloudInfo.Content = updatedInfo.Content;
        }

        await context.SaveChangesAsync();
    }

    public async Task<List<CloudViewModel>> GetAll()
    {
        var clouds = await context.Cloud
            .Include(c => c.Dreams)
            .ToListAsync();

        return mapper.ToViewModels(clouds);
    }

    public async Task<JoinCloudResult> Join(int cloudId, string userId)
    {
        var cloud = await context.Cloud.FindAsync(cloudId);
        if (cloud == null)
            return new JoinCloudResult(JoinCloudStatus.CloudNotFound);

        var user = await userManager.FindByIdAsync(userId);
        if (user == null)
            return new JoinCloudResult(JoinCloudStatus.UserNotFound);

        var claim = new Claim(Constants.JOINED_CLOUD_CLAIM, cloudId.ToString());
        var hasWallet = await context.Wallet
            .AsNoTracking()
            .AnyAsync(w => w.UserID == user.Id && w.CloudID == cloudId);
        var userClaims = await userManager.GetClaimsAsync(user);
        var hasClaim = userClaims.Any(c => c.Type == claim.Type && c.Value == claim.Value);

        if (hasClaim && hasWallet)
            return new JoinCloudResult(JoinCloudStatus.AlreadyJoined);

        await using var transaction = context.Database.IsRelational() && context.Database.CurrentTransaction == null
            ? await context.Database.BeginTransactionAsync()
            : null;

        Wallet? createdWallet = null;
        if (!hasWallet)
        {
            createdWallet = new Wallet { UserID = user.Id, CloudID = cloudId };
            context.Wallet.Add(createdWallet);

            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                context.Entry(createdWallet).State = EntityState.Detached;
                if (transaction != null)
                    await transaction.RollbackAsync();

                var walletExists = await context.Wallet
                    .AsNoTracking()
                    .AnyAsync(w => w.UserID == user.Id && w.CloudID == cloudId);
                if (walletExists)
                    return new JoinCloudResult(JoinCloudStatus.AlreadyJoined);

                throw;
            }
        }

        if (!hasClaim)
        {
            var addClaimResult = await userManager.AddClaimAsync(user, claim);
            if (!addClaimResult.Succeeded)
            {
                if (transaction != null)
                {
                    await transaction.RollbackAsync();
                }
                else if (createdWallet != null)
                {
                    context.Wallet.Remove(createdWallet);
                    await context.SaveChangesAsync();
                }

                var alreadyJoinedConcurrently =
                    await context.Wallet.AsNoTracking().AnyAsync(w => w.UserID == user.Id && w.CloudID == cloudId) &&
                    await context.UserClaims.AsNoTracking().AnyAsync(c =>
                        c.UserId == user.Id && c.ClaimType == claim.Type && c.ClaimValue == claim.Value);
                if (alreadyJoinedConcurrently)
                    return new JoinCloudResult(JoinCloudStatus.AlreadyJoined);

                return new JoinCloudResult(JoinCloudStatus.Failed);
            }
        }

        if (transaction != null)
            await transaction.CommitAsync();

        await signInManager.RefreshSignInAsync(user);

        return new JoinCloudResult(JoinCloudStatus.Success);
    }

    public async Task<bool> UserHasJoinedCloud(string userId)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user == null)
            return false;

        return await UserHasJoinedCloud(user);
    }
    
    public async Task<bool> UserHasJoinedCloud(ClaimsPrincipal user)
    {
        var cloudId = cloudNameService.CloudID.ToString();
        return user.HasClaim(c =>
            c.Type == Constants.JOINED_CLOUD_CLAIM &&
            c.Value == cloudId);
    }
    
    public async Task<bool> UserHasJoinedCloud(User user)
    {
        var userClaims = await userManager.GetClaimsAsync(user);
        var cloudId = cloudNameService.CloudID.ToString();
        return userClaims.Any(c =>
            c.Type == Constants.JOINED_CLOUD_CLAIM &&
            c.Value == cloudId);
    }

    public async Task<bool> IsDreamingPeriodActive(int cloudID)
    {
        var cloud = await context.Cloud.FindAsync(cloudID);
        if (cloud == null)
            return false;
        
        var viewModel = mapper.ToViewModel(cloud);
    
        return viewModel.IsDreamingPeriodActive(appTime);
    }
}