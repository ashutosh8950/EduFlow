using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using EduFlow.Web.Middleware;

namespace EduFlow.Tests;

public sealed class SecurityHeadersTests
{
    [Fact]
    public async Task EnforcedHeadersArePresentOnNormalPage()
    {
        using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient();
        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("camera=(), microphone=(), geolocation=(), payment=(), usb=()",
            response.Headers.GetValues("Permissions-Policy").Single());
        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy,
            response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"));

        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("home-hero-copy", page);
        Assert.DoesNotContain("style=", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReportOnlyModeUsesReportOnlyHeaderName()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => ConfigureCspMode(builder, "ReportOnly"));
        using var client = CreateHttpsClient(factory);
        using var response = await client.GetAsync("/");

        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy,
            response.Headers.GetValues("Content-Security-Policy-Report-Only").Single());
        Assert.False(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task OffModeOmitsCspHeaders()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => ConfigureCspMode(builder, "Off"));
        using var client = CreateHttpsClient(factory);
        using var response = await client.GetAsync("/");

        Assert.False(response.Headers.Contains("Content-Security-Policy"));
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task HstsIsNotSentInTesting()
    {
        using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient("eduflow.test");
        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task HstsIsSentInProduction()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = CreateHttpsClient(factory, "eduflow.test");
        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Home/Privacy")]
    [InlineData("/Account/Login")]
    public async Task ExistingPagesRemainAvailable(string path)
    {
        using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient();
        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static HttpClient CreateHttpsClient(WebApplicationFactory<Program> factory, string host = "localhost") =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{host}") });

    private static void ConfigureCspMode(IWebHostBuilder builder, string mode)
    {
        builder.UseSetting("Security:Csp:Mode", mode);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Security:Csp:Mode"] = mode }));
    }
}