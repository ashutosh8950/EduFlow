using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public sealed class AdmissionsAnalyticsRepository(ApplicationDbContext dbContext) : IAdmissionsAnalyticsRepository
{
    public async Task<AdmissionsAnalyticsRepositoryData> GetAsync(CancellationToken cancellationToken)
    {
        var statusCounts = await dbContext.AdmissionApplications
            .AsNoTracking()
            .GroupBy(application => application.Status)
            .Select(group => new AdmissionsAnalyticsApplicationStatusCount(group.Key, group.Count()))
            .ToListAsync(cancellationToken);

        var publishedCourseIds = await dbContext.AllocationRuns
            .AsNoTracking()
            .Select(run => run.CourseId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var courseData = await dbContext.Courses
            .AsNoTracking()
            .Select(course => new
            {
                course.CourseId,
                course.Code,
                course.Name,
                TotalSeats = course.SeatPlan == null ? 0 : course.SeatPlan.TotalSeats,
                OpenSeats = course.SeatPlan == null ? 0 : course.SeatPlan.OpenSeats,
                OBCSeats = course.SeatPlan == null ? 0 : course.SeatPlan.OBCSeats,
                SCSeats = course.SeatPlan == null ? 0 : course.SeatPlan.SCSeats,
                STSeats = course.SeatPlan == null ? 0 : course.SeatPlan.STSeats,
                EWSSeats = course.SeatPlan == null ? 0 : course.SeatPlan.EWSSeats
            })
            .ToListAsync(cancellationToken);

        var allocationCounts = await dbContext.ApplicationAllocations
            .AsNoTracking()
            .GroupBy(allocation => allocation.CourseId)
            .Select(group => new
            {
                CourseId = group.Key,
                Allocated = group.Count(item => item.Outcome == AllocationOutcome.Allocated),
                Accepted = group.Count(item =>
                    item.Outcome == AllocationOutcome.Allocated && item.OfferResponse == AllocationOfferResponse.Accepted),
                PendingOffers = group.Count(item =>
                    item.Outcome == AllocationOutcome.Allocated && item.OfferResponse == AllocationOfferResponse.Pending),
                Declined = group.Count(item =>
                    item.Outcome == AllocationOutcome.Released && item.OfferResponse == AllocationOfferResponse.Declined),
                ExpiredOrReleased = group.Count(item =>
                    item.Outcome == AllocationOutcome.Released && item.OfferResponse != AllocationOfferResponse.Declined),
                Waitlisted = group.Count(item => item.Outcome == AllocationOutcome.Waitlisted)
            })
            .ToDictionaryAsync(item => item.CourseId, cancellationToken);

        var categoryCounts = await dbContext.ApplicationAllocations
            .AsNoTracking()
            .Where(allocation => dbContext.AllocationRuns.Any(run => run.CourseId == allocation.CourseId))
            .GroupBy(allocation => allocation.ApplicantCategory)
            .Select(group => new AdmissionsAnalyticsCategoryData(
                group.Key,
                group.Count(item => item.Outcome == AllocationOutcome.Allocated),
                group.Count(item =>
                    item.Outcome == AllocationOutcome.Allocated && item.OfferResponse == AllocationOfferResponse.Accepted)))
            .ToListAsync(cancellationToken);

        var courses = courseData
            .Select(course =>
            {
                allocationCounts.TryGetValue(course.CourseId, out var counts);
                return new AdmissionsAnalyticsCourseData(
                    course.CourseId,
                    course.Code,
                    course.Name,
                    course.TotalSeats,
                    course.OpenSeats,
                    course.OBCSeats,
                    course.SCSeats,
                    course.STSeats,
                    course.EWSSeats,
                    publishedCourseIds.Contains(course.CourseId),
                    counts?.Allocated ?? 0,
                    counts?.Accepted ?? 0,
                    counts?.PendingOffers ?? 0,
                    counts?.Declined ?? 0,
                    counts?.ExpiredOrReleased ?? 0,
                    counts?.Waitlisted ?? 0);
            })
            .OrderBy(course => course.CourseCode)
            .ThenBy(course => course.CourseId)
            .ToArray();

        return new AdmissionsAnalyticsRepositoryData(statusCounts, courses, categoryCounts);
    }
}
