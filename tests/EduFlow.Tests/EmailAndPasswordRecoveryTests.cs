using System.Net;
using System.Text.RegularExpressions;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Email;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace EduFlow.Tests;

public sealed class EmailAndPasswordRecoveryTests
{
    [Fact]
    public async Task FileEmailSenderWritesExpectedContentWithoutUserInputInFileName()
    {
        var root = Path.Combine(Path.GetTempPath(), $"EduFlow-email-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var sender = new FileEmailSender(new TestHostEnvironment(root));
            await sender.SendAsync(
                new EmailMessage("student@example.com", "Subject/with-input", "Message body"),
                CancellationToken.None);

            var files = Directory.GetFiles(Path.Combine(root, "App_Data", "emails"), "*.txt");
            var file = Assert.Single(files);
            Assert.DoesNotContain("student", Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Subject", Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
            var content = await File.ReadAllTextAsync(file);
            Assert.Contains("To: student@example.com", content);
            Assert.Contains("Subject: Subject/with-input", content);
            Assert.Contains("Message body", content);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ForgotPasswordDoesNotEnumerateAndEmailsOnlyActiveUsers()
    {
        await using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient();
        var activeEmail = $"active-{Guid.NewGuid():N}@example.invalid";
        var inactiveEmail = $"inactive-{Guid.NewGuid():N}@example.invalid";
        await CreateUserAsync(factory, activeEmail, isActive: true);
        await CreateUserAsync(factory, inactiveEmail, isActive: false);
        var sender = factory.Services.GetRequiredService<CapturingEmailSender>();

        var activeResponse = await PostForgotPasswordAsync(client, activeEmail);
        var activeBody = await activeResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, activeResponse.StatusCode);
        Assert.Contains("If an active EduFlow account matches", activeBody);
        Assert.Single(sender.Messages);

        sender.Clear();
        var unknownResponse = await PostForgotPasswordAsync(client, $"unknown-{Guid.NewGuid():N}@example.invalid");
        var unknownBody = await unknownResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, unknownResponse.StatusCode);
        Assert.Contains("If an active EduFlow account matches", unknownBody);
        Assert.Empty(sender.Messages);

        sender.Clear();
        await PostForgotPasswordAsync(client, inactiveEmail);
        Assert.Empty(sender.Messages);
    }

    [Fact]
    public async Task ResetPasswordChangesPasswordAndRejectsTokenReuse()
    {
        await using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient();
        var email = $"reset-{Guid.NewGuid():N}@example.invalid";
        const string oldPassword = "OldPassword!123";
        const string newPassword = "NewPassword!456";
        var user = await CreateUserAsync(factory, email, isActive: true, oldPassword);
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var encodedToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
            System.Text.Encoding.UTF8.GetBytes(token));

        var firstResponse = await PostResetPasswordAsync(client, user.Id, email, encodedToken, newPassword);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var refreshed = await userManager.FindByIdAsync(user.Id);
        Assert.NotNull(refreshed);
        Assert.False(await userManager.CheckPasswordAsync(refreshed!, oldPassword));
        Assert.True(await userManager.CheckPasswordAsync(refreshed!, newPassword));

        var secondResponse = await PostResetPasswordAsync(client, user.Id, email, encodedToken, "AnotherPassword!789");
        var secondBody = await secondResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Contains("The link is invalid or has expired.", secondBody);
    }

    [Fact]
    public async Task ResetPasswordWithInvalidTokenShowsGenericError()
    {
        await using var factory = new SecurityWebApplicationFactory();
        using var client = factory.CreateHttpsClient();
        var email = $"invalid-reset-{Guid.NewGuid():N}@example.invalid";
        var user = await CreateUserAsync(factory, email, isActive: true);

        var response = await PostResetPasswordAsync(
            client,
            user.Id,
            email,
            "not-a-valid-token",
            "NewPassword!456");

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The link is invalid or has expired.", body);
    }

    [Fact]
    public void RecoveryPostActionsRequireAntiforgeryAndUseAuthRateLimit()
    {
        var controllerType = typeof(EduFlow.Web.Controllers.AccountController);
        foreach (var methodName in new[] { "ForgotPassword", "ResetPassword" })
        {
            var method = controllerType.GetMethods()
                .Single(methodInfo => methodInfo.Name == methodName && methodInfo.GetParameters().Any(
                    parameter => parameter.ParameterType != typeof(string) && parameter.ParameterType != typeof(CancellationToken)));
            Assert.NotNull(method.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), inherit: true).SingleOrDefault());
            var limiter = method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), inherit: true)
                .Cast<EnableRateLimitingAttribute>()
                .Single();
            Assert.Equal("auth", limiter.PolicyName);
        }
    }

    private static async Task<HttpResponseMessage> PostForgotPasswordAsync(HttpClient client, string email)
    {
        using var getResponse = await client.GetAsync("/Account/ForgotPassword");
        var token = await ExtractAntiforgeryTokenAsync(getResponse);
        return await client.PostAsync(
            "/Account/ForgotPassword",
            new FormUrlEncodedContent([
                new KeyValuePair<string, string>("Email", email),
                new KeyValuePair<string, string>("__RequestVerificationToken", token)
            ]));
    }

    private static async Task<HttpResponseMessage> PostResetPasswordAsync(
        HttpClient client,
        string userId,
        string email,
        string token,
        string password)
    {
        using var getResponse = await client.GetAsync(
            $"/Account/ResetPassword?userId={Uri.EscapeDataString(userId)}&email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}");
        var antiforgeryToken = await ExtractAntiforgeryTokenAsync(getResponse);
        return await client.PostAsync(
            "/Account/ResetPassword",
            new FormUrlEncodedContent([
                new KeyValuePair<string, string>("UserId", userId),
                new KeyValuePair<string, string>("Email", email),
                new KeyValuePair<string, string>("Token", token),
                new KeyValuePair<string, string>("Password", password),
                new KeyValuePair<string, string>("ConfirmPassword", password),
                new KeyValuePair<string, string>("__RequestVerificationToken", antiforgeryToken)
            ]));
    }

    private static async Task<string> ExtractAntiforgeryTokenAsync(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\\\"__RequestVerificationToken\\\" type=\\\"hidden\\\" value=\\\"([^\\\"]+)\\\"", RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            throw new Xunit.Sdk.XunitException("The page did not contain an antiforgery token.");
        }

        return match.Groups[1].Value;
    }

    private static async Task<ApplicationUser> CreateUserAsync(
        SecurityWebApplicationFactory factory,
        string email,
        bool isActive,
        string password = "ValidPassword!123")
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid().ToString("N"),
            UserName = email,
            Email = email,
            FirstName = "Recovery",
            LastName = "Test",
            IsActive = isActive
        };
        var result = await userManager.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Description)));
        return user;
    }

    private sealed class TestHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "EduFlow.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
