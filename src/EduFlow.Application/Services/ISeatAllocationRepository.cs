using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;

namespace EduFlow.Application.Services;

public interface ISeatAllocationRepository
{
    Task<CourseSeatPlan?> GetSeatPlanAsync(int courseId, CancellationToken cancellationToken);
    Task<bool> CourseExistsAsync(int courseId, CancellationToken cancellationToken);
    Task<bool> HasPublishedAllocationAsync(int courseId, CancellationToken cancellationToken);
    Task<IReadOnlyList<int>> GetPublishedCourseIdsAsync(CancellationToken cancellationToken);
    Task<string?> GetPublishedRunActorUserIdAsync(int courseId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AdmissionApplication>> GetApprovedApplicationsAsync(int courseId, CancellationToken cancellationToken);
    Task<AdmissionApplication?> GetApplicationAsync(long applicationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ApplicationAllocation>> GetCurrentAllocationsAsync(int courseId, CancellationToken cancellationToken);
    Task<AllocationRun?> GetRunAsync(long runId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AllocationRun>> GetRunHistoryAsync(int courseId, int take, CancellationToken cancellationToken);
    Task<AllocationPublishPersistenceResult> PublishAsync(
        int courseId,
        string actorUserId,
        string idempotencyKey,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        CancellationToken cancellationToken);
    Task<ApplicationAllocation?> GetAllocationForStudentAsync(
        long applicationId,
        string studentUserId,
        CancellationToken cancellationToken);
    Task<OfferActionPersistenceResult> RespondToOfferAsync(
        long applicationId,
        string studentUserId,
        OfferResponseAction action,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        Func<SeatAllocationResult, ReleasedSeat, SeatAllocationPromotionResult> promote,
        CancellationToken cancellationToken);
    Task<OfferExpiryPersistenceResult> ExpireOffersAsync(
        int courseId,
        string actorUserId,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        Func<SeatAllocationResult, ReleasedSeat, SeatAllocationPromotionResult> promote,
        CancellationToken cancellationToken);
    Task<bool> SaveSeatPlanAsync(CourseSeatPlan seatPlan, byte[] originalRowVersion, CancellationToken cancellationToken);
    Task<bool> CreateSeatPlanAsync(CourseSeatPlan seatPlan, CancellationToken cancellationToken);
    Task<bool> SaveMeritReviewAsync(AdmissionApplication application, byte[] originalRowVersion, CancellationToken cancellationToken);
    Task AddRunAsync(AllocationRun run, CancellationToken cancellationToken);
}
