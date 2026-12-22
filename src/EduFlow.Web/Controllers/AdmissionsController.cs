using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduFlow.Web.Controllers;

[Authorize(Policy = "CanReviewApplications")]
public sealed class AdmissionsController(IAdmissionApplicationService admissionService) : Controller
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
            a.Status, a.RowVersion, a.StatusHistory);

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
}
