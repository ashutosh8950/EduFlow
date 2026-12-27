using System.Collections.Immutable;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using Microsoft.Extensions.Logging;

namespace EduFlow.Application.Services;

public sealed record AllocationActor(string UserId, IReadOnlySet<string> Roles);

public sealed record CourseSeatPlanInput(
    int TotalSeats,
    int OpenSeats,
    int OBCSeats,
    int SCSeats,
    int STSeats,
    int EWSSeats,
    byte[]? RowVersion);

public sealed record CourseSeatPlanDto(
    int CourseId,
    int TotalSeats,
    int OpenSeats,
    int OBCSeats,
    int SCSeats,
    int STSeats,
    int EWSSeats,
    byte[] RowVersion,
    bool IsConfigured);

public sealed record ApplicantCategoryDto(long ApplicationId, ApplicantCategory? Category, byte[] RowVersion);

public sealed record MeritReviewDto(
    long ApplicationId,
    ApplicantCategory? Category,
    bool CategoryVerified,
    decimal? MeritScore,
    string? VerifiedByUserId,
    DateTimeOffset? VerifiedUtc,
    byte[] RowVersion);

public enum AllocationPreviewExclusionReason
{
    MissingCategory,
    CategoryNotVerified,
    MissingMeritScore
}

public sealed record AllocationPreviewExclusion(
    long ApplicationId,
    IReadOnlyList<AllocationPreviewExclusionReason> Reasons);

public sealed record AllocationPreviewDto(
    int CourseId,
    SeatAllocationResult Result,
    IReadOnlyList<AllocationPreviewExclusion> ExcludedApprovedApplications,
    string? SeatPlanMessage = null);

public sealed record AllocationPublishDto(
    long RunId,
    int EligibleCount,
    int AllocatedCount,
    int WaitlistedCount,
    int VacantSeatCount,
    DateTimeOffset StartedUtc,
    bool Replayed);

public sealed record AllocationRunSummaryDto(
    long RunId,
    int CourseId,
    string IdempotencyKey,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    int EligibleCount,
    int AllocatedCount,
    int WaitlistedCount,
    int VacantSeatCount);

public sealed record StudentAllocationDto(
    long ApplicationId,
    AllocationOutcome Outcome,
    AllocationSeatPool? SeatPool,
    int OverallMeritRank,
    int? OpenWaitlistRank,
    int? CategoryWaitlistRank,
    DateTimeOffset UpdatedUtc,
    DateTimeOffset? OfferDeadlineUtc,
    AllocationOfferResponse? OfferResponse);

public sealed class SeatAllocationOptions
{
    public int OfferDays { get; set; } = 7;
    public int ExpirySweepMinutes { get; set; } = 15;
    public bool AutoExpiryEnabled { get; set; } = true;
}

public enum OfferResponseAction
{
    Accept,
    Decline
}

public sealed record OfferExpiryDto(int ExpiredCount, int PromotedCount);

public enum OfferActionPersistenceStatus
{
    Applied,
    Idempotent,
    Conflict,
    Rejected
}

public sealed record OfferActionPersistenceResult(
    OfferActionPersistenceStatus Status,
    ApplicationAllocation? Allocation,
    string? Error,
    IReadOnlyList<AllocationNotificationData>? Notifications = null)
{
    public bool Succeeded => Status is OfferActionPersistenceStatus.Applied or OfferActionPersistenceStatus.Idempotent;
}

public sealed record OfferExpiryPersistenceResult(
    bool Succeeded,
    int ExpiredCount,
    int PromotedCount,
    string? Error,
    IReadOnlyList<AllocationNotificationData>? Notifications = null);

public enum AllocationPublishPersistenceStatus
{
    Published,
    Replayed,
    Conflict,
    Rejected
}

public sealed record AllocationPublishPersistenceResult(
    AllocationPublishPersistenceStatus Status,
    AllocationRun? Run,
    string? Error,
    IReadOnlyList<AllocationNotificationData>? Notifications = null)
{
    public bool Succeeded => Status is AllocationPublishPersistenceStatus.Published or AllocationPublishPersistenceStatus.Replayed;
}

