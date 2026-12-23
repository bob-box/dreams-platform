using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Identity;
using Borderland.Dreams.Enums;
using Microsoft.AspNetCore.Authorization;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Middleware;
using Borderland.Dreams.Services;
using Borderland.Dreams.ViewModels;
using Borderland.Dreams.Extensions;
using Borderland.Dreams.Exceptions;
using Borderland.Dreams.Storage.Bunny;

namespace Borderland.Dreams.Controllers;

[Authorize]
public class DreamController(
    UserManager<User> userManager,
    IDreamService dreamService,
    IFavoriteDreamService favoriteDreamService,
    IDreamFundingService dreamFundingService,
    ICommentService commentService,
    ICloudService cloudService,
    ITagService tagService,
    IDreamApplicationFieldService applicationFieldService,
    IAppTime appTime,
    ICloudNameResolver cloudNameService,
    IFundingRoundService fundingRoundService,
    IDreamImageService imageService
) : Controller
{
    // GET: Dream
    [AllowAnonymous]
    public async Task<IActionResult> Index(
        string? searchText,
        DreamStatus? statusFilter,
        int? tagFilter,
        DreamSortOrder sortOrder = DreamSortOrder.NameAsc
    )
    {
        var currentUserId = GetCurrentUserId();

        var filterViewModel = await dreamService.BuildDreamFilterViewModel(
            searchText,
            statusFilter,
            tagFilter,
            sortOrder,
            currentUserId,
            User.IsInRole(Constants.AdminRole));

        return View(filterViewModel);
    }

    // GET: Dream/Details/5
    [AllowAnonymous]
    public async Task<IActionResult> Details(int? id)
    {
        if (id == null)
            return NotFound();

        var result = await dreamService.GetFull(id.Value);
        if (result.Status == DreamServiceStatus.NotFound) return NotFound();
        if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();

        // Expose whether editing is allowed (based on cloud's DreamEditDeadline) to the view
        var cloud = await cloudService.GetById(cloudNameService.CloudID);
        ViewBag.IsEditAllowed = User.IsInRole(Constants.AdminRole) || cloud.IsBeforeEditDeadline(appTime);

        var userId = GetCurrentUserId();
        var isBeforeDreamEditDeadline = cloud.IsBeforeEditDeadline(appTime);
        var isDreamer = result.Dream!.Dreamers.Any(d => d.UserID == userId);
        var hasStartedFundingRound = await fundingRoundService.HasActiveOrPassedFundingRound(cloudNameService.CloudID);
        var isAdmin = User.IsInRole(Constants.AdminRole);

        // Keep the button visibility aligned with the service rules; Publish enforces these rules again on POST.
        ViewBag.IsPublishAllowed = result.Dream.Status == DreamStatus.Draft
            && (isAdmin || (isDreamer && isBeforeDreamEditDeadline && !hasStartedFundingRound));
        ViewBag.PublishButtonText = isAdmin && hasStartedFundingRound
            ? "Activate"
            : "Ready for funding";
        ViewBag.IsReturnToDraftAllowed = result.Dream.Status == DreamStatus.ReadyForFunding
            && isBeforeDreamEditDeadline;
        ViewBag.CurrentUserId = userId;
        ViewBag.IsFavorited = !string.IsNullOrWhiteSpace(userId)
            && await favoriteDreamService.IsFavoritedAsync(result.Dream.ID, userId);
        ViewBag.CanComment = !string.IsNullOrWhiteSpace(userId)
            && await cloudService.UserHasJoinedCloud(User);

        RestoreCommentForm(result.Dream.ID);

        return View(result.Dream);
    }

    // GET: Dream/Comments/5
    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Comments(int? id)
    {
        if (id == null)
            return NotFound();

        var authStatus = await dreamService.AuthorizeRead(id.Value);
        if (authStatus == DreamServiceStatus.NotFound) return NotFound();
        if (authStatus == DreamServiceStatus.NotAllowed) return Forbid();

        var comments = await commentService.GetForDream(id.Value);
        var userId = GetCurrentUserId();
        ViewBag.CurrentUserId = userId;
        ViewBag.CanComment = !string.IsNullOrWhiteSpace(userId)
            && await cloudService.UserHasJoinedCloud(User);

        RestoreReplyForm(id.Value, comments);
        RestoreEditForm(id.Value, comments);

        return PartialView("_Comments", comments);
    }

    /// <summary>
    /// Restores comment input and validation errors after an invalid post, or initializes a blank form.
    /// </summary>
    private void RestoreCommentForm(int dreamId)
    {
        var commentForm = new CommentPostViewModel { DreamId = dreamId };
        if (TempData.Peek(CommentTempDataKeys.InvalidCommentDream) is int savedDreamId && savedDreamId == dreamId)
        {
            TempData.Remove(CommentTempDataKeys.InvalidCommentDream);
            commentForm.Body = TempData[CommentTempDataKeys.InvalidCommentBody] as string;
            commentForm.ErrorMessage = TempData[CommentTempDataKeys.InvalidCommentError] as string;
        }

        ViewBag.CommentForm = commentForm;
    }

    /// <summary>
    /// Restores a rejected reply form on the comment it targeted.
    /// </summary>
    /// <param name="dreamId">The dream whose comments are being rendered.</param>
    /// <param name="comments">The loaded top-level comments and their replies.</param>
    private void RestoreReplyForm(int dreamId, IReadOnlyList<CommentViewModel> comments)
    {
        if (TempData.Peek(CommentTempDataKeys.InvalidReplyDream) is not int savedDreamId || savedDreamId != dreamId)
            return;

        TempData.Remove(CommentTempDataKeys.InvalidReplyDream);
        var errorMessage = TempData[CommentTempDataKeys.InvalidReplyError] as string;
        if (!TempData.TryGetValue(CommentTempDataKeys.InvalidReplyBody, out var savedBody)
            || savedBody is not string body
            || !TempData.TryGetValue(CommentTempDataKeys.InvalidReplyParent, out var savedParentId)
            || !int.TryParse(savedParentId?.ToString(), out var parentCommentId))
        {
            return;
        }

        var target = comments
            .SelectMany(comment => new[] { comment }.Concat(comment.Replies))
            .FirstOrDefault(comment => comment.Id == parentCommentId);
        if (target == null)
            return;

        target.ReplyForm = new CommentPostViewModel
        {
            DreamId = dreamId,
            ParentCommentId = parentCommentId,
            Body = body,
            ErrorMessage = errorMessage
        };
    }

    /// <summary>
    /// Restores an invalid edit form on the comment it targeted.
    /// </summary>
    private void RestoreEditForm(int dreamId, IReadOnlyList<CommentViewModel> comments)
    {
        if (!TempData.TryGetValue(CommentTempDataKeys.InvalidEditComment, out var savedCommentId)
            || !int.TryParse(savedCommentId?.ToString(), out var commentId)
            || !TempData.TryGetValue(CommentTempDataKeys.InvalidEditBody, out var savedBody)
            || savedBody is not string body)
        {
            return;
        }

        var currentUserId = GetCurrentUserId();
        var target = comments
            .SelectMany(comment => new[] { comment }.Concat(comment.Replies))
            .FirstOrDefault(comment => comment.Id == commentId);
        if (target == null || target.AuthorId != currentUserId)
            return;

        var errorMessage = TempData.TryGetValue(CommentTempDataKeys.InvalidEditError, out var savedError)
            ? savedError as string
            : null;
        target.EditForm = new CommentPostViewModel
        {
            DreamId = dreamId,
            CommentId = commentId,
            Body = body,
            ErrorMessage = errorMessage
        };
    }

    // GET: Dream/Create
    public async Task<IActionResult> Create()
    {
        if (await GetCreateDreamGuardResult() is { } guardResult)
            return guardResult;

        var viewModel = new DreamViewModel();
        var user = await userManager.GetUserAsync(User) ?? throw new InvalidOperationException("User not found.");
        var dreamer = new DreamerViewModel
        {
            UserID = user.Id,
            IsMainDreamer = true,
            Name = user.Name,
        };
        viewModel.Dreamers.Add(dreamer); // Add the main dreamer (current user)
        await PopulateApplicationAnswers(viewModel);
        ViewBag.AvailableTags = await tagService.GetAll();

        return View(viewModel);
    }

    // POST: Dream/Create
    // To protect from overposting attacks, enable the specific properties you want to bind to.
    // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ImageSanitizer.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImageSanitizer.MaxRequestBytes)]
    public async Task<IActionResult> Create(
        [Bind("ID,Name,BudgetItems,Dreamers,SelectedTagIds,ApplicationAnswers")] DreamViewModel viewModel,
        [FromForm(Name = "newImages")] IFormFile[]? newImages,
        [FromForm(Name = "imageOrder")] string[]? imageOrder)
    {
        if (await GetCreateDreamGuardResult() is { } guardResult)
            return guardResult;

        if (!ModelState.IsValid)
        {
            ViewBag.UploadedImagesNotRetained = newImages?.Any(image => image.Length > 0) == true;
            await PopulateApplicationAnswers(viewModel);
            ViewBag.AvailableTags = await tagService.GetAll();
            return View(viewModel);
        }

        int dreamId;
        try
        {
            dreamId = await dreamService.Create(viewModel);
        }
        catch (DreamApplicationAnswerValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            ViewBag.UploadedImagesNotRetained = newImages?.Any(image => image.Length > 0) == true;
            await PopulateApplicationAnswers(viewModel);
            ViewBag.AvailableTags = await tagService.GetAll();
            return View(viewModel);
        }

        try
        {
            var imageResult = await SynchronizeImages(dreamId, imageOrder, newImages);
            if (imageResult.Status == DreamServiceStatus.NotFound) return NotFound();
            if (imageResult.Status == DreamServiceStatus.NotAllowed) return Forbid();
            if (!string.IsNullOrWhiteSpace(imageResult.CleanupWarning))
                TempData["DreamImageWarning"] = imageResult.CleanupWarning;
        }
        catch (ImageValidationException ex)
        {
            TempData["DreamImageError"] = ex.Message;
        }
        catch (BunnyStorageException ex)
        {
            TempData["DreamImageError"] = ex.Message;
        }

        return RedirectToAction(nameof(Details), new { id = dreamId });
    }

    // GET: Dream/Edit/5
    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null)
            return NotFound();

        // Check cloud edit deadline
        var cloud = await cloudService.GetById(cloudNameService.CloudID);
        if (!User.IsInRole(Constants.AdminRole) && !cloud.IsBeforeEditDeadline(appTime))
        {
            return BadRequest("The editing deadline for this cloud has passed.");
        }

        var result = await dreamService.GetFull(id.Value);
        if (result.Status == DreamServiceStatus.NotFound) return NotFound();
        if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();

        result.Dream!.SelectedTagIds = result.Dream.Tags.Select(t => t.ID).ToList();
        await PopulateApplicationAnswers(result.Dream);
        ViewBag.AvailableTags = await tagService.GetAll();

        return View(result.Dream);
    }

    // POST: Dream/Edit/5
    // To protect from overposting attacks, enable the specific properties you want to bind to.
    // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ImageSanitizer.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImageSanitizer.MaxRequestBytes)]
    public async Task<IActionResult> Edit(
        int id,
        [Bind("ID,Name,BudgetItems,Dreamers,SelectedTagIds,ApplicationAnswers")] DreamViewModel viewModel,
        [FromForm(Name = "newImages")] IFormFile[]? newImages,
        [FromForm(Name = "imageOrder")] string[]? imageOrder)
    {
        if (id != viewModel.ID)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            ViewBag.UploadedImagesNotRetained = newImages?.Any(image => image.Length > 0) == true;
            await PopulateApplicationAnswers(viewModel);
            await PopulateDreamImages(viewModel, imageOrder);
            ViewBag.AvailableTags = await tagService.GetAll();
            return View(viewModel);
        }

        // Check cloud edit deadline before attempting update
        var cloud = await cloudService.GetById(cloudNameService.CloudID);
        if (!User.IsInRole(Constants.AdminRole) && !cloud.IsBeforeEditDeadline(appTime))
        {
            return BadRequest("The editing deadline for this cloud has passed.");
        }

        try
        {
            var result = await dreamService.Update(viewModel);
            if (result.Status == DreamServiceStatus.NotFound) return NotFound();
            if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();
            var imageResult = await SynchronizeImages(viewModel.ID, imageOrder, newImages);
            if (imageResult.Status == DreamServiceStatus.NotFound) return NotFound();
            if (imageResult.Status == DreamServiceStatus.NotAllowed) return Forbid();
            if (!string.IsNullOrWhiteSpace(imageResult.CleanupWarning))
                TempData["DreamImageWarning"] = imageResult.CleanupWarning;
        }
        catch (Exception ex) when (ex is ImageValidationException
                              or BunnyStorageException
                              or DreamApplicationAnswerValidationException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            ViewBag.UploadedImagesNotRetained = newImages?.Any(image => image.Length > 0) == true;
            await PopulateApplicationAnswers(viewModel);
            await PopulateDreamImages(viewModel, imageOrder);
            ViewBag.AvailableTags = await tagService.GetAll();
            return View(viewModel);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!dreamService.DreamExists(viewModel.ID, cloudNameService.CloudID))
            {
                return NotFound();
            }
            else
            {
                throw;
            }
        }
        return RedirectToAction(nameof(Details), new { id = viewModel.ID });
    }

    private async Task PopulateApplicationAnswers(DreamViewModel viewModel)
    {
        var existingValues = viewModel.ApplicationAnswers
            .GroupBy(answer => answer.FieldID)
            .ToDictionary(group => group.Key, group => group.Last().Value);
        var fields = await applicationFieldService.GetAll();

        viewModel.ApplicationAnswers = fields.Select(field => new DreamApplicationAnswerViewModel
        {
            FieldID = field.ID,
            Title = field.Title,
            HelpText = field.HelpText,
            MaxCharacters = field.MaxCharacters,
            Value = existingValues.GetValueOrDefault(field.ID, string.Empty)
        }).ToList();
    }

    private async Task PopulateDreamImages(DreamViewModel viewModel, IReadOnlyList<string>? imageOrder = null)
    {
        var result = await dreamService.GetFull(viewModel.ID);
        if (result.Status == DreamServiceStatus.Success)
        {
            var images = result.Dream!.Images;
            if (imageOrder == null)
            {
                viewModel.Images = images;
                return;
            }

            var imagesById = images.ToDictionary(image => image.ID);
            var orderedImages = new List<DreamImageViewModel>();
            foreach (var selection in imageOrder)
            {
                if (selection.StartsWith("existing:", StringComparison.Ordinal) &&
                    int.TryParse(selection.AsSpan("existing:".Length), out var imageId) &&
                    imagesById.Remove(imageId, out var image))
                {
                    orderedImages.Add(image);
                }
            }

            viewModel.Images = orderedImages;
        }
    }

    private Task<ImageSyncResult> SynchronizeImages(
        int dreamId,
        string[]? imageOrder,
        IFormFile[]? newImages)
    {
        return imageService.SynchronizeAsync(
            dreamId,
            imageOrder ?? [],
            newImages ?? []);
    }

    // GET: Dream/Delete/5
    public async Task<IActionResult> Delete(int? id)
    {
        if (id == null)
            return NotFound();

        var result = await dreamService.GetForDelete(id.Value);
        if (result.Status == DreamServiceStatus.NotFound) return NotFound();
        if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();

        return View(result.Dream);
    }

    // POST: Dream/Delete/5
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        var result = await dreamService.Delete(id);
        if (result.Status == DreamServiceStatus.NotFound) return NotFound();
        if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();

        return RedirectToAction("Index", "Cloud");
    }

    // GET: Dream/Cancel/5
    public async Task<IActionResult> Cancel(int? id)
    {
        if (id == null)
            return NotFound();

        var result = await dreamService.GetForCancel(id.Value);
        if (result.Status == DreamServiceStatus.NotFound) return NotFound();
        if (result.Status == DreamServiceStatus.NotAllowed) return Forbid();

        return View(result.Dream);
    }

    // POST: Dream/Cancel/5
    [HttpPost, ActionName("Cancel")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelConfirmed(int id)
    {
        var result = await dreamService.Cancel(id);
        return result.Status switch
        {
            DreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id }),
            DreamServiceStatus.NotFound => NotFound(),
            DreamServiceStatus.NotAllowed => Forbid(),
            _ => BadRequest("Unable to cancel dream.")
        };
    }

    // POST: Dream/Publish/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Publish(int id)
    {
        var result = await dreamService.Publish(id);
        return result.Status switch
        {
            DreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id = id }),
            DreamServiceStatus.NotFound => NotFound(),
            DreamServiceStatus.NotAllowed => Forbid(),
            DreamServiceStatus.InvalidRequestedBudget => BadRequest("The total requested budget must be greater than 0 before publishing."),
            DreamServiceStatus.MissingApplicationAnswers => BadRequest("Complete all dream application fields before publishing."),
            _ => BadRequest("Unable to publish dream.")
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnToDraft(int id)
    {
        var result = await dreamService.ReturnToDraft(id);
        return result.Status switch
        {
            DreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id }),
            DreamServiceStatus.NotFound => NotFound(),
            DreamServiceStatus.NotAllowed => Forbid(),
            _ => BadRequest("Unable to return dream to draft.")
        };
    }

    [HttpPost]
    [Authorize(Roles = Constants.AdminRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Hide(int id)
    {
        var result = await dreamService.SetDreamStatusTo(id, DreamStatus.Hidden);
        return result.Status switch
        {
            DreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id = id }),
            DreamServiceStatus.NotFound => NotFound(),
            DreamServiceStatus.NotAllowed => Forbid(),
            _ => BadRequest("Unable to hide dream.")
        };
    }

    [HttpPost]
    [Authorize(Roles = Constants.AdminRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnHide(int id)
    {
        var result = await dreamService.SetDreamStatusTo(id, DreamStatus.Draft);
        return result.Status switch
        {
            DreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id = id }),
            DreamServiceStatus.NotFound => NotFound(),
            DreamServiceStatus.NotAllowed => Forbid(),
            _ => BadRequest("Unable to hide dream.")
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FindDreamer([FromBody] FindDreamerViewModel request)
    {
        var dreamID = request.DreamID;
        var email = request.Email;

        // Check data
        if (string.IsNullOrWhiteSpace(email) || dreamID < 0)
        {
            return BadRequest("Invalid data provided.");
        }

        // The lookup reveals whether an email is registered, so only allow it for users
        // who may create a dream (DreamID = 0) or edit the dreamers of an existing one.
        Func<string, bool> isAlreadyDreamer;
        if (dreamID == 0)
        {
            if (await GetCreateDreamGuardResult() is { } guardResult)
                return guardResult;
            // The creator is always the main dreamer
            isAlreadyDreamer = userId => userId == GetCurrentUserId();
        }
        else
        {
            var result = await dreamService.GetFull(dreamID);
            if (result.Status == DreamServiceStatus.NotFound)
                return NotFound("Dream not found or you do not have access to it.");
            if (result.Status == DreamServiceStatus.NotAllowed ||
                !await dreamService.CanUserEditDreamers(result.Dream!, User))
                return new ForbiddenResult("You are not allowed to add dreamers to this dream.");
            isAlreadyDreamer = userId => result.Dream!.Dreamers.Any(d => d.UserID == userId);
        }

        // Check user stuff
        var userToAdd = await userManager.FindByEmailAsync(email);
        if (userToAdd == null)
        {
            return NotFound("User not found.");
        }
        if (userToAdd.EmailConfirmed == false)
        {
            return BadRequest("This user has not confirmed their email address and cannot be added as a dreamer.");
        }
        if (isAlreadyDreamer(userToAdd.Id))
        {
            return BadRequest("This user is already a dreamer for this dream.");
        }
        var userToAddClaims = await userManager.GetClaimsAsync(userToAdd);
        bool hasJoinedCloud = userToAddClaims.Any(c => c.Type == Constants.JOINED_CLOUD_CLAIM && c.Value == cloudNameService.CloudID.ToString());
        if (!hasJoinedCloud)
        {
            return BadRequest("This user has not joined the cloud and cannot be added as a dreamer.");
        }

        // All good, add the dreamer
        var newDreamer = new DreamerViewModel
        {
            UserID = userToAdd.Id,
            Name = userToAdd.Name,
            DreamID = dreamID,
            IsMainDreamer = false
        };

        ViewData["canEditDreamers"] = true; // Needed for the delete button to be shown
        return PartialView("~/Views/Shared/EditorTemplates/DreamerSingle.cshtml", newDreamer);
    }

    /// <summary>
    /// Renders a blank editor row for a budget item.
    /// </summary>
    [Authorize]
    public PartialViewResult NewBudgetItem()
    {
        return PartialView("~/Views/Shared/EditorTemplates/BudgetItemViewModel.cshtml", new BudgetItemViewModel());
    }

    [HttpGet]
    public async Task<IActionResult> GetFundingModal(int dreamId)
    {
        var userId = GetCurrentUserId() ?? throw new UnauthorizedAccessException("Not logged in");
        var result = await dreamFundingService.GetFundingModal(dreamId, userId);
        return result.Status switch
        {
            FundDreamServiceStatus.Success => PartialView("_FundingModal", result.ViewModel),
            FundDreamServiceStatus.CantFundDream => BadRequest(result.Message),
            FundDreamServiceStatus.NoActiveFundingRound => BadRequest(result.Message),
            FundDreamServiceStatus.WalletNotFound => BadRequest(result.Message),
            _ => BadRequest("Unable to load funding data." + result.Message)
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Fund(int dreamId, decimal amount)
    {
        var userId = GetCurrentUserId() ?? throw new UnauthorizedAccessException("Not logged in");
        var result = await dreamFundingService.FundDream(dreamId, amount, userId);
        return result.Status switch
        {
            FundDreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id = dreamId }),
            FundDreamServiceStatus.CantFundDream => BadRequest(),
            FundDreamServiceStatus.InvalidAmount => BadRequest(result.Message),
            FundDreamServiceStatus.WalletNotFound => BadRequest(result.Message),
            FundDreamServiceStatus.InsufficientFunds => BadRequest(result.Message),
            FundDreamServiceStatus.ExceedsRoundLimit => BadRequest(result.Message),
            FundDreamServiceStatus.NoActiveFundingRound => BadRequest(result.Message),
            _ => BadRequest("Unable to fund dream." + result.Message)
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetFavorite(int id, bool isFavorite)
    {
        if (cloudNameService.CloudID <= 0)
            return NotFound();

        var userId = GetCurrentUserId();
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var result = await favoriteDreamService.SetFavoriteAsync(
            cloudNameService.CloudID,
            id,
            userId,
            User,
            isFavorite);

        return result.Status switch
        {
            FavoriteDreamServiceStatus.Success => RedirectToAction(nameof(Details), new { id }),
            FavoriteDreamServiceStatus.NotFound => NotFound(),
            FavoriteDreamServiceStatus.NotAllowed => Forbid(),
            _ => BadRequest("Unable to update favorite.")
        };
    }


    private string? GetCurrentUserId() => userManager.GetUserId(User);

    private async Task<IActionResult?> GetCreateDreamGuardResult()
    {
        if (!await cloudService.UserHasJoinedCloud(User))
            return Problem("You have not joined this cloud yet, so you are not allowed to create a dream here.");

        if (!User.IsInRole(Constants.AdminRole) && !await cloudService.IsDreamingPeriodActive(cloudNameService.CloudID))
            return Problem("The dreaming period is not active, so you are not allowed to create a dream here.");

        return null;
    }
}