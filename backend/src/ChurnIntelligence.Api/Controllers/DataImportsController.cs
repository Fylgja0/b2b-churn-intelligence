using ChurnIntelligence.Api.Authorization;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.DataImports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ChurnIntelligence.Api.Controllers;

[ApiController]
[RequireTenant]
[Authorize(Policy = TenantPolicies.TenantWrite)]
[Route("api/data-imports")]
[MultipartUploadExceptionFilter]
public sealed class DataImportsController(ITenantDataImportService tenantDataImportService) : ControllerBase
{
    public const long MaxMultipartRequestBytes = 10L * 1024L * 1024L; // 10 MiB

    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxMultipartRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxMultipartRequestBytes)]
    [ProducesResponseType<TenantDataImportReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Preview(
        [FromForm] IFormFile? plansFile,
        [FromForm] IFormFile? accountsFile,
        [FromForm] IFormFile? subscriptionsFile,
        CancellationToken cancellationToken) =>
        ExecuteImportAsync(plansFile, accountsFile, subscriptionsFile, apply: false, cancellationToken);

    [HttpPost("apply")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxMultipartRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxMultipartRequestBytes)]
    [ProducesResponseType<TenantDataImportReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Apply(
        [FromForm] IFormFile? plansFile,
        [FromForm] IFormFile? accountsFile,
        [FromForm] IFormFile? subscriptionsFile,
        CancellationToken cancellationToken) =>
        ExecuteImportAsync(plansFile, accountsFile, subscriptionsFile, apply: true, cancellationToken);

    private async Task<IActionResult> ExecuteImportAsync(
        IFormFile? plansFile,
        IFormFile? accountsFile,
        IFormFile? subscriptionsFile,
        bool apply,
        CancellationToken cancellationToken)
    {
        if (!ValidateFile(plansFile, nameof(plansFile), out var plansError))
        {
            return plansError!;
        }

        if (!ValidateFile(accountsFile, nameof(accountsFile), out var accountsError))
        {
            return accountsError!;
        }

        if (!ValidateFile(subscriptionsFile, nameof(subscriptionsFile), out var subscriptionsError))
        {
            return subscriptionsError!;
        }

        await using var plansStream = plansFile!.OpenReadStream();
        await using var accountsStream = accountsFile!.OpenReadStream();
        await using var subscriptionsStream = subscriptionsFile!.OpenReadStream();

        try
        {
            var report = await tenantDataImportService.ExecuteAsync(
                new TenantDataImportRequest(
                    plansStream,
                    accountsStream,
                    subscriptionsStream,
                    apply),
                cancellationToken);

            return Ok(report);
        }
        catch (TenantDataImportValidationException ex)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid CSV data import.",
                Detail = ex.Message
            });
        }
        catch (TenantDataImportConflictException ex)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Data import conflict.",
                Detail = ex.Message
            });
        }
    }

    private bool ValidateFile(IFormFile? file, string fieldName, out IActionResult? errorResult)
    {
        if (file is null)
        {
            errorResult = BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Missing required CSV file.",
                Detail = $"Uploaded file '{fieldName}' is required."
            });
            return false;
        }

        if (file.Length <= 0)
        {
            errorResult = BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Empty CSV file.",
                Detail = $"Uploaded file '{fieldName}' must not be empty."
            });
            return false;
        }

        if (file.Length > MaxMultipartRequestBytes)
        {
            errorResult = BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "CSV file exceeds size limit.",
                Detail = $"Uploaded file '{fieldName}' exceeds the maximum allowed size of {MaxMultipartRequestBytes} bytes."
            });
            return false;
        }

        var rawFileName = file.FileName?.Trim();
        if (string.IsNullOrEmpty(rawFileName) ||
            !string.Equals(Path.GetExtension(rawFileName), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            errorResult = BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid CSV file extension.",
                Detail = $"Uploaded file '{fieldName}' must have a .csv extension."
            });
            return false;
        }

        errorResult = null;
        return true;
    }

    private sealed class MultipartUploadExceptionFilterAttribute : ExceptionFilterAttribute
    {
        public override void OnException(ExceptionContext context)
        {
            if (context.Exception is InvalidDataException or BadHttpRequestException)
            {
                var statusCode = context.Exception is BadHttpRequestException badHttp &&
                                 badHttp.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? StatusCodes.Status413PayloadTooLarge
                    : StatusCodes.Status400BadRequest;

                context.Result = new ObjectResult(new ProblemDetails
                {
                    Status = statusCode,
                    Title = statusCode == StatusCodes.Status413PayloadTooLarge
                        ? "Upload size limit exceeded."
                        : "Invalid multipart/form-data upload.",
                    Detail = statusCode == StatusCodes.Status413PayloadTooLarge
                        ? $"Multipart request size exceeds the maximum allowed limit of {MaxMultipartRequestBytes} bytes."
                        : "The request must be a valid multipart/form-data payload within the 10 MiB size limit."
                })
                {
                    StatusCode = statusCode
                };
                context.ExceptionHandled = true;
            }
        }
    }
}
