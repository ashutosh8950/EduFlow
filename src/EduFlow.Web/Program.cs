using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using EduFlow.Application.Domain;
using EduFlow.Infrastructure;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Web.Identity;
using EduFlow.Web.Middleware;
using EduFlow.Web.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var forwardedHeadersEnabled = builder.Configuration.GetValue<bool>("Security:ForwardedHeaders:Enabled");
var forwardedHeaderLimit = Math.Max(1, builder.Configuration.GetValue("Security:ForwardedHeaders:ForwardLimit", 1));
var knownProxies = builder.Configuration.GetSection("Security:ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var httpsPortConfigured = !string.IsNullOrWhiteSpace(builder.Configuration["ASPNETCORE_HTTPS_PORT"])
    || !string.IsNullOrWhiteSpace(builder.Configuration["ASPNETCORE_HTTPS_PORTS"]);

if (forwardedHeadersEnabled)
{
    if (knownProxies.Length == 0)
    {
        throw new InvalidOperationException(
            "Configure at least one Security:ForwardedHeaders:KnownProxies entry before enabling forwarded headers.");
    }

    var knownProxyAddresses = knownProxies.Select(IPAddress.Parse).ToArray();
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = forwardedHeaderLimit;
        foreach (var proxyAddress in knownProxyAddresses)
        {
            if (!options.KnownProxies.Contains(proxyAddress))
            {
                options.KnownProxies.Add(proxyAddress);
            }
        }
    });
}

var rateLimitingConfiguration = builder.Configuration.GetSection("Security:RateLimiting");
var rateLimitingEnabled = rateLimitingConfiguration.GetValue("Enabled", true);
var globalPermitLimit = Math.Max(1, rateLimitingConfiguration.GetValue("Global:PermitLimit", 120));
var globalWindowSeconds = Math.Max(1, rateLimitingConfiguration.GetValue("Global:WindowSeconds", 60));
var globalQueueLimit = Math.Max(0, rateLimitingConfiguration.GetValue("Global:QueueLimit", 0));
var authPermitLimit = Math.Max(1, rateLimitingConfiguration.GetValue("Auth:PermitLimit", 10));
var authWindowSeconds = Math.Max(1, rateLimitingConfiguration.GetValue("Auth:WindowSeconds", 60));
var authQueueLimit = Math.Max(0, rateLimitingConfiguration.GetValue("Auth:QueueLimit", 0));

builder.Services.AddControllersWithViews();
builder.Services.AddOpenApi();
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (rejection, cancellationToken) =>
    {
        var response = rejection.HttpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.ContentType = "text/plain; charset=utf-8";

        if (rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            response.Headers["Retry-After"] = Math.Ceiling(retryAfter.TotalSeconds)
                .ToString(CultureInfo.InvariantCulture);
        }

        await response.WriteAsync("Too many requests. Please try again later.", cancellationToken);
    };

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var clientIp = GetClientIpPartitionKey(context);
        if (context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetRateLimitExemptMetadata>() is not null)
        {
            return RateLimitPartition.GetNoLimiter($"static:{clientIp}");
        }

        return RateLimitPartition.GetFixedWindowLimiter($"global:{clientIp}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = globalPermitLimit,
                Window = TimeSpan.FromSeconds(globalWindowSeconds),
                QueueLimit = globalQueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        GetClientIpPartitionKey(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = authPermitLimit,
            Window = TimeSpan.FromSeconds(authWindowSeconds),
            QueueLimit = authQueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        }));
});

builder.Services.AddScoped<AdministratorInitializer>();
builder.Services.AddScoped<DemoDataSeeder>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdministratorOnly", policy =>
        policy.RequireRole(RoleNames.Administrator));
    options.AddPolicy("CanReviewApplications", policy =>
        policy.RequireRole(RoleNames.Administrator, RoleNames.AdmissionsOfficer));
    options.AddPolicy("StudentAccess", policy =>
        policy.RequireRole(RoleNames.Student));
});

var app = builder.Build();
var bootstrapAccountsOnce = builder.Configuration.GetValue<bool>("BootstrapAccounts:RunOnce");
var applyMigrationsOnStartup = builder.Configuration.GetValue("Database:ApplyMigrationsOnStartup", false);

if (applyMigrationsOnStartup)
{
    await ApplyMigrationsAsync(app.Services, app.Logger);
}

await using (var scope = app.Services.CreateAsyncScope())
{
    var administratorInitializer = scope.ServiceProvider.GetRequiredService<AdministratorInitializer>();
    await administratorInitializer.InitializeAsync(explicitlyRequested: bootstrapAccountsOnce);

    var demoDataSeeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
    await demoDataSeeder.SeedAsync();
}

if (bootstrapAccountsOnce)
{
    return;
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}
else
{
    app.MapOpenApi();
}

if (forwardedHeadersEnabled)
{
    // Forwarded client and protocol headers are trusted only behind a configured known proxy.
    app.UseForwardedHeaders();
}

if (app.Environment.IsProduction())
{
    app.UseHsts();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
if (!app.Environment.IsProduction() || httpsPortConfigured)
{
    app.UseHttpsRedirection();
}
app.UseRouting();
if (rateLimitingEnabled)
{
    app.UseRateLimiter();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets().WithMetadata(new StaticAssetRateLimitExemptMetadata());
app.MapGet("/healthz", () => Results.Text("Healthy", "text/plain"))
    .DisableRateLimiting();
app.MapControllers();
app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

static string GetClientIpPartitionKey(HttpContext context)
{
    var remoteIpAddress = context.Connection.RemoteIpAddress;
    if (remoteIpAddress is null)
    {
        return "unknown-client-ip";
    }

    return remoteIpAddress.IsIPv4MappedToIPv6
        ? remoteIpAddress.MapToIPv4().ToString()
        : remoteIpAddress.ToString();
}

static async Task ApplyMigrationsAsync(IServiceProvider services, ILogger logger)
{
    const int maxAttempts = 5;
    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await dbContext.Database.MigrateAsync();
            logger.LogInformation("Database migrations applied successfully.");
            return;
        }
        catch (Exception) when (attempt < maxAttempts)
        {
            logger.LogWarning("Database migration attempt {Attempt} of {MaxAttempts} failed; retrying.", attempt, maxAttempts);
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    logger.LogError("Database migrations could not be applied after {MaxAttempts} attempts.", maxAttempts);
    throw new InvalidOperationException("Database migrations could not be applied at startup.");
}

public partial class Program;
