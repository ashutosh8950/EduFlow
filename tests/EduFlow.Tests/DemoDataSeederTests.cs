using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Web.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EduFlow.Tests;

public sealed class DemoDataSeederTests
{
    [Fact]
    public async Task SeedingTwiceKeepsIdenticalCounts()
    {
        using var factory = CreateFactory(seed: true);
        using var scope = factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();

        var before = await ReadCountsAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        await seeder.SeedAsync();
        var after = await ReadCountsAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());

        Assert.Equal(before, after);
        Assert.Equal(4, after.Courses);
        Assert.Equal(16, after.Applications);
    }

    [Fact]
    public async Task OfficerQueueContainsSubmittedAndUnderReviewDemoApplications()
    {
        using var factory = CreateFactory(seed: true);
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var courseIds = await dbContext.Courses
            .Where(course => course.Code.StartsWith("DEMO-"))
            .Select(course => course.CourseId)
            .ToArrayAsync();
        var expected = await dbContext.AdmissionApplications
            .CountAsync(application => courseIds.Contains(application.CourseId) &&
                (application.Status == AdmissionStatus.Submitted || application.Status == AdmissionStatus.UnderReview));

        var service = scope.ServiceProvider.GetRequiredService<IAdmissionApplicationService>();
        var page = await service.GetReviewQueueAsync(
            allStatuses: false,
            new AdmissionApplicationSearchQuery(null, null, null, null, null, "submissionDate", true, 1, 25),
            CancellationToken.None);

        Assert.Equal(expected, page.TotalCount);
        Assert.Equal(9, expected);
    }

    [Fact]
    public async Task DisabledFlagSeedsNothing()
    {
        using var factory = CreateFactory(seed: false);
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Assert.Equal(0, await dbContext.Courses.CountAsync(course => course.Code.StartsWith("DEMO-")));
        Assert.Equal(0, await dbContext.AdmissionApplications.CountAsync());
    }

    private static WebApplicationFactory<Program> CreateFactory(bool seed)
    {
        var factory = new SecurityWebApplicationFactory();
        return factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DemoData:Seed"] = seed.ToString(),
                ["DemoData:StudentPassword"] = string.Empty
            })));
    }

    private static async Task<DemoCounts> ReadCountsAsync(ApplicationDbContext dbContext)
    {
        var courses = await dbContext.Courses
            .Where(course => course.Code.StartsWith("DEMO-"))
            .ToListAsync();
        var courseIds = courses.Select(course => course.CourseId).ToArray();
        var applications = await dbContext.AdmissionApplications
            .Where(application => courseIds.Contains(application.CourseId))
            .ToListAsync();

        return new DemoCounts(
            courses.Count,
            applications.Count,
            applications.Count(item => item.Status == AdmissionStatus.Draft),
            applications.Count(item => item.Status == AdmissionStatus.Submitted),
            applications.Count(item => item.Status == AdmissionStatus.UnderReview),
            applications.Count(item => item.Status == AdmissionStatus.Approved),
            applications.Count(item => item.Status == AdmissionStatus.Rejected));
    }

    private sealed record DemoCounts(
        int Courses,
        int Applications,
        int Draft,
        int Submitted,
        int UnderReview,
        int Approved,
        int Rejected);
}
