using System.Net;
using System.Text.RegularExpressions;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EduFlow.Tests;

public sealed class SeatAllocationPublishedWebTests(SecurityWebApplicationFactory factory)
    : IClassFixture<SecurityWebApplicationFactory>
{
    [Fact]
    public async Task LockedSeatPlanPostKeepsStoredValuesAndShowsFriendlyMessage()
    {
        var seeded = await SeedPublishedCourseAsync();
        using var client = await SignInAdministratorAsync(seeded.Email, seeded.Password);

        var page = await client.GetAsync($"/Courses/Seats/{seeded.CourseId}");
        var pageHtml = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("Save seat plan", pageHtml, StringComparison.Ordinal);
        Assert.Contains("locked because an allocation has already been published", pageHtml, StringComparison.OrdinalIgnoreCase);

        var token = AntiForgeryToken(pageHtml);
        var response = await client.PostAsync(
            $"/Courses/Seats/{seeded.CourseId}",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["TotalSeats"] = "99",
                ["OBCSeats"] = "0",
                ["SCSeats"] = "0",
                ["STSeats"] = "0",
                ["EWSSeats"] = "0",
                ["RowVersion"] = string.Empty
            }));

        var responseHtml = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("This seat plan is locked because an allocation has already been published.", responseHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal Server Error", responseHtml, StringComparison.OrdinalIgnoreCase);

        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var storedPlan = await context.CourseSeatPlans.SingleAsync(plan => plan.CourseId == seeded.CourseId);
        Assert.Equal(1, storedPlan.TotalSeats);
        Assert.Equal(1, storedPlan.OpenSeats);
    }

    [Fact]
    public async Task PublishedAllocationPageShowsPublishedStateAndHidesPublishButton()
    {
        var seeded = await SeedPublishedCourseAsync();
        using var client = await SignInAdministratorAsync(seeded.Email, seeded.Password);

        var response = await client.GetAsync($"/Admissions/Allocation/{seeded.CourseId}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Published", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Publish allocation", html, StringComparison.Ordinal);
        Assert.Contains("Process expired offers", html, StringComparison.Ordinal);
    }

    private async Task<(int CourseId, string Email, string Password)> SeedPublishedCourseAsync()
    {
        var email = $"admin-{Guid.NewGuid():N}@example.invalid";
        const string password = "Strong-Admin123!";
        await using var scope = factory.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        if (!await roleManager.RoleExistsAsync(RoleNames.Administrator))
        {
            Assert.True((await roleManager.CreateAsync(new IdentityRole(RoleNames.Administrator))).Succeeded);
        }

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Test",
            LastName = "Administrator"
        };
        Assert.True((await userManager.CreateAsync(user, password)).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(user, RoleNames.Administrator)).Succeeded);

        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var course = new Course
        {
            Code = $"WEB-{Guid.NewGuid():N}"[..12],
            Name = "Published web test course",
            Description = "Test course",
            DurationMonths = 12,
            IsActive = true
        };
        context.Courses.Add(course);
        await context.SaveChangesAsync();
        context.CourseSeatPlans.Add(new CourseSeatPlan
        {
            CourseId = course.CourseId,
            TotalSeats = 1,
            OpenSeats = 1
        });
        context.AllocationRuns.Add(new AllocationRun
        {
            CourseId = course.CourseId,
            TriggeredByUserId = user.Id,
            StartedUtc = DateTimeOffset.UtcNow,
            CompletedUtc = DateTimeOffset.UtcNow,
            Mode = AllocationRunMode.Committed,
            IdempotencyKey = $"web-published-{Guid.NewGuid():N}",
            InputFingerprint = "test",
            InputSnapshotSummary = "[]",
            ResultSummary = "{}",
            EligibleCount = 0,
            AllocatedCount = 0,
            WaitlistedCount = 0,
            VacantSeatCount = 1
        });
        await context.SaveChangesAsync();
        return (course.CourseId, email, password);
    }

    private async Task<HttpClient> SignInAdministratorAsync(string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        var loginPage = await client.GetAsync("/Account/Login");
        var loginHtml = await loginPage.Content.ReadAsStringAsync();
        var response = await client.PostAsync(
            "/Account/Login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = AntiForgeryToken(loginHtml),
                ["Email"] = email,
                ["Password"] = password,
                ["ReturnUrl"] = string.Empty
            }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    private static string AntiForgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "The page did not contain an antiforgery token.");
        return match.Groups[1].Value;
    }
}
