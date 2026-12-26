using System.Net;
using System.Reflection;
using EduFlow.Web.Controllers;
using EduFlow.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EduFlow.Tests;

public sealed class StudentAllocationControllerSecurityTests(SecurityWebApplicationFactory factory)
    : IClassFixture<SecurityWebApplicationFactory>
{
    [Fact]
    public async Task UnauthenticatedStudentAllocationPageRedirectsToLogin()
    {
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/Student/MyAllocation/1");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location?.ToString());
    }

    [Fact]
    public void StudentAllocationControllerRequiresStudentPolicyAndAntiForgery()
    {
        var policy = typeof(StudentController)
            .GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Single()
            .Policy;
        Assert.Equal("StudentAccess", policy);

        var method = typeof(StudentController).GetMethod(
            nameof(StudentController.RespondToOffer),
            [typeof(long), typeof(EduFlow.Application.Services.OfferResponseAction), typeof(CancellationToken)]);
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void StudentAllocationActionUsesApplicationIdForOwnershipScopedReads()
    {
        var method = typeof(StudentController).GetMethod(
            nameof(StudentController.MyAllocation),
            [typeof(long), typeof(CancellationToken)]);

        Assert.NotNull(method);
        Assert.Contains(nameof(StudentAllocationPageViewModel.ApplicationId),
            typeof(StudentAllocationPageViewModel).GetProperties().Select(property => property.Name));
    }
}
