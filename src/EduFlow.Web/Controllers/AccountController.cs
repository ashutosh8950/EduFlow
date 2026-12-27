using EduFlow.Application.Domain;
using EduFlow.Application.Services;
using EduFlow.Infrastructure.Identity;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Web.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace EduFlow.Web.Controllers;

public sealed class AccountController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext dbContext,
    ILogger<AccountController> logger,
    IEmailSender? emailSender = null) : Controller
{
    [HttpGet]
    public IActionResult Register(string? returnUrl = null)
    {
        return View(new RegisterViewModel());
    }

    [HttpPost]
    [EnableRateLimiting("auth")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (await userManager.FindByEmailAsync(model.Email) is not null)
        {
            ModelState.AddModelError(nameof(model.Email), "An account with this email already exists.");
            return View(model);
        }

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            var user = new ApplicationUser
            {
                FirstName = model.FirstName.Trim(),
                LastName = model.LastName.Trim(),
                Email = model.Email.Trim(),
                UserName = model.Email.Trim(),
                IsActive = true
            };

            var createResult = await userManager.CreateAsync(user, model.Password);
            if (!createResult.Succeeded)
            {
                if (createResult.Errors.Any(error => error.Code.Contains("Duplicate", StringComparison.OrdinalIgnoreCase)))
                {
                    ModelState.AddModelError(nameof(model.Email), "An account with this email already exists.");
                }
                else
                {
                    ModelState.AddModelError(string.Empty, "Registration could not be completed. Please check your details and try again.");
                }

                await RollbackAsync(transaction);
                return View(model);
            }

            var roleResult = await userManager.AddToRoleAsync(user, RoleNames.Student);
            if (!roleResult.Succeeded)
            {
                await RollbackAsync(transaction);
                ModelState.AddModelError(string.Empty, "Registration could not be completed. Please try again later.");
                return View(model);
            }

            dbContext.StudentProfiles.Add(new StudentProfile { UserId = user.Id });
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            TempData["StatusMessage"] = "Your account has been created. You can now sign in.";
            return RedirectToAction(nameof(Login));
        }
        catch (DbUpdateException exception)
        {
            await RollbackAsync(transaction);
            logger.LogWarning(exception, "Student registration could not be persisted.");
            ModelState.AddModelError(string.Empty, "Registration could not be completed. If this email is already registered, try signing in.");
            return View(model);
        }
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        return View(new LoginViewModel { ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null });
    }

    [HttpPost]
    [EnableRateLimiting("auth")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await signInManager.PasswordSignInAsync(
            model.Email,
            model.Password,
            isPersistent: false,
            lockoutOnFailure: true);

        if (result.Succeeded)
        {
            return Url.IsLocalUrl(model.ReturnUrl)
                ? LocalRedirect(model.ReturnUrl!)
                : RedirectToAction("Index", "Home");
        }

        ModelState.AddModelError(string.Empty, "Invalid email or password.");
        return View(model);
    }

    [HttpGet]
    public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

    [HttpPost]
    [EnableRateLimiting("auth")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordViewModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = await userManager.FindByEmailAsync(model.Email);
        if (user is not null && user.IsActive && !string.IsNullOrWhiteSpace(user.Email) && emailSender is not null)
        {
            try
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(user);
                var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
                var resetLink = Url.Action(
                    nameof(ResetPassword),
                    "Account",
                    new { userId = user.Id, email = user.Email, token = encodedToken },
                    Request.Scheme);
                if (!string.IsNullOrWhiteSpace(resetLink))
                {
                    await emailSender.SendAsync(
                        new EmailMessage(
                            user.Email!,
                            "Reset your EduFlow password",
                            $"Hello {user.FirstName},\n\nUse this link to reset your EduFlow password:\n{resetLink}\n\nThe link expires in one hour."),
                        cancellationToken);
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Password recovery email could not be sent.");
            }
        }

        return RedirectToAction(nameof(ForgotPasswordConfirmation));
    }

    [HttpGet]
    public IActionResult ForgotPasswordConfirmation() => View();

    [HttpGet]
    public IActionResult ResetPassword(
        string? userId,
        string? email,
        string? token) =>
        View(new ResetPasswordViewModel
        {
            UserId = userId ?? string.Empty,
            Email = email ?? string.Empty,
            Token = token ?? string.Empty
        });

    [HttpPost]
    [EnableRateLimiting("auth")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordViewModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = await userManager.FindByIdAsync(model.UserId);
        IdentityResult resetResult;
        if (user is null || !string.Equals(user.Email, model.Email, StringComparison.OrdinalIgnoreCase))
        {
            resetResult = IdentityResult.Failed(new IdentityError { Description = "Invalid password reset request." });
        }
        else
        {
            try
            {
                var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(model.Token));
                resetResult = await userManager.ResetPasswordAsync(user, token, model.Password);
            }
            catch (FormatException)
            {
                resetResult = IdentityResult.Failed(new IdentityError { Description = "Invalid password reset request." });
            }
        }

        if (!resetResult.Succeeded)
        {
            ModelState.AddModelError(string.Empty, "The link is invalid or has expired.");
            return View(model);
        }

        await userManager.ResetAccessFailedCountAsync(user!);
        return RedirectToAction(nameof(ResetPasswordConfirmation));
    }

    [HttpGet]
    public IActionResult ResetPasswordConfirmation() => View();

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await signInManager.SignOutAsync();
        return RedirectToAction("Index", "Home");
    }

    [HttpGet]
    public IActionResult AccessDenied()
    {
        return View();
    }

    private static async Task RollbackAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction)
    {
        if (transaction is not null)
        {
            await transaction.RollbackAsync();
        }
    }
}
