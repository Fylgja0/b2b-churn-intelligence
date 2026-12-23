using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Application.Abstractions.Email;
using ChurnIntelligence.Infrastructure.Authentication;
using ChurnIntelligence.Infrastructure.Email;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager,
    IJwtTokenService jwtTokenService,
    IEmailSender emailSender,
    IOptions<AuthSecurityOptions> authSecurityOptions,
    IOptions<EmailOptions> emailOptions,
    IOptions<PasswordResetOptions> passwordResetOptions,
    IHostEnvironment hostEnvironment,
    ILogger<AuthController> logger) : ControllerBase
{
    private const string GenericForgotPasswordMessage =
        "If an account with that email address exists, a password reset link has been sent.";

    private const string GenericInvalidResetTokenMessage =
        "Password reset link is invalid or has expired.";

    [AllowAnonymous]
    [HttpGet("config")]
    [ProducesResponseType<AuthConfigResponse>(StatusCodes.Status200OK)]
    public IActionResult GetConfig()
    {
        var publicRegistrationEnabled = authSecurityOptions.Value.IsPublicRegistrationAllowed(
            hostEnvironment.IsProduction());
        var passwordResetEnabled = emailOptions.Value.Enabled;

        return Ok(new AuthConfigResponse(
            publicRegistrationEnabled,
            passwordResetEnabled));
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!authSecurityOptions.Value.IsPublicRegistrationAllowed(hostEnvironment.IsProduction()))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = "Registration disabled.",
                    Detail = "Public self-registration is disabled in this environment."
                });
        }

        var email = request.Email.Trim();

        var existingUser = await userManager.FindByEmailAsync(email);
        if (existingUser is not null)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Registration failed.",
                Detail = "An account with this email address already exists."
            });
        }

        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            UserName = email,
            Email = email
        };

        IdentityResult createResult;
        try
        {
            createResult = await userManager.CreateAsync(user, request.Password);
        }
        catch (DbUpdateException ex) when (IsDuplicateIdentityUniqueViolation(ex))
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Registration failed.",
                Detail = "An account with this email address already exists."
            });
        }

        if (!createResult.Succeeded)
        {
            var isDuplicate = createResult.Errors.Any(e =>
                string.Equals(e.Code, "DuplicateEmail", StringComparison.Ordinal) ||
                string.Equals(e.Code, "DuplicateUserName", StringComparison.Ordinal));

            if (isDuplicate)
            {
                return Conflict(new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Title = "Registration failed.",
                    Detail = "An account with this email address already exists."
                });
            }

            foreach (var error in createResult.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return ValidationProblem(ModelState);
        }

        var tokenResult = jwtTokenService.GenerateToken(user.Id, user.Email!);
        var response = CreateAuthResponse(user, tokenResult);

        return CreatedAtAction(nameof(Me), response);
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var email = request.Email.Trim();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            return InvalidCredentials();
        }

        var signInResult = await signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);

        if (!signInResult.Succeeded)
        {
            return InvalidCredentials();
        }

        var tokenResult = jwtTokenService.GenerateToken(user.Id, user.Email!);
        return Ok(CreateAuthResponse(user, tokenResult));
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    [ProducesResponseType<ForgotPasswordResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!emailOptions.Value.Enabled)
        {
            return PasswordResetUnavailable();
        }

        var email = request.Email.Trim();
        var user = await userManager.FindByEmailAsync(email);
        if (user is not null && !string.IsNullOrWhiteSpace(user.Email))
        {
            var rawToken = await userManager.GeneratePasswordResetTokenAsync(user);
            var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawToken));
            var resetUrl = BuildPasswordResetUrl(user.Email, encodedToken);
            var lifespanMinutes = passwordResetOptions.Value.TokenLifespanMinutes;

            var message = new EmailMessage(
                ToEmail: user.Email,
                Subject: "Reset your B2B Churn Intelligence password",
                HtmlBody: BuildPasswordResetHtmlBody(resetUrl, lifespanMinutes),
                TextBody: BuildPasswordResetTextBody(resetUrl, lifespanMinutes));

            try
            {
                await emailSender.SendAsync(message, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Never log email address, reset token, or reset URL.
                logger.LogError(
                    "Password reset email dispatch failed with {ExceptionType}.",
                    ex.GetType().Name);
            }
        }

        return Ok(new ForgotPasswordResponse(GenericForgotPasswordMessage));
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("reset-password")]
    [ProducesResponseType<ResetPasswordResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!emailOptions.Value.Enabled)
        {
            return PasswordResetUnavailable();
        }

        if (!TryDecodeResetToken(request.Token, out var decodedToken))
        {
            return InvalidResetToken();
        }

        var email = request.Email.Trim();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            return InvalidResetToken();
        }

        var resetResult = await userManager.ResetPasswordAsync(user, decodedToken, request.NewPassword);
        if (!resetResult.Succeeded)
        {
            var hasOnlyPasswordPolicyErrors = resetResult.Errors.All(e =>
                e.Code.StartsWith("Password", StringComparison.Ordinal));

            if (hasOnlyPasswordPolicyErrors && resetResult.Errors.Any())
            {
                foreach (var error in resetResult.Errors)
                {
                    ModelState.AddModelError(nameof(request.NewPassword), error.Description);
                }

                return ValidationProblem(ModelState);
            }

            return InvalidResetToken();
        }

        await userManager.ResetAccessFailedCountAsync(user);
        await userManager.SetLockoutEndDateAsync(user, null);

        return Ok(new ResetPasswordResponse(
            "Your password has been reset successfully. You can now sign in with your new password."));
    }

    [Authorize]
    [HttpGet("me")]
    [ProducesResponseType<AuthUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subjectClaim = User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (!Guid.TryParse(subjectClaim, out var userId))
        {
            return Unauthorized();
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Unauthorized();
        }

        return Ok(new AuthUserResponse(
            user.Id,
            user.Email ?? string.Empty,
            user.UserName ?? string.Empty,
            user.CreatedAt));
    }

    private ObjectResult PasswordResetUnavailable()
    {
        return StatusCode(
            StatusCodes.Status503ServiceUnavailable,
            new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Password reset unavailable.",
                Detail = "Password reset email delivery is currently disabled in this environment."
            });
    }

    private BadRequestObjectResult InvalidResetToken()
    {
        return BadRequest(new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Password reset failed.",
            Detail = GenericInvalidResetTokenMessage
        });
    }

    private string BuildPasswordResetUrl(string email, string encodedToken)
    {
        var options = passwordResetOptions.Value;
        var baseUrl = options.FrontendBaseUrl?.Trim().TrimEnd('/')
            ?? throw new InvalidOperationException("PasswordReset:FrontendBaseUrl is not configured.");
        var resetPath = options.ResetPath.Trim();
        if (!resetPath.StartsWith('/'))
        {
            resetPath = "/" + resetPath;
        }

        return $"{baseUrl}{resetPath}?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(encodedToken)}";
    }

    private static bool TryDecodeResetToken(string encodedToken, out string decodedToken)
    {
        decodedToken = string.Empty;
        if (string.IsNullOrWhiteSpace(encodedToken))
        {
            return false;
        }

        try
        {
            var bytes = WebEncoders.Base64UrlDecode(encodedToken.Trim());
            if (bytes.Length == 0)
            {
                return false;
            }

            decodedToken = Encoding.UTF8.GetString(bytes);
            return !string.IsNullOrWhiteSpace(decodedToken);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string BuildPasswordResetHtmlBody(string resetUrl, int lifespanMinutes)
    {
        var safeUrl = WebUtility.HtmlEncode(resetUrl);
        return $"""
            <p>You requested a password reset for your B2B Churn Intelligence account.</p>
            <p><a href="{safeUrl}">Reset your password</a></p>
            <p>This link is single-use and expires in {lifespanMinutes} minutes. If you did not request a password reset, you can safely ignore this email.</p>
            """;
    }

    private static string BuildPasswordResetTextBody(string resetUrl, int lifespanMinutes)
    {
        return $"""
            You requested a password reset for your B2B Churn Intelligence account.

            Reset your password:
            {resetUrl}

            This link is single-use and expires in {lifespanMinutes} minutes. If you did not request a password reset, you can safely ignore this email.
            """;
    }

    private UnauthorizedObjectResult InvalidCredentials()
    {
        return Unauthorized(new ProblemDetails
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = "Authentication failed.",
            Detail = "Email or password is incorrect."
        });
    }

    private static bool IsDuplicateIdentityUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pgException)
            {
                return string.Equals(
                           pgException.SqlState,
                           PostgresErrorCodes.UniqueViolation,
                           StringComparison.Ordinal) &&
                       (string.Equals(
                            pgException.ConstraintName,
                            "ix_asp_net_users_normalized_email",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(
                            pgException.ConstraintName,
                            "ix_asp_net_users_normalized_user_name",
                            StringComparison.OrdinalIgnoreCase));
            }
        }

        return false;
    }

    private static AuthResponse CreateAuthResponse(AppUser user, AccessTokenResult tokenResult)
    {
        return new AuthResponse(
            tokenResult.AccessToken,
            "Bearer",
            tokenResult.ExpiresAt,
            new AuthUserResponse(
                user.Id,
                user.Email ?? string.Empty,
                user.UserName ?? string.Empty,
                user.CreatedAt));
    }
}

public sealed record AuthConfigResponse(
    bool PublicRegistrationEnabled,
    bool PasswordResetEnabled);

public sealed record RegisterRequest(
    [Required] [EmailAddress] string Email,
    [Required] [MinLength(12)] string Password);

public sealed record LoginRequest(
    [Required] [EmailAddress] string Email,
    [Required] string Password);

public sealed record ForgotPasswordRequest(
    [Required] [EmailAddress] string Email);

public sealed record ForgotPasswordResponse(
    string Message);

public sealed record ResetPasswordRequest(
    [Required] [EmailAddress] string Email,
    [Required] string Token,
    [Required] [MinLength(12)] string NewPassword);

public sealed record ResetPasswordResponse(
    string Message);

public sealed record AuthUserResponse(
    Guid Id,
    string Email,
    string UserName,
    DateTimeOffset CreatedAt);

public sealed record AuthResponse(
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAt,
    AuthUserResponse User);
