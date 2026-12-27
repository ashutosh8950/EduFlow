using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;

namespace EduFlow.Application.Services;

public sealed record AdmissionsAnalyticsApplicationStatusCount(AdmissionStatus Status, int Count);

public sealed record AdmissionsAnalyticsCourseData(
    int CourseId,
    string CourseCode,
    string CourseName,
    int TotalSeats,
    int OpenSeats,
    int OBCSeats,
    int SCSeats,
    int STSeats,
    int EWSSeats,
    bool Published,
    int Allocated,
    int Accepted,
    int PendingOffers,
    int Declined,
    int ExpiredOrReleased,
    int Waitlisted);

public sealed record AdmissionsAnalyticsCategoryData(
    ApplicantCategory Category,
    int Allocated,
    int Accepted);

public sealed record AdmissionsAnalyticsRepositoryData(
    IReadOnlyList<AdmissionsAnalyticsApplicationStatusCount> ApplicationStatuses,
    IReadOnlyList<AdmissionsAnalyticsCourseData> Courses,
    IReadOnlyList<AdmissionsAnalyticsCategoryData> Categories);

public sealed record AdmissionsAnalyticsFunnelItemDto(AdmissionStatus Status, int Count);

public sealed record AdmissionsAnalyticsCourseDto(
    int CourseId,
    string CourseCode,
    string CourseName,
    int TotalSeats,
    int Allocated,
    int Accepted,
    int PendingOffers,
    int Declined,
    int ExpiredOrReleased,
    int Waitlisted,
    int VacantSeats,
    bool Published);

public sealed record AdmissionsAnalyticsCategoryDto(
    ApplicantCategory Category,
    int Seats,
    int Allocated,
    int Accepted);

public sealed record AdmissionsAnalyticsTotalsDto(
    int TotalApplications,
    int TotalSeats,
    int Allocated,
    int Accepted,
    int PendingOffers,
    int Declined,
    int ExpiredOrReleased,
    int Waitlisted,
    int VacantSeats);

public sealed record AdmissionsAnalyticsDto(
    IReadOnlyList<AdmissionsAnalyticsFunnelItemDto> ApplicationFunnel,
    IReadOnlyList<AdmissionsAnalyticsCourseDto> Courses,
    IReadOnlyList<AdmissionsAnalyticsCategoryDto> Categories,
    AdmissionsAnalyticsTotalsDto Totals);

public interface IAdmissionsAnalyticsRepository
{
    Task<AdmissionsAnalyticsRepositoryData> GetAsync(CancellationToken cancellationToken);
}

public interface IAdmissionsAnalyticsService
{
    Task<AdmissionsAnalyticsDto> GetAsync(CancellationToken cancellationToken);
}

public sealed class AdmissionsAnalyticsService(IAdmissionsAnalyticsRepository repository) : IAdmissionsAnalyticsService
{
    public async Task<AdmissionsAnalyticsDto> GetAsync(CancellationToken cancellationToken)
    {
        var data = await repository.GetAsync(cancellationToken);
        var funnel = Enum.GetValues<AdmissionStatus>()
            .Select(status => new AdmissionsAnalyticsFunnelItemDto(
                status,
                data.ApplicationStatuses.FirstOrDefault(item => item.Status == status)?.Count ?? 0))
            .ToArray();

        var courses = data.Courses
            .Select(course => new AdmissionsAnalyticsCourseDto(
                course.CourseId,
                course.CourseCode,
                course.CourseName,
                course.TotalSeats,
                course.Allocated,
                course.Accepted,
                course.PendingOffers,
                course.Declined,
                course.ExpiredOrReleased,
                course.Waitlisted,
                Math.Max(0, course.TotalSeats - course.Accepted - course.PendingOffers),
                course.Published))
            .ToArray();

        var categoryData = data.Categories.ToDictionary(item => item.Category);
        var publishedCourses = data.Courses.Where(course => course.Published).ToArray();
        var categories = Enum.GetValues<ApplicantCategory>()
            .Select(category => new AdmissionsAnalyticsCategoryDto(
                category,
                publishedCourses.Sum(course => category switch
                {
                    ApplicantCategory.General => course.OpenSeats,
                    ApplicantCategory.OBC => course.OBCSeats,
                    ApplicantCategory.SC => course.SCSeats,
                    ApplicantCategory.ST => course.STSeats,
                    ApplicantCategory.EWS => course.EWSSeats,
                    _ => 0
                }),
                categoryData.GetValueOrDefault(category)?.Allocated ?? 0,
                categoryData.GetValueOrDefault(category)?.Accepted ?? 0))
            .ToArray();

        var totals = new AdmissionsAnalyticsTotalsDto(
            funnel.Sum(item => item.Count),
            courses.Sum(course => course.TotalSeats),
            courses.Sum(course => course.Allocated),
            courses.Sum(course => course.Accepted),
            courses.Sum(course => course.PendingOffers),
            courses.Sum(course => course.Declined),
            courses.Sum(course => course.ExpiredOrReleased),
            courses.Sum(course => course.Waitlisted),
            courses.Sum(course => course.VacantSeats));

        return new AdmissionsAnalyticsDto(funnel, courses, categories, totals);
    }
}
