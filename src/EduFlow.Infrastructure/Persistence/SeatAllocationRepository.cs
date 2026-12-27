using System.Data;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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

    public async Task<IReadOnlyList<int>> GetPublishedCourseIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.AllocationRuns
            .AsNoTracking()
            .Select(run => run.CourseId)
            .Distinct()
            .OrderBy(courseId => courseId)
            .ToListAsync(cancellationToken);

    public Task<string?> GetPublishedRunActorUserIdAsync(int courseId, CancellationToken cancellationToken) =>
        dbContext.AllocationRuns
            .AsNoTracking()
            .Where(run => run.CourseId == courseId)
            .OrderByDescending(run => run.CompletedUtc)
            .Select(run => run.TriggeredByUserId)
            .FirstOrDefaultAsync(cancellationToken);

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

    public async Task<AllocationPublishPersistenceResult> PublishAsync(
        int courseId,
        string actorUserId,
        string idempotencyKey,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        CancellationToken cancellationToken)
    {
        IDbContextTransaction? transaction = null;
        try
        {
            if (dbContext.Database.IsRelational())
            {
                transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                if (dbContext.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer" &&
                    !await AcquireCourseLockAsync(courseId, cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return new AllocationPublishPersistenceResult(
                        AllocationPublishPersistenceStatus.Conflict,
                        null,
                        "Another allocation publish is already in progress for this course.");
                }
            }

            var existingRun = await dbContext.AllocationRuns
                .SingleOrDefaultAsync(run => run.CourseId == courseId && run.IdempotencyKey == idempotencyKey, cancellationToken);
            if (existingRun is not null)
            {
                await CommitAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Replayed,
                    existingRun,
                    null);
            }

            if (await dbContext.AllocationRuns.AnyAsync(run => run.CourseId == courseId, cancellationToken))
            {
                await RollbackAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Conflict,
                    null,
                    "An allocation has already been published for this course.");
            }

            if (!await dbContext.Courses.AnyAsync(course => course.CourseId == courseId, cancellationToken))
            {
                await RollbackAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Rejected,
                    null,
                    "Course not found.");
            }

            var plan = await dbContext.CourseSeatPlans
                .SingleOrDefaultAsync(seatPlan => seatPlan.CourseId == courseId, cancellationToken);
            var seatPlan = new SeatAllocationSeatPlan(
                plan?.TotalSeats ?? 0,
                plan?.OpenSeats ?? 0,
                plan?.OBCSeats ?? 0,
                plan?.SCSeats ?? 0,
                plan?.STSeats ?? 0,
                plan?.EWSSeats ?? 0);
            if (seatPlan.TotalSeats == 0)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Rejected,
                    null,
                    "Allocation cannot be published because the course has zero total seats.");
            }

            var applications = await dbContext.AdmissionApplications
                .AsNoTracking()
                .Where(application => application.CourseId == courseId && application.Status == AdmissionStatus.Approved)
                .OrderBy(application => application.ApplicationId)
                .ToListAsync(cancellationToken);
            var candidates = applications.Select(application => new SeatAllocationCandidate(
                application.ApplicationId,
                application.Status,
                application.ApplicantCategory,
                application.CategoryVerified,
                application.MeritScore,
                application.SubmittedUtc,
                application.CreatedUtc)).ToArray();

            SeatAllocationResult allocation;
            try
            {
                allocation = allocate(seatPlan, candidates);
            }
            catch (ArgumentException exception)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Rejected,
                    null,
                    $"Allocation publish input is invalid: {exception.Message}");
            }

            if (allocation.Applicants.Length == 0)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new AllocationPublishPersistenceResult(
                    AllocationPublishPersistenceStatus.Rejected,
                    null,
                    "Allocation cannot be published because there are no eligible applicants.");
            }

            var fingerprint = ComputeFingerprint(seatPlan, candidates);
            var allocatedCount = allocation.Applicants.Count(applicant => applicant.Outcome == AllocationOutcome.Allocated);
            var waitlistedCount = allocation.Applicants.Count(applicant => applicant.Outcome == AllocationOutcome.Waitlisted);
            var run = new AllocationRun
            {
                CourseId = courseId,
                TriggeredByUserId = actorUserId,
                StartedUtc = now,
                CompletedUtc = now,
                Mode = AllocationRunMode.Committed,
                SeatPlanVersion = NormalizeVersion(plan?.RowVersion),
                IdempotencyKey = idempotencyKey,
                InputFingerprint = fingerprint,
                InputSnapshotSummary = JsonSerializer.Serialize(candidates.Select(candidate => new
                {
                    candidate.ApplicationId,
                    candidate.Category,
                    candidate.MeritScore,
                    RankingTimestampUtc = candidate.SubmittedUtc ?? candidate.CreatedUtc
                })),
                ResultSummary = JsonSerializer.Serialize(new
                {
                    Allocated = allocatedCount,
                    Waitlisted = waitlistedCount,
                    VacantSeats = Math.Max(0, seatPlan.TotalSeats - allocatedCount)
                }),
                EligibleCount = allocation.Applicants.Length,
                AllocatedCount = allocatedCount,
                WaitlistedCount = waitlistedCount,
                VacantSeatCount = Math.Max(0, seatPlan.TotalSeats - allocatedCount)
            };
            dbContext.AllocationRuns.Add(run);
            await dbContext.SaveChangesAsync(cancellationToken);

            var deadline = now.AddDays(offerDays);
            foreach (var applicant in allocation.Applicants)
            {
                var runItem = new AllocationRunItem
                {
                    RunId = run.RunId,
                    ApplicationId = applicant.ApplicationId,
                    Category = applicant.Category,
                    MeritScore = applicant.MeritScore,
                    RankingTimestampUtc = applicant.RankingTimestampUtc,
                    OverallMeritRank = applicant.MeritRank,
                    Outcome = applicant.Outcome,
                    SeatPool = applicant.SeatPool,
                    OpenWaitlistRank = applicant.OpenWaitlistRank,
                    CategoryWaitlistRank = applicant.CategoryWaitlistRank
                };
                dbContext.AllocationRunItems.Add(runItem);

                dbContext.ApplicationAllocations.Add(new ApplicationAllocation
                {
                    ApplicationId = applicant.ApplicationId,
                    CourseId = courseId,
                    ApplicantCategory = applicant.Category,
                    Outcome = applicant.Outcome,
                    SeatPool = applicant.SeatPool,
                    OverallMeritRank = applicant.MeritRank,
                    OpenWaitlistRank = applicant.OpenWaitlistRank,
                    CategoryWaitlistRank = applicant.CategoryWaitlistRank,
                    LastRunId = run.RunId,
                    UpdatedUtc = now,
                    OfferDeadlineUtc = applicant.Outcome == AllocationOutcome.Allocated ? deadline : null,
                    OfferResponse = applicant.Outcome == AllocationOutcome.Allocated ? AllocationOfferResponse.Pending : null
                });
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            var offerCreatedApplicationIds = allocation.Applicants
                .Where(applicant => applicant.Outcome == AllocationOutcome.Allocated)
                .Select(applicant => applicant.ApplicationId)
                .ToArray();
            var notifications = await BuildNotificationDataAsync(
                courseId,
                offerCreatedApplicationIds,
                AllocationNotificationKind.OfferCreated,
                cancellationToken);
            await CommitAsync(transaction, cancellationToken);
            return new AllocationPublishPersistenceResult(
                AllocationPublishPersistenceStatus.Published,
                run,
                null,
                notifications);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            await RollbackAsync(transaction, cancellationToken);
            return new AllocationPublishPersistenceResult(
                AllocationPublishPersistenceStatus.Conflict,
                null,
                "Another allocation publish already committed for this course or idempotency key.");
        }
        catch
        {
            await RollbackAsync(transaction, cancellationToken);
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    public Task<ApplicationAllocation?> GetAllocationForStudentAsync(
        long applicationId,
        string studentUserId,
        CancellationToken cancellationToken) =>
        dbContext.ApplicationAllocations
            .AsNoTracking()
            .Include(allocation => allocation.Application)
            .SingleOrDefaultAsync(
                allocation => allocation.ApplicationId == applicationId &&
                    allocation.Application!.StudentUserId == studentUserId,
                cancellationToken);

    public async Task<OfferActionPersistenceResult> RespondToOfferAsync(
        long applicationId,
        string studentUserId,
        OfferResponseAction action,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        Func<SeatAllocationResult, ReleasedSeat, SeatAllocationPromotionResult> promote,
        CancellationToken cancellationToken)
    {
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await BeginCourseTransactionAsyncForApplication(applicationId, cancellationToken);
            var allocation = await dbContext.ApplicationAllocations
                .Include(item => item.Application)
                .SingleOrDefaultAsync(item => item.ApplicationId == applicationId, cancellationToken);
            if (allocation?.Application is null || allocation.Application.StudentUserId != studentUserId)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(
                    OfferActionPersistenceStatus.Rejected,
                    null,
                    "Allocation offer not found for this student.");
            }

            if (!await dbContext.AllocationRuns.AnyAsync(run => run.CourseId == allocation.CourseId, cancellationToken))
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(
                    OfferActionPersistenceStatus.Rejected,
                    null,
                    "The allocation run is not published.");
            }

            if (action == OfferResponseAction.Accept &&
                allocation.Outcome == AllocationOutcome.Allocated &&
                allocation.OfferResponse == AllocationOfferResponse.Accepted)
            {
                await CommitAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(OfferActionPersistenceStatus.Idempotent, allocation, null);
            }
            if (action == OfferResponseAction.Decline &&
                allocation.Outcome == AllocationOutcome.Released &&
                allocation.OfferResponse == AllocationOfferResponse.Declined)
            {
                await CommitAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(OfferActionPersistenceStatus.Idempotent, allocation, null);
            }
            if (allocation.Outcome != AllocationOutcome.Allocated ||
                allocation.OfferResponse != AllocationOfferResponse.Pending)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(
                    OfferActionPersistenceStatus.Conflict,
                    null,
                    "This offer can no longer be changed.");
            }
            if (allocation.OfferDeadlineUtc is null || allocation.OfferDeadlineUtc <= now)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(
                    OfferActionPersistenceStatus.Conflict,
                    null,
                    "This offer has expired.");
            }

            if (action == OfferResponseAction.Accept)
            {
                allocation.OfferResponse = AllocationOfferResponse.Accepted;
                allocation.UpdatedUtc = now;
                await dbContext.SaveChangesAsync(cancellationToken);
                await CommitAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(OfferActionPersistenceStatus.Applied, allocation, null);
            }

            var plan = await dbContext.CourseSeatPlans.SingleOrDefaultAsync(
                seatPlan => seatPlan.CourseId == allocation.CourseId,
                cancellationToken);
            if (plan is null)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferActionPersistenceResult(
                    OfferActionPersistenceStatus.Rejected,
                    null,
                    "The course seat plan is missing.");
            }

            var batch = await ApplyReleaseBatchAsync(
                allocation.CourseId,
                studentUserId,
                now,
                offerDays,
                [new ReleaseRequest(applicationId, AllocationOfferResponse.Declined)],
                plan,
                allocate,
                promote,
                cancellationToken);
            var notifications = await BuildNotificationDataAsync(
                allocation.CourseId,
                batch.PromotedApplicationIds,
                AllocationNotificationKind.OfferPromoted,
                cancellationToken);
            await CommitAsync(transaction, cancellationToken);
            return new OfferActionPersistenceResult(
                OfferActionPersistenceStatus.Applied,
                batch.Allocations[applicationId],
                null,
                notifications);
        }
        catch (CourseLockUnavailableException)
        {
            return new OfferActionPersistenceResult(
                OfferActionPersistenceStatus.Conflict,
                null,
                "Another offer action is already in progress for this course.");
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            await RollbackAsync(transaction, cancellationToken);
            return new OfferActionPersistenceResult(
                OfferActionPersistenceStatus.Conflict,
                null,
                "The offer response conflicted with another course update.");
        }
        catch (DbUpdateException)
        {
            await RollbackAsync(transaction, cancellationToken);
            return new OfferActionPersistenceResult(
                OfferActionPersistenceStatus.Rejected,
                null,
                "The offer response could not be committed.");
        }
        catch
        {
            await RollbackAsync(transaction, cancellationToken);
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    public async Task<OfferExpiryPersistenceResult> ExpireOffersAsync(
        int courseId,
        string actorUserId,
        DateTimeOffset now,
        int offerDays,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        Func<SeatAllocationResult, ReleasedSeat, SeatAllocationPromotionResult> promote,
        CancellationToken cancellationToken)
    {
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await BeginCourseTransactionAsync(courseId, cancellationToken);
            if (!await dbContext.AllocationRuns.AnyAsync(run => run.CourseId == courseId, cancellationToken))
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferExpiryPersistenceResult(false, 0, 0, "The allocation run is not published.");
            }

            var expired = await dbContext.ApplicationAllocations
                .Where(item => item.CourseId == courseId &&
                    item.Outcome == AllocationOutcome.Allocated &&
                    item.OfferResponse == AllocationOfferResponse.Pending &&
                    item.OfferDeadlineUtc != null && item.OfferDeadlineUtc < now)
                .OrderBy(item => item.OfferDeadlineUtc)
                .ThenBy(item => item.ApplicationId)
                .ToListAsync(cancellationToken);
            if (expired.Count == 0)
            {
                await CommitAsync(transaction, cancellationToken);
                return new OfferExpiryPersistenceResult(true, 0, 0, null);
            }

            var plan = await dbContext.CourseSeatPlans.SingleOrDefaultAsync(
                seatPlan => seatPlan.CourseId == courseId,
                cancellationToken);
            if (plan is null)
            {
                await RollbackAsync(transaction, cancellationToken);
                return new OfferExpiryPersistenceResult(false, 0, 0, "The course seat plan is missing.");
            }

            var batch = await ApplyReleaseBatchAsync(
                courseId,
                actorUserId,
                now,
                offerDays,
                expired.Select(item => new ReleaseRequest(item.ApplicationId, AllocationOfferResponse.Expired)).ToArray(),
                plan,
                allocate,
                promote,
                cancellationToken);
            var notifications = (await BuildNotificationDataAsync(
                    courseId,
                    expired.Select(item => item.ApplicationId).ToArray(),
                    AllocationNotificationKind.OfferExpired,
                    cancellationToken))
                .Concat(await BuildNotificationDataAsync(
                    courseId,
                    batch.PromotedApplicationIds,
                    AllocationNotificationKind.OfferPromoted,
                    cancellationToken))
                .ToArray();
            await CommitAsync(transaction, cancellationToken);
            return new OfferExpiryPersistenceResult(true, expired.Count, batch.PromotedCount, null, notifications);
        }
        catch (CourseLockUnavailableException)
        {
            return new OfferExpiryPersistenceResult(false, 0, 0, "Another offer action is already in progress for this course.");
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            await RollbackAsync(transaction, cancellationToken);
            return new OfferExpiryPersistenceResult(false, 0, 0, "Offer expiry conflicted with another course update.");
        }
        catch (DbUpdateException)
        {
            await RollbackAsync(transaction, cancellationToken);
            return new OfferExpiryPersistenceResult(false, 0, 0, "Offer expiry could not be committed.");
        }
        catch
        {
            await RollbackAsync(transaction, cancellationToken);
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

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

    private async Task<ReleaseBatchResult> ApplyReleaseBatchAsync(
        int courseId,
        string actorUserId,
        DateTimeOffset now,
        int offerDays,
        IReadOnlyList<ReleaseRequest> releases,
        CourseSeatPlan plan,
        Func<SeatAllocationSeatPlan, IReadOnlyList<SeatAllocationCandidate>, SeatAllocationResult> allocate,
        Func<SeatAllocationResult, ReleasedSeat, SeatAllocationPromotionResult> promote,
        CancellationToken cancellationToken)
    {
        _ = allocate;
        var currentState = await LoadCurrentAllocationStateAsync(courseId, plan, cancellationToken);
        var currentResult = currentState.Result;
        var audits = new List<PromotionWorkItem>();
        foreach (var release in releases)
        {
            var releasedApplicant = currentResult.Applicants.SingleOrDefault(
                applicant => applicant.ApplicationId == release.ApplicationId);
            if (releasedApplicant is null ||
                releasedApplicant.Outcome != AllocationOutcome.Allocated ||
                releasedApplicant.SeatPool is null)
            {
                continue;
            }

            var before = currentResult;
            var promotion = promote(
                before,
                new ReleasedSeat(releasedApplicant.SeatPool.Value, releasedApplicant.ApplicationId));
            currentResult = promotion.Allocation;
            if (promotion.PromotedApplicationId is long promotedApplicationId)
            {
                var promotedApplicant = before.Applicants.Single(applicant => applicant.ApplicationId == promotedApplicationId);
                audits.Add(new PromotionWorkItem(
                    releasedApplicant.ApplicationId,
                    promotedApplicationId,
                    releasedApplicant.SeatPool.Value,
                    GetPoolRank(promotedApplicant, releasedApplicant.SeatPool.Value)));
            }
        }

        var allocatedCount = currentResult.Applicants.Count(applicant => applicant.Outcome == AllocationOutcome.Allocated);
        var waitlistedCount = currentResult.Applicants.Count(applicant => applicant.Outcome == AllocationOutcome.Waitlisted);
        var promotionRun = new AllocationRun
        {
            CourseId = courseId,
            TriggeredByUserId = actorUserId,
            StartedUtc = now,
            CompletedUtc = now,
            Mode = AllocationRunMode.Promotion,
            SeatPlanVersion = NormalizeVersion(plan.RowVersion),
            IdempotencyKey = $"promotion-{Guid.NewGuid():N}",
            InputFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"promotion:{courseId}:{now.UtcDateTime.Ticks}:{string.Join(',', releases.Select(item => item.ApplicationId))}"))).ToLowerInvariant(),
            InputSnapshotSummary = JsonSerializer.Serialize(releases.Select(item => new
            {
                item.ApplicationId,
                item.Response
            })),
            ResultSummary = JsonSerializer.Serialize(new
            {
                Allocated = allocatedCount,
                Waitlisted = waitlistedCount,
                Promoted = audits.Count
            }),
            EligibleCount = currentResult.Applicants.Length,
            AllocatedCount = allocatedCount,
            WaitlistedCount = waitlistedCount,
            VacantSeatCount = Math.Max(0, currentResult.SeatPlan.TotalSeats - allocatedCount)
        };
        dbContext.AllocationRuns.Add(promotionRun);
        await dbContext.SaveChangesAsync(cancellationToken);

        var releasedResponses = releases.ToDictionary(item => item.ApplicationId, item => item.Response);
        var promotedIds = audits.Select(item => item.PromotedApplicationId).ToHashSet();
        var finalById = currentResult.Applicants.ToDictionary(item => item.ApplicationId);
        var deadline = now.AddDays(offerDays);
        foreach (var allocation in currentState.Allocations.Values)
        {
            var final = finalById[allocation.ApplicationId];
            var changed = allocation.Outcome != final.Outcome ||
                allocation.SeatPool != final.SeatPool ||
                allocation.OverallMeritRank != final.MeritRank ||
                allocation.OpenWaitlistRank != final.OpenWaitlistRank ||
                allocation.CategoryWaitlistRank != final.CategoryWaitlistRank;
            if (!changed)
            {
                continue;
            }

            allocation.Outcome = final.Outcome;
            allocation.SeatPool = final.SeatPool;
            allocation.OverallMeritRank = final.MeritRank;
            allocation.OpenWaitlistRank = final.OpenWaitlistRank;
            allocation.CategoryWaitlistRank = final.CategoryWaitlistRank;
            allocation.UpdatedUtc = now;
            allocation.LastRunId = promotionRun.RunId;
            if (promotedIds.Contains(allocation.ApplicationId))
            {
                allocation.OfferDeadlineUtc = deadline;
                allocation.OfferResponse = AllocationOfferResponse.Pending;
            }
            else if (releasedResponses.TryGetValue(allocation.ApplicationId, out var response))
            {
                allocation.OfferDeadlineUtc = null;
                allocation.OfferResponse = response;
            }
            else if (final.Outcome == AllocationOutcome.Waitlisted)
            {
                allocation.OfferDeadlineUtc = null;
                allocation.OfferResponse = null;
            }
        }

        foreach (var audit in audits)
        {
            dbContext.AllocationPromotionAudits.Add(new AllocationPromotionAudit
            {
                RunId = promotionRun.RunId,
                CourseId = courseId,
                ReleasedApplicationId = audit.ReleasedApplicationId,
                PromotedApplicationId = audit.PromotedApplicationId,
                SeatPool = audit.SeatPool,
                PriorWaitlistRank = audit.PriorWaitlistRank,
                ActorUserId = actorUserId,
                PromotedUtc = now
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new ReleaseBatchResult(
            currentState.Allocations,
            audits.Count,
            promotionRun.RunId,
            audits.Select(audit => audit.PromotedApplicationId).ToArray());
    }

    private async Task<CurrentAllocationState> LoadCurrentAllocationStateAsync(
        int courseId,
        CourseSeatPlan plan,
        CancellationToken cancellationToken)
    {
        var allocations = await dbContext.ApplicationAllocations
            .Where(item => item.CourseId == courseId)
            .ToListAsync(cancellationToken);
        var applicationIds = allocations.Select(item => item.ApplicationId).ToArray();
        var items = await dbContext.AllocationRunItems
            .Where(item => applicationIds.Contains(item.ApplicationId))
            .OrderBy(item => item.RunId)
            .ToListAsync(cancellationToken);
        var itemByApplication = items
            .GroupBy(item => item.ApplicationId)
            .ToDictionary(group => group.Key, group => group.First());
        var applicants = allocations.Select(allocation =>
        {
            if (!itemByApplication.TryGetValue(allocation.ApplicationId, out var item))
            {
                throw new InvalidOperationException($"Allocation run item is missing for application {allocation.ApplicationId}.");
            }

            return new SeatAllocationApplicantResult(
                allocation.ApplicationId,
                allocation.ApplicantCategory,
                item.MeritScore,
                item.RankingTimestampUtc,
                allocation.OverallMeritRank,
                allocation.Outcome,
                allocation.SeatPool,
                allocation.OpenWaitlistRank,
                allocation.CategoryWaitlistRank);
        }).ToImmutableArray();
        return new CurrentAllocationState(
            new SeatAllocationResult(
                new SeatAllocationSeatPlan(
                    plan.TotalSeats,
                    plan.OpenSeats,
                    plan.OBCSeats,
                    plan.SCSeats,
                    plan.STSeats,
                    plan.EWSSeats),
                applicants),
            allocations.ToDictionary(item => item.ApplicationId));
    }

    private async Task<IReadOnlyList<AllocationNotificationData>> BuildNotificationDataAsync(
        int courseId,
        IReadOnlyList<long> applicationIds,
        AllocationNotificationKind kind,
        CancellationToken cancellationToken)
    {
        if (applicationIds.Count == 0)
        {
            return [];
        }

        var rows = await (
            from allocation in dbContext.ApplicationAllocations
            join application in dbContext.AdmissionApplications
                on allocation.ApplicationId equals application.ApplicationId
            join user in dbContext.Users
                on application.StudentUserId equals user.Id
            join course in dbContext.Courses
                on allocation.CourseId equals course.CourseId
            where allocation.CourseId == courseId && applicationIds.Contains(allocation.ApplicationId)
            select new
            {
                allocation.ApplicationId,
                user.Email,
                user.FirstName,
                user.LastName,
                CourseName = course.Name,
                allocation.OfferDeadlineUtc
            }).ToListAsync(cancellationToken);

        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Email))
            .Select(row => new AllocationNotificationData(
                kind,
                row.Email!,
                $"{row.FirstName} {row.LastName}".Trim(),
                row.CourseName,
                $"APP-{row.ApplicationId:D8}",
                row.OfferDeadlineUtc))
            .ToArray();
    }

    private async Task<IDbContextTransaction?> BeginCourseTransactionAsyncForApplication(
        long applicationId,
        CancellationToken cancellationToken)
    {
        var courseId = await dbContext.ApplicationAllocations
            .Where(item => item.ApplicationId == applicationId)
            .Select(item => (int?)item.CourseId)
            .SingleOrDefaultAsync(cancellationToken);
        return courseId is null
            ? null
            : await BeginCourseTransactionAsync(courseId.Value, cancellationToken);
    }

    private async Task<IDbContextTransaction?> BeginCourseTransactionAsync(
        int courseId,
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            return null;
        }

        var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (dbContext.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer" &&
            !await AcquireCourseLockAsync(courseId, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
            throw new CourseLockUnavailableException();
        }

        return transaction;
    }

    private static int GetPoolRank(SeatAllocationApplicantResult applicant, AllocationSeatPool pool) =>
        pool == AllocationSeatPool.Open
            ? applicant.OpenWaitlistRank ?? throw new InvalidOperationException("Open waitlist rank is missing.")
            : applicant.CategoryWaitlistRank ?? throw new InvalidOperationException("Category waitlist rank is missing.");

    private sealed record ReleaseRequest(long ApplicationId, AllocationOfferResponse Response);

    private sealed record PromotionWorkItem(
        long ReleasedApplicationId,
        long PromotedApplicationId,
        AllocationSeatPool SeatPool,
        int PriorWaitlistRank);

    private sealed record CurrentAllocationState(
        SeatAllocationResult Result,
        Dictionary<long, ApplicationAllocation> Allocations);

    private sealed record ReleaseBatchResult(
        Dictionary<long, ApplicationAllocation> Allocations,
        int PromotedCount,
        long PromotionRunId,
        IReadOnlyList<long> PromotedApplicationIds);

    private sealed class CourseLockUnavailableException : Exception
    {
    }

    private async Task<bool> AcquireCourseLockAsync(int courseId, CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = dbContext.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000; SELECT @result;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = $"EduFlow:SeatAllocation:Course:{courseId}";
        command.Parameters.Add(parameter);
        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        return result >= 0;
    }

    private static string ComputeFingerprint(
        SeatAllocationSeatPlan seatPlan,
        IReadOnlyList<SeatAllocationCandidate> candidates)
    {
        var payload = JsonSerializer.Serialize(new
        {
            seatPlan,
            Candidates = candidates.Select(candidate => new
            {
                candidate.ApplicationId,
                candidate.Status,
                candidate.Category,
                candidate.CategoryVerified,
                candidate.MeritScore,
                candidate.SubmittedUtc,
                candidate.CreatedUtc
            })
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static byte[] NormalizeVersion(byte[]? rowVersion) =>
        rowVersion is { Length: 8 } ? rowVersion.ToArray() : new byte[8];

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.GetBaseException() is Microsoft.Data.SqlClient.SqlException sqlException &&
        (sqlException.Number is 2601 or 2627);

    private static async Task CommitAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private static async Task RollbackAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
        }
    }
}
