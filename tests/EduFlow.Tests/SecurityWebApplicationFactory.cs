using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Persistence;

namespace EduFlow.Tests;

public sealed class SecurityWebApplicationFactory : WebApplicationFactory<Program>
{
    private const string TestConnectionString =
        "Server=never-connect.invalid;Database=EduFlow_TEST_ONLY;Encrypt=True;TrustServerCertificate=False";
    private readonly string databaseName = $"EduFlowWebTests-{Guid.NewGuid():N}";

    public HttpClient CreateHttpsClient(string host = "localhost") => CreateClient(
        new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{host}") });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", TestConnectionString);
        builder.UseSetting("Security:Csp:Mode", "Enforce");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = TestConnectionString,
                ["Security:Csp:Mode"] = "Enforce",
                ["BootstrapAccounts:RunOnce"] = "false",
                ["AdminBootstrap:Email"] = string.Empty,
                ["AdminBootstrap:Password"] = string.Empty,
                ["AdmissionsOfficerBootstrap:Email"] = string.Empty,
                ["AdmissionsOfficerBootstrap:Password"] = string.Empty,
                ["Security:ForwardedHeaders:Enabled"] = "false",
                ["Security:RateLimiting:Enabled"] = "false"
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<ApplicationDbContext>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseInMemoryDatabase(databaseName));
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<CapturingEmailSender>();
            services.AddSingleton<IEmailSender>(serviceProvider =>
                serviceProvider.GetRequiredService<CapturingEmailSender>());
        });
    }
}

public sealed class CapturingEmailSender : IEmailSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<EmailMessage> messages = new();

    public IReadOnlyList<EmailMessage> Messages => messages.ToArray();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        messages.Enqueue(message);
        return Task.CompletedTask;
    }

    public void Clear()
    {
        while (messages.TryDequeue(out _))
        {
        }
    }
}
