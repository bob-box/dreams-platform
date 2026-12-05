using Borderland.Dreams.Authorization;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Borderland.Dreams.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = Constants.AdminRole)]
public class DreamApplicationFieldController(
    IDreamApplicationFieldService fieldService,
    ICloudNameResolver cloudNameResolver) : Controller
{
    public async Task<IActionResult> Index()
    {
        if (cloudNameResolver.CloudID <= 0)
            return NotFound();

        return View(await fieldService.GetAll());
    }

    public IActionResult Create() => cloudNameResolver.CloudID > 0
        ? View(new DreamApplicationFieldViewModel())
        : NotFound();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        [Bind("Title,HelpText,MaxCharacters")] DreamApplicationFieldViewModel viewModel)
    {
        if (cloudNameResolver.CloudID <= 0)
            return NotFound();
        if (!ModelState.IsValid)
            return View(viewModel);

        await fieldService.Create(viewModel);
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null || cloudNameResolver.CloudID <= 0)
            return NotFound();

        var viewModel = await fieldService.GetById(id.Value);
        return viewModel == null ? NotFound() : View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        int id,
        [Bind("ID,Title,HelpText,MaxCharacters")] DreamApplicationFieldViewModel viewModel)
    {
        if (id != viewModel.ID || cloudNameResolver.CloudID <= 0)
            return NotFound();
        if (!ModelState.IsValid)
            return View(viewModel);

        return await fieldService.Update(viewModel)
            ? RedirectToAction(nameof(Index))
            : NotFound();
    }

    public async Task<IActionResult> Delete(int? id)
    {
        if (id == null || cloudNameResolver.CloudID <= 0)
            return NotFound();

        var viewModel = await fieldService.GetById(id.Value);
        return viewModel == null ? NotFound() : View(viewModel);
    }

    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        if (cloudNameResolver.CloudID <= 0)
            return NotFound();
        return await fieldService.Delete(id)
            ? RedirectToAction(nameof(Index))
            : NotFound();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveUp(int id)
    {
        if (cloudNameResolver.CloudID <= 0)
            return NotFound();
        return await fieldService.Move(id, -1)
            ? RedirectToAction(nameof(Index))
            : NotFound();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveDown(int id)
    {
        if (cloudNameResolver.CloudID <= 0)
            return NotFound();
        return await fieldService.Move(id, 1)
            ? RedirectToAction(nameof(Index))
            : NotFound();
    }
}
