using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public sealed class SeatAllocationRepository(ApplicationDbContext dbContext) : ISeatAllocationRepository
{
    public Task<CourseSeatPlan?> GetSeatPlanAsync(int courseId, CancellationToken cancellationToken) =>
        dbContext.CourseSeatPlans.SingleOrDefaultAsync(plan => plan.CourseId == courseId, cancellationToken);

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

    public async Task AddRunAsync(AllocationRun run, CancellationToken cancellationToken)
    {
        dbContext.AllocationRuns.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}