using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Borderland.Dreams.Areas.Identity.Pages.Account.Manage;

public class FundedDreamsModel(ApplicationDbContext context, UserManager<User> userManager) : PageModel
{

    public List<CloudFundingGroup> Clouds { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"Unable to load user with ID '{userManager.GetUserId(User)}'.");
        }

        var fundRows = await context.Fund
            .AsNoTracking()
            .Where(f => f.UserID == user.Id && !f.Dream.IsDeleted && !f.Dream.Cloud.IsDeleted)
            .Select(f => new
            {
                f.Dream.CloudID,
                CloudName = f.Dream.Cloud.Name,
                CloudSlug = f.Dream.Cloud.Slug,
                DreamId = f.Dream.ID,
                DreamName = f.Dream.Name,
                f.Amount
            })
            .ToListAsync();

        Clouds = fundRows
            .GroupBy(f => new { f.CloudID, f.CloudName, f.CloudSlug })
            .Select(cloudGroup => new CloudFundingGroup
            {
                CloudId = cloudGroup.Key.CloudID,
                CloudName = cloudGroup.Key.CloudName,
                CloudSlug = cloudGroup.Key.CloudSlug,
                TotalAmountFunded = cloudGroup.Sum(f => f.Amount),
                Dreams = cloudGroup
                    .GroupBy(f => new { f.DreamId, f.DreamName })
                    .Select(dreamGroup => new FundedDreamEntry
                    {
                        ID = dreamGroup.Key.DreamId,
                        Name = dreamGroup.Key.DreamName,
                        AmountFundedByMe = dreamGroup.Sum(f => f.Amount)
                    })
                    .ToList()
            })
            .ToList();

        return Page();
    }

    public class CloudFundingGroup
    {
        public int CloudId { get; set; }
        public string CloudName { get; set; } = string.Empty;
        public string CloudSlug { get; set; } = string.Empty;
        public decimal TotalAmountFunded { get; set; }
        public List<FundedDreamEntry> Dreams { get; set; } = [];
    }

    public class FundedDreamEntry
    {
        public int ID { get; set; }
        public required string Name { get; set; }
        public decimal AmountFundedByMe { get; set; }
    }
}