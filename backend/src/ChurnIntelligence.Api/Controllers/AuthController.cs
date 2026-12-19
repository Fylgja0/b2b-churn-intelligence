using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Infrastructure.Authentication;
using ChurnIntelligence.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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
    IOptions<AuthSecurityOptions> authSecurityOptions,
    IHostEnvironment hostEnvironment) : ControllerBase
{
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

public sealed record RegisterRequest(
    [Required] [EmailAddress] string Email,
    [Required] [MinLength(12)] string Password);

public sealed record LoginRequest(
    [Required] [EmailAddress] string Email,
    [Required] string Password);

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
