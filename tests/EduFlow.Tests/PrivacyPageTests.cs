using System.Net;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EduFlow.Tests;

public sealed class PrivacyPageTests(SecurityWebApplicationFactory factory)
    : IClassFixture<SecurityWebApplicationFactory>
{
    [Fact]
    public async Task PrivacyPageExplainsDemoDataAndCookieUse()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/Home/Privacy");
        var content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("portfolio demonstration", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fake data only", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("real student data", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("authentication cookies", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data is not sold", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HomePageFooterLinksToPrivacy()
    {
        using var client = factory.CreateClient();
        var content = await client.GetStringAsync("/");

        Assert.Contains("href=\"/Home/Privacy\"", content);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Account/Login")]
    [InlineData("/Account/Register")]
    [InlineData("/Account/ForgotPassword")]
    [InlineData("/Home/Privacy")]
    public async Task AnonymousPagesDoNotRenderInlineStylesOrStyleElements(string path)
    {
        using var client = factory.CreateClient();
        var content = await client.GetStringAsync(path);

        Assert.DoesNotContain(" style=\"", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<style", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestHostUsesInMemoryDatabase()
    {
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Assert.Equal("Microsoft.EntityFrameworkCore.InMemory", dbContext.Database.ProviderName);
    }
}
