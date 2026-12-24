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
            TimeProvider.System);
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

    private sealed record SeededDatabase(SqlTestDatabase Database, string StudentUserId, int CourseId, long ApplicationId);
}
