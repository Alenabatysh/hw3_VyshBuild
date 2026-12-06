using System.Text.Json.Serialization;

namespace StoreService.DTOs;

public sealed record SubmissionInfoResponse(
    [property: JsonPropertyName("submissionId")] Guid SubmissionId,
    [property: JsonPropertyName("assignmentId")] string AssignmentId,
    [property: JsonPropertyName("artifactId")] Guid ArtifactId,
    [property: JsonPropertyName("studentId")] string StudentId);