public sealed record SeatAllocationServiceResult<T>(T? Value, string? Error, string? ErrorField, bool Conflict = false)
    where T : class
{
    public bool Succeeded => Value is not null && Error is null;
}

public interface ISeatAllocationService
{
    Task<SeatAllocationServiceResult<CourseSeatPlanDto>> GetSeatPlanAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<CourseSeatPlanDto>> UpdateSeatPlanAsync(
        AllocationActor actor,
        int courseId,
        CourseSeatPlanInput input,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<ApplicantCategoryDto>> DeclareCategoryAsync(
        AllocationActor actor,
        long applicationId,
        ApplicantCategory category,
        byte[] originalRowVersion,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<MeritReviewDto>> SetMeritReviewAsync(
        AllocationActor actor,
        long applicationId,
        ApplicantCategory category,
        decimal meritScore,
        byte[] originalRowVersion,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<AllocationPreviewDto>> PreviewAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<AllocationPublishDto>> PublishAsync(
        AllocationActor actor,
        int courseId,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<StudentAllocationDto>> GetStudentAllocationAsync(
        AllocationActor actor,
        long applicationId,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<IReadOnlyList<AllocationRunSummaryDto>>> GetAllocationRunsAsync(
        AllocationActor actor,
        int courseId,
        int take,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<StudentAllocationDto>> RespondToOfferAsync(
        AllocationActor actor,
        long applicationId,
        OfferResponseAction action,
        CancellationToken cancellationToken);

    Task<SeatAllocationServiceResult<OfferExpiryDto>> ExpireOffersAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken);
}

public sealed class SeatAllocationService(
    ISeatAllocationRepository repository,
    IAdmissionApplicationRepository admissionRepository,
    SeatAllocationEngine engine,
    TimeProvider timeProvider,
    SeatAllocationOptions allocationOptions,
    IAllocationNotifier? allocationNotifier = null,
    ILogger<SeatAllocationService>? logger = null) : ISeatAllocationService
{
    public async Task<SeatAllocationServiceResult<CourseSeatPlanDto>> GetSeatPlanAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator(actor))
        {
            return Failure<CourseSeatPlanDto>("Only an Administrator can view course seat plans.");
        }

        var plan = await repository.GetSeatPlanAsync(courseId, cancellationToken);
        if (plan is not null)
        {
            return Success(ToDto(plan, isConfigured: true));
        }

        if (!await repository.CourseExistsAsync(courseId, cancellationToken))
        {
            return Failure<CourseSeatPlanDto>("Seat plan or course not found.");
        }

        return Success(ToDto(new CourseSeatPlan { CourseId = courseId }, isConfigured: false));
    }

    public async Task<SeatAllocationServiceResult<CourseSeatPlanDto>> UpdateSeatPlanAsync(
        AllocationActor actor,
        int courseId,
        CourseSeatPlanInput input,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator(actor))
        {
            return Failure<CourseSeatPlanDto>("Only an Administrator can update course seat plans.");
        }

        var validation = ValidateSeatPlan(input);
        if (validation is not null)
        {
            return Failure<CourseSeatPlanDto>(validation.Value.Error, validation.Value.Field);
        }

        var plan = await repository.GetSeatPlanAsync(courseId, cancellationToken);
        if (plan is null)
        {
            if (!await repository.CourseExistsAsync(courseId, cancellationToken))
            {
                return Failure<CourseSeatPlanDto>("Seat plan or course not found.");
            }

            if (input.RowVersion is { Length: > 0 })
            {
                return Failure<CourseSeatPlanDto>("The seat plan changed in another request. Reload it and try again.", conflict: true);
            }

            if (await repository.HasPublishedAllocationAsync(courseId, cancellationToken))
            {
                return Failure<CourseSeatPlanDto>("Seat plans are locked after an allocation is published.");
            }

            plan = new CourseSeatPlan
            {
                CourseId = courseId,
                TotalSeats = input.TotalSeats,
                OpenSeats = input.OpenSeats,
                OBCSeats = input.OBCSeats,
                SCSeats = input.SCSeats,
                STSeats = input.STSeats,
                EWSSeats = input.EWSSeats
            };

            if (!await repository.CreateSeatPlanAsync(plan, cancellationToken))
            {
                return Failure<CourseSeatPlanDto>("The seat plan changed in another request. Reload it and try again.", conflict: true);
            }

            return Success(ToDto(plan, isConfigured: true));
        }
        if (await repository.HasPublishedAllocationAsync(courseId, cancellationToken))
        {
            return Failure<CourseSeatPlanDto>("Seat plans are locked after an allocation is published.");
        }

        if (input.RowVersion is not { Length: > 0 })
        {
            return Failure<CourseSeatPlanDto>("The seat plan changed in another request. Reload it and try again.", conflict: true);
        }

        plan.TotalSeats = input.TotalSeats;
        plan.OpenSeats = input.OpenSeats;
        plan.OBCSeats = input.OBCSeats;
        plan.SCSeats = input.SCSeats;
        plan.STSeats = input.STSeats;
        plan.EWSSeats = input.EWSSeats;

        if (!await repository.SaveSeatPlanAsync(plan, input.RowVersion ?? [], cancellationToken))
        {
            return Failure<CourseSeatPlanDto>("The seat plan changed in another request. Reload it and try again.", conflict: true);
        }

        return Success(ToDto(plan, isConfigured: true));
    }

    public async Task<SeatAllocationServiceResult<ApplicantCategoryDto>> DeclareCategoryAsync(
        AllocationActor actor,
        long applicationId,
        ApplicantCategory category,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        if (!HasRole(actor, RoleNames.Student))
        {
            return Failure<ApplicantCategoryDto>("Only a Student can declare an applicant category.");
        }
        if (!Enum.IsDefined(category))
        {
            return Failure<ApplicantCategoryDto>("Applicant category is invalid.", nameof(category));
        }

        var application = await admissionRepository.GetDraftForStudentAsync(applicationId, actor.UserId, cancellationToken);
        if (application is null)
        {
            return Failure<ApplicantCategoryDto>("Editable application not found.");
        }
        if (await repository.HasPublishedAllocationAsync(application.CourseId, cancellationToken))
        {
            return Failure<ApplicantCategoryDto>("Application details are locked after an allocation is published.");
        }

        application.ApplicantCategory = category;
        application.CategoryVerified = false;
        application.CategoryVerifiedByUserId = null;
        application.CategoryVerifiedUtc = null;
        application.MeritScore = null;
        application.UpdatedUtc = timeProvider.GetUtcNow();
        if (!await admissionRepository.UpdateAsync(application, originalRowVersion, cancellationToken))
        {
            return Failure<ApplicantCategoryDto>("The application changed in another request. Reload it and try again.", conflict: true);
        }

        return Success(new ApplicantCategoryDto(application.ApplicationId, application.ApplicantCategory, application.RowVersion));
    }

    public async Task<SeatAllocationServiceResult<MeritReviewDto>> SetMeritReviewAsync(
        AllocationActor actor,
        long applicationId,
        ApplicantCategory category,
        decimal meritScore,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        if (!IsAdmissionsReviewer(actor))
        {
            return Failure<MeritReviewDto>("Only an Admissions Officer or Administrator can verify merit data.");
        }
        if (!Enum.IsDefined(category))
        {
            return Failure<MeritReviewDto>("Applicant category is invalid.", nameof(category));
        }
        if (meritScore is < 0m or > 100m || decimal.Round(meritScore, 2) != meritScore)
        {
            return Failure<MeritReviewDto>("Merit score must be between 0 and 100 with at most two decimal places.", nameof(meritScore));
        }

        var application = await repository.GetApplicationAsync(applicationId, cancellationToken);
        if (application is null)
        {
            return Failure<MeritReviewDto>("Application not found.");
        }
        if (application.Status != AdmissionStatus.Approved)
        {
            return Failure<MeritReviewDto>("Merit data can only be set for Approved applications.");
        }
        if (await repository.HasPublishedAllocationAsync(application.CourseId, cancellationToken))
        {
            return Failure<MeritReviewDto>("Merit data is locked after an allocation is published.");
        }

        var verifiedUtc = timeProvider.GetUtcNow();
        application.ApplicantCategory = category;
        application.CategoryVerified = true;
        application.MeritScore = meritScore;
        application.CategoryVerifiedByUserId = actor.UserId;
        application.CategoryVerifiedUtc = verifiedUtc;
        application.UpdatedUtc = verifiedUtc;
        if (!await repository.SaveMeritReviewAsync(application, originalRowVersion, cancellationToken))
        {
            return Failure<MeritReviewDto>("The application changed in another request. Reload it and try again.", conflict: true);
        }

        return Success(new MeritReviewDto(
            application.ApplicationId,
            application.ApplicantCategory,
            application.CategoryVerified,
            application.MeritScore,
            application.CategoryVerifiedByUserId,
            application.CategoryVerifiedUtc,
            application.RowVersion));
    }

    public async Task<SeatAllocationServiceResult<AllocationPreviewDto>> PreviewAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken)
    {
        if (!IsAdmissionsReviewer(actor))
        {
            return Failure<AllocationPreviewDto>("Only an Admissions Officer or Administrator can preview allocations.");
        }

        var plan = await repository.GetSeatPlanAsync(courseId, cancellationToken);
        var isConfigured = plan is not null;
        plan ??= new CourseSeatPlan { CourseId = courseId };

        var approvedApplications = await repository.GetApprovedApplicationsAsync(courseId, cancellationToken);
        var candidates = approvedApplications.Select(application => new SeatAllocationCandidate(
            application.ApplicationId,
            application.Status,
            application.ApplicantCategory,
            application.CategoryVerified,
            application.MeritScore,
            application.SubmittedUtc,
            application.CreatedUtc)).ToImmutableArray();

        SeatAllocationResult allocation;
        try
        {
            allocation = engine.Allocate(new SeatAllocationInput(
                new SeatAllocationSeatPlan(
                    plan.TotalSeats,
                    plan.OpenSeats,
                    plan.OBCSeats,
                    plan.SCSeats,
                    plan.STSeats,
                    plan.EWSSeats),
                candidates));
        }
        catch (ArgumentException exception)
        {
            return Failure<AllocationPreviewDto>($"Allocation preview input is invalid: {exception.Message}");
        }

        var excluded = approvedApplications
            .Select(application => new AllocationPreviewExclusion(
                application.ApplicationId,
                GetExclusionReasons(application)))
            .Where(item => item.Reasons.Count > 0)
            .ToArray();

        return Success(new AllocationPreviewDto(
            courseId,
            allocation,
            excluded,
            isConfigured ? null : "No seat plan is configured for this course; preview uses zero seats."));
    }

    public async Task<SeatAllocationServiceResult<AllocationPublishDto>> PublishAsync(
        AllocationActor actor,
        int courseId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!IsAdmissionsReviewer(actor))
        {
            return Failure<AllocationPublishDto>("Only an Admissions Officer or Administrator can publish allocations.");
        }
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
        {
            return Failure<AllocationPublishDto>("A valid idempotency key is required.", nameof(idempotencyKey));
        }

        var persistence = await repository.PublishAsync(
            courseId,
            actor.UserId,
            idempotencyKey,
            timeProvider.GetUtcNow(),
            Math.Max(0, allocationOptions.OfferDays),
            (seatPlan, candidates) => engine.Allocate(new SeatAllocationInput(
                seatPlan,
                candidates.ToImmutableArray())),
            cancellationToken);

        if (!persistence.Succeeded)
        {
            return Failure<AllocationPublishDto>(
                persistence.Error ?? "Allocation publish failed.",
                conflict: persistence.Status == AllocationPublishPersistenceStatus.Conflict);
        }

        await NotifyAsync(persistence.Notifications, cancellationToken);
        var run = persistence.Run!;
        return Success(new AllocationPublishDto(
            run.RunId,
            run.EligibleCount,
            run.AllocatedCount,
            run.WaitlistedCount,
            run.VacantSeatCount,
            run.StartedUtc,
            persistence.Status == AllocationPublishPersistenceStatus.Replayed));
    }

