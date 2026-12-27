using System.Net;
using System.Reflection;
using System.Security.Claims;
using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Web.Controllers;
using EduFlow.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace EduFlow.Tests;

public sealed class AllocationControllerSecurityTests(SecurityWebApplicationFactory factory)
    : IClassFixture<SecurityWebApplicationFactory>
{
    [Fact]
    public async Task UnauthenticatedSeatAllocationPagesRedirectToLogin()
    {
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var seats = await client.GetAsync("/Courses/Seats/1");
        var allocation = await client.GetAsync("/Admissions/Allocation/1");
        var analytics = await client.GetAsync("/Admissions/Analytics");

        Assert.Equal(HttpStatusCode.Redirect, seats.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, allocation.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, analytics.StatusCode);
        Assert.Contains("/Account/Login", seats.Headers.Location?.ToString());
        Assert.Contains("/Account/Login", allocation.Headers.Location?.ToString());
        Assert.Contains("/Account/Login", analytics.Headers.Location?.ToString());
    }

    [Fact]
    public void ProtectedPostActionsRequireAntiForgeryMetadata()
    {
        AssertAntiForgery(typeof(CoursesController), nameof(CoursesController.Seats), typeof(int), typeof(CourseSeatPlanViewModel), typeof(CancellationToken));
        AssertAntiForgery(typeof(AdmissionsController), nameof(AdmissionsController.SetMerit), typeof(MeritReviewViewModel), typeof(CancellationToken));
        AssertAntiForgery(typeof(AdmissionsController), nameof(AdmissionsController.PublishAllocation), typeof(int), typeof(string), typeof(CancellationToken));
        AssertAntiForgery(typeof(AdmissionsController), nameof(AdmissionsController.ExpireOffers), typeof(int), typeof(CancellationToken));
    }

    [Fact]
    public async Task SeatPlanAndAllocationPoliciesSeparateAdministratorAndReviewRoles()
    {
        var administratorOnly = GetPolicy(typeof(CoursesController));
        var reviewPolicy = GetPolicy(typeof(AdmissionsController));

        Assert.Equal("AdministratorOnly", administratorOnly);
        Assert.Equal("CanReviewApplications", reviewPolicy);

        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var student = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, RoleNames.Student)], "test"));
        var officer = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, RoleNames.AdmissionsOfficer)], "test"));
        var administrator = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, RoleNames.Administrator)], "test"));

        Assert.False((await authorization.AuthorizeAsync(student, null, administratorOnly)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(student, null, reviewPolicy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(officer, null, reviewPolicy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(administrator, null, administratorOnly)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(administrator, null, reviewPolicy)).Succeeded);
    }

    private static string GetPolicy(Type controllerType) => controllerType
        .GetCustomAttributes<AuthorizeAttribute>(inherit: true)
        .Single()
        .Policy!;

    private static void AssertAntiForgery(Type controllerType, string methodName, params Type[] parameterTypes)
    {
        var method = controllerType.GetMethod(methodName, parameterTypes);
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }
}
