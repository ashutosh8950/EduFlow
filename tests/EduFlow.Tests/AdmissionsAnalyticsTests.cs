using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EduFlow.Tests;

public sealed class AdmissionsAnalyticsTests
{
    [Fact]
    public async Task AnalyticsServiceReturnsExactFunnelCourseCategoryAndTotals()
    {
        await using var context = CreateContext();
        var published = new Course { Code = "PUB101", Name = "Published course", Description = "Published" };
        var unpublished = new Course { Code = "DRAFT101", Name = "Unpublished course", Description = "Draft" };
        context.Courses.AddRange(published, unpublished);
        await context.SaveChangesAsync();
        context.CourseSeatPlans.AddRange(
            new CourseSeatPlan { CourseId = published.CourseId, TotalSeats = 10, OpenSeats = 5, OBCSeats = 3, SCSeats = 2 },
            new CourseSeatPlan { CourseId = unpublished.CourseId, TotalSeats = 4, OpenSeats = 4 });

        AddApplications(context, published.CourseId);
        context.ApplicationAllocations.AddRange(
            Allocation(1, published.CourseId, ApplicantCategory.General, AllocationOutcome.Allocated, AllocationOfferResponse.Accepted),
            Allocation(2, published.CourseId, ApplicantCategory.OBC, AllocationOutcome.Allocated, AllocationOfferResponse.Pending),
            Allocation(3, published.CourseId, ApplicantCategory.OBC, AllocationOutcome.Released, AllocationOfferResponse.Declined),
            Allocation(4, published.CourseId, ApplicantCategory.SC, AllocationOutcome.Released, AllocationOfferResponse.Expired),
            Allocation(5, published.CourseId, ApplicantCategory.General, AllocationOutcome.Waitlisted, null));
        context.AllocationRuns.Add(new AllocationRun
        {
            CourseId = published.CourseId,
            TriggeredByUserId = "analytics-user",
            StartedUtc = DateTimeOffset.UtcNow,
            CompletedUtc = DateTimeOffset.UtcNow,
            Mode = AllocationRunMode.Committed,
            IdempotencyKey = "analytics",
            InputFingerprint = new string('a', 64),
            InputSnapshotSummary = "{}",
            ResultSummary = "{}"
        });
        await context.SaveChangesAsync();

        var result = await new AdmissionsAnalyticsService(new AdmissionsAnalyticsRepository(context))
            .GetAsync(CancellationToken.None);

        Assert.Equal(6, result.Totals.TotalApplications);
        Assert.Equal(14, result.Totals.TotalSeats);
        Assert.Equal(2, result.Totals.Allocated);
        Assert.Equal(1, result.Totals.Accepted);
        Assert.Equal(1, result.Totals.PendingOffers);
        Assert.Equal(1, result.Totals.Declined);
        Assert.Equal(1, result.Totals.ExpiredOrReleased);
        Assert.Equal(1, result.Totals.Waitlisted);
        Assert.Equal(12, result.Totals.VacantSeats);

        var funnel = result.ApplicationFunnel.ToDictionary(item => item.Status, item => item.Count);
        Assert.Equal(1, funnel[AdmissionStatus.Draft]);
        Assert.Equal(1, funnel[AdmissionStatus.Submitted]);
        Assert.Equal(1, funnel[AdmissionStatus.UnderReview]);
        Assert.Equal(1, funnel[AdmissionStatus.Approved]);
        Assert.Equal(1, funnel[AdmissionStatus.Rejected]);
        Assert.Equal(1, funnel[AdmissionStatus.Withdrawn]);

        var course = Assert.Single(result.Courses.Where(item => item.CourseCode == "PUB101"));
        Assert.Equal(10, course.TotalSeats);
        Assert.Equal(8, course.VacantSeats);
        Assert.True(course.Published);
        Assert.False(result.Courses.Single(item => item.CourseCode == "DRAFT101").Published);

        var categories = result.Categories.ToDictionary(item => item.Category);
        Assert.Equal(5, categories[ApplicantCategory.General].Seats);
        Assert.Equal(1, categories[ApplicantCategory.General].Accepted);
        Assert.Equal(3, categories[ApplicantCategory.OBC].Seats);
        Assert.Equal(1, categories[ApplicantCategory.OBC].Allocated);
        Assert.Equal(2, categories[ApplicantCategory.SC].Seats);
    }

