using System.Data;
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
            await CommitAsync(transaction, cancellationToken);
            return new AllocationPublishPersistenceResult(
                AllocationPublishPersistenceStatus.Published,
                run,
                null);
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
