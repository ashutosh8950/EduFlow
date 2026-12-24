using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public sealed class SeatAllocationRepository(ApplicationDbContext dbContext) : ISeatAllocationRepository
{
    public Task<CourseSeatPlan?> GetSeatPlanAsync(int courseId, CancellationToken cancellationToken) =>
        dbContext.CourseSeatPlans.SingleOrDefaultAsync(plan => plan.CourseId == courseId, cancellationToken);

    public Task<bool> CourseExistsAsync(int courseId, CancellationToken cancellationToken) =>
        dbContext.Courses.AnyAsync(course => course.CourseId == courseId, cancellationToken);

    public async Task<bool> HasPublishedAllocationAsync(int courseId, CancellationToken cancellationToken)
    {
        if (await dbContext.AllocationRuns.AnyAsync(run => run.CourseId == courseId, cancellationToken))
        {
            return true;
        }

        return await dbContext.ApplicationAllocations.AnyAsync(
            allocation => allocation.CourseId == courseId,
            cancellationToken);
    }

    public async Task<IReadOnlyList<AdmissionApplication>> GetApprovedApplicationsAsync(
        int courseId,
        CancellationToken cancellationToken) =>
        await dbContext.AdmissionApplications.AsNoTracking()
            .Where(application => application.CourseId == courseId && application.Status == AdmissionStatus.Approved)
            .OrderBy(application => application.ApplicationId)
            .ToListAsync(cancellationToken);

    public Task<AdmissionApplication?> GetApplicationAsync(long applicationId, CancellationToken cancellationToken) =>
        dbContext.AdmissionApplications.SingleOrDefaultAsync(application => application.ApplicationId == applicationId, cancellationToken);

    public async Task<IReadOnlyList<ApplicationAllocation>> GetCurrentAllocationsAsync(
        int courseId,
        CancellationToken cancellationToken) =>
        await dbContext.ApplicationAllocations.AsNoTracking()
            .Where(allocation => allocation.CourseId == courseId)
            .OrderBy(allocation => allocation.ApplicationId)
            .ToListAsync(cancellationToken);

    public Task<AllocationRun?> GetRunAsync(long runId, CancellationToken cancellationToken) =>
        dbContext.AllocationRuns.AsNoTracking()
            .Include(run => run.Items)
            .SingleOrDefaultAsync(run => run.RunId == runId, cancellationToken);

    public async Task<IReadOnlyList<AllocationRun>> GetRunHistoryAsync(
        int courseId,
        int take,
        CancellationToken cancellationToken) =>
        await dbContext.AllocationRuns.AsNoTracking()
            .Where(run => run.CourseId == courseId)
            .OrderByDescending(run => run.StartedUtc)
            .Take(Math.Clamp(take, 1, 100))
            .ToListAsync(cancellationToken);

    public async Task<bool> SaveSeatPlanAsync(
        CourseSeatPlan seatPlan,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        var entry = dbContext.Entry(seatPlan);
        if (entry.State == EntityState.Detached)
        {
            dbContext.CourseSeatPlans.Attach(seatPlan);
            entry.State = EntityState.Modified;
        }

        entry.Property(plan => plan.CourseId).IsModified = false;
        entry.Property(plan => plan.RowVersion).OriginalValue = originalRowVersion;
        entry.Property(plan => plan.RowVersion).IsModified = false;
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            entry.State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> CreateSeatPlanAsync(CourseSeatPlan seatPlan, CancellationToken cancellationToken)
    {
        dbContext.CourseSeatPlans.Add(seatPlan);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            dbContext.Entry(seatPlan).State = EntityState.Detached;
            return false;
        }
    }

    private static bool IsDuplicateKey(DbUpdateException exception) =>
        exception.GetBaseException() is Microsoft.Data.SqlClient.SqlException sqlException &&
        (sqlException.Number is 2601 or 2627);

    public async Task<bool> SaveMeritReviewAsync(
        AdmissionApplication application,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        dbContext.Entry(application).Property(item => item.RowVersion).OriginalValue = originalRowVersion;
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

    public async Task AddRunAsync(AllocationRun run, CancellationToken cancellationToken)
    {
        dbContext.AllocationRuns.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