    public async Task<SeatAllocationServiceResult<StudentAllocationDto>> GetStudentAllocationAsync(
        AllocationActor actor,
        long applicationId,
        CancellationToken cancellationToken)
    {
        if (!HasRole(actor, RoleNames.Student))
        {
            return Failure<StudentAllocationDto>("Only a Student can view a student allocation result.");
        }

        var allocation = await repository.GetAllocationForStudentAsync(applicationId, actor.UserId, cancellationToken);
        return allocation is null
            ? Failure<StudentAllocationDto>("No published allocation result is available.")
            : Success(new StudentAllocationDto(
                allocation.ApplicationId,
                allocation.Outcome,
                allocation.SeatPool,
                allocation.OverallMeritRank,
                allocation.OpenWaitlistRank,
                allocation.CategoryWaitlistRank,
                allocation.UpdatedUtc,
                allocation.OfferDeadlineUtc,
                allocation.OfferResponse));
    }

    public async Task<SeatAllocationServiceResult<IReadOnlyList<AllocationRunSummaryDto>>> GetAllocationRunsAsync(
        AllocationActor actor,
        int courseId,
        int take,
        CancellationToken cancellationToken)
    {
        if (!IsAdmissionsReviewer(actor))
        {
            return Failure<IReadOnlyList<AllocationRunSummaryDto>>(
                "Only an Admissions Officer or Administrator can view allocation runs.");
        }

        var runs = await repository.GetRunHistoryAsync(courseId, take, cancellationToken);
        return Success<IReadOnlyList<AllocationRunSummaryDto>>(runs.Select(run => new AllocationRunSummaryDto(
            run.RunId,
            run.CourseId,
            run.IdempotencyKey,
            run.StartedUtc,
            run.CompletedUtc,
            run.EligibleCount,
            run.AllocatedCount,
            run.WaitlistedCount,
            run.VacantSeatCount)).ToArray());
    }

