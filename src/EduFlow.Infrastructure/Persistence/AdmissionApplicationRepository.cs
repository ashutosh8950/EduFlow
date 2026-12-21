using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public sealed class AdmissionApplicationRepository(ApplicationDbContext dbContext) : IAdmissionApplicationRepository
{
    public async Task<IReadOnlyList<AdmissionApplication>> GetForStudentAsync(string studentUserId, CancellationToken cancellationToken) =>
        await LoadApplications(dbContext.AdmissionApplications.AsNoTracking().Where(a => a.StudentUserId == studentUserId))
            .OrderByDescending(a => a.CreatedUtc).ToListAsync(cancellationToken);

    public Task<AdmissionApplication?> GetForStudentAsync(long applicationId, string studentUserId, CancellationToken cancellationToken) =>
        LoadApplications(dbContext.AdmissionApplications.AsNoTracking().Where(a => a.ApplicationId == applicationId && a.StudentUserId == studentUserId))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<AdmissionApplication?> GetDraftForStudentAsync(long applicationId, string studentUserId, CancellationToken cancellationToken) =>
        LoadApplications(dbContext.AdmissionApplications.Where(a => a.ApplicationId == applicationId &&
            a.StudentUserId == studentUserId && a.Status == AdmissionStatus.Draft)).SingleOrDefaultAsync(cancellationToken);

    public Task<AdmissionApplication?> GetByIdAsync(long applicationId, CancellationToken cancellationToken) =>
        LoadApplications(dbContext.AdmissionApplications.Where(a => a.ApplicationId == applicationId)).SingleOrDefaultAsync(cancellationToken);

    public async Task<AdmissionApplicationPage> GetReviewQueueAsync(
        bool allStatuses,
        AdmissionApplicationSearchQuery query,
        CancellationToken cancellationToken)
    {
        query = query.Normalize();
        var applications =
            from application in dbContext.AdmissionApplications.AsNoTracking()
            join user in dbContext.Users.AsNoTracking() on application.StudentUserId equals user.Id
            join course in dbContext.Courses.AsNoTracking() on application.CourseId equals course.CourseId
            select new { application, user, course };

        if (!allStatuses)
        {
            applications = applications.Where(a => a.application.Status == AdmissionStatus.Submitted ||
                a.application.Status == AdmissionStatus.UnderReview);
        }

        if (query.Status is not null)
        {
            applications = applications.Where(a => a.application.Status == query.Status.Value);
        }

        if (query.CourseId is not null)
        {
            applications = applications.Where(a => a.application.CourseId == query.CourseId.Value);
        }

        if (query.SubmittedFromUtc is not null)
        {
            applications = applications.Where(a => a.application.SubmittedUtc >= query.SubmittedFromUtc.Value);
        }

        if (query.SubmittedToUtc is not null)
        {
            applications = applications.Where(a => a.application.SubmittedUtc < query.SubmittedToUtc.Value);
        }

        if (query.Search is not null)
        {
            var referenceId = ParseReferenceId(query.Search);
            applications = applications.Where(a =>
                (referenceId != null && a.application.ApplicationId == referenceId) ||
                (a.user.FirstName + " " + a.user.LastName).Contains(query.Search) ||
                a.user.Email!.Contains(query.Search) ||
                a.course.Code.Contains(query.Search) ||
                a.course.Name.Contains(query.Search));
        }

        var totalCount = await applications.CountAsync(cancellationToken);
        var totalPages = Math.Max((int)Math.Ceiling(totalCount / (double)query.PageSize), 1);
        var effectivePage = totalCount == 0 ? 1 : Math.Min(query.Page, totalPages);
        var ordered = query.SortBy switch
        {
            "reference" => query.SortDescending
                ? applications.OrderByDescending(a => a.application.ApplicationId).ThenByDescending(a => a.application.CreatedUtc)
                : applications.OrderBy(a => a.application.ApplicationId).ThenBy(a => a.application.CreatedUtc),
            "student" => query.SortDescending
                ? applications.OrderByDescending(a => a.user.LastName).ThenByDescending(a => a.user.FirstName).ThenByDescending(a => a.application.ApplicationId)
                : applications.OrderBy(a => a.user.LastName).ThenBy(a => a.user.FirstName).ThenBy(a => a.application.ApplicationId),
            "course" => query.SortDescending
                ? applications.OrderByDescending(a => a.course.Name).ThenByDescending(a => a.application.ApplicationId)
                : applications.OrderBy(a => a.course.Name).ThenBy(a => a.application.ApplicationId),
            "status" => query.SortDescending
                ? applications.OrderByDescending(a => a.application.Status).ThenByDescending(a => a.application.ApplicationId)
                : applications.OrderBy(a => a.application.Status).ThenBy(a => a.application.ApplicationId),
            _ => query.SortDescending
                ? applications.OrderByDescending(a => a.application.SubmittedUtc ?? a.application.CreatedUtc).ThenByDescending(a => a.application.ApplicationId)
                : applications.OrderBy(a => a.application.SubmittedUtc ?? a.application.CreatedUtc).ThenBy(a => a.application.ApplicationId)
        };

        var rows = await ordered
            .Skip((effectivePage - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(a => new
            {
                a.application.ApplicationId,
                a.user.FirstName,
                a.user.LastName,
                StudentEmail = a.user.Email,
                a.course.Code,
                CourseName = a.course.Name,
                a.application.CreatedUtc,
                a.application.SubmittedUtc,
                a.application.Status
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(a => new ReviewApplicationListDto(
            a.ApplicationId,
            $"APP-{a.ApplicationId:D8}",
            $"{a.FirstName} {a.LastName}".Trim(),
            a.StudentEmail ?? string.Empty,
            a.Code,
            a.CourseName,
            a.CreatedUtc,
            a.SubmittedUtc,
            a.Status)).ToArray();

        return new AdmissionApplicationPage(items, effectivePage, query.PageSize, totalCount);
    }

    public async Task<IReadOnlyList<ApplicationCourseOptionDto>> GetApplicationCourseOptionsAsync(CancellationToken cancellationToken) =>
        await dbContext.Courses.AsNoTracking()
            .Where(course => dbContext.AdmissionApplications.Any(application => application.CourseId == course.CourseId))
            .OrderBy(course => course.Name)
            .Select(course => new ApplicationCourseOptionDto(course.CourseId, course.Code, course.Name))
            .ToListAsync(cancellationToken);

    public async Task<AdministratorDashboardData> GetAdministratorDashboardAsync(
        int recentLimit,
        CancellationToken cancellationToken)
    {
        recentLimit = Math.Clamp(recentLimit, 1, 50);

        var counts = await dbContext.AdmissionApplications
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Submitted = group.Count(application => application.Status == AdmissionStatus.Submitted),
                UnderReview = group.Count(application => application.Status == AdmissionStatus.UnderReview),
                Approved = group.Count(application => application.Status == AdmissionStatus.Approved),
                Rejected = group.Count(application => application.Status == AdmissionStatus.Rejected)
            })
            .SingleOrDefaultAsync(cancellationToken);

        var activeCourses = await dbContext.Courses
            .AsNoTracking()
            .CountAsync(course => course.IsActive, cancellationToken);

        var recentApplications = await (
            from application in dbContext.AdmissionApplications.AsNoTracking()
            join user in dbContext.Users.AsNoTracking() on application.StudentUserId equals user.Id
            join course in dbContext.Courses.AsNoTracking() on application.CourseId equals course.CourseId
            orderby (application.UpdatedUtc ?? application.CreatedUtc) descending
            select new AdministratorRecentApplicationData(
                application.ApplicationId,
                user.FirstName + " " + user.LastName,
                course.Name,
                application.Status,
                application.CreatedUtc,
                application.SubmittedUtc)
        ).Take(recentLimit).ToListAsync(cancellationToken);

        return new AdministratorDashboardData(
            counts?.Total ?? 0,
            counts?.Submitted ?? 0,
            counts?.UnderReview ?? 0,
            counts?.Approved ?? 0,
            counts?.Rejected ?? 0,
            activeCourses,
            recentApplications);
    }

    public Task<bool> ExistsForCourseAsync(string studentUserId, int courseId, CancellationToken cancellationToken) =>
        dbContext.AdmissionApplications.AnyAsync(a => a.StudentUserId == studentUserId && a.CourseId == courseId, cancellationToken);

    public Task<AdmissionApplication?> GetDraftForCourseAsync(string studentUserId, int courseId, CancellationToken cancellationToken) =>
        dbContext.AdmissionApplications.Include(a => a.Course).Include(a => a.StatusHistory)
            .SingleOrDefaultAsync(a => a.StudentUserId == studentUserId && a.CourseId == courseId && a.Status == AdmissionStatus.Draft, cancellationToken);

    public Task<Course?> GetActiveCourseAsync(int courseId, CancellationToken cancellationToken) =>
        dbContext.Courses.SingleOrDefaultAsync(c => c.CourseId == courseId && c.IsActive, cancellationToken);

    public async Task<bool> AddAsync(AdmissionApplication application, CancellationToken cancellationToken)
    {
        if (application.Course is not null)
        {
            dbContext.Entry(application.Course).State = EntityState.Unchanged;
        }
        dbContext.AdmissionApplications.Add(application);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<bool> UpdateAsync(AdmissionApplication application, byte[] originalRowVersion, CancellationToken cancellationToken)
    {
        dbContext.Entry(application).Property(a => a.RowVersion).OriginalValue = originalRowVersion;
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<bool> SaveReviewAsync(AdmissionApplication application, ApplicationStatusHistory history, byte[] originalRowVersion, CancellationToken cancellationToken)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        dbContext.Entry(application).Property(a => a.RowVersion).OriginalValue = originalRowVersion;
        dbContext.ApplicationStatusHistory.Add(history);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }
            dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    private static IQueryable<AdmissionApplication> LoadApplications(IQueryable<AdmissionApplication> query) =>
        query.Include(a => a.Course).Include(a => a.StatusHistory);

    private static long? ParseReferenceId(string search)
    {
        var value = search.StartsWith("APP-", StringComparison.OrdinalIgnoreCase) ? search[4..] : search;
        return long.TryParse(value, out var id) ? id : null;
    }

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 } ||
        exception.InnerException?.InnerException is SqlException { Number: 2601 or 2627 };
}
