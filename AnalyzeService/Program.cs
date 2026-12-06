using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnalyzeService.Data;
using AnalyzeService.DTOs;
using AnalyzeService.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient("StoreService", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});

var connectionString =
    builder.Configuration.GetConnectionString("AnalyzeDb")
    ?? "Host=localhost;Database=analyze_db;Username=analyze;Password=analyze";

var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
dataSourceBuilder.EnableDynamicJson();
var dataSource = dataSourceBuilder.Build();

builder.Services.AddDbContext<AnalyzeDbContext>(options =>
    options.UseNpgsql(dataSource));

var app = builder.Build();

if (!EF.IsDesignTime)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AnalyzeDbContext>();
    db.Database.Migrate();
}

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", () =>
    Results.Ok(new { status = "ok", service = "analyze" }));

app.MapGet("/health/ready", async (
    AnalyzeDbContext db,
    CancellationToken cancellationToken,
    ILogger<Program> logger) =>
{
    try
    {
        var canConnect = await db.Database.CanConnectAsync(cancellationToken);

        if (!canConnect)
        {
            return Results.Problem(
                title: "Analyze database unavailable",
                detail: "The analyze database is not ready.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Ok(new
        {
            status = "ready",
            service = "analyze",
            database = "ok"
        });
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Analyze database readiness check failed");

        return Results.Problem(
            title: "Analyze database unavailable",
            detail: "The analyze database is not ready.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapPost("/reports", async (
    ReportRequest request,
    AnalyzeDbContext db,
    IHttpClientFactory httpClientFactory,
    IConfiguration config,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (request.SubmissionId == Guid.Empty ||
        request.ArtifactId == Guid.Empty ||
        string.IsNullOrWhiteSpace(request.AssignmentId))
    {
        return Results.BadRequest(new
        {
            error = "submissionId, assignmentId and artifactId are required."
        });
    }

    try
    {
        var assignmentId = request.AssignmentId.Trim();

        var storeUrl = (
            config["STORE_BASE_URL"] ?? "http://store:8080"
        ).TrimEnd('/');

        var client = httpClientFactory.CreateClient("StoreService");

        HttpResponseMessage submissionResponse;

        try
        {
            submissionResponse = await client.GetAsync(
                $"{storeUrl}/submissions/{request.SubmissionId}",
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem(
                title: "Store Service timeout",
                detail: "Store Service did not respond in time.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(
                ex,
                "Could not connect to Store Service while checking submission {SubmissionId}.",
                request.SubmissionId);

            return Results.Problem(
                title: "Store Service unavailable",
                detail: "Could not connect to Store Service.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using (submissionResponse)
        {
            if (submissionResponse.StatusCode == HttpStatusCode.NotFound)
            {
                return Results.NotFound(new
                {
                    error = "Submission does not exist."
                });
            }

            if (!submissionResponse.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Store Service returned HTTP {StatusCode} while checking submission {SubmissionId}.",
                    (int)submissionResponse.StatusCode,
                    request.SubmissionId);

                return Results.Problem(
                    title: "Store Service error",
                    detail: $"Store Service returned HTTP {(int)submissionResponse.StatusCode}.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            StoreSubmissionInfo? storedSubmission;

            try
            {
                storedSubmission = await submissionResponse.Content
                    .ReadFromJsonAsync<StoreSubmissionInfo>(
                        cancellationToken: cancellationToken);
            }
            catch (JsonException ex)
            {
                logger.LogError(
                    ex,
                    "Store Service returned invalid JSON for submission {SubmissionId}.",
                    request.SubmissionId);

                return Results.Problem(
                    title: "Invalid response from Store Service",
                    detail: "Store Service returned an invalid submission representation.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            if (storedSubmission is null ||
                storedSubmission.SubmissionId == Guid.Empty ||
                string.IsNullOrWhiteSpace(storedSubmission.AssignmentId) ||
                storedSubmission.ArtifactId == Guid.Empty ||
                string.IsNullOrWhiteSpace(storedSubmission.StudentId))
            {
                return Results.Problem(
                    title: "Invalid response from Store Service",
                    detail: "Store Service returned incomplete submission data.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            if (storedSubmission.SubmissionId != request.SubmissionId)
            {
                return Results.Problem(
                    title: "Invalid response from Store Service",
                    detail: "Store Service returned a different submission.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            if (!string.Equals(
                storedSubmission.AssignmentId.Trim(),
                assignmentId,
                StringComparison.Ordinal))
            {
                return Results.Conflict(new
                {
                    error = "AssignmentId does not match the submission."
                });
            }

            if (storedSubmission.ArtifactId != request.ArtifactId)
            {
                return Results.Conflict(new
                {
                    error = "ArtifactId does not match the submission."
                });
            }
        }

        HttpResponseMessage artifactResponse;

        try
        {
            artifactResponse = await client.GetAsync(
                $"{storeUrl}/artifacts/{request.ArtifactId}/download",
                cancellationToken);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem(
                title: "Store Service timeout",
                detail: "Store Service did not respond in time while downloading the artifact.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(
                ex,
                "Could not download artifact {ArtifactId} from Store Service.",
                request.ArtifactId);

            return Results.Problem(
                title: "Store Service unavailable",
                detail: "Could not connect to Store Service.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using (artifactResponse)
        {
            if (artifactResponse.StatusCode == HttpStatusCode.NotFound)
            {
                return Results.NotFound(new
                {
                    error = "Artifact not found in Store Service."
                });
            }

            if (!artifactResponse.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Store Service returned HTTP {StatusCode} while downloading artifact {ArtifactId}.",
                    (int)artifactResponse.StatusCode,
                    request.ArtifactId);

                return Results.Problem(
                    title: "Store Service error",
                    detail: $"Store Service returned HTTP {(int)artifactResponse.StatusCode}.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            var details = new List<string>();
            var success = false;

            try
            {
                await using var fileStream =
                    await artifactResponse.Content.ReadAsStreamAsync(cancellationToken);

                using var archive = new ZipArchive(
                    fileStream,
                    ZipArchiveMode.Read,
                    leaveOpen: true);

                const int maxEntries = 2000;
                const long maxUncompressedBytes = 100L * 1024 * 1024;

                var archiveRejected = false;

                if (archive.Entries.Count > maxEntries)
                {
                    details.Add("Archive contains too many entries.");
                    archiveRejected = true;
                }

                long totalUncompressedBytes = 0;

                foreach (var entry in archive.Entries)
                {
                    if (entry.Length > maxUncompressedBytes - totalUncompressedBytes)
                    {
                        details.Add("Archive exceeds the uncompressed size limit.");
                        archiveRejected = true;
                        break;
                    }

                    totalUncompressedBytes += entry.Length;
                }

                var hasUnsafePaths = archive.Entries.Any(entry =>
                {
                    var path = entry.FullName.Replace('\\', '/');

                    return path.StartsWith("/", StringComparison.Ordinal)
                        || (path.Length >= 2 &&
                            char.IsLetter(path[0]) &&
                            path[1] == ':')
                        || path.Split('/').Any(part => part == "..");
                });

                if (hasUnsafePaths)
                {
                    details.Add("Unsafe paths detected in ZIP archive.");
                    archiveRejected = true;
                }

                if (!archiveRejected)
                {
                    var files = archive.Entries
                        .Where(entry => !string.IsNullOrEmpty(entry.Name))
                        .Select(entry => entry.FullName.Replace('\\', '/'))
                        .ToList();

                    details.Add("Valid ZIP archive.");
                    details.Add($"Archive contains {files.Count} file(s).");

                    var sourceExtensions = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase)
                    {
                        ".cs", ".py", ".java", ".cpp", ".c",
                        ".h", ".hpp", ".js", ".ts", ".go", ".rs"
                    };

                    var hasSourceFiles = files.Any(file =>
                        sourceExtensions.Contains(Path.GetExtension(file)));

                    details.Add(hasSourceFiles
                        ? "Source code files found."
                        : "No source code files found.");

                    var projectFiles = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase)
                    {
                        "pom.xml",
                        "build.gradle",
                        "build.gradle.kts",
                        "package.json",
                        "requirements.txt",
                        "pyproject.toml",
                        "setup.py",
                        "CMakeLists.txt",
                        "Makefile",
                        "Cargo.toml",
                        "go.mod"
                    };

                    var fileNames = files
                        .Select(Path.GetFileName)
                        .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
                        .Select(fileName => fileName!)
                        .ToList();

                    var hasProjectFile = fileNames.Any(fileName =>
                        projectFiles.Contains(fileName) ||
                        Path.GetExtension(fileName).Equals(
                            ".csproj",
                            StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(fileName).Equals(
                            ".sln",
                            StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(fileName).Equals(
                            ".slnx",
                            StringComparison.OrdinalIgnoreCase));

                    details.Add(hasProjectFile
                        ? "Project build file found."
                        : "No project build file found.");

                    var entryPoints = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase)
                    {
                        "Program.cs",
                        "main.py",
                        "app.py",
                        "Main.java",
                        "index.js",
                        "index.ts",
                        "main.cpp",
                        "main.c",
                        "main.go",
                        "main.rs"
                    };

                    var hasEntryPoint = fileNames.Any(fileName =>
                        entryPoints.Contains(fileName));

                    details.Add(hasEntryPoint
                        ? "Recognized entry point found."
                        : "No standard entry point found. This may be a library project.");

                    success = hasSourceFiles && hasProjectFile;
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                logger.LogWarning(
                    ex,
                    "Artifact {ArtifactId} is not a valid ZIP archive.",
                    request.ArtifactId);

                details.Add("Error: File is not a valid ZIP archive or is corrupted.");
                success = false;
            }
            catch (IOException ex)
            {
                logger.LogError(
                    ex,
                    "I/O error while reading artifact {ArtifactId}.",
                    request.ArtifactId);

                details.Add("Error while reading ZIP archive.");
                success = false;
            }

            var report = new Report
            {
                SubmissionId = request.SubmissionId,
                AssignmentId = assignmentId,
                Success = success,
                Status = success ? "GREEN" : "RED",
                Details = details
            };

            db.Reports.Add(report);
            await db.SaveChangesAsync(cancellationToken);

            var responseDto = new ReportResponse(
                report.Id,
                report.SubmissionId,
                report.AssignmentId,
                report.Success,
                report.Status,
                report.Details,
                report.CreatedAt);

            return Results.Created($"/reports/{report.Id}", responseDto);
        }
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
        when (FindNpgsqlException(ex) is not null)
    {
        return CreateDatabaseError(ex, logger, "processing submission analysis");
    }
    catch (DbUpdateException ex)
    {
        logger.LogError(
            ex,
            "Could not persist report for submission {SubmissionId}.",
            request.SubmissionId);

        return Results.Problem(
            title: "Could not save report",
            detail: "An unexpected database error occurred while saving the report.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
    catch (Exception ex)
    {
        logger.LogError(
            ex,
            "Unexpected error while processing submission {SubmissionId}.",
            request.SubmissionId);

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while processing the analysis request.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
})
.WithName("AnalyzeSubmission");

app.MapGet("/reports/{id:guid}", async (
    Guid id,
    AnalyzeDbContext db,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var report = await db.Reports
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

        if (report is null)
        {
            return Results.NotFound(new
            {
                error = "Report not found."
            });
        }

        var responseDto = new ReportResponse(
            report.Id,
            report.SubmissionId,
            report.AssignmentId,
            report.Success,
            report.Status,
            report.Details,
            report.CreatedAt);

        return Results.Ok(responseDto);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
        when (FindNpgsqlException(ex) is not null)
    {
        return CreateDatabaseError(ex, logger, "getting report");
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
    AnalyzeDbContext db,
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

    var normalizedAssignmentId = assignmentId.Trim();

    try
    {
        var reports = await db.Reports
            .AsNoTracking()
            .Where(r => r.AssignmentId == normalizedAssignmentId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new ReportResponse(
                r.Id,
                r.SubmissionId,
                r.AssignmentId,
                r.Success,
                r.Status,
                r.Details,
                r.CreatedAt))
            .ToListAsync(cancellationToken);

        if (reports.Count == 0)
        {
            return Results.NotFound(new
            {
                error = $"No reports found for assignment '{normalizedAssignmentId}'."
            });
        }

        var responseDto = new AssignmentReportsResponse(
            normalizedAssignmentId,
            reports.Count,
            reports.Count(report => report.Success),
            reports.Count(report => !report.Success),
            reports);

        return Results.Ok(responseDto);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
        when (FindNpgsqlException(ex) is not null)
    {
        return CreateDatabaseError(
            ex,
            logger,
            "getting assignment reports");
    }
    catch (Exception ex)
    {
        logger.LogError(
            ex,
            "Unexpected error while getting reports for assignment {AssignmentId}.",
            normalizedAssignmentId);

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while retrieving assignment reports.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
})
.WithName("GetAssignmentReports");

app.Run();

static NpgsqlException? FindNpgsqlException(Exception exception)
{
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
        if (current is NpgsqlException npgsqlException)
        {
            return npgsqlException;
        }
    }

    return null;
}

static IResult CreateDatabaseError(
    Exception exception,
    ILogger logger,
    string operation)
{
    logger.LogError(exception, "Database error while {Operation}", operation);

    if (FindNpgsqlException(exception)?.IsTransient == true)
    {
        return Results.Problem(
            title: "Analyze database unavailable",
            detail: "The analyze database is temporarily unavailable. Please try again later.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Problem(
        title: "Analyze database operation failed",
        detail: "The analyze database could not complete the requested operation.",
        statusCode: StatusCodes.Status500InternalServerError);
}