    public async Task<SeatAllocationServiceResult<StudentAllocationDto>> RespondToOfferAsync(
        AllocationActor actor,
        long applicationId,
        OfferResponseAction action,
        CancellationToken cancellationToken)
    {
        if (!HasRole(actor, RoleNames.Student))
        {
            return Failure<StudentAllocationDto>("Only the owning Student can respond to an offer.");
        }
        if (!Enum.IsDefined(action))
        {
            return Failure<StudentAllocationDto>("Offer response is invalid.");
        }

        var result = await repository.RespondToOfferAsync(
            applicationId,
            actor.UserId,
            action,
            timeProvider.GetUtcNow(),
            Math.Max(0, allocationOptions.OfferDays),
            (seatPlan, candidates) => engine.Allocate(new SeatAllocationInput(seatPlan, candidates.ToImmutableArray())),
            (current, released) => engine.Promote(current, released),
            cancellationToken);
        if (!result.Succeeded)
        {
            return Failure<StudentAllocationDto>(
                result.Error ?? "Offer response could not be applied.",
                conflict: result.Status == OfferActionPersistenceStatus.Conflict);
        }

        if (result.Allocation is null)
        {
            return Failure<StudentAllocationDto>("Offer response succeeded without a current allocation result.");
        }

        await NotifyAsync(result.Notifications, cancellationToken);
        return Success(ToStudentAllocationDto(result.Allocation));
    }

