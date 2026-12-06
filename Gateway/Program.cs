using Gateway.DTOs;
using Gateway.Services;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Text.Encodings.Web;
using System.Threading;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient<StoreClient>(client =>
{
    var storeUrl = builder.Configuration["STORE_BASE_URL"]
        ?? "http://store:8080";

    client.BaseAddress = new Uri(storeUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHttpClient<AnalyzeClient>(client =>
{
    var analyzeUrl = builder.Configuration["ANALYZE_BASE_URL"]
        ?? "http://analyze:8080";

    client.BaseAddress = new Uri(analyzeUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(60);
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", () =>
    Results.Ok(new { status = "ok", service = "gateway" }));

app.MapPost("/submissions", async (
    [FromForm(Name = "student_id")] string? studentId,
    [FromForm(Name = "assignment_id")] string? assignmentId,
    [FromForm] IFormFile? file,
    StoreClient storeClient,
    AnalyzeClient analyzeClient,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (file is null || file.Length == 0)
    {
        return Results.BadRequest(new
        {
            error = "File is missing or empty."
        });
    }

    if (string.IsNullOrWhiteSpace(studentId) ||
        string.IsNullOrWhiteSpace(assignmentId))
    {
        return Results.BadRequest(new
        {
            error = "student_id and assignment_id are required."
        });
    }

    studentId = studentId.Trim();
    assignmentId = assignmentId.Trim();

    var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));

    if (string.IsNullOrWhiteSpace(fileName))
    {
        return Results.BadRequest(new
        {
            error = "File name is required."
        });
    }

    if (!string.Equals(
        Path.GetExtension(fileName),
        ".zip",
        StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new
        {
            error = "Only .zip files are allowed."
        });
    }

    const long maxFileSize = 10L * 1024 * 1024;
    if (file.Length > maxFileSize)
    {
        return Results.Problem(
            title: "File is too large",
            detail: "File size exceeds the 10MB limit.",
            statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    StoreUploadResponse storeResult;

    try
    {
        storeResult = await storeClient.UploadSubmissionAsync(
            studentId,
            assignmentId,
            file,
            cancellationToken);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException ex)
    {
        logger.LogError(ex,
            "Timeout while uploading submission to Store Service.");

        return Results.Problem(
            title: "Store Service timeout",
            detail: "Store Service did not respond in time.",
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException ex)
    {
        logger.LogError(ex, "Store Service request failed while uploading submission.");

        var statusCode = MapUpstreamStatus(ex, preserveClientErrors: true);

        return Results.Problem(
            title: "Store Service error",
            detail: statusCode switch
            {
                StatusCodes.Status503ServiceUnavailable =>
                    "Store Service is unavailable. Please try again later.",
                StatusCodes.Status504GatewayTimeout =>
                    "Store Service did not respond in time.",
                StatusCodes.Status400BadRequest =>
                    "Store Service rejected the submitted data.",
                StatusCodes.Status413PayloadTooLarge =>
                    "The uploaded file is too large.",
                _ =>
                    "Store Service could not save the submission."
            },
            statusCode: statusCode);
    }
    catch (InvalidDataException ex)
    {
        logger.LogError(ex, "Store Service returned an invalid upload response.");

        return Results.Problem(
            title: "Invalid response from Store Service",
            detail: "Store Service returned invalid submission data.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unexpected error while uploading submission to Store Service.");

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while saving the submission.",
            statusCode: StatusCodes.Status500InternalServerError);
    }

    var analyzeRequest = new AnalyzeReportRequest(
        storeResult.SubmissionId,
        assignmentId,
        storeResult.ArtifactId);

    ReportResponse report;

    try
    {
        report = await analyzeClient.AnalyzeSubmissionAsync(
            analyzeRequest,
            cancellationToken);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException ex)
    {
        logger.LogError(ex,
            "Timeout while sending submission {SubmissionId} to Analyze Service.",
            storeResult.SubmissionId);

        return CreatePartialSubmissionProblem(
            storeResult,
            "Analyze Service timeout",
            "The file was saved, but Analyze Service did not respond in time.",
            StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException ex)
    {
        logger.LogError(ex,
            "Analyze Service request failed for submission {SubmissionId}.",
            storeResult.SubmissionId);

        var statusCode = MapUpstreamStatus(ex, preserveClientErrors: false);

        return CreatePartialSubmissionProblem(
            storeResult,
            "Analyze Service error",
            statusCode switch
            {
                StatusCodes.Status503ServiceUnavailable =>
                    "The file was saved, but Analyze Service is unavailable.",
                StatusCodes.Status504GatewayTimeout =>
                    "The file was saved, but Analyze Service did not respond in time.",
                _ =>
                    "The file was saved, but Analyze Service could not create the report."
            },
            statusCode);
    }
    catch (InvalidDataException ex)
    {
        logger.LogError(ex,
            "Analyze Service returned invalid report data for submission {SubmissionId}.",
            storeResult.SubmissionId);

        return CreatePartialSubmissionProblem(
            storeResult,
            "Invalid response from Analyze Service",
            "The file was saved, but Analyze Service returned invalid report data.",
            StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "Unexpected error while analyzing submission {SubmissionId}.",
            storeResult.SubmissionId);

        return CreatePartialSubmissionProblem(
            storeResult,
            "Internal Server Error",
            "The file was saved, but an unexpected error occurred during analysis.",
            StatusCodes.Status500InternalServerError);
    }

    var responseDto = new SubmissionBuildResponse(
        storeResult.SubmissionId,
        storeResult.ArtifactId,
        report);

    return Results.Created($"/reports/{report.Id}", responseDto);
})
.WithName("CreateAndAnalyzeSubmission")
.DisableAntiforgery();

app.MapGet("/reports/{id:guid}", async (
    Guid id,
    AnalyzeClient analyzeClient,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var report = await analyzeClient.GetReportAsync(id, cancellationToken);
        return Results.Ok(report);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException ex)
    {
        logger.LogError(ex, "Timeout while getting report {ReportId} from Analyze Service.", id);

        return Results.Problem(
            title: "Analyze Service timeout",
            detail: "Analyze Service did not respond in time.",
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException ex)
    {
        logger.LogError(ex, "Analyze Service request failed while getting report {ReportId}.", id);

        return Results.Problem(
            title: "Analyze Service error",
            detail: GetUpstreamErrorDetail(ex, "retrieve the report"),
            statusCode: MapUpstreamStatus(ex, preserveClientErrors: true));
    }
    catch (InvalidDataException ex)
    {
        logger.LogError(ex, "Analyze Service returned invalid data for report {ReportId}.", id);

        return Results.Problem(
            title: "Invalid response from Analyze Service",
            detail: "Analyze Service returned invalid report data.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unexpected error while getting report {ReportId}.", id);

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while retrieving the report.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
})
.WithName("GetReport");

app.MapGet("/assignments/{assignmentId}/reports", async (
    string assignmentId,
    AnalyzeClient analyzeClient,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(assignmentId))
    {
        return Results.BadRequest(new
        {
            error = "AssignmentId is required."
        });
    }

    try
    {
        var result = await analyzeClient.GetAssignmentReportsAsync(
            assignmentId,
            cancellationToken);

        return Results.Ok(result);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException ex)
    {
        logger.LogError(ex,
            "Timeout while getting reports for assignment {AssignmentId} from Analyze Service.",
            assignmentId);

        return Results.Problem(
            title: "Analyze Service timeout",
            detail: "Analyze Service did not respond in time.",
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException ex)
    {
        logger.LogError(ex,
            "Analyze Service request failed while getting reports for assignment {AssignmentId}.",
            assignmentId);

        return Results.Problem(
            title: "Analyze Service error",
            detail: GetUpstreamErrorDetail(ex, "retrieve assignment reports"),
            statusCode: MapUpstreamStatus(ex, preserveClientErrors: true));
    }
    catch (InvalidDataException ex)
    {
        logger.LogError(ex,
            "Analyze Service returned invalid data for assignment {AssignmentId}.",
            assignmentId);

        return Results.Problem(
            title: "Invalid response from Analyze Service",
            detail: "Analyze Service returned invalid assignment report data.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "Unexpected error while getting reports for assignment {AssignmentId}.",
            assignmentId);

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while retrieving assignment reports.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
})
.WithName("GetAssignmentReports");

app.MapGet("/reports/{id:guid}/view", async (
    Guid id,
    AnalyzeClient analyzeClient,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var report = await analyzeClient.GetReportAsync(
            id,
            cancellationToken);

        var encoder = HtmlEncoder.Default;

        var assignmentId = encoder.Encode(report.AssignmentId);
        var status = encoder.Encode(report.Status);

        var detailsText = report.Details is { Count: > 0 }
        ? string.Join(Environment.NewLine, report.Details)
        : "No additional information available.";

        var details = encoder.Encode(detailsText);

        var resultClass = report.Success ? "success" : "failed";

        var resultText = report.Success
        ? "Build passed"
        : "Build failed";

        var createdAt = report.CreatedAt.ToString("dd.MM.yyyy HH:mm");

        var html = $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Build Report - VyshBuild</title>

            <style>
                body {
                    font-family: Arial, sans-serif;
                    background: #f3f4f6;
                    color: #1f2937;
                    margin: 0;
                    padding: 40px 20px;
                }

                .card {
                    max-width: 700px;
                    margin: auto;
                    padding: 30px;
                    background: white;
                    border-radius: 16px;
                    box-shadow: 0 4px 20px rgba(0,0,0,0.07);
                }

                h1 {
                    margin-top: 0;
                }

                .badge {
                    display: inline-block;
                    padding: 9px 14px;
                    border-radius: 20px;
                    font-weight: bold;
                }

                .success {
                    background: #dcfce7;
                    color: #166534;
                }

                .failed {
                    background: #fee2e2;
                    color: #991b1b;
                }

                .field {
                    margin-top: 22px;
                }

                .label {
                    color: #6b7280;
                    font-size: 13px;
                    margin-bottom: 5px;
                }

                pre {
                    white-space: pre-wrap;
                    overflow-wrap: anywhere;
                    background: #f9fafb;
                    padding: 16px;
                    border-radius: 8px;
                    font-family: inherit;
                    line-height: 1.5;
                }
            </style>
        </head>

        <body>
            <div class="card">
               <h1>Build Analysis Report</h1>

                <span class="badge {{resultClass}}">
                    {{resultText}}
                </span>

                <div class="field">
                    <div class="label">Report ID</div>
                    <div>{{report.Id}}</div>
                </div>

                <div class="field">
                    <div class="label">Submission ID</div>
                    <div>{{report.SubmissionId}}</div>
                </div>

                <div class="field">
                    <div class="label">Assignment</div>
                    <div>{{assignmentId}}</div>
                </div>

                <div class="field">
                    <div class="label">Analysis Status</div>
                    <div>{{status}}</div>
                </div>

                <div class="field">
                    <div class="label">Created At</div>
                    <div>{{createdAt}}</div>
                </div>

                <div class="field">
                    <div class="label">Analysis Details</div>
                    <pre>{{details}}</pre>
                </div>
            </div>
        </body>
        </html>
        """;

        return Results.Content(
            html,
            "text/html; charset=utf-8");
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException ex)
    {
        logger.LogError(ex,
            "Timeout while getting report {ReportId} for HTML view.", id);

        return Results.Problem(
            title: "Analyze Service timeout",
            detail: "Analyze Service did not respond in time.",
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException ex)
    {
        logger.LogError(ex,
            "Analyze Service request failed while creating HTML view for report {ReportId}.",
            id);

        return Results.Problem(
            title: "Analyze Service error",
            detail: GetUpstreamErrorDetail(ex, "retrieve the report"),
            statusCode: MapUpstreamStatus(ex, preserveClientErrors: true));
    }
    catch (InvalidDataException ex)
    {
        logger.LogError(ex,
            "Analyze Service returned invalid data for HTML view of report {ReportId}.",
            id);

        return Results.Problem(
            title: "Invalid response from Analyze Service",
            detail: "Analyze Service returned invalid report data.",
            statusCode: StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "Unexpected error while creating HTML view for report {ReportId}.",
            id);

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while displaying the report.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
});

app.Run();

static IResult CreatePartialSubmissionProblem(
    StoreUploadResponse storeResult,
    string title,
    string detail,
    int statusCode)
{
    return Results.Problem(
        title: title,
        detail: detail,
        statusCode: statusCode,
        extensions: new Dictionary<string, object?>
        {
            ["submissionId"] = storeResult.SubmissionId,
            ["artifactId"] = storeResult.ArtifactId,
            ["analysisCompleted"] = false
        });
}

static int MapUpstreamStatus(
    HttpRequestException exception,
    bool preserveClientErrors)
{
    if (exception.StatusCode is null)
    {
        return StatusCodes.Status503ServiceUnavailable;
    }

    var statusCode = (int)exception.StatusCode.Value;

    if (statusCode == StatusCodes.Status503ServiceUnavailable)
    {
        return StatusCodes.Status503ServiceUnavailable;
    }

    if (statusCode == StatusCodes.Status504GatewayTimeout)
    {
        return StatusCodes.Status504GatewayTimeout;
    }

    if (preserveClientErrors && statusCode is (
        StatusCodes.Status400BadRequest or
        StatusCodes.Status404NotFound or
        StatusCodes.Status409Conflict or
        StatusCodes.Status413PayloadTooLarge or
        StatusCodes.Status415UnsupportedMediaType or
        StatusCodes.Status422UnprocessableEntity))
    {
        return statusCode;
    }

    return StatusCodes.Status502BadGateway;
}

static string GetUpstreamErrorDetail(
    HttpRequestException exception,
    string operation)
{
    return exception.StatusCode switch
    {
        HttpStatusCode.NotFound => "The requested resource was not found.",
        HttpStatusCode.BadRequest => "The request was rejected by Analyze Service.",
        HttpStatusCode.ServiceUnavailable => "Analyze Service is temporarily unavailable.",
        HttpStatusCode.GatewayTimeout => "Analyze Service did not respond in time.",
        _ => $"Analyze Service could not {operation}."
    };
}
