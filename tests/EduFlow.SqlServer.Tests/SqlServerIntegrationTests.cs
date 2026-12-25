using EduFlow.Application.Domain;
using EduFlow.Application.Allocation;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EduFlow.SqlServer.Tests;

[Collection(SqlServerTestCollection.Name)]
public sealed class SqlServerIntegrationTests(SqlServerFixture fixture)
{
    [RequiresDockerFact]
    public async Task MigrationsApplyToAnEmptyDatabase()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var context = database.CreateContext();

        await context.Database.MigrateAsync();

        var appliedMigrations = await context.Database.GetAppliedMigrationsAsync();
        var pendingMigrations = await context.Database.GetPendingMigrationsAsync();
        Assert.Equal(4, appliedMigrations.Count());
        Assert.Empty(pendingMigrations);
    }

    [RequiresDockerFact]
    public async Task CourseSeatPlanCheckConstraintRejectsMismatchedPoolTotal()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = seeded.CourseId,
            TotalSeats = 1
        });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 547);
    }

    [RequiresDockerFact]
    public async Task CourseSeatPlanRejectsNegativeQuota()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = seeded.CourseId,
            OpenSeats = -1
        });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 547);
    }

    [RequiresDockerFact]
    public async Task AdmissionApplicationCheckConstraintRejectsMeritScoreAboveOneHundred()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        var application = await context.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
        application.ApplicantCategory = ApplicantCategory.General;
        application.MeritScore = 100.01m;
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 547);
    }

    [RequiresDockerFact]
    public async Task AllocationRunRejectsDuplicateCourseIdempotencyKey()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        context.AllocationRuns.Add(CreateAllocationRun(seeded.CourseId, seeded.StudentUserId, "retry-key"));
        await context.SaveChangesAsync();

        context.AllocationRuns.Add(CreateAllocationRun(seeded.CourseId, seeded.StudentUserId, "retry-key"));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 2601, 2627);
    }

    [RequiresDockerFact]
    public async Task AllocationRunItemRejectsDuplicateApplicationForSameRun()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        long runId;
        await using (var context = database.CreateContext())
        {
            var run = CreateAllocationRun(seeded.CourseId, seeded.StudentUserId, "run-item-key");
            context.AllocationRuns.Add(run);
            await context.SaveChangesAsync();
            runId = run.RunId;
            context.AllocationRunItems.Add(CreateRunItem(runId, seeded.ApplicationId));
            await context.SaveChangesAsync();
        }

        await using var secondContext = database.CreateContext();
        secondContext.AllocationRunItems.Add(CreateRunItem(runId, seeded.ApplicationId));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => secondContext.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 2601, 2627);
    }

    [RequiresDockerFact]
    public async Task ApplicationAllocationRejectsDuplicateCurrentResultForApplication()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using (var context = database.CreateContext())
        {
            context.ApplicationAllocations.Add(CreateCurrentAllocation(seeded.ApplicationId, seeded.CourseId));
            await context.SaveChangesAsync();
        }

        await using var secondContext = database.CreateContext();
        secondContext.ApplicationAllocations.Add(CreateCurrentAllocation(seeded.ApplicationId, seeded.CourseId));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => secondContext.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 2601, 2627);
    }

    [RequiresDockerFact]
    public async Task UniqueStudentCourseIndexRejectsDuplicateApplication()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        context.AdmissionApplications.Add(CreateApplication(seeded.StudentUserId, seeded.CourseId, AdmissionStatus.Draft));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 2601, 2627);
    }

    [RequiresDockerFact]
    public async Task NormalizedEmailIndexRejectsDuplicateEmail()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync();

        var email = $"student-{Guid.NewGuid():N}@example.invalid";
        context.Users.Add(CreateUser(email));
        await context.SaveChangesAsync();

        context.Users.Add(CreateUser(email));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 2601, 2627);
    }

    [RequiresDockerFact]
    public async Task ApplicationStatusCheckConstraintRejectsUnknownValue()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        var student = CreateUser($"student-{Guid.NewGuid():N}@example.invalid");
        context.Users.Add(student);
        await context.SaveChangesAsync();

        context.AdmissionApplications.Add(CreateApplication(student.Id, seeded.CourseId, (AdmissionStatus)999));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 547);
    }

    [RequiresDockerFact]
    public async Task HistoryStatusCheckConstraintRejectsUnknownValue()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Submitted);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        context.ApplicationStatusHistory.Add(new ApplicationStatusHistory
        {
            ApplicationId = seeded.ApplicationId,
            ChangedByUserId = seeded.StudentUserId,
            FromStatus = AdmissionStatus.Submitted,
            ToStatus = (AdmissionStatus)999
        });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        AssertSqlErrorNumber(exception, 547);
    }

    [RequiresDockerFact]
    public async Task RowVersionRejectsStaleDraftUpdate()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var firstContext = database.CreateContext();
        await using var secondContext = database.CreateContext();
        var firstService = new AdmissionApplicationService(new AdmissionApplicationRepository(firstContext));
        var secondService = new AdmissionApplicationService(new AdmissionApplicationRepository(secondContext));

        var firstSnapshot = await firstService.GetStudentApplicationAsync(seeded.ApplicationId, seeded.StudentUserId, CancellationToken.None);
        var staleSnapshot = await secondService.GetStudentApplicationAsync(seeded.ApplicationId, seeded.StudentUserId, CancellationToken.None);
        Assert.NotNull(firstSnapshot);
        Assert.NotNull(staleSnapshot);

        var firstUpdate = await firstService.UpdateDraftAsync(
            seeded.StudentUserId, seeded.ApplicationId, "First update", submit: false, firstSnapshot.RowVersion, CancellationToken.None);
        var staleUpdate = await secondService.UpdateDraftAsync(
            seeded.StudentUserId, seeded.ApplicationId, "Stale update", submit: false, staleSnapshot.RowVersion, CancellationToken.None);

        Assert.True(firstUpdate.Succeeded);
        Assert.True(staleUpdate.Conflict);
        Assert.Equal("First update", firstUpdate.StudentApplication!.PersonalStatement);

        await using var verifyContext = database.CreateContext();
        var persisted = await verifyContext.AdmissionApplications.SingleAsync(application => application.ApplicationId == seeded.ApplicationId);
        Assert.Equal("First update", persisted.PersonalStatement);
    }

    [RequiresDockerFact]
    public async Task CourseSeatPlanRowVersionRejectsStaleUpdate()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var firstContext = database.CreateContext();
        await using var secondContext = database.CreateContext();
        firstContext.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = seeded.CourseId,
            TotalSeats = 0,
            OpenSeats = 0,
            OBCSeats = 0,
            SCSeats = 0,
            STSeats = 0,
            EWSSeats = 0
        });
        await firstContext.SaveChangesAsync();
        var firstPlan = await firstContext.CourseSeatPlans.SingleAsync(plan => plan.CourseId == seeded.CourseId);
        var stalePlan = await secondContext.CourseSeatPlans.SingleAsync(plan => plan.CourseId == seeded.CourseId);
        var firstVersion = firstPlan.RowVersion.ToArray();
        var staleVersion = stalePlan.RowVersion.ToArray();

        firstPlan.TotalSeats = 1;
        firstPlan.OpenSeats = 1;
        Assert.True(await new SeatAllocationRepository(firstContext)
            .SaveSeatPlanAsync(firstPlan, firstVersion, CancellationToken.None));

        stalePlan.TotalSeats = 2;
        stalePlan.OpenSeats = 2;
        Assert.False(await new SeatAllocationRepository(secondContext)
            .SaveSeatPlanAsync(stalePlan, staleVersion, CancellationToken.None));

        await using var verifyContext = database.CreateContext();
        var persisted = await verifyContext.CourseSeatPlans.SingleAsync(plan => plan.CourseId == seeded.CourseId);
        Assert.Equal(1, persisted.TotalSeats);
        Assert.Equal(1, persisted.OpenSeats);
    }

    [RequiresDockerFact]
    public async Task CourseCreatedAfterMigrationGetsSeatPlanOnFirstUpdate()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();

        Assert.Empty(await context.CourseSeatPlans
            .Where(plan => plan.CourseId == seeded.CourseId)
            .ToListAsync());

        var service = new SeatAllocationService(
            new SeatAllocationRepository(context),
            new AdmissionApplicationRepository(context),
            new SeatAllocationEngine(),
            TimeProvider.System,
            new SeatAllocationOptions());
        var result = await service.UpdateSeatPlanAsync(
            new AllocationActor(seeded.StudentUserId, new HashSet<string>([RoleNames.Administrator], StringComparer.Ordinal)),
            seeded.CourseId,
            new CourseSeatPlanInput(5, 2, 1, 1, 0, 1, null),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        var persisted = await context.CourseSeatPlans.SingleAsync(plan => plan.CourseId == seeded.CourseId);
        Assert.Equal(5, persisted.TotalSeats);
        Assert.Equal(2, persisted.OpenSeats);
    }

    [RequiresDockerFact]
    public async Task PublishWritesMixedAllocationRowsThatSatisfyAllConstraints()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        var general = CreateUser($"general-{Guid.NewGuid():N}@example.invalid");
        var obc = CreateUser($"obc-{Guid.NewGuid():N}@example.invalid");
        var sc = CreateUser($"sc-{Guid.NewGuid():N}@example.invalid");
        var ews = CreateUser($"ews-{Guid.NewGuid():N}@example.invalid");
        var extraObc = CreateUser($"extra-obc-{Guid.NewGuid():N}@example.invalid");
        context.Users.AddRange(reviewer, general, obc, sc, ews, extraObc);
        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = seeded.CourseId,
            TotalSeats = 3,
            OpenSeats = 1,
            OBCSeats = 1,
            SCSeats = 1,
            STSeats = 0,
            EWSSeats = 0
        });
        var applications = new[]
        {
            CreateVerifiedApplication(general.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.General, 100m),
            CreateVerifiedApplication(obc.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.OBC, 90m),
            CreateVerifiedApplication(sc.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.SC, 80m),
            CreateVerifiedApplication(ews.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.EWS, 70m),
            CreateVerifiedApplication(extraObc.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.OBC, 60m)
        };
        context.AdmissionApplications.AddRange(applications);
        await context.SaveChangesAsync();

        var service = new SeatAllocationService(
            new SeatAllocationRepository(context),
            new AdmissionApplicationRepository(context),
            new SeatAllocationEngine(),
            TimeProvider.System,
            new SeatAllocationOptions());
        var result = await service.PublishAsync(
            new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal)),
            seeded.CourseId,
            "mixed-publish",
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(5, result.Value!.EligibleCount);
        Assert.Equal(3, result.Value.AllocatedCount);
        Assert.Equal(2, result.Value.WaitlistedCount);
        Assert.Equal(1, await context.AllocationRuns.CountAsync());
        Assert.Equal(5, await context.AllocationRunItems.CountAsync());
        Assert.Equal(5, await context.ApplicationAllocations.CountAsync());
        Assert.Equal(AllocationOutcome.Waitlisted, (await context.ApplicationAllocations.SingleAsync(item => item.ApplicantCategory == ApplicantCategory.EWS)).Outcome);
        Assert.Equal(1, (await context.ApplicationAllocations.SingleAsync(item => item.ApplicantCategory == ApplicantCategory.EWS)).CategoryWaitlistRank);
    }

    [RequiresDockerFact]
    public async Task PublishSameKeyReplaysSameRunWithoutNewRows()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        context.Users.Add(reviewer);
        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = seeded.CourseId,
            TotalSeats = 1,
            OpenSeats = 1
        });
        var application = await context.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
        SetVerifiedApplication(application, reviewer.Id, ApplicantCategory.General, 90m);
        await context.SaveChangesAsync();
        var actor = new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal));
        var service = new SeatAllocationService(new SeatAllocationRepository(context), new AdmissionApplicationRepository(context), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());

        var first = await service.PublishAsync(actor, seeded.CourseId, "replay-key", CancellationToken.None);
        var runCount = await context.AllocationRuns.CountAsync();
        var itemCount = await context.AllocationRunItems.CountAsync();
        var allocationCount = await context.ApplicationAllocations.CountAsync();
        var replay = await service.PublishAsync(actor, seeded.CourseId, "replay-key", CancellationToken.None);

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
        Assert.Equal(runCount, await context.AllocationRuns.CountAsync());
        Assert.Equal(itemCount, await context.AllocationRunItems.CountAsync());
        Assert.Equal(allocationCount, await context.ApplicationAllocations.CountAsync());
    }

    [RequiresDockerFact]
    public async Task ConcurrentPublishesProduceOneRunAndOneConflict()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using (var setup = database.CreateContext())
        {
            var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
            setup.Users.Add(reviewer);
            setup.CourseSeatPlans.Add(new CourseSeatPlan { CourseId = seeded.CourseId, TotalSeats = 1, OpenSeats = 1 });
            var application = await setup.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
            SetVerifiedApplication(application, reviewer.Id, ApplicantCategory.General, 90m);
            await setup.SaveChangesAsync();
            var actor = new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal));

            await using var firstContext = database.CreateContext();
            await using var secondContext = database.CreateContext();
            var firstService = new SeatAllocationService(new SeatAllocationRepository(firstContext), new AdmissionApplicationRepository(firstContext), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
            var secondService = new SeatAllocationService(new SeatAllocationRepository(secondContext), new AdmissionApplicationRepository(secondContext), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
            var results = await Task.WhenAll(
                firstService.PublishAsync(actor, seeded.CourseId, "concurrent-a", CancellationToken.None),
                secondService.PublishAsync(actor, seeded.CourseId, "concurrent-b", CancellationToken.None));

            Assert.Equal(1, results.Count(result => result.Succeeded && result.Value is { Replayed: false }));
            Assert.Equal(1, results.Count(result => !result.Succeeded && result.Conflict));
        }

        await using var verify = database.CreateContext();
        Assert.Equal(1, await verify.AllocationRuns.CountAsync());
    }

    [RequiresDockerFact]
    public async Task PublishRollsBackRunAndItemsWhenAllocationInsertFails()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        context.Users.Add(reviewer);
        context.CourseSeatPlans.Add(new CourseSeatPlan { CourseId = seeded.CourseId, TotalSeats = 1, OpenSeats = 1 });
        var application = await context.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
        SetVerifiedApplication(application, reviewer.Id, ApplicantCategory.General, 90m);
        await context.SaveChangesAsync();
        context.ApplicationAllocations.Add(new ApplicationAllocation
        {
            ApplicationId = application.ApplicationId,
            CourseId = seeded.CourseId,
            ApplicantCategory = ApplicantCategory.General,
            Outcome = AllocationOutcome.Released,
            OverallMeritRank = 1,
            UpdatedUtc = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = new SeatAllocationService(new SeatAllocationRepository(context), new AdmissionApplicationRepository(context), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
        var result = await service.PublishAsync(
            new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal)),
            seeded.CourseId,
            "rollback-publish",
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, await context.AllocationRuns.CountAsync());
        Assert.Equal(0, await context.AllocationRunItems.CountAsync());
        Assert.Equal(1, await context.ApplicationAllocations.CountAsync());
    }

    [RequiresDockerFact]
    public async Task DeclineWritesPromotionAuditAndKeepsAllocationRanksValid()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        await using var context = database.CreateContext();
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        var waitlistedUser = CreateUser($"waitlisted-{Guid.NewGuid():N}@example.invalid");
        context.Users.AddRange(reviewer, waitlistedUser);
        context.CourseSeatPlans.Add(new CourseSeatPlan { CourseId = seeded.CourseId, TotalSeats = 1, OpenSeats = 1 });
        var allocated = await context.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
        SetVerifiedApplication(allocated, reviewer.Id, ApplicantCategory.General, 90m);
        var waitlisted = CreateVerifiedApplication(waitlistedUser.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.General, 80m);
        context.AdmissionApplications.Add(waitlisted);
        await context.SaveChangesAsync();
        var actor = new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal));
        var service = new SeatAllocationService(new SeatAllocationRepository(context), new AdmissionApplicationRepository(context), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
        Assert.True((await service.PublishAsync(actor, seeded.CourseId, "decline-audit", CancellationToken.None)).Succeeded);

        var studentService = new SeatAllocationService(new SeatAllocationRepository(context), new AdmissionApplicationRepository(context), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
        var declined = await studentService.RespondToOfferAsync(
            new AllocationActor(seeded.StudentUserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            allocated.ApplicationId,
            OfferResponseAction.Decline,
            CancellationToken.None);

        Assert.True(declined.Succeeded);
        Assert.Single(await context.AllocationPromotionAudits.ToListAsync());
        var allocations = await context.ApplicationAllocations.OrderBy(item => item.ApplicationId).ToListAsync();
        Assert.Equal(AllocationOutcome.Released, allocations.Single(item => item.ApplicationId == allocated.ApplicationId).Outcome);
        Assert.Equal(AllocationOutcome.Allocated, allocations.Single(item => item.ApplicationId == waitlisted.ApplicationId).Outcome);
        Assert.Equal(1, allocations.Count(item => item.Outcome == AllocationOutcome.Allocated));
        Assert.Equal(allocations.Count(item => item.Outcome == AllocationOutcome.Waitlisted),
            allocations.Where(item => item.Outcome == AllocationOutcome.Waitlisted).Select(item => item.OpenWaitlistRank).Distinct().Count());
    }

    [RequiresDockerFact]
    public async Task ConcurrentDeclineAndExpiryKeepOneSeatAndValidRanks()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        var waitlistedUser = CreateUser($"waitlisted-{Guid.NewGuid():N}@example.invalid");
        await using (var setup = database.CreateContext())
        {
            setup.Users.AddRange(reviewer, waitlistedUser);
            setup.CourseSeatPlans.Add(new CourseSeatPlan { CourseId = seeded.CourseId, TotalSeats = 1, OpenSeats = 1 });
            var allocated = await setup.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
            SetVerifiedApplication(allocated, reviewer.Id, ApplicantCategory.General, 90m);
            setup.AdmissionApplications.Add(CreateVerifiedApplication(waitlistedUser.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.General, 80m));
            await setup.SaveChangesAsync();
        }

        var reviewerActor = new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal));
        await using (var publishContext = database.CreateContext())
        {
            var publishService = new SeatAllocationService(new SeatAllocationRepository(publishContext), new AdmissionApplicationRepository(publishContext), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
            Assert.True((await publishService.PublishAsync(reviewerActor, seeded.CourseId, "concurrent-release", CancellationToken.None)).Succeeded);
        }

        var now = DateTimeOffset.UtcNow.AddDays(8);
        await using var declineContext = database.CreateContext();
        await using var expiryContext = database.CreateContext();
        var declineService = new SeatAllocationService(new SeatAllocationRepository(declineContext), new AdmissionApplicationRepository(declineContext), new SeatAllocationEngine(), new FixedSqlTimeProvider(now), new SeatAllocationOptions());
        var expiryService = new SeatAllocationService(new SeatAllocationRepository(expiryContext), new AdmissionApplicationRepository(expiryContext), new SeatAllocationEngine(), new FixedSqlTimeProvider(now), new SeatAllocationOptions());
        var declineTask = declineService.RespondToOfferAsync(
            new AllocationActor(seeded.StudentUserId, new HashSet<string>([RoleNames.Student], StringComparer.Ordinal)),
            seeded.ApplicationId,
            OfferResponseAction.Decline,
            CancellationToken.None);
        var expiryTask = expiryService.ExpireOffersAsync(reviewerActor, seeded.CourseId, CancellationToken.None);
        await Task.WhenAll(declineTask, expiryTask);
        var declineResult = await declineTask;
        var expiryResult = await expiryTask;

        Assert.True(declineResult.Succeeded || expiryResult.Succeeded);
        await using var verify = database.CreateContext();
        var current = await verify.ApplicationAllocations.ToListAsync();
        Assert.Equal(1, current.Count(item => item.Outcome == AllocationOutcome.Allocated));
        Assert.Equal(current.Count(item => item.Outcome == AllocationOutcome.Waitlisted),
            current.Where(item => item.Outcome == AllocationOutcome.Waitlisted).Select(item => item.OpenWaitlistRank).Distinct().Count());
        Assert.Equal(1, await verify.AllocationPromotionAudits.CountAsync());
        var allocatedApplicationIds = current.Where(item => item.Outcome == AllocationOutcome.Allocated).Select(item => item.ApplicationId).ToArray();
        var allocatedStudentIds = await verify.AdmissionApplications
            .Where(application => allocatedApplicationIds.Contains(application.ApplicationId))
            .Select(application => application.StudentUserId)
            .ToListAsync();
        Assert.Equal(allocatedStudentIds.Count, allocatedStudentIds.Distinct().Count());
    }

    [RequiresDockerFact]
    public async Task ExpiryFailureRollsBackReleaseAndPromotion()
    {
        var seeded = await CreateSeededDatabaseAsync(AdmissionStatus.Draft);
        await using var database = seeded.Database;
        var reviewer = CreateUser($"reviewer-{Guid.NewGuid():N}@example.invalid");
        var waitlistedUser = CreateUser($"waitlisted-{Guid.NewGuid():N}@example.invalid");
        await using (var setup = database.CreateContext())
        {
            setup.Users.AddRange(reviewer, waitlistedUser);
            setup.CourseSeatPlans.Add(new CourseSeatPlan { CourseId = seeded.CourseId, TotalSeats = 1, OpenSeats = 1 });
            var allocated = await setup.AdmissionApplications.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
            SetVerifiedApplication(allocated, reviewer.Id, ApplicantCategory.General, 90m);
            setup.AdmissionApplications.Add(CreateVerifiedApplication(waitlistedUser.Id, seeded.CourseId, reviewer.Id, ApplicantCategory.General, 80m));
            await setup.SaveChangesAsync();
        }

        await using (var context = database.CreateContext())
        {
            var service = new SeatAllocationService(new SeatAllocationRepository(context), new AdmissionApplicationRepository(context), new SeatAllocationEngine(), TimeProvider.System, new SeatAllocationOptions());
            Assert.True((await service.PublishAsync(new AllocationActor(reviewer.Id, new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal)), seeded.CourseId, "expiry-rollback-publish", CancellationToken.None)).Succeeded);
        }

        await using var actionContext = database.CreateContext();
        var expiryService = new SeatAllocationService(new SeatAllocationRepository(actionContext), new AdmissionApplicationRepository(actionContext), new SeatAllocationEngine(), new FixedSqlTimeProvider(DateTimeOffset.UtcNow.AddDays(8)), new SeatAllocationOptions());
        var result = await expiryService.ExpireOffersAsync(
            new AllocationActor("missing-user", new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal)),
            seeded.CourseId,
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, await actionContext.AllocationPromotionAudits.CountAsync());
        var allocation = await actionContext.ApplicationAllocations.SingleAsync(item => item.ApplicationId == seeded.ApplicationId);
        Assert.Equal(AllocationOutcome.Allocated, allocation.Outcome);
        Assert.Equal(AllocationOfferResponse.Pending, allocation.OfferResponse);
    }

    private async Task<SeededDatabase> CreateSeededDatabaseAsync(AdmissionStatus status)
    {
        var database = await fixture.CreateDatabaseAsync();
        await using var context = database.CreateContext();
        await context.Database.MigrateAsync();

        var user = CreateUser($"student-{Guid.NewGuid():N}@example.invalid");
        var course = new Course
        {
            Code = $"IT-{Guid.NewGuid():N}"[..15],
            Name = "Integration test course",
            Description = "Isolated SQL Server integration test data",
            DurationMonths = 12,
            IsActive = true
        };
        context.Users.Add(user);
        context.Courses.Add(course);
        await context.SaveChangesAsync();

        var application = CreateApplication(user.Id, course.CourseId, status);
        context.AdmissionApplications.Add(application);
        await context.SaveChangesAsync();

        return new SeededDatabase(database, user.Id, course.CourseId, application.ApplicationId);
    }

    private static ApplicationUser CreateUser(string email)
    {
        var username = $"user-{Guid.NewGuid():N}";
        return new ApplicationUser
        {
            Id = Guid.NewGuid().ToString(),
            UserName = username,
            NormalizedUserName = username.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            FirstName = "SQL",
            LastName = "Test",
            IsActive = true
        };
    }

    private static AdmissionApplication CreateApplication(string studentUserId, int courseId, AdmissionStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        return new AdmissionApplication
        {
            StudentUserId = studentUserId,
            CourseId = courseId,
            Status = status,
            PersonalStatement = "Integration test statement",
            CreatedUtc = now,
            SubmittedUtc = status == AdmissionStatus.Draft ? null : now
        };
    }

    private static AdmissionApplication CreateVerifiedApplication(
        string studentUserId,
        int courseId,
        string reviewerUserId,
        ApplicantCategory category,
        decimal meritScore)
    {
        var application = CreateApplication(studentUserId, courseId, AdmissionStatus.Approved);
        SetVerifiedApplication(application, reviewerUserId, category, meritScore);
        return application;
    }

    private static void SetVerifiedApplication(
        AdmissionApplication application,
        string reviewerUserId,
        ApplicantCategory category,
        decimal meritScore)
    {
        application.Status = AdmissionStatus.Approved;
        application.ApplicantCategory = category;
        application.CategoryVerified = true;
        application.MeritScore = meritScore;
        application.CategoryVerifiedByUserId = reviewerUserId;
        application.CategoryVerifiedUtc = DateTimeOffset.UtcNow;
        application.SubmittedUtc ??= application.CreatedUtc;
    }

    private static AllocationRun CreateAllocationRun(int courseId, string actorUserId, string idempotencyKey)
    {
        var now = DateTimeOffset.UtcNow;
        return new AllocationRun
        {
            CourseId = courseId,
            TriggeredByUserId = actorUserId,
            StartedUtc = now,
            CompletedUtc = now,
            Mode = AllocationRunMode.Committed,
            SeatPlanVersion = new byte[8],
            IdempotencyKey = idempotencyKey,
            InputFingerprint = new string('a', 64),
            InputSnapshotSummary = "{}",
            ResultSummary = "{}"
        };
    }

    private static AllocationRunItem CreateRunItem(long runId, long applicationId) => new()
    {
        RunId = runId,
        ApplicationId = applicationId,
        Category = ApplicantCategory.General,
        MeritScore = 80m,
        RankingTimestampUtc = DateTimeOffset.UtcNow,
        OverallMeritRank = 1,
        Outcome = AllocationOutcome.Allocated,
        SeatPool = AllocationSeatPool.Open
    };

    private static ApplicationAllocation CreateCurrentAllocation(long applicationId, int courseId) => new()
    {
        ApplicationId = applicationId,
        CourseId = courseId,
        ApplicantCategory = ApplicantCategory.General,
        Outcome = AllocationOutcome.Allocated,
        SeatPool = AllocationSeatPool.Open,
        OverallMeritRank = 1,
        UpdatedUtc = DateTimeOffset.UtcNow,
        OfferDeadlineUtc = DateTimeOffset.UtcNow.AddDays(7),
        OfferResponse = AllocationOfferResponse.Pending
    };

    private static void AssertSqlErrorNumber(DbUpdateException exception, params int[] expectedNumbers)
    {
        var sqlException = exception.InnerException as SqlException ?? exception.GetBaseException() as SqlException;
        Assert.NotNull(sqlException);
        Assert.Contains(sqlException!.Number, expectedNumbers);
    }

    private sealed class FixedSqlTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed record SeededDatabase(SqlTestDatabase Database, string StudentUserId, int CourseId, long ApplicationId);
}