    public async Task<SeatAllocationServiceResult<OfferExpiryDto>> ExpireOffersAsync(
        AllocationActor actor,
        int courseId,
        CancellationToken cancellationToken)
    {
        if (!IsAdmissionsReviewer(actor))
        {
            return Failure<OfferExpiryDto>("Only an Admissions Officer or Administrator can expire offers.");
        }

        var result = await repository.ExpireOffersAsync(
            courseId,
            actor.UserId,
            timeProvider.GetUtcNow(),
            Math.Max(0, allocationOptions.OfferDays),
            (seatPlan, candidates) => engine.Allocate(new SeatAllocationInput(seatPlan, candidates.ToImmutableArray())),
            (current, released) => engine.Promote(current, released),
            cancellationToken);
        if (!result.Succeeded)
        {
            return Failure<OfferExpiryDto>(result.Error ?? "Offer expiry could not be processed.");
        }

        await NotifyAsync(result.Notifications, cancellationToken);
        return Success(new OfferExpiryDto(result.ExpiredCount, result.PromotedCount));
    }

    private static IReadOnlyList<AllocationPreviewExclusionReason> GetExclusionReasons(AdmissionApplication application)
    {
        var reasons = new List<AllocationPreviewExclusionReason>();
        if (application.ApplicantCategory is null)
        {
            reasons.Add(AllocationPreviewExclusionReason.MissingCategory);
        }
        if (!application.CategoryVerified)
        {
            reasons.Add(AllocationPreviewExclusionReason.CategoryNotVerified);
        }
        if (application.MeritScore is null)
        {
            reasons.Add(AllocationPreviewExclusionReason.MissingMeritScore);
        }

        return reasons;
    }

