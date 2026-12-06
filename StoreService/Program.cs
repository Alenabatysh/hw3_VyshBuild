using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StoreService.Data;
using StoreService.DTOs;
using StoreService.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var connectionString = builder.Configuration.GetConnectionString("StoreDb")
    ?? "Host=localhost;Database=store_db;Username=store;Password=store";

builder.Services.AddDbContext<StoreDbContext>(options =>
    options.UseNpgsql(connectionString));

var app = builder.Build();

if (!EF.IsDesignTime)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
    db.Database.Migrate();
}

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", () =>
    Results.Ok(new { status = "ok", service = "store" }));

app.MapGet("/health/ready", async (
    StoreDbContext db,
    CancellationToken cancellationToken,
    ILogger<Program> logger) =>
{
    try
    {
        var canConnect = await db.Database.CanConnectAsync(cancellationToken);

        if (!canConnect)
        {
            return Results.Problem(
                title: "Store database unavailable",
                detail: "The storage database is not ready.",
                statusCode: 503);
        }

        return Results.Ok(new
        {
            status = "ready",
            service = "store",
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
        logger.LogError(ex, "Store database readiness check failed");

        return Results.Problem(
            title: "Store database unavailable",
            detail: "The storage database is not ready.",
            statusCode: 503);
    }
});

app.MapPost("/submissions", async (
    [FromForm(Name = "student_id")] string studentId,
    [FromForm(Name = "assignment_id")] string assignmentId,
    [FromForm] IFormFile? file,
    StoreDbContext db,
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

    var originalFilename = Path.GetFileName(
     file.FileName.Replace('\\', '/'));

    if (string.IsNullOrWhiteSpace(originalFilename))
    {
        return Results.BadRequest(new
        {
            error = "File name is required."
        });
    }

    var extension = Path.GetExtension(originalFilename);

    if (!string.Equals(
        extension,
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
        return Results.BadRequest(new
        {
            error = "File size exceeds the 10MB limit."
        });
    }

    string? storedPath = null;

    try
    {
        var artifactsDirectory = Path.Combine("/data", "artifacts");
        Directory.CreateDirectory(artifactsDirectory);

        var fileId = Guid.NewGuid();
        storedPath = Path.Combine(artifactsDirectory, $"{fileId}.zip");

        await using (var stream = new FileStream(
            storedPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            options: FileOptions.Asynchronous))
        {
            await file.CopyToAsync(stream, cancellationToken);
        }

        var artifact = new Artifact
        {
            Id = fileId,
            OriginalFilename = originalFilename,
            StoredPath = storedPath,
            ContentType = "application/zip",
            SizeBytes = file.Length
        };

        var submission = new Submission
        {
            StudentId = studentId,
            AssignmentId = assignmentId,
            ArtifactId = artifact.Id
        };

        db.Artifacts.Add(artifact);
        db.Submissions.Add(submission);
        await db.SaveChangesAsync(cancellationToken);

        var responseDto = new SubmissionUploadResponse(
            submission.Id,
            artifact.Id,
            "File successfully saved.");

        return Results.Created(
            $"/submissions/{submission.Id}",
        responseDto);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        TryDeleteFile(storedPath, logger);
        throw;
    }
    catch (Exception ex)
        when (FindNpgsqlException(ex) is not null)
    {
        TryDeleteFile(storedPath, logger);
        return CreateDatabaseError(ex, logger, "saving submission");
    }
    catch (DbUpdateException ex)
    {
        TryDeleteFile(storedPath, logger);

        logger.LogError(ex, "Database update failed");

        return Results.Problem(
            title: "Database update failed",
            detail: "Could not save the submission.",
            statusCode: 500);
    }
    catch (UnauthorizedAccessException ex)
    {
        TryDeleteFile(storedPath, logger);

        logger.LogError(ex, "Access denied while saving submission file");

        return Results.Problem(
            title: "File storage error",
            detail: "The server could not access the file storage directory.",
            statusCode: 500);
    }
    catch (IOException ex)
    {
        TryDeleteFile(storedPath, logger);

        logger.LogError(ex, "File system error while saving submission");

        return Results.Problem(
            title: "File storage error",
            detail: "Could not save the uploaded file.",
            statusCode: 500);
    }
    catch (Exception ex)
    {
        TryDeleteFile(storedPath, logger);

        logger.LogError(ex, "Unexpected error while saving submission");

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while processing the submission.",
            statusCode: 500);
    }
})
.WithName("UploadSubmission")
.DisableAntiforgery();

app.MapGet("/artifacts/{id:guid}/download", async (
    Guid id,
    StoreDbContext db,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var artifact = await db.Artifacts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

        if (artifact is null)
        {
            return Results.NotFound(new
            {
                error = "Artifact not found in database."
            });
        }

        if (!File.Exists(artifact.StoredPath))
        {
            return Results.NotFound(new
            {
                error = "File is missing on the server disk."
            });
        }

        return Results.File(
            artifact.StoredPath,
            contentType: artifact.ContentType,
            fileDownloadName: artifact.OriginalFilename);
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
        when (FindNpgsqlException(ex) is not null)
    {
        return CreateDatabaseError(ex, logger, "loading artifact metadata");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unexpected error while downloading artifact");

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while retrieving the artifact.",
            statusCode: 500);
    }
})
.WithName("DownloadArtifact");

app.MapGet("/submissions/{id:guid}", async (
    Guid id,
    StoreDbContext db,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var submission = await db.Submissions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (submission is null)
        {
            return Results.NotFound(new
            {
                error = "Submission not found."
            });
        }

        var responseDto = new SubmissionInfoResponse(
            submission.Id,
            submission.AssignmentId,
            submission.ArtifactId,
            submission.StudentId);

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
            ex, logger, "loading submission");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unexpected error while loading submission");

        return Results.Problem(
            title: "Internal Server Error",
            detail: "An unexpected error occurred while retrieving the submission.",
            statusCode: 500);
    }
})
.WithName("GetSubmission");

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

static bool IsTransientDatabaseError(Exception exception)
{
    return FindNpgsqlException(exception)?.IsTransient == true;
}

static IResult CreateDatabaseError(
    Exception exception,
    ILogger logger,
    string operation)
{
    logger.LogError(exception, "Database error while {Operation}", operation);

    if (IsTransientDatabaseError(exception))
    {
        return Results.Problem(
            title: "Database unavailable",
            detail: "The storage database is temporarily unavailable. Please try again later.",
            statusCode: 503);
    }

    return Results.Problem(
        title: "Database operation failed",
        detail: "The storage database could not complete the requested operation.",
        statusCode: 500);
}

static void TryDeleteFile(string? path, ILogger logger)
{
    if (string.IsNullOrWhiteSpace(path))
    {
        return;
    }

    try
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Could not remove incomplete artifact file {StoredPath}", path);
    }
}