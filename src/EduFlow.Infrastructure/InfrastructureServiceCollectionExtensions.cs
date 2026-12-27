using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Application.Services;
using EduFlow.Application.Allocation;
using EduFlow.Infrastructure.Email;
using EduFlow.Infrastructure.Background;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EduFlow.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

        if (environment.IsProduction())
        {
            var sqlConnection = new SqlConnectionStringBuilder(connectionString);
            if (sqlConnection.Encrypt == SqlConnectionEncryptOption.Optional || sqlConnection.TrustServerCertificate)
            {
                throw new InvalidOperationException(
                    "Production SQL connections must use encryption and validate the server certificate.");
            }
        }

        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString));
        services.AddScoped<ICourseRepository, CourseRepository>();
        services.AddScoped<ICourseService, CourseService>();
        services.AddScoped<IAdmissionApplicationRepository, AdmissionApplicationRepository>();
        services.AddScoped<IAdmissionsAnalyticsRepository, AdmissionsAnalyticsRepository>();
        services.AddScoped<IAdmissionApplicationService, AdmissionApplicationService>();
        services.AddScoped<ISeatAllocationRepository, SeatAllocationRepository>();
        services.AddOptions<SeatAllocationOptions>()
            .Bind(configuration.GetSection("SeatAllocation"))
            .PostConfigure(options =>
            {
                options.OfferDays = Math.Max(0, options.OfferDays);
                options.ExpirySweepMinutes = OfferExpiryBackgroundService.NormalizeSweepMinutes(options.ExpirySweepMinutes);
                if (environment.IsEnvironment("Testing"))
                {
                    options.AutoExpiryEnabled = false;
                }
            })
            .Validate(options => options.ExpirySweepMinutes >= 1,
                "SeatAllocation:ExpirySweepMinutes must be at least 1.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<SeatAllocationOptions>>().Value);
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection("Email"))
            .Validate(options =>
            {
                if (!options.Provider.Equals("File", StringComparison.OrdinalIgnoreCase) &&
                    !options.Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!options.Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                return environment.IsDevelopment() ||
                    (!string.IsNullOrWhiteSpace(options.Smtp.Host) &&
                     options.Smtp.Port > 0 &&
                     !string.IsNullOrWhiteSpace(options.Smtp.FromAddress) &&
                     (string.IsNullOrWhiteSpace(options.Smtp.Username) ||
                      !string.IsNullOrWhiteSpace(options.Smtp.Password)));
            }, "SMTP email settings are incomplete or the email provider is invalid.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<EmailOptions>>().Value);
        services.AddSingleton<IEmailSender>(sp =>
        {
            var options = sp.GetRequiredService<EmailOptions>();
            return options.Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase)
                ? new SmtpEmailSender(options)
                : new FileEmailSender(sp.GetRequiredService<IHostEnvironment>());
        });
        services.AddSingleton<IAllocationNotifier, AllocationEmailNotifier>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SeatAllocationEngine>();
        services.AddScoped<ISeatAllocationService, SeatAllocationService>();
        services.AddScoped<IAdmissionsAnalyticsService, AdmissionsAnalyticsService>();
        services.AddScoped<IStudentProfileService, StudentProfileService>();
        services.AddHostedService<OfferExpiryBackgroundService>();

        var resetTokenHours = double.TryParse(configuration["Auth:ResetTokenHours"], out var configuredResetTokenHours) &&
            configuredResetTokenHours > 0
            ? configuredResetTokenHours
            : 1d;
        services.Configure<DataProtectionTokenProviderOptions>(options =>
            options.TokenLifespan = TimeSpan.FromHours(resetTokenHours));

        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedAccount = false;
                options.Password.RequiredLength = 10;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager<ActiveAccountSignInManager>()
            .AddDefaultTokenProviders();

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = ".EduFlow.Identity";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.LoginPath = "/Account/Login";
            options.AccessDeniedPath = "/Account/AccessDenied";
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
        });

        return services;
    }
}
