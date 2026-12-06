using System.Text.Json.Serialization;

namespace StoreService.DTOs;

public sealed record SubmissionUploadResponse(
    [property: JsonPropertyName("submission_id")] Guid SubmissionId,
    [property: JsonPropertyName("artifact_id")] Guid ArtifactId,
    string Message);