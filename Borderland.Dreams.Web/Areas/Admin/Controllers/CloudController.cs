using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.ViewModels;
using Borderland.Dreams.Utils;

namespace Borderland.Dreams.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = Constants.AdminRole)]
public class CloudController(
    ICloudService cloudService)
    : Controller
{
    public async Task<IActionResult> Create()
    {
        return View(new CloudViewModel { Name = "" });
    }

    [HttpGet]
    public IActionResult PreviewSlug(string? name)
    {
        return Json(new { slug = CloudSlugGenerator.Generate(name) });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CloudViewModel viewModel)
    {
        viewModel.Slug = CloudSlugGenerator.Generate(viewModel.Name);
        if (!ModelState.IsValid)
            return View(viewModel);

        var result = await cloudService.Create(viewModel);
        if (result == CloudServiceStatus.SlugAlreadyInUse)
        {
            ModelState.AddModelError(nameof(viewModel.Name), "Another cloud already uses this URL slug. Choose a different name.");
            return View(viewModel);
        }

        return RedirectToAction(nameof(Index), "Home");
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null)
        {
            return NotFound();
        }

        var viewModel = await cloudService.GetById(id.Value);
        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        int id,
        [Bind(
            nameof(CloudViewModel.ID),
            nameof(CloudViewModel.Name),
            nameof(CloudViewModel.TotalFundsAvailable),
            nameof(CloudViewModel.DreamCreatePeriodStart),
            nameof(CloudViewModel.DreamCreatePeriodEnd),
            nameof(CloudViewModel.DreamEditDeadline))]
        CloudViewModel viewModel)
    {
        if (id != viewModel.ID)
            return NotFound();

        if (!ModelState.IsValid)
        {
            if (!await TryPopulateReadOnlyFieldsAsync(viewModel))
                return NotFound();

            return View(viewModel);
        }

        var result = await cloudService.Update(viewModel);
        if (result == CloudServiceStatus.NotFound)
            return NotFound();

        if (result == CloudServiceStatus.NameAlreadyInUse)
        {
            ModelState.AddModelError(nameof(viewModel.Name), "Another cloud already uses this name. Choose a different name.");
            if (!await TryPopulateReadOnlyFieldsAsync(viewModel))
                return NotFound();

            return View(viewModel);
        }

        TempData["SuccessMessage"] = "Cloud updated successfully.";
        return RedirectToAction(nameof(Edit), new { id = viewModel.ID });
    }

    private async Task<bool> TryPopulateReadOnlyFieldsAsync(CloudViewModel viewModel)
    {
        try
        {
            var existing = await cloudService.GetById(viewModel.ID);
            viewModel.TotalFundsSpent = existing.TotalFundsSpent;
            return true;
        }
        catch (KeyNotFoundException)
        {
            return false;
        }
    }

    public async Task<IActionResult> Delete(int? id)
    {
        if (id == null)
        {
            return NotFound();
        }

        var viewModel = await cloudService.GetById(id.Value);
        return View(viewModel);
    }

    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        var result = await cloudService.Delete(id);
        if (result == CloudServiceStatus.NotFound)
            return NotFound();

        return RedirectToAction(nameof(Index), "Home", routeValues: new { cloudSlug = "" });
    }
}