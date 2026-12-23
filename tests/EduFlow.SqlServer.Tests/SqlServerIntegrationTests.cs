using EduFlow.Application.Domain;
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
        Assert.Equal(3, appliedMigrations.Count());
        Assert.Empty(pendingMigrations);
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

    private static void AssertSqlErrorNumber(DbUpdateException exception, params int[] expectedNumbers)
    {
        var sqlException = exception.InnerException as SqlException ?? exception.GetBaseException() as SqlException;
        Assert.NotNull(sqlException);
        Assert.Contains(sqlException!.Number, expectedNumbers);
    }

    private sealed record SeededDatabase(SqlTestDatabase Database, string StudentUserId, int CourseId, long ApplicationId);
}
