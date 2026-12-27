using System.Collections.Immutable;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Background;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EduFlow.Tests;

public sealed class SeatAllocationServiceTests
{
    private static readonly AllocationActor Administrator = Actor(RoleNames.Administrator);
    private static readonly AllocationActor Officer = Actor(RoleNames.AdmissionsOfficer);
    private static readonly AllocationActor Student = Actor(RoleNames.Student);
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-1, 0, 0, 0, 0, 0)]
    [InlineData(2, 1, 0, 0, 0, 0)]
    public async Task SeatPlanUpdateRejectsNegativeCountsAndQuotaSumMismatch(
        int total,
        int open,
        int obc,
        int sc,
        int st,
        int ews)
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var service = CreateService(context);

        var result = await service.UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(total, open, obc, sc, st, ews, []),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Error!);
        var persisted = await context.CourseSeatPlans.SingleAsync(plan => plan.CourseId == fixture.Course.CourseId);
        Assert.Equal(0, persisted.TotalSeats);
        Assert.Equal(0, persisted.OpenSeats);
    }

    [Fact]
    public async Task AdministratorCanUpdateSeatPlanWithValidAbsoluteQuotas()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var service = CreateService(context);
        var plan = await context.CourseSeatPlans.SingleAsync(item => item.CourseId == fixture.Course.CourseId);

        var result = await service.UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(5, 2, 1, 1, 0, 1, plan.RowVersion),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Value!.OpenSeats);
        Assert.Equal(1, result.Value.OBCSeats);
        Assert.Equal(1, result.Value.SCSeats);
        Assert.Equal(1, result.Value.EWSSeats);
    }

    [Fact]
    public async Task SeatPlanUpdateIsRejectedAfterPublishedRun()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        AddCommittedRun(context, fixture.Course.CourseId, fixture.UserId);
        var plan = await context.CourseSeatPlans.SingleAsync(item => item.CourseId == fixture.Course.CourseId);

        var result = await CreateService(context).UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(1, 1, 0, 0, 0, 0, plan.RowVersion),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("locked", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, (await context.CourseSeatPlans.SingleAsync()).TotalSeats);
    }

    [Fact]
    public async Task ReadingMissingSeatPlanReturnsUnconfiguredZerosWithoutWriting()
    {
        var fixture = await CreateCourseWithoutPlanAsync();
        await using var context = fixture.Context;
        var service = CreateService(context);

        var result = await service.GetSeatPlanAsync(Administrator, fixture.Course.CourseId, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Value!.TotalSeats);
        Assert.Equal(0, result.Value.OpenSeats);
        Assert.False(result.Value.IsConfigured);
        Assert.Empty(result.Value.RowVersion);
        Assert.Equal(0, await context.CourseSeatPlans.CountAsync());
    }

    [Fact]
    public async Task UpdatingMissingSeatPlanCreatesIt()
    {
        var fixture = await CreateCourseWithoutPlanAsync();
        await using var context = fixture.Context;

        var result = await CreateService(context).UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(5, 2, 1, 1, 0, 1, null),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.IsConfigured);
        var persisted = await context.CourseSeatPlans.SingleAsync();
        Assert.Equal(5, persisted.TotalSeats);
        Assert.Equal(2, persisted.OpenSeats);
    }

    [Fact]
    public async Task UpdatingMissingSeatPlanWithExistingConcurrentPlanReturnsConflict()
    {
        var fixture = await CreateCourseWithoutPlanAsync();
        await using var context = fixture.Context;
        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = fixture.Course.CourseId,
            TotalSeats = 1,
            OpenSeats = 1
        });
        await context.SaveChangesAsync();

        var result = await CreateService(context).UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(5, 5, 0, 0, 0, 0, null),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.Conflict);
        Assert.Equal(1, (await context.CourseSeatPlans.SingleAsync()).TotalSeats);
    }

    [Fact]
    public async Task StudentCanDeclareCategoryOnlyOnOwnEditableDraft()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var draft = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Draft);
        await context.SaveChangesAsync();

        var result = await CreateService(context).DeclareCategoryAsync(
            new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            draft.ApplicationId,
            ApplicantCategory.OBC,
            draft.RowVersion,
            CancellationToken.None);

        Assert.True(result.Succeeded);
        var persisted = await context.AdmissionApplications.SingleAsync(application => application.ApplicationId == draft.ApplicationId);
        Assert.Equal(ApplicantCategory.OBC, persisted.ApplicantCategory);
        Assert.False(persisted.CategoryVerified);
        Assert.Null(persisted.CategoryVerifiedByUserId);
        Assert.Null(persisted.CategoryVerifiedUtc);
        Assert.Null(persisted.MeritScore);
        Assert.Equal(FixedUtcNow, persisted.UpdatedUtc);
    }

    [Fact]
    public async Task StudentCannotDeclareCategoryForAnotherStudentsDraft()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var otherStudentId = AddUser(context, "other-student");
        var draft = AddApplication(context, otherStudentId, fixture.Course.CourseId, AdmissionStatus.Draft);
        await context.SaveChangesAsync();

        var result = await CreateService(context).DeclareCategoryAsync(
            Student,
            draft.ApplicationId,
            ApplicantCategory.SC,
            draft.RowVersion,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Null((await context.AdmissionApplications.SingleAsync()).ApplicantCategory);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    [InlineData(50.001)]
    public async Task MeritReviewRejectsInvalidScores(decimal score)
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved);
        await context.SaveChangesAsync();

        var result = await CreateService(context).SetMeritReviewAsync(
            Officer,
            application.ApplicationId,
            ApplicantCategory.General,
            score,
            application.RowVersion,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Null((await context.AdmissionApplications.SingleAsync()).MeritScore);
    }

    [Fact]
    public async Task MeritReviewOnlyAppliesToApprovedApplications()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Submitted);
        await context.SaveChangesAsync();

        var result = await CreateService(context).SetMeritReviewAsync(
            Officer,
            application.ApplicationId,
            ApplicantCategory.General,
            80m,
            application.RowVersion,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Null((await context.AdmissionApplications.SingleAsync()).MeritScore);
    }

    [Fact]
    public async Task MeritReviewRecordsVerifierAndTimeForApprovedApplication()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved);
        await context.SaveChangesAsync();

        var result = await CreateService(context).SetMeritReviewAsync(
            Officer,
            application.ApplicationId,
            ApplicantCategory.OBC,
            100m,
            application.RowVersion,
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(Officer.UserId, result.Value!.VerifiedByUserId);
        Assert.Equal(FixedUtcNow, result.Value.VerifiedUtc);
        Assert.Equal(100m, result.Value.MeritScore);
        Assert.True(result.Value.CategoryVerified);
    }

    [Fact]
    public async Task MeritReviewIsRejectedAfterPublishedRun()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved);
        await context.SaveChangesAsync();
        AddCommittedRun(context, fixture.Course.CourseId, fixture.UserId);

        var result = await CreateService(context).SetMeritReviewAsync(
            Administrator,
            application.ApplicationId,
            ApplicantCategory.General,
            80m,
            application.RowVersion,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("locked", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Null((await context.AdmissionApplications.SingleAsync()).MeritScore);
    }

    [Fact]
    public async Task PreviewExcludesUnreadyApprovedApplicationsAndStoresNothing()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(2, 1, 1, 0, 0, 0));
        await using var context = fixture.Context;
        var ready = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.OBC, verified: true, score: 90m);
        var unverified = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: false, score: null);
        var missingCategory = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            category: null, verified: false, score: 70m);
        var missingScore = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: null);
        var submitted = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Submitted,
            ApplicantCategory.General, verified: true, score: 100m);
        await context.SaveChangesAsync();
        var service = CreateService(context);

        var allocationCountBefore = await context.ApplicationAllocations.CountAsync();
        var runCountBefore = await context.AllocationRuns.CountAsync();
        var itemCountBefore = await context.AllocationRunItems.CountAsync();
        var preview = await service.PreviewAsync(Officer, fixture.Course.CourseId, CancellationToken.None);

        Assert.True(preview.Succeeded);
        Assert.Equal([ready.ApplicationId], preview.Value!.Result.Applicants.Select(item => item.ApplicationId));
        var exclusions = preview.Value.ExcludedApprovedApplications.ToDictionary(item => item.ApplicationId, item => item.Reasons);
        Assert.Equal(3, exclusions.Count);
        Assert.Contains(AllocationPreviewExclusionReason.CategoryNotVerified, exclusions[unverified.ApplicationId]);
        Assert.Contains(AllocationPreviewExclusionReason.MissingMeritScore, exclusions[unverified.ApplicationId]);
        Assert.Contains(AllocationPreviewExclusionReason.MissingCategory, exclusions[missingCategory.ApplicationId]);
        Assert.Contains(AllocationPreviewExclusionReason.MissingMeritScore, exclusions[missingScore.ApplicationId]);
        Assert.DoesNotContain(submitted.ApplicationId, exclusions.Keys);
        Assert.Equal(allocationCountBefore, await context.ApplicationAllocations.CountAsync());
        Assert.Equal(runCountBefore, await context.AllocationRuns.CountAsync());
        Assert.Equal(itemCountBefore, await context.AllocationRunItems.CountAsync());

        var expected = new SeatAllocationEngine().Allocate(new SeatAllocationInput(
            new SeatAllocationSeatPlan(2, 1, 1, 0, 0, 0),
            [
                new SeatAllocationCandidate(ready.ApplicationId, AdmissionStatus.Approved, ApplicantCategory.OBC, true, 90m, ready.SubmittedUtc, ready.CreatedUtc),
                new SeatAllocationCandidate(unverified.ApplicationId, AdmissionStatus.Approved, ApplicantCategory.General, false, null, unverified.SubmittedUtc, unverified.CreatedUtc),
                new SeatAllocationCandidate(missingCategory.ApplicationId, AdmissionStatus.Approved, null, false, 70m, missingCategory.SubmittedUtc, missingCategory.CreatedUtc),
                new SeatAllocationCandidate(missingScore.ApplicationId, AdmissionStatus.Approved, ApplicantCategory.General, true, null, missingScore.SubmittedUtc, missingScore.CreatedUtc)
            ]));
        Assert.Equal(expected.Applicants.ToArray(), preview.Value.Result.Applicants.ToArray());
    }

    [Fact]
    public async Task PreviewWithoutConfiguredSeatPlanUsesZeroSeatsAndExplainsWhy()
    {
        var fixture = await CreateCourseWithPlanAsync();
        await using var context = fixture.Context;
        context.CourseSeatPlans.Remove(await context.CourseSeatPlans.SingleAsync());
        await context.SaveChangesAsync();

        var result = await CreateService(context).PreviewAsync(Officer, fixture.Course.CourseId, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Value!.Result.SeatPlan.TotalSeats);
        Assert.Contains("No seat plan", result.Value.SeatPlanMessage);
    }

    [Fact]
    public async Task PublishStoresRunItemsAndCurrentAllocations()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(2, 1, 1, 0, 0, 0));
        await using var context = fixture.Context;
        var allocated = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        var reserved = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.OBC, verified: true, score: 80m);
        var waitlisted = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.SC, verified: true, score: 70m);
        await context.SaveChangesAsync();

        var result = await CreateService(context).PublishAsync(Officer, fixture.Course.CourseId, "publish-1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.False(result.Value!.Replayed);
        Assert.Equal(3, result.Value.EligibleCount);
        Assert.Equal(2, result.Value.AllocatedCount);
        Assert.Equal(1, result.Value.WaitlistedCount);
        Assert.Equal(1, await context.AllocationRuns.CountAsync());
        Assert.Equal(3, await context.AllocationRunItems.CountAsync());
        Assert.Equal(3, await context.ApplicationAllocations.CountAsync());
        Assert.Equal(AllocationOutcome.Allocated, (await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == allocated.ApplicationId)).Outcome);
        Assert.Equal(AllocationOutcome.Allocated, (await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == reserved.ApplicationId)).Outcome);
        var waitlistedAllocation = await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == waitlisted.ApplicationId);
        Assert.Equal(AllocationOutcome.Waitlisted, waitlistedAllocation.Outcome);
        Assert.Equal(1, waitlistedAllocation.CategoryWaitlistRank);
        Assert.Equal(FixedUtcNow.AddDays(7), (await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == allocated.ApplicationId)).OfferDeadlineUtc);

        var summaries = await CreateService(context).GetAllocationRunsAsync(Officer, fixture.Course.CourseId, 10, CancellationToken.None);
        Assert.True(summaries.Succeeded);
        var summaryValues = summaries.Value;
        Assert.NotNull(summaryValues);
        Assert.Single(summaryValues);
        var publishedRun = result.Value;
        Assert.NotNull(publishedRun);
        if (summaryValues is null || publishedRun is null)
        {
            throw new Xunit.Sdk.XunitException("A successful publish must return a run and run summaries.");
        }
        Assert.Equal(publishedRun.RunId, summaryValues[0].RunId);
    }

    [Fact]
    public async Task PublishNotifiesAllocatedApplicantsAndNotificationFailureDoesNotFailPublish()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(2, 2, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var secondUserId = AddUser(context, "notified-second");
        AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        AddApplication(context, secondUserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 80m);
        await context.SaveChangesAsync();
        var notifier = new CapturingAllocationNotifier { ThrowOnSend = true };

        var result = await CreateService(context, notifier: notifier).PublishAsync(
            Officer, fixture.Course.CourseId, "notification-publish", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(2, notifier.Created.Count);
    }

    [Fact]
    public async Task DeclineAndExpiryNotifyPromotionAndExpiry()
    {
        var declineFixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var declineContext = declineFixture.Context;
        var waitlistedUserId = AddUser(declineContext, "notified-waitlisted");
        var allocated = AddApplication(declineContext, declineFixture.UserId, declineFixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 90m);
        AddApplication(declineContext, waitlistedUserId, declineFixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 80m);
        await declineContext.SaveChangesAsync();
        var notifier = new CapturingAllocationNotifier();
        var service = CreateService(declineContext, notifier: notifier);
        Assert.True((await service.PublishAsync(Officer, declineFixture.Course.CourseId, "notification-decline", CancellationToken.None)).Succeeded);

        var declineResult = await service.RespondToOfferAsync(
            new AllocationActor(declineFixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            allocated.ApplicationId, OfferResponseAction.Decline, CancellationToken.None);

        Assert.True(declineResult.Succeeded);
        Assert.Single(notifier.Promoted);

        var expiryFixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var expiryContext = expiryFixture.Context;
        AddApplication(expiryContext, expiryFixture.UserId, expiryFixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 90m);
        await expiryContext.SaveChangesAsync();
        var expiryNotifier = new CapturingAllocationNotifier { ThrowOnSend = true };
        var expiryService = CreateService(expiryContext, FixedUtcNow.AddDays(8), expiryNotifier);
        Assert.True((await CreateService(expiryContext, notifier: expiryNotifier).PublishAsync(
            Officer, expiryFixture.Course.CourseId, "notification-expiry", CancellationToken.None)).Succeeded);

        var expiryResult = await expiryService.ExpireOffersAsync(Officer, expiryFixture.Course.CourseId, CancellationToken.None);

        Assert.True(expiryResult.Succeeded);
        Assert.Single(expiryNotifier.Expired);
    }

    [Fact]
    public async Task PublishWithSameKeyReplaysWithoutAddingRows()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        var service = CreateService(context);

        var first = await service.PublishAsync(Officer, fixture.Course.CourseId, "same-key", CancellationToken.None);
        var runs = await context.AllocationRuns.CountAsync();
        var allocations = await context.ApplicationAllocations.CountAsync();
        var replay = await service.PublishAsync(Officer, fixture.Course.CourseId, "same-key", CancellationToken.None);

        Assert.True(first.Succeeded);
        Assert.True(replay.Succeeded);
        var firstPublish = first.Value;
        var replayPublish = replay.Value;
        Assert.NotNull(firstPublish);
        Assert.NotNull(replayPublish);
        if (firstPublish is null || replayPublish is null)
        {
            throw new Xunit.Sdk.XunitException("A successful idempotent publish must return both run values.");
        }
        Assert.True(replayPublish.Replayed);
        Assert.Equal(firstPublish.RunId, replayPublish.RunId);
        Assert.Equal(runs, await context.AllocationRuns.CountAsync());
        Assert.Equal(allocations, await context.ApplicationAllocations.CountAsync());
    }

    [Fact]
    public async Task SecondPublishWithDifferentKeyIsRejected()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        var service = CreateService(context);

        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "first", CancellationToken.None)).Succeeded);
        var second = await service.PublishAsync(Officer, fixture.Course.CourseId, "second", CancellationToken.None);

        Assert.False(second.Succeeded);
        Assert.True(second.Conflict);
        Assert.Contains("already", second.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PublishRejectsNoEligibleApplicantsAndZeroTotalSeats()
    {
        var noEligible = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var noEligibleContext = noEligible.Context;
        AddApplication(noEligibleContext, noEligible.UserId, noEligible.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: false, score: null);
        await noEligibleContext.SaveChangesAsync();
        var noEligibleResult = await CreateService(noEligibleContext).PublishAsync(Officer, noEligible.Course.CourseId, "no-eligible", CancellationToken.None);
        Assert.False(noEligibleResult.Succeeded);
        Assert.Contains("no eligible", noEligibleResult.Error, StringComparison.OrdinalIgnoreCase);

        var zeroSeats = await CreateCourseWithPlanAsync();
        await using var zeroSeatsContext = zeroSeats.Context;
        AddApplication(zeroSeatsContext, zeroSeats.UserId, zeroSeats.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await zeroSeatsContext.SaveChangesAsync();
        var zeroSeatsResult = await CreateService(zeroSeatsContext).PublishAsync(Officer, zeroSeats.Course.CourseId, "zero-seats", CancellationToken.None);
        Assert.False(zeroSeatsResult.Succeeded);
        Assert.Contains("zero total seats", zeroSeatsResult.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StudentSeesOnlyOwnPublishedResultAndNothingBeforePublish()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(2, 2, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var otherUserId = AddUser(context, "other");
        var own = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        var other = AddApplication(context, otherUserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 80m);
        await context.SaveChangesAsync();
        var ownActor = new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal));
        var service = CreateService(context);

        var before = await service.GetStudentAllocationAsync(ownActor, own.ApplicationId, CancellationToken.None);
        Assert.False(before.Succeeded);

        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "student-result", CancellationToken.None)).Succeeded);
        var ownResult = await service.GetStudentAllocationAsync(ownActor, own.ApplicationId, CancellationToken.None);
        var otherResult = await service.GetStudentAllocationAsync(ownActor, other.ApplicationId, CancellationToken.None);

        Assert.True(ownResult.Succeeded);
        Assert.Equal(own.ApplicationId, ownResult.Value!.ApplicationId);
        Assert.False(otherResult.Succeeded);
    }

    [Fact]
    public async Task PublishRejectsUnauthorizedActorAndLocksEdits()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        var service = CreateService(context);

        var unauthorized = await service.PublishAsync(Student, fixture.Course.CourseId, "unauthorized", CancellationToken.None);
        Assert.False(unauthorized.Succeeded);

        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "lock-edits", CancellationToken.None)).Succeeded);
        var merit = await service.SetMeritReviewAsync(Officer, application.ApplicationId, ApplicantCategory.General, 80m, application.RowVersion, CancellationToken.None);
        Assert.False(merit.Succeeded);
        Assert.Contains("locked", merit.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StudentCanAcceptOfferAndRepeatIsIdempotent()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        var service = CreateService(context);
        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "accept-offer", CancellationToken.None)).Succeeded);

        var actor = new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal));
        var accepted = await service.RespondToOfferAsync(actor, application.ApplicationId, OfferResponseAction.Accept, CancellationToken.None);
        var repeated = await service.RespondToOfferAsync(actor, application.ApplicationId, OfferResponseAction.Accept, CancellationToken.None);

        Assert.True(accepted.Succeeded);
        Assert.Equal(AllocationOfferResponse.Accepted, (await context.ApplicationAllocations.SingleAsync()).OfferResponse);
        Assert.True(repeated.Succeeded);
        Assert.Equal(AllocationOutcome.Allocated, repeated.Value!.Outcome);
        var studentResult = await service.GetStudentAllocationAsync(actor, application.ApplicationId, CancellationToken.None);
        Assert.Equal(AllocationOfferResponse.Accepted, studentResult.Value!.OfferResponse);
    }

    [Fact]
    public async Task StudentDeclineReleasesSeatPromotesWaitlistAndRepeatsIdempotently()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var otherUserId = AddUser(context, "waitlisted");
        var allocated = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        var waitlisted = AddApplication(context, otherUserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 80m);
        await context.SaveChangesAsync();
        var service = CreateService(context);
        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "decline-offer", CancellationToken.None)).Succeeded);

        var declined = await service.RespondToOfferAsync(
            new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            allocated.ApplicationId,
            OfferResponseAction.Decline,
            CancellationToken.None);
        var repeated = await service.RespondToOfferAsync(
            new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            allocated.ApplicationId,
            OfferResponseAction.Decline,
            CancellationToken.None);

        var declinedRow = await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == allocated.ApplicationId);
        var promotedRow = await context.ApplicationAllocations.SingleAsync(item => item.ApplicationId == waitlisted.ApplicationId);
        Assert.True(declined.Succeeded);
        Assert.Equal(AllocationOutcome.Released, declinedRow.Outcome);
        Assert.Equal(AllocationOfferResponse.Declined, declinedRow.OfferResponse);
        Assert.Equal(AllocationOutcome.Allocated, promotedRow.Outcome);
        Assert.Equal(AllocationOfferResponse.Pending, promotedRow.OfferResponse);
        Assert.Equal(FixedUtcNow.AddDays(7), promotedRow.OfferDeadlineUtc);
        Assert.Single(await context.AllocationPromotionAudits.ToListAsync());
        Assert.True(repeated.Succeeded);
    }

    [Fact]
    public async Task WrongStudentExpiredOfferAndConflictingActionAreRejected()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var otherUserId = AddUser(context, "other");
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        var service = CreateService(context);
        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "offer-rejections", CancellationToken.None)).Succeeded);

        var wrongStudent = await service.RespondToOfferAsync(
            new AllocationActor(otherUserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            application.ApplicationId,
            OfferResponseAction.Accept,
            CancellationToken.None);
        var expiredService = CreateService(context, FixedUtcNow.AddDays(8));
        var expired = await expiredService.RespondToOfferAsync(
            new AllocationActor(fixture.UserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            application.ApplicationId,
            OfferResponseAction.Accept,
            CancellationToken.None);

        Assert.False(wrongStudent.Succeeded);
        Assert.False(expired.Succeeded);
        Assert.Contains("expired", expired.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExpiryIsOfficerOnlyPromotesAndIsIdempotent()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var otherUserId = AddUser(context, "waitlisted");
        AddApplication(context, fixture.UserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 90m);
        AddApplication(context, otherUserId, fixture.Course.CourseId, AdmissionStatus.Approved,
            ApplicantCategory.General, verified: true, score: 80m);
        await context.SaveChangesAsync();
        var service = CreateService(context);
        Assert.True((await service.PublishAsync(Officer, fixture.Course.CourseId, "expiry-offer", CancellationToken.None)).Succeeded);
        var expiredService = CreateService(context, FixedUtcNow.AddDays(8));

        var studentAttempt = await expiredService.ExpireOffersAsync(Student, fixture.Course.CourseId, CancellationToken.None);
        var first = await expiredService.ExpireOffersAsync(Officer, fixture.Course.CourseId, CancellationToken.None);
        var second = await expiredService.ExpireOffersAsync(Officer, fixture.Course.CourseId, CancellationToken.None);

        Assert.False(studentAttempt.Succeeded);
        Assert.True(first.Succeeded);
        Assert.Equal(1, first.Value!.ExpiredCount);
        Assert.Equal(1, first.Value.PromotedCount);
        Assert.True(second.Succeeded);
        Assert.Equal(0, second.Value!.ExpiredCount);
        Assert.Equal(0, second.Value.PromotedCount);
        Assert.Single(await context.AllocationPromotionAudits.ToListAsync());
    }

    [Fact]
    public async Task AutomaticExpirySweepExpiresOffersPromotesWaitlistAndIsIdempotent()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var waitlistedUserId = AddUser(context, "automatic-waitlisted");
        var allocated = AddApplication(context, fixture.UserId, fixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 90m);
        var waitlisted = AddApplication(context, waitlistedUserId, fixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 80m);
        await context.SaveChangesAsync();
        Assert.True((await CreateService(context).PublishAsync(
            Officer, fixture.Course.CourseId, "automatic-expiry", CancellationToken.None)).Succeeded);

        using var provider = CreateExpirySweepProvider(fixture.DatabaseName, fixture.DatabaseRoot, FixedUtcNow.AddDays(8));
        var logger = provider.GetRequiredService<ILogger<OfferExpiryBackgroundService>>();
        var options = new SeatAllocationOptions { ExpirySweepMinutes = 15 };
        var sweeper = new OfferExpiryBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), options, logger);

        await sweeper.SweepOnceAsync(CancellationToken.None);

        await using var firstAssertionContext = CreateDbContext(fixture.DatabaseName, fixture.DatabaseRoot);
        var expired = await firstAssertionContext.ApplicationAllocations.SingleAsync(item => item.ApplicationId == allocated.ApplicationId);
        var promoted = await firstAssertionContext.ApplicationAllocations.SingleAsync(item => item.ApplicationId == waitlisted.ApplicationId);
        Assert.Equal(AllocationOutcome.Released, expired.Outcome);
        Assert.Equal(AllocationOfferResponse.Expired, expired.OfferResponse);
        Assert.Equal(AllocationOutcome.Allocated, promoted.Outcome);
        Assert.Equal(AllocationOfferResponse.Pending, promoted.OfferResponse);
        Assert.Single(await firstAssertionContext.AllocationPromotionAudits.ToListAsync());

        await sweeper.SweepOnceAsync(CancellationToken.None);

        await using var secondAssertionContext = CreateDbContext(fixture.DatabaseName, fixture.DatabaseRoot);
        Assert.Single(await secondAssertionContext.AllocationPromotionAudits.ToListAsync());
        Assert.Equal(AllocationOutcome.Allocated,
            (await secondAssertionContext.ApplicationAllocations.SingleAsync(item => item.ApplicationId == waitlisted.ApplicationId)).Outcome);
    }

    [Fact]
    public async Task AutomaticExpirySweepLeavesFutureOffersUntouched()
    {
        var fixture = await CreateCourseWithPlanAsync(new SeatAllocationSeatPlan(1, 1, 0, 0, 0, 0));
        await using var context = fixture.Context;
        var application = AddApplication(context, fixture.UserId, fixture.Course.CourseId,
            AdmissionStatus.Approved, ApplicantCategory.General, verified: true, score: 90m);
        await context.SaveChangesAsync();
        Assert.True((await CreateService(context).PublishAsync(
            Officer, fixture.Course.CourseId, "automatic-future", CancellationToken.None)).Succeeded);

        using var provider = CreateExpirySweepProvider(fixture.DatabaseName, fixture.DatabaseRoot, FixedUtcNow.AddDays(1));
        var logger = provider.GetRequiredService<ILogger<OfferExpiryBackgroundService>>();
        var sweeper = new OfferExpiryBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new SeatAllocationOptions(),
            logger);

        await sweeper.SweepOnceAsync(CancellationToken.None);

        await using var assertionContext = CreateDbContext(fixture.DatabaseName, fixture.DatabaseRoot);
        var current = await assertionContext.ApplicationAllocations.SingleAsync(item => item.ApplicationId == application.ApplicationId);
        Assert.Equal(AllocationOutcome.Allocated, current.Outcome);
        Assert.Equal(AllocationOfferResponse.Pending, current.OfferResponse);
    }

    [Fact]
    public async Task AutomaticExpirySweepExceptionIsContainedAndIntervalIsClamped()
    {
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var sweeper = new OfferExpiryBackgroundService(
            new ThrowingScopeFactory(),
            new SeatAllocationOptions { ExpirySweepMinutes = 0 },
            loggerFactory.CreateLogger<OfferExpiryBackgroundService>());

        Assert.False(await sweeper.TrySweepOnceAsync(CancellationToken.None));
        Assert.False(await sweeper.TrySweepOnceAsync(CancellationToken.None));
        Assert.Equal(1, OfferExpiryBackgroundService.NormalizeSweepMinutes(0));
        Assert.Equal(15, new SeatAllocationOptions().ExpirySweepMinutes);
    }

    [Fact]
    public async Task UpdatingMissingSeatPlanAfterPublishedRunIsLocked()
    {
        var fixture = await CreateCourseWithoutPlanAsync();
        await using var context = fixture.Context;
        AddCommittedRun(context, fixture.Course.CourseId, fixture.UserId);

        var result = await CreateService(context).UpdateSeatPlanAsync(
            Administrator,
            fixture.Course.CourseId,
            new CourseSeatPlanInput(1, 1, 0, 0, 0, 0, null),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("locked", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await context.CourseSeatPlans.ToListAsync());
    }

    private static async Task<CourseFixture> CreateCourseWithPlanAsync(SeatAllocationSeatPlan? seatPlan = null)
    {
        var fixture = await CreateCourseWithoutPlanAsync();
        var context = fixture.Context;
        seatPlan ??= new SeatAllocationSeatPlan(0, 0, 0, 0, 0, 0);
        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = fixture.Course.CourseId,
            TotalSeats = seatPlan.TotalSeats,
            OpenSeats = seatPlan.OpenSeats,
            OBCSeats = seatPlan.OBCSeats,
            SCSeats = seatPlan.SCSeats,
            STSeats = seatPlan.STSeats,
            EWSSeats = seatPlan.EWSSeats,
            RowVersion = [1]
        });
        await context.SaveChangesAsync();
        return fixture;
    }

    private static async Task<CourseFixture> CreateCourseWithoutPlanAsync()
    {
        var databaseName = Guid.NewGuid().ToString();
        var databaseRoot = new InMemoryDatabaseRoot();
        var context = CreateDbContext(databaseName, databaseRoot);
        var userId = AddUser(context, "student");
        var course = new Course
        {
            Code = $"T-{Guid.NewGuid():N}"[..10],
            Name = "Test course",
            Description = "Course for seat allocation service tests",
            DurationMonths = 12
        };
        context.Courses.Add(course);
        await context.SaveChangesAsync();
        return new CourseFixture(context, course, userId, databaseName, databaseRoot);
    }

    private static AdmissionApplication AddApplication(
        ApplicationDbContext context,
        string studentUserId,
        int courseId,
        AdmissionStatus status,
        ApplicantCategory? category = null,
        bool verified = false,
        decimal? score = null)
    {
        var now = FixedUtcNow.AddMinutes(context.AdmissionApplications.Local.Count);
        var application = new AdmissionApplication
        {
            StudentUserId = studentUserId,
            CourseId = courseId,
            Status = status,
            ApplicantCategory = category,
            CategoryVerified = verified,
            MeritScore = score,
            CategoryVerifiedByUserId = verified ? Officer.UserId : null,
            CategoryVerifiedUtc = verified ? FixedUtcNow : null,
            CreatedUtc = now,
            SubmittedUtc = status == AdmissionStatus.Draft ? null : now
        };
        context.AdmissionApplications.Add(application);
        return application;
    }

    private static void AddCommittedRun(ApplicationDbContext context, int courseId, string actorId)
    {
        context.AllocationRuns.Add(new AllocationRun
        {
            CourseId = courseId,
            TriggeredByUserId = actorId,
            StartedUtc = FixedUtcNow,
            CompletedUtc = FixedUtcNow,
            Mode = AllocationRunMode.Committed,
            SeatPlanVersion = new byte[8],
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            InputFingerprint = new string('a', 64),
            InputSnapshotSummary = "{}",
            ResultSummary = "{}"
        });
        context.SaveChanges();
    }

    private static string AddUser(ApplicationDbContext context, string prefix)
    {
        var userId = $"{prefix}-{Guid.NewGuid():N}";
        var email = $"{userId}@example.invalid";
        context.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            FirstName = "Test",
            LastName = prefix,
            IsActive = true
        });
        context.SaveChanges();
        return userId;
    }

    private static AllocationActor Actor(string role)
    {
        var userId = role == RoleNames.Student ? "student" : role.ToLowerInvariant();
        return new AllocationActor(userId, new HashSet<string>([role], StringComparer.Ordinal));
    }

    private static SeatAllocationService CreateService(
        ApplicationDbContext context,
        DateTimeOffset? now = null,
        IAllocationNotifier? notifier = null) => new(
        new SeatAllocationRepository(context),
        new AdmissionApplicationRepository(context),
        new SeatAllocationEngine(),
        new FixedTimeProvider(now ?? FixedUtcNow),
        new SeatAllocationOptions(),
        notifier);

    private static ApplicationDbContext CreateDbContext(
        string? databaseName = null,
        InMemoryDatabaseRoot? databaseRoot = null)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        var name = databaseName ?? Guid.NewGuid().ToString();
        if (databaseRoot is null)
        {
            options.UseInMemoryDatabase(name);
        }
        else
        {
            options.UseInMemoryDatabase(name, databaseRoot);
        }

        return new ApplicationDbContext(options.Options);
    }

    private static ServiceProvider CreateExpirySweepProvider(
        string databaseName,
        InMemoryDatabaseRoot databaseRoot,
        DateTimeOffset now)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ApplicationDbContext>(_ => CreateDbContext(databaseName, databaseRoot));
        services.AddScoped<ISeatAllocationRepository, SeatAllocationRepository>();
        services.AddScoped<IAdmissionApplicationRepository, AdmissionApplicationRepository>();
        services.AddScoped<ISeatAllocationService>(serviceProvider => new SeatAllocationService(
            serviceProvider.GetRequiredService<ISeatAllocationRepository>(),
            serviceProvider.GetRequiredService<IAdmissionApplicationRepository>(),
            new SeatAllocationEngine(),
            new FixedTimeProvider(now),
            new SeatAllocationOptions()));
        return services.BuildServiceProvider();
    }

    private sealed record CourseFixture(
        ApplicationDbContext Context,
        Course Course,
        string UserId,
        string DatabaseName,
        InMemoryDatabaseRoot DatabaseRoot);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("test sweep failure");
    }

    private sealed class CapturingAllocationNotifier : IAllocationNotifier
    {
        public List<AllocationNotificationData> Created { get; } = [];
        public List<AllocationNotificationData> Promoted { get; } = [];
        public List<AllocationNotificationData> Expired { get; } = [];
        public bool ThrowOnSend { get; init; }

        public Task OfferCreatedAsync(AllocationNotificationData data, CancellationToken cancellationToken)
        {
            Created.Add(data);
            return ThrowIfRequested();
        }

        public Task OfferPromotedAsync(AllocationNotificationData data, CancellationToken cancellationToken)
        {
            Promoted.Add(data);
            return ThrowIfRequested();
        }

        public Task OfferExpiredAsync(AllocationNotificationData data, CancellationToken cancellationToken)
        {
            Expired.Add(data);
            return ThrowIfRequested();
        }

        private Task ThrowIfRequested() => ThrowOnSend
            ? Task.FromException(new InvalidOperationException("test notifier failure"))
            : Task.CompletedTask;
    }
}
