using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Tests;

public sealed class AdmissionWorkflowTests
{
    [Fact]
    public async Task StudentCanCreateDraftAndSubmitIt()
    {
        await using var db = CreateDb();
        var course = AddCourse(db, true);
        var service = Service(db);

        var draft = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, null, false), CancellationToken.None);
        var submitted = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "My statement", true), CancellationToken.None);

        Assert.True(draft.Succeeded);
        Assert.True(submitted.Succeeded);
        Assert.Equal(AdmissionStatus.Submitted, submitted.StudentApplication!.Status);
        Assert.Single(await db.ApplicationStatusHistory.ToListAsync());
    }

    [Fact]
    public async Task ExistingDraftLoadsWithSavedStatementAndCanBeEditedWithoutDuplication()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "Original statement", false), CancellationToken.None);

        var loaded = await service.GetStudentApplicationAsync(created.StudentApplication!.ApplicationId, "student-1", CancellationToken.None);
        var updated = await service.UpdateDraftAsync("student-1", loaded!.ApplicationId, "Updated statement", false, loaded.RowVersion, CancellationToken.None);

        Assert.Equal("Original statement", loaded.PersonalStatement);
        Assert.True(updated.Succeeded);
        Assert.Equal(loaded.ApplicationId, updated.StudentApplication!.ApplicationId);
        Assert.Equal("Updated statement", updated.StudentApplication.PersonalStatement);
        Assert.Single(await db.AdmissionApplications.ToListAsync());
    }

    [Fact]
    public async Task ExistingDraftCanBeSubmittedThroughDraftUpdate()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "Draft statement", false), CancellationToken.None);
        var submitted = await service.UpdateDraftAsync("student-1", created.StudentApplication!.ApplicationId, "Final statement", true, created.StudentApplication.RowVersion, CancellationToken.None);

        Assert.True(submitted.Succeeded);
        Assert.Equal(AdmissionStatus.Submitted, submitted.StudentApplication!.Status);
        Assert.NotNull(submitted.StudentApplication.SubmittedUtc);
        Assert.Single(await db.ApplicationStatusHistory.ToListAsync());
    }

    [Fact]
    public async Task SubmittedDraftCannotBeSubmittedAgain()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "Statement", false), CancellationToken.None);
        var submitted = await service.UpdateDraftAsync("student-1", created.StudentApplication!.ApplicationId, "Statement", true, created.StudentApplication.RowVersion, CancellationToken.None);
        var secondAttempt = await service.UpdateDraftAsync("student-1", created.StudentApplication.ApplicationId, "Changed", true, submitted.StudentApplication!.RowVersion, CancellationToken.None);

        Assert.False(secondAttempt.Succeeded);
        Assert.Single(await db.ApplicationStatusHistory.ToListAsync());
    }

    [Fact]
    public async Task StudentCannotEditAnotherStudentsDraft()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "Private draft", false), CancellationToken.None);
        var result = await service.UpdateDraftAsync("student-2", created.StudentApplication!.ApplicationId, "Tampered", false, created.StudentApplication.RowVersion, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Private draft", (await db.AdmissionApplications.SingleAsync()).PersonalStatement);
    }

    [Fact]
    public async Task SubmittedApplicationCannotBeEditedAsDraft()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "Submitted", true), CancellationToken.None);
        var result = await service.UpdateDraftAsync("student-1", created.StudentApplication!.ApplicationId, "Changed", false, created.StudentApplication.RowVersion, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Submitted", (await db.AdmissionApplications.SingleAsync()).PersonalStatement);
    }

    [Fact]
    public async Task DuplicateSubmittedApplicationIsRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        Assert.True((await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None)).Succeeded);
        var duplicate = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "B", true), CancellationToken.None);
        Assert.False(duplicate.Succeeded);
    }

    [Fact]
    public void DatabaseModelDefinesUniqueStudentCourseIndex()
    {
        using var db = CreateDb();
        var index = db.Model.FindEntityType(typeof(AdmissionApplication))!.GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual([nameof(AdmissionApplication.StudentUserId), nameof(AdmissionApplication.CourseId)]));
        Assert.True(index.IsUnique);
        Assert.Equal("UX_AdmissionApplications_StudentUserId_CourseId", index.GetDatabaseName());
    }

    [Fact]
    public async Task InactiveCourseIsRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, false); var service = Service(db);
        var result = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task SubmissionWithoutStatementIsRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var result = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, " ", true), CancellationToken.None);
        Assert.False(result.Succeeded); Assert.Equal("PersonalStatement", result.ErrorField);
    }

    [Fact]
    public async Task OverlongReviewMessageIsRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var result = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId,
            new ReviewApplicationInput(AdmissionStatus.UnderReview, new string('x', 501), null, created.StudentApplication.RowVersion), CancellationToken.None);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task StudentReadsOnlyOwnApplicationsAndPublicHistory()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var first = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        await service.ReviewAsync("officer", first.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, "Received", "secret", first.StudentApplication.RowVersion), CancellationToken.None);
        var own = await service.GetStudentApplicationsAsync("student-1", CancellationToken.None);
        var other = await service.GetStudentApplicationAsync(first.StudentApplication.ApplicationId, "student-2", CancellationToken.None);
        Assert.Single(own); Assert.Null(other); Assert.Equal("Received", own[0].StatusHistory[1].PublicMessage);
        Assert.DoesNotContain("secret", own[0].StatusHistory.Select(h => h.PublicMessage));
    }

    [Fact]
    public async Task ValidReviewTransitionsPersistHistory()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var underReview = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, null, "check", created.StudentApplication.RowVersion), CancellationToken.None);
        var approved = await service.ReviewAsync("officer", created.StudentApplication.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Approved, "Welcome", null, underReview.ReviewApplication!.RowVersion), CancellationToken.None);
        Assert.True(approved.Succeeded); Assert.Equal(3, await db.ApplicationStatusHistory.CountAsync());
    }

    [Fact]
    public async Task InvalidReviewTransitionIsRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var result = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Approved, null, null, created.StudentApplication.RowVersion), CancellationToken.None);
        Assert.False(result.Succeeded); Assert.Single(await db.ApplicationStatusHistory.ToListAsync());
    }

    [Fact]
    public void ReviewTargetsMatchTheCurrentStatus()
    {
        Assert.Equal(new[] { AdmissionStatus.UnderReview },
            AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.Submitted));
        Assert.Equal(new[] { AdmissionStatus.Approved, AdmissionStatus.Rejected },
            AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.UnderReview));
        Assert.Empty(AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.Draft));
        Assert.Empty(AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.Approved));
        Assert.Empty(AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.Rejected));
        Assert.Empty(AdmissionStatusTransitions.GetReviewTargets(AdmissionStatus.Withdrawn));
    }

    [Fact]
    public async Task UnderReviewCanBeRejected()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var review = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, null, null, created.StudentApplication.RowVersion), CancellationToken.None);
        var rejected = await service.ReviewAsync("officer", created.StudentApplication.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Rejected, "Not this time", null, review.ReviewApplication!.RowVersion), CancellationToken.None);
        Assert.True(rejected.Succeeded); Assert.Equal(AdmissionStatus.Rejected, rejected.ReviewApplication!.Status);
    }

    [Fact]
    public async Task ApprovedApplicationCannotBeReviewedAgain()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var review = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, null, null, created.StudentApplication.RowVersion), CancellationToken.None);
        var approved = await service.ReviewAsync("officer", created.StudentApplication.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Approved, null, null, review.ReviewApplication!.RowVersion), CancellationToken.None);
        var again = await service.ReviewAsync("officer", created.StudentApplication.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Rejected, null, null, approved.ReviewApplication!.RowVersion), CancellationToken.None);
        Assert.False(again.Succeeded);
    }

    [Fact]
    public async Task OfficerQueueExcludesApprovedApplications()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var review = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, null, null, created.StudentApplication.RowVersion), CancellationToken.None);
        await service.ReviewAsync("officer", created.StudentApplication.ApplicationId, new ReviewApplicationInput(AdmissionStatus.Approved, null, null, review.ReviewApplication!.RowVersion), CancellationToken.None);
        Assert.Empty((await service.GetReviewQueueAsync(false, QueueQuery(), CancellationToken.None)).Items);
    }

    [Fact]
    public async Task DraftIsReturnedToItsOwner()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "draft", false), CancellationToken.None);
        var details = await service.GetStudentApplicationAsync(created.StudentApplication!.ApplicationId, "student-1", CancellationToken.None);
        Assert.Equal(AdmissionStatus.Draft, details!.Status); Assert.Equal("draft", details.PersonalStatement);
    }

    [Fact]
    public async Task PublicStudentProjectionContainsNoInternalNoteField()
    {
        await using var db = CreateDb(); var course = AddCourse(db, true); var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        var result = await service.ReviewAsync("officer", created.StudentApplication!.ApplicationId, new ReviewApplicationInput(AdmissionStatus.UnderReview, null, "private", created.StudentApplication.RowVersion), CancellationToken.None);
        var publicDetails = await service.GetStudentApplicationAsync(created.StudentApplication.ApplicationId, "student-1", CancellationToken.None);
        Assert.DoesNotContain("private", publicDetails!.StatusHistory.Select(h => h.PublicMessage));
        Assert.NotNull(result.ReviewApplication);
    }

    [Fact]
    public async Task ReviewQueueCanIncludeAllApplicationsForAdministrator()
    {
        await using var db = CreateDb(); AddUser(db, "student-1", "Student", "One", "student@example.com"); var course = AddCourse(db, true); var service = Service(db);
        await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, null, false), CancellationToken.None);
        var all = await service.GetReviewQueueAsync(true, QueueQuery(), CancellationToken.None);
        var reviewable = await service.GetReviewQueueAsync(false, QueueQuery(), CancellationToken.None);
        Assert.Single(all.Items); Assert.Empty(reviewable.Items);
    }

    [Fact]
    public async Task ReviewQueueSearchesReferenceStudentEmailAndCourseInSqlQuery()
    {
        await using var db = CreateDb();
        AddUser(db, "student-1", "Ada", "Lovelace", "ada@example.com");
        var course = AddCourse(db, true, "CS101", "Computer Science");
        var service = Service(db);
        var created = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);

        var reference = await service.GetReviewQueueAsync(false, QueueQuery($"APP-{created.StudentApplication!.ApplicationId:D8}"), CancellationToken.None);
        var student = await service.GetReviewQueueAsync(false, QueueQuery("ada@example.com"), CancellationToken.None);
        var courseSearch = await service.GetReviewQueueAsync(false, QueueQuery("Computer Science"), CancellationToken.None);

        Assert.Equal(1, reference.TotalCount);
        Assert.Equal("Ada Lovelace", student.Items.Single().StudentName);
        Assert.Equal("ada@example.com", student.Items.Single().StudentEmail);
        Assert.Equal("CS101", courseSearch.Items.Single().CourseCode);
    }

    [Fact]
    public async Task ReviewQueueFiltersByStatusCourseAndSubmissionDate()
    {
        await using var db = CreateDb();
        AddUser(db, "student-1", "Ada", "Lovelace", "ada@example.com");
        var course = AddCourse(db, true, "CS101", "Computer Science");
        var otherCourse = AddCourse(db, true, "MATH101", "Mathematics");
        var service = Service(db);
        var first = await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "A", true), CancellationToken.None);
        await service.ReviewAsync("officer", first.StudentApplication!.ApplicationId,
            new ReviewApplicationInput(AdmissionStatus.UnderReview, null, null, first.StudentApplication.RowVersion), CancellationToken.None);
        await service.CreateAsync("student-1", new CreateApplicationInput(otherCourse.CourseId, "B", true), CancellationToken.None);

        var filtered = await service.GetReviewQueueAsync(false, new AdmissionApplicationSearchQuery(
            null, AdmissionStatus.UnderReview, course.CourseId, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1),
            "submissionDate", true, 1, 10), CancellationToken.None);

        Assert.Single(filtered.Items);
        Assert.Equal("CS101", filtered.Items[0].CourseCode);
        Assert.Equal(AdmissionStatus.UnderReview, filtered.Items[0].Status);
    }

    [Fact]
    public async Task ReviewQueueSortsAndPaginatesWithStableBoundaries()
    {
        await using var db = CreateDb();
        AddUser(db, "student-1", "Zoe", "Student", "zoe@example.com");
        var firstCourse = AddCourse(db, true, "AAA", "Alpha");
        var secondCourse = AddCourse(db, true, "BBB", "Beta");
        var service = Service(db);
        await service.CreateAsync("student-1", new CreateApplicationInput(firstCourse.CourseId, "A", true), CancellationToken.None);
        await service.CreateAsync("student-1", new CreateApplicationInput(secondCourse.CourseId, "B", true), CancellationToken.None);
        for (var index = 0; index < 9; index++)
        {
            var course = AddCourse(db, true, $"C{index:00}", $"Course {index:00}");
            await service.CreateAsync("student-1", new CreateApplicationInput(course.CourseId, "C", true), CancellationToken.None);
        }

        var page = await service.GetReviewQueueAsync(false, new AdmissionApplicationSearchQuery(
            null, null, null, null, null, "course", false, 2, 10), CancellationToken.None);

        Assert.Equal(11, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.Single(page.Items);
        Assert.Equal("C08", page.Items[0].CourseCode);
    }

    [Fact]
    public async Task ReviewQueueNormalizesInvalidPageAndPageSizeAndSupportsEmptyResults()
    {
        await using var db = CreateDb();
        var service = Service(db);
        var result = await service.GetReviewQueueAsync(false, new AdmissionApplicationSearchQuery(
            "does-not-exist", null, null, null, null, "unknown", false, 0, 999), CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.Page);
        Assert.Equal(AdmissionApplicationSearchQuery.DefaultPageSize, result.PageSize);
        Assert.Equal(1, result.TotalPages);
    }

    private static AdmissionApplicationService Service(ApplicationDbContext db) => new(new AdmissionApplicationRepository(db));
    private static AdmissionApplicationSearchQuery QueueQuery(string? search = null) =>
        new(search, null, null, null, null, "submissionDate", true, 1, 10);

    private static void AddUser(ApplicationDbContext db, string id, string firstName, string lastName, string email)
    {
        db.Users.Add(new EduFlow.Infrastructure.Identity.ApplicationUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(),
            Email = email, NormalizedEmail = email.ToUpperInvariant(), FirstName = firstName, LastName = lastName
        });
        db.SaveChanges();
    }

    private static Course AddCourse(ApplicationDbContext db, bool active, string? code = null, string? name = null)
    {
        var course = new Course { Code = code ?? Guid.NewGuid().ToString("N")[..8], Name = name ?? "Course", Description = "Description", DurationMonths = 12, IsActive = active };
        db.Courses.Add(course); db.SaveChanges(); return course;
    }
    private static ApplicationDbContext CreateDb() => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
