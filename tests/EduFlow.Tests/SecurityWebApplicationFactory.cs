using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using EduFlow.Infrastructure.Persistence;

namespace EduFlow.Tests;

public sealed class SecurityWebApplicationFactory : WebApplicationFactory<Program>
{
    private const string TestConnectionString =
        "Server=never-connect.invalid;Database=EduFlow_TEST_ONLY;Encrypt=False;TrustServerCertificate=True";
    private readonly string databaseName = $"EduFlowWebTests-{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", TestConnectionString);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = TestConnectionString,
                ["BootstrapAccounts:RunOnce"] = "false",
                ["AdminBootstrap:Email"] = string.Empty,
                ["AdminBootstrap:Password"] = string.Empty,
                ["AdmissionsOfficerBootstrap:Email"] = string.Empty,
                ["AdmissionsOfficerBootstrap:Password"] = string.Empty,
                ["Security:RateLimiting:Enabled"] = "false"
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<ApplicationDbContext>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseInMemoryDatabase(databaseName));
        });
    }
}