using Borderland.Dreams.Data;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Borderland.Dreams.Services;

public class TagService(
    ApplicationDbContext context,
    ICloudNameResolver cloudNameResolver,
    IMemoryCache memoryCache,
    IMapperFacade mapper) : ITagService
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(60);
    private string TagsCacheKey => $"tags:cloud:{cloudNameResolver.CloudID}";

    public async Task<List<TagViewModel>> GetAll()
    {
        if (memoryCache.TryGetValue(TagsCacheKey, out List<TagViewModel>? cachedTags) && cachedTags != null)
            return cachedTags;

        var tags = await context.Tag
            .AsNoTracking()
            .Where(t => t.CloudID == cloudNameResolver.CloudID)
            .OrderBy(t => t.Title)
            .Select(t => mapper.ToViewModel(t))
            .ToListAsync();

        memoryCache.Set(TagsCacheKey, tags, CacheDuration);
        return tags;
    }

    public async Task<TagViewModel?> GetById(int id)
    {
        var tag = await context.Tag
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.ID == id && t.CloudID == cloudNameResolver.CloudID);
        return tag == null ? null : mapper.ToViewModel(tag);
    }

    public async Task Create(TagViewModel viewModel)
    {
        var tag = new Tag
        {
            Title = viewModel.Title,
            CloudID = cloudNameResolver.CloudID
        };

        context.Tag.Add(tag);
        await context.SaveChangesAsync();
        InvalidateGetAllCache();
    }

    public async Task<bool> Update(TagViewModel viewModel)
    {
        var tag = await GetTag(viewModel.ID);
        if (tag == null)
            return false;

        tag.Title = viewModel.Title;
        await context.SaveChangesAsync();
        InvalidateGetAllCache();
        return true;
    }

    public async Task<bool> Delete(int id)
    {
        var tag = await GetTag(id);
        if (tag == null)
            return false;

        context.Tag.Remove(tag);
        await context.SaveChangesAsync();
        InvalidateGetAllCache();
        return true;
    }

    private Task<Tag?> GetTag(int id)
    {
        return context.Tag.SingleOrDefaultAsync(t => t.ID == id && t.CloudID == cloudNameResolver.CloudID);
    }

    private void InvalidateGetAllCache()
    {
        memoryCache.Remove(TagsCacheKey);
    }
}