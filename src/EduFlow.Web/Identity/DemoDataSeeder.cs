using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Web.Identity;

public sealed record DemoDataSeedResult(
    bool Seeded,
    int CourseCount,
    int ApplicationCount,
    int DraftCount,
    int SubmittedCount,
    int UnderReviewCount,
    int ApprovedCount,
    int RejectedCount);

public sealed class DemoDataSeeder(
    IConfiguration configuration,
    ApplicationDbContext dbContext,
    ICourseService courseService,
    IAdmissionApplicationService admissionService,
    ISeatAllocationService seatAllocationService,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    ILogger<DemoDataSeeder> logger)
{
    private const string DemoCoursePrefix = "DEMO-";
    private const string DemoReviewerEmail = "demo.seed.admin@example.test";

    private static readonly DemoCourseDefinition[] Courses =
    [
        new("DEMO-COMP", "Demo Computing Foundations", 4, 2, 1, 1, 0, 0),
        new("DEMO-DATA", "Demo Data Systems", 4, 2, 1, 1, 0, 0),
        new("DEMO-DESIGN", "Demo Digital Design", 4, 2, 1, 1, 0, 0),
        new("DEMO-SPACE", "Demo Spatial Planning", 4, 2, 0, 0, 0, 2)
    ];

    private static readonly DemoApplicationDefinition[] Applications =
    [
        new(0, 0, AdmissionStatus.Draft),
        new(1, 0, AdmissionStatus.Submitted),
        new(2, 0, AdmissionStatus.UnderReview),
        new(3, 0, AdmissionStatus.Approved, ApplicantCategory.General, 95m),

        new(0, 1, AdmissionStatus.Approved, ApplicantCategory.OBC, 92m),
        new(1, 1, AdmissionStatus.Submitted),
        new(2, 1, AdmissionStatus.UnderReview),
        new(3, 1, AdmissionStatus.Submitted),

        new(0, 2, AdmissionStatus.Submitted),
        new(1, 2, AdmissionStatus.UnderReview),
        new(2, 2, AdmissionStatus.Approved, ApplicantCategory.SC, 90m),
        new(3, 2, AdmissionStatus.Rejected),

        new(0, 3, AdmissionStatus.Submitted),
        new(1, 3, AdmissionStatus.UnderReview),
        new(2, 3, AdmissionStatus.Approved, ApplicantCategory.EWS, 88m),
        new(3, 3, AdmissionStatus.Approved, ApplicantCategory.General, 85m)
    ];

    public async Task<DemoDataSeedResult> SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!configuration.GetValue<bool>("DemoData:Seed"))
        {
            return new DemoDataSeedResult(false, 0, 0, 0, 0, 0, 0, 0);
        }

        if (await dbContext.Courses.AnyAsync(course => course.Code.StartsWith(DemoCoursePrefix), cancellationToken))
        {
            return new DemoDataSeedResult(false, 0, 0, 0, 0, 0, 0, 0);
        }

        var reviewer = await EnsureReviewerAsync(cancellationToken);
        var students = await EnsureStudentsAsync(cancellationToken);
        var reviewerActor = new AllocationActor(
            reviewer.Id,
            new HashSet<string>(StringComparer.Ordinal) { RoleNames.Administrator });

        var createdCourses = new List<CourseDto>(Courses.Length);
        foreach (var definition in Courses)
        {
            var result = await courseService.CreateAsync(
                new CourseInput(
                    definition.Code,
                    definition.Name,
                    $"Illustrative EduFlow demo course: {definition.Name}.",
                    12,
                    true),
                cancellationToken);
            if (!result.Succeeded || result.Course is null)
            {
                throw new InvalidOperationException("Demo course creation failed.");
            }

            createdCourses.Add(result.Course);
        }

        foreach (var (definition, course) in Courses.Zip(createdCourses))
        {
            var planResult = await seatAllocationService.UpdateSeatPlanAsync(
                reviewerActor,
                course.CourseId,
                new CourseSeatPlanInput(
                    definition.TotalSeats,
                    definition.OpenSeats,
                    definition.OBCSeats,
                    definition.SCSeats,
                    definition.STSeats,
                    definition.EWSSeats,
                    null),
                cancellationToken);
            if (!planResult.Succeeded)
            {
                throw new InvalidOperationException("Demo seat plan creation failed.");
            }
        }

        var applicationIds = new Dictionary<(int StudentIndex, int CourseIndex), ReviewApplicationDto>();
        foreach (var definition in Applications)
        {
            var student = students[definition.StudentIndex];
            var courseId = createdCourses[definition.CourseIndex].CourseId;
            var application = await CreateApplicationAsync(student.Id, courseId, definition, reviewer.Id, cancellationToken);
            applicationIds[(definition.StudentIndex, definition.CourseIndex)] = application;
        }

        foreach (var definition in Applications.Where(item => item.FinalStatus == AdmissionStatus.Approved))
        {
            var application = applicationIds[(definition.StudentIndex, definition.CourseIndex)];
            var reviewResult = await seatAllocationService.SetMeritReviewAsync(
                reviewerActor,
                application.ApplicationId,
                definition.Category!.Value,
                definition.MeritScore!.Value,
                application.RowVersion,
                cancellationToken);
            if (!reviewResult.Succeeded)
            {
                throw new InvalidOperationException("Demo merit review creation failed.");
            }
        }

        foreach (var course in createdCourses)
        {
            var publishResult = await seatAllocationService.PublishAsync(
                reviewerActor,
                course.CourseId,
                $"demo-{course.Code}",
                cancellationToken);
            if (!publishResult.Succeeded)
            {
                throw new InvalidOperationException("Demo allocation publish failed.");
            }
        }

        var counts = Applications.GroupBy(item => item.FinalStatus)
            .ToDictionary(group => group.Key, group => group.Count());
        var seedResult = new DemoDataSeedResult(
            true,
            createdCourses.Count,
            Applications.Length,
            counts.GetValueOrDefault(AdmissionStatus.Draft),
            counts.GetValueOrDefault(AdmissionStatus.Submitted),
            counts.GetValueOrDefault(AdmissionStatus.UnderReview),
            counts.GetValueOrDefault(AdmissionStatus.Approved),
            counts.GetValueOrDefault(AdmissionStatus.Rejected));

        logger.LogInformation(
            "Demo data seeded: {CourseCount} courses, {ApplicationCount} applications (Draft: {DraftCount}, Submitted: {SubmittedCount}, UnderReview: {UnderReviewCount}, Approved: {ApprovedCount}, Rejected: {RejectedCount}).",
            seedResult.CourseCount,
            seedResult.ApplicationCount,
            seedResult.DraftCount,
            seedResult.SubmittedCount,
            seedResult.UnderReviewCount,
            seedResult.ApprovedCount,
            seedResult.RejectedCount);
        return seedResult;
    }

    private async Task<ApplicationUser> EnsureReviewerAsync(CancellationToken cancellationToken)
    {
        await EnsureRoleAsync(RoleNames.Administrator);
        var reviewers = await userManager.GetUsersInRoleAsync(RoleNames.Administrator);
        if (reviewers.Count > 0)
        {
            return reviewers[0];
        }

        var reviewer = new ApplicationUser
        {
            UserName = DemoReviewerEmail,
            Email = DemoReviewerEmail,
            FirstName = "Demo",
            LastName = "Reviewer",
            IsActive = true
        };
        var createResult = await userManager.CreateAsync(reviewer);
        if (!createResult.Succeeded)
        {
            throw new InvalidOperationException("Demo reviewer creation failed.");
        }

        var roleResult = await userManager.AddToRoleAsync(reviewer, RoleNames.Administrator);
        if (!roleResult.Succeeded)
        {
            throw new InvalidOperationException("Demo reviewer role assignment failed.");
        }

        return reviewer;
    }

    private async Task<IReadOnlyList<ApplicationUser>> EnsureStudentsAsync(CancellationToken cancellationToken)
    {
        await EnsureRoleAsync(RoleNames.Student);
        var password = configuration["DemoData:StudentPassword"]?.Trim();
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("Demo student password is not configured; demo student accounts will not have login passwords.");
        }

        var students = new List<ApplicationUser>(4);
        for (var index = 0; index < 4; index++)
        {
            var email = $"demo.student{index + 1:00}@example.test";
            var student = await userManager.FindByEmailAsync(email);
            if (student is null)
            {
                student = new ApplicationUser
                {
                    UserName = email,
                    Email = email,
                    FirstName = "Demo",
                    LastName = $"Student {index + 1:00}",
                    IsActive = true
                };
                var createResult = string.IsNullOrWhiteSpace(password)
                    ? await userManager.CreateAsync(student)
                    : index == 0
                        ? await userManager.CreateAsync(student, password)
                        : await userManager.CreateAsync(student);
                if (!createResult.Succeeded)
                {
                    throw new InvalidOperationException("Demo student creation failed.");
                }
            }

            if (!await userManager.IsInRoleAsync(student, RoleNames.Student))
            {
                var roleResult = await userManager.AddToRoleAsync(student, RoleNames.Student);
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException("Demo student role assignment failed.");
                }
            }

            if (!await dbContext.StudentProfiles.AnyAsync(profile => profile.UserId == student.Id, cancellationToken))
            {
                dbContext.StudentProfiles.Add(new StudentProfile { UserId = student.Id });
            }

            students.Add(student);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return students;
    }

    private async Task EnsureRoleAsync(string roleName)
    {
        if (await roleManager.RoleExistsAsync(roleName))
        {
            return;
        }

        var result = await roleManager.CreateAsync(new IdentityRole(roleName));
        if (!result.Succeeded && !await roleManager.RoleExistsAsync(roleName))
        {
            throw new InvalidOperationException("Demo role creation failed.");
        }
    }

    private async Task<ReviewApplicationDto> CreateApplicationAsync(
        string studentId,
        int courseId,
        DemoApplicationDefinition definition,
        string reviewerId,
        CancellationToken cancellationToken)
    {
        var createResult = await admissionService.CreateAsync(
            studentId,
            new CreateApplicationInput(
                courseId,
                $"Illustrative demo statement for application {definition.StudentIndex + 1:00}.",
                definition.FinalStatus != AdmissionStatus.Draft),
            cancellationToken);
        if (!createResult.Succeeded || createResult.StudentApplication is null)
        {
            throw new InvalidOperationException("Demo application creation failed.");
        }

        var current = new ReviewApplicationDto(
            createResult.StudentApplication.ApplicationId,
            createResult.StudentApplication.Reference,
            studentId,
            createResult.StudentApplication.CourseId,
            string.Empty,
            string.Empty,
            createResult.StudentApplication.PersonalStatement,
            createResult.StudentApplication.CreatedUtc,
            createResult.StudentApplication.SubmittedUtc,
            createResult.StudentApplication.Status,
            createResult.StudentApplication.RowVersion,
            [],
            null,
            null,
            false);

        if (definition.FinalStatus is AdmissionStatus.UnderReview or AdmissionStatus.Approved or AdmissionStatus.Rejected)
        {
            current = await ReviewAsync(current, AdmissionStatus.UnderReview, reviewerId, cancellationToken);
        }
        if (definition.FinalStatus is AdmissionStatus.Approved or AdmissionStatus.Rejected)
        {
            current = await ReviewAsync(current, definition.FinalStatus, reviewerId, cancellationToken);
        }

        return current;
    }

    private async Task<ReviewApplicationDto> ReviewAsync(
        ReviewApplicationDto current,
        AdmissionStatus targetStatus,
        string reviewerId,
        CancellationToken cancellationToken)
    {
        var result = await admissionService.ReviewAsync(
            reviewerId,
            current.ApplicationId,
            new ReviewApplicationInput(targetStatus, null, null, current.RowVersion),
            cancellationToken);
        if (!result.Succeeded || result.ReviewApplication is null)
        {
            throw new InvalidOperationException("Demo application review creation failed.");
        }

        return result.ReviewApplication;
    }

    private sealed record DemoCourseDefinition(
        string Code,
        string Name,
        int TotalSeats,
        int OpenSeats,
        int OBCSeats,
        int SCSeats,
        int STSeats,
        int EWSSeats);

    private sealed record DemoApplicationDefinition(
        int StudentIndex,
        int CourseIndex,
        AdmissionStatus FinalStatus,
        ApplicantCategory? Category = null,
        decimal? MeritScore = null);
}
