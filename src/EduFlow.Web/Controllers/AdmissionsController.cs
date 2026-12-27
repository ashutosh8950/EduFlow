using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace EduFlow.Web.Controllers;

[Authorize(Policy = "CanReviewApplications")]
public sealed class AdmissionsController(
    IAdmissionApplicationService admissionService,
    ISeatAllocationService seatAllocationService,
    ICourseService courseService,
    UserManager<ApplicationUser> userManager,
    SeatAllocationOptions allocationOptions,
    IAdmissionsAnalyticsService analyticsService) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(
        string? search,
        AdmissionStatus? status,
        int? courseId,
        DateTime? submittedFrom,
        DateTime? submittedTo,
        string sortBy = "submissionDate",
        bool sortDescending = true,
        int page = 1,
        int pageSize = AdmissionApplicationSearchQuery.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var allStatuses = User.IsInRole(RoleNames.Administrator);
        var query = new AdmissionApplicationSearchQuery(
            search,
            status,
            courseId,
            ToUtcStart(submittedFrom),
            ToUtcEnd(submittedTo),
            sortBy,
            sortDescending,
            page,
            pageSize).Normalize();
        var results = await admissionService.GetReviewQueueAsync(allStatuses, query, cancellationToken);
        var courses = await admissionService.GetApplicationCourseOptionsAsync(cancellationToken);
        var model = new AdmissionsQueueViewModel
        {
            Applications = results.Items.Select(ToListItem).ToArray(),
            Courses = courses.Select(course => new AdmissionCourseFilterViewModel(course.CourseId, course.Code, course.Name)).ToArray(),
            Search = query.Search,
            Status = query.Status,
            CourseId = query.CourseId,
            SubmittedFrom = submittedFrom,
            SubmittedTo = submittedTo,
            SortBy = query.SortBy,
            SortDescending = query.SortDescending,
            Page = results.Page,
            PageSize = results.PageSize,
            TotalCount = results.TotalCount,
            TotalPages = results.TotalPages
        };
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Details(long id, CancellationToken cancellationToken)
    {
        var application = await admissionService.GetReviewApplicationAsync(id, cancellationToken);
        return application is null ? NotFound() : View(ToDetails(application));
    }

    [HttpGet]
    public async Task<IActionResult> Review(long id, CancellationToken cancellationToken)
    {
        var application = await admissionService.GetReviewApplicationAsync(id, cancellationToken);
        if (application is null)
        {
            return NotFound();
        }

        var model = ToReviewModel(application);
        return model.AllowedTransitions.Count == 0
            ? RedirectToAction(nameof(Details), new { id })
            : View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(ReviewApplicationViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return View(model);
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (userId is null) return Challenge();

        var result = await admissionService.ReviewAsync(userId, model.ApplicationId,
            new ReviewApplicationInput(model.ToStatus, model.PublicMessage, model.InternalNote, model.RowVersion), cancellationToken);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "The review could not be saved.");
            return View(model);
        }

        TempData["SuccessMessage"] = "Application review saved.";
        return RedirectToAction(nameof(Details), new { id = model.ApplicationId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetMerit(MeritReviewViewModel model, CancellationToken cancellationToken)
    {
        var details = await admissionService.GetReviewApplicationAsync(model.ApplicationId, cancellationToken);
        if (details is null)
        {
            return NotFound();
        }

        if (!ModelState.IsValid || model.Category is null || model.MeritScore is null)
        {
            if (model.Category is null)
            {
                ModelState.AddModelError(nameof(model.Category), "Select an applicant category.");
            }
            if (model.MeritScore is null)
            {
                ModelState.AddModelError(nameof(model.MeritScore), "Enter a merit score.");
            }
            return View(nameof(Details), details);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return Challenge();
        }

        var result = await seatAllocationService.SetMeritReviewAsync(
            CurrentActor(userId),
            model.ApplicationId,
            model.Category.Value,
            model.MeritScore.Value,
            model.RowVersion,
            cancellationToken);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Category and merit could not be saved.");
            return View(nameof(Details), details);
        }

        TempData["SuccessMessage"] = "Category verified and merit score saved.";
        return RedirectToAction(nameof(Details), new { id = model.ApplicationId });
    }

    [HttpGet]
    public async Task<IActionResult> AllocationCourses(CancellationToken cancellationToken)
    {
        var courses = await admissionService.GetApplicationCourseOptionsAsync(cancellationToken);
        return View(courses.Select(course => new AllocationCourseViewModel(
            course.CourseId, course.Code, course.Name)).ToArray());
    }

    [HttpGet]
    public async Task<IActionResult> Analytics(CancellationToken cancellationToken)
    {
        return View(await analyticsService.GetAsync(cancellationToken));
    }

    [HttpGet]
    public async Task<IActionResult> Allocation(int id, CancellationToken cancellationToken)
    {
        if (id <= 0)
        {
            return NotFound();
        }

        return await BuildAllocationViewAsync(id, Guid.NewGuid().ToString("N"), cancellationToken);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PublishAllocation(
        int id,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await seatAllocationService.PublishAsync(
            CurrentActor(), id, idempotencyKey, cancellationToken);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Allocation could not be published.");
            return await BuildAllocationViewAsync(id, idempotencyKey, cancellationToken);
        }

        TempData["SuccessMessage"] = result.Value!.Replayed
            ? "The allocation publish request was already processed."
            : "Allocation published successfully.";
        return RedirectToAction(nameof(Allocation), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExpireOffers(int id, CancellationToken cancellationToken)
    {
        var result = await seatAllocationService.ExpireOffersAsync(CurrentActor(), id, cancellationToken);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Expired offers could not be processed.");
            return await BuildAllocationViewAsync(id, Guid.NewGuid().ToString("N"), cancellationToken);
        }

        TempData["SuccessMessage"] = $"Processed {result.Value!.ExpiredCount} expired offer(s) and promoted {result.Value.PromotedCount} applicant(s).";
        return RedirectToAction(nameof(Allocation), new { id });
    }

    private static ReviewApplicationListItemViewModel ToListItem(ReviewApplicationListDto a) =>
        new(a.ApplicationId, a.Reference, a.StudentName, a.StudentEmail, a.CourseCode, a.CourseName, a.CreatedUtc, a.SubmittedUtc, a.Status);

    private static DateTimeOffset? ToUtcStart(DateTime? value) => value is null
        ? null
        : new DateTimeOffset(DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Utc));

    private static DateTimeOffset? ToUtcEnd(DateTime? value) => value is null
        ? null
        : new DateTimeOffset(DateTime.SpecifyKind(value.Value.Date.AddDays(1), DateTimeKind.Utc));

    private static ReviewApplicationDetailsViewModel ToDetails(ReviewApplicationDto a) =>
        new(a.ApplicationId, a.Reference, a.CourseCode, a.CourseName, a.PersonalStatement, a.CreatedUtc, a.SubmittedUtc,
            a.Status, a.RowVersion, a.StatusHistory, a.Category, a.MeritScore, a.CategoryVerified);

    private static ReviewApplicationViewModel ToReviewModel(ReviewApplicationDto a)
    {
        var transitions = AdmissionStatusTransitions.GetReviewTargets(a.Status);
        return new ReviewApplicationViewModel
        {
            ApplicationId = a.ApplicationId,
            Reference = a.Reference,
            CourseCode = a.CourseCode,
            CourseName = a.CourseName,
            PersonalStatement = a.PersonalStatement,
            Status = a.Status,
            RowVersion = a.RowVersion,
            ToStatus = transitions.FirstOrDefault()
        };
    }

    private AllocationActor CurrentActor() => CurrentActor(
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty);

    private AllocationActor CurrentActor(string userId) => new(
        userId,
        new HashSet<string>(User.Claims
            .Where(claim => claim.Type == ClaimTypes.Role)
            .Select(claim => claim.Value), StringComparer.Ordinal));

    private async Task<IActionResult> BuildAllocationViewAsync(
        int courseId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var course = await courseService.GetByIdAsync(courseId, cancellationToken);
        if (course is null)
        {
            return NotFound();
        }

        var preview = await seatAllocationService.PreviewAsync(CurrentActor(), courseId, cancellationToken);
        var runHistory = await seatAllocationService.GetAllocationRunsAsync(CurrentActor(), courseId, 1, cancellationToken);
        var publishedRun = runHistory.Succeeded ? runHistory.Value?.FirstOrDefault() : null;
        var model = new AllocationPageViewModel
        {
            CourseId = courseId,
            CourseCode = course.Code,
            CourseName = course.Name,
            Preview = preview.Value,
            ApplicantNames = await GetApplicantNamesAsync(preview.Value, cancellationToken),
            IsPublished = publishedRun is not null,
            PublishedUtc = publishedRun?.CompletedUtc,
            ExpirySweepMinutes = allocationOptions.ExpirySweepMinutes,
            Error = ModelState.IsValid
                ? preview.Error
                : string.Join(" ", ModelState.Values
                    .SelectMany(value => value.Errors)
                    .Select(error => error.ErrorMessage)
                    .Where(message => !string.IsNullOrWhiteSpace(message))),
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
                ? Guid.NewGuid().ToString("N")
                : idempotencyKey
        };
        return View(model);
    }

    private async Task<IReadOnlyDictionary<long, string>> GetApplicantNamesAsync(
        AllocationPreviewDto? preview,
        CancellationToken cancellationToken)
    {
        if (preview is null)
        {
            return new Dictionary<long, string>();
        }

        var ids = preview.Result.Applicants.Select(item => item.ApplicationId)
            .Concat(preview.ExcludedApprovedApplications.Select(item => item.ApplicationId))
            .Distinct()
            .ToArray();
        var names = new Dictionary<long, string>();
        foreach (var applicationId in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var application = await admissionService.GetReviewApplicationAsync(applicationId, cancellationToken);
            if (application is null)
            {
                continue;
            }

            var user = await userManager.FindByIdAsync(application.StudentUserId);
            names[applicationId] = user is null
                ? "Student"
                : $"{user.FirstName} {user.LastName}".Trim();
        }

        return names;
    }
}
