using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EduFlow.Tests;

public sealed class RateLimitingTests
{
    [Fact]
    public async Task AuthPolicyReturnsFriendly429AfterConfiguredLimit()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(baseFactory, globalPermitLimit: 20, authPermitLimit: 1);
        using var client = factory.CreateClient();

        using var firstResponse = await PostLoginAsync(client);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, firstResponse.StatusCode);

        using var rejectedResponse = await PostLoginAsync(client);
        var body = await rejectedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, rejectedResponse.StatusCode);
        Assert.Equal("Too many requests. Please try again later.", body);
        Assert.True(rejectedResponse.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        Assert.True(int.TryParse(retryAfterValues!.Single(), out var retryAfterSeconds));
        Assert.True(retryAfterSeconds > 0);
        Assert.DoesNotContain("Exception", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Server=", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stack trace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GlobalLimiterReturns429AfterConfiguredLimit()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(baseFactory, globalPermitLimit: 1, authPermitLimit: 10);
        using var client = factory.CreateClient();

        using var firstResponse = await client.GetAsync("/");
        using var rejectedResponse = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejectedResponse.StatusCode);
    }

    [Fact]
    public async Task StaticFilesDoNotConsumeGlobalRateLimit()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(baseFactory, globalPermitLimit: 1, authPermitLimit: 10);
        using var client = factory.CreateClient();

        using var firstAssetResponse = await client.GetAsync("/css/site.css");
        using var secondAssetResponse = await client.GetAsync("/css/site.css");
        using var firstPageResponse = await client.GetAsync("/");
        using var limitedPageResponse = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, firstAssetResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondAssetResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, firstPageResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedPageResponse.StatusCode);
    }

    [Fact]
    public async Task TestingEnvironmentDisablesLimitsByDefault()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(
            baseFactory,
            globalPermitLimit: 1,
            authPermitLimit: 1,
            rateLimitingEnabled: null);
        using var client = factory.CreateClient();

        using var firstResponse = await client.GetAsync("/");
        using var secondResponse = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
    }

    [Fact]
    public async Task ForwardedClientAddressPartitionsLimitsWhenEnabled()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(
            baseFactory,
            globalPermitLimit: 1,
            authPermitLimit: 10,
            forwardedHeadersEnabled: true);
        using var client = factory.CreateClient();

        using var firstClientResponse = await GetWithForwardedForAsync(client, "203.0.113.10");
        using var secondClientResponse = await GetWithForwardedForAsync(client, "203.0.113.11");
        using var repeatedFirstClientResponse = await GetWithForwardedForAsync(client, "203.0.113.10");

        Assert.Equal(HttpStatusCode.OK, firstClientResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondClientResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, repeatedFirstClientResponse.StatusCode);
    }

    [Fact]
    public async Task ForwardedClientAddressIsIgnoredWhenDisabled()
    {
        using var baseFactory = new SecurityWebApplicationFactory();
        using var factory = CreateRateLimitedFactory(
            baseFactory,
            globalPermitLimit: 1,
            authPermitLimit: 10,
            forwardedHeadersEnabled: false);
        using var client = factory.CreateClient();

        using var firstClientResponse = await GetWithForwardedForAsync(client, "203.0.113.10");
        using var secondClientResponse = await GetWithForwardedForAsync(client, "203.0.113.11");

        Assert.Equal(HttpStatusCode.OK, firstClientResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondClientResponse.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateRateLimitedFactory(
        SecurityWebApplicationFactory baseFactory,
        int globalPermitLimit,
        int authPermitLimit,
        bool? rateLimitingEnabled = true,
        bool forwardedHeadersEnabled = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Security:RateLimiting:Global:PermitLimit"] = globalPermitLimit.ToString(),
            ["Security:RateLimiting:Global:WindowSeconds"] = "60",
            ["Security:RateLimiting:Global:QueueLimit"] = "0",
            ["Security:RateLimiting:Auth:PermitLimit"] = authPermitLimit.ToString(),
            ["Security:RateLimiting:Auth:WindowSeconds"] = "60",
            ["Security:RateLimiting:Auth:QueueLimit"] = "0",
            ["Security:ForwardedHeaders:Enabled"] = forwardedHeadersEnabled.ToString()
        };

        if (rateLimitingEnabled is not null)
        {
            settings["Security:RateLimiting:Enabled"] = rateLimitingEnabled.Value.ToString();
        }

        if (forwardedHeadersEnabled)
        {
            settings["Security:ForwardedHeaders:ForwardLimit"] = "1";
            settings["Security:ForwardedHeaders:KnownProxies:0"] = "127.0.0.1";
        }

        return baseFactory.WithWebHostBuilder(builder =>
        {
            foreach (var setting in settings)
            {
                builder.UseSetting(setting.Key, setting.Value);
            }

            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
        });
    }

    private static Task<HttpResponseMessage> PostLoginAsync(HttpClient client) => client.PostAsync(
        "/Account/Login",
        new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "student@example.invalid",
            ["Password"] = "invalid-password"
        }));

    private static async Task<HttpResponseMessage> GetWithForwardedForAsync(HttpClient client, string ipAddress)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", ipAddress);
        return await client.SendAsync(request);
    }
}