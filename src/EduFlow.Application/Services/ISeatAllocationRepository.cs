using EduFlow.Application.Domain;

namespace EduFlow.Application.Services;

public interface ISeatAllocationRepository
{
    Task<CourseSeatPlan?> GetSeatPlanAsync(int courseId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ApplicationAllocation>> GetCurrentAllocationsAsync(int courseId, CancellationToken cancellationToken);
    Task<AllocationRun?> GetRunAsync(long runId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AllocationRun>> GetRunHistoryAsync(int courseId, int take, CancellationToken cancellationToken);
    Task<bool> SaveSeatPlanAsync(CourseSeatPlan seatPlan, byte[] originalRowVersion, CancellationToken cancellationToken);
    Task AddRunAsync(AllocationRun run, CancellationToken cancellationToken);
}