    private static (string Error, string Field)? ValidateSeatPlan(CourseSeatPlanInput input)
    {
        if (input.TotalSeats < 0 || input.OBCSeats < 0 ||
            input.SCSeats < 0 || input.STSeats < 0 || input.EWSSeats < 0)
        {
            return ("Seat counts cannot be negative.", nameof(input.TotalSeats));
        }

        if (input.OpenSeats < 0)
        {
            return ("Reserved quotas exceed total seats.", nameof(input.TotalSeats));
        }

        var quotaTotal = (long)input.OpenSeats + input.OBCSeats + input.SCSeats + input.STSeats + input.EWSSeats;
        return quotaTotal == input.TotalSeats
            ? null
            : ("Open and reserved quotas must sum to total seats.", nameof(input.TotalSeats));
    }

    private static bool IsAdministrator(AllocationActor actor) => HasRole(actor, RoleNames.Administrator);

    private static bool IsAdmissionsReviewer(AllocationActor actor) =>
        HasRole(actor, RoleNames.Administrator) || HasRole(actor, RoleNames.AdmissionsOfficer);

    private static bool HasRole(AllocationActor actor, string role) =>
        !string.IsNullOrWhiteSpace(actor.UserId) && actor.Roles.Contains(role);

    private static CourseSeatPlanDto ToDto(CourseSeatPlan plan, bool isConfigured) => new(
        plan.CourseId,
        plan.TotalSeats,
        plan.OpenSeats,
        plan.OBCSeats,
        plan.SCSeats,
        plan.STSeats,
        plan.EWSSeats,
        plan.RowVersion,
        isConfigured);

    private static StudentAllocationDto ToStudentAllocationDto(ApplicationAllocation allocation) => new(
        allocation.ApplicationId,
        allocation.Outcome,
        allocation.SeatPool,
        allocation.OverallMeritRank,
        allocation.OpenWaitlistRank,
        allocation.CategoryWaitlistRank,
        allocation.UpdatedUtc,
        allocation.OfferDeadlineUtc,
        allocation.OfferResponse);

    private async Task NotifyAsync(
        IReadOnlyList<AllocationNotificationData>? notifications,
        CancellationToken cancellationToken)
    {
        if (allocationNotifier is null || notifications is null)
        {
            return;
        }

        foreach (var notification in notifications)
        {
            try
            {
                switch (notification.Kind)
                {
                    case AllocationNotificationKind.OfferCreated:
                        await allocationNotifier.OfferCreatedAsync(notification, cancellationToken);
                        break;
                    case AllocationNotificationKind.OfferPromoted:
                        await allocationNotifier.OfferPromotedAsync(notification, cancellationToken);
                        break;
                    case AllocationNotificationKind.OfferExpired:
                        await allocationNotifier.OfferExpiredAsync(notification, cancellationToken);
                        break;
                }
            }
            catch (Exception exception)
            {
                logger?.LogWarning(exception, "Allocation email notification failed for {ApplicationNumber}.", notification.ApplicationNumber);
            }
        }
    }

    private static SeatAllocationServiceResult<T> Success<T>(T value) where T : class => new(value, null, null);

    private static SeatAllocationServiceResult<T> Failure<T>(string error, string? field = null, bool conflict = false)
        where T : class => new(null, error, field, conflict);
}