    [Fact]
    public async Task EmptyAnalyticsDatabaseReturnsZeros()
    {
        await using var context = CreateContext();

        var result = await new AdmissionsAnalyticsService(new AdmissionsAnalyticsRepository(context))
            .GetAsync(CancellationToken.None);

        Assert.Empty(result.Courses);
        Assert.Equal(0, result.Totals.TotalApplications);
        Assert.All(result.ApplicationFunnel, item => Assert.Equal(0, item.Count));
        Assert.All(result.Categories, item =>
        {
            Assert.Equal(0, item.Seats);
            Assert.Equal(0, item.Allocated);
            Assert.Equal(0, item.Accepted);
        });
    }

    [Fact]
    public void AnalyticsViewUsesTheRealReviewPolicy()
    {
        var policy = typeof(EduFlow.Web.Controllers.AdmissionsController)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Single()
            .Policy;
        Assert.Equal("CanReviewApplications", policy);
    }

    private static ApplicationAllocation Allocation(
        long applicationId,
        int courseId,
        ApplicantCategory category,
        AllocationOutcome outcome,
        AllocationOfferResponse? response) => new()
        {
            ApplicationId = applicationId,
            CourseId = courseId,
            ApplicantCategory = category,
            Outcome = outcome,
            OfferResponse = response,
            OverallMeritRank = (int)applicationId,
            UpdatedUtc = DateTimeOffset.UtcNow
        };

    private static void AddApplications(ApplicationDbContext context, int courseId)
    {
        context.AdmissionApplications.AddRange(
            new AdmissionApplication { ApplicationId = 1, CourseId = courseId, StudentUserId = "student-1", Status = AdmissionStatus.Draft },
            new AdmissionApplication { ApplicationId = 2, CourseId = courseId, StudentUserId = "student-2", Status = AdmissionStatus.Submitted },
            new AdmissionApplication { ApplicationId = 3, CourseId = courseId, StudentUserId = "student-3", Status = AdmissionStatus.UnderReview },
            new AdmissionApplication { ApplicationId = 4, CourseId = courseId, StudentUserId = "student-4", Status = AdmissionStatus.Approved },
            new AdmissionApplication { ApplicationId = 5, CourseId = courseId, StudentUserId = "student-5", Status = AdmissionStatus.Rejected },
            new AdmissionApplication { ApplicationId = 6, CourseId = courseId, StudentUserId = "student-6", Status = AdmissionStatus.Withdrawn });
    }

    private static ApplicationDbContext CreateContext() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);
}

public sealed class AdmissionsAnalyticsWebApplicationFactory : SecurityWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "AnalyticsTest";
                    options.DefaultChallengeScheme = "AnalyticsTest";
                })
                .AddScheme<AuthenticationSchemeOptions, AnalyticsAdminAuthenticationHandler>("AnalyticsTest", _ => { });
        });
    }
}

public sealed class AnalyticsAdminAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    System.Text.Encodings.Web.UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "analytics-admin"), new Claim(ClaimTypes.Role, RoleNames.Administrator)],
            Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

public sealed class AdmissionsAnalyticsViewTests(AdmissionsAnalyticsWebApplicationFactory factory)
    : IClassFixture<AdmissionsAnalyticsWebApplicationFactory>
{
    [Fact]
    public async Task AdministratorAnalyticsPageRendersWithoutInlineStyleOrScript()
    {
        using var client = factory.CreateHttpsClient();

        var response = await client.GetAsync("/Admissions/Analytics");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Admissions analytics", body);
        Assert.DoesNotContain("style=", body, StringComparison.OrdinalIgnoreCase);
        Assert.False(Regex.IsMatch(body, "<script(?![^>]*\\bsrc=)", RegexOptions.IgnoreCase));
    }
}
