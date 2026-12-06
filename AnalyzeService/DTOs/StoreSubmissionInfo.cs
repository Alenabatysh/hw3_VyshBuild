using System.Text.Json.Serialization;

namespace AnalyzeService.DTOs;

public sealed record StoreSubmissionInfo(
    [property: JsonPropertyName("submissionId")]
    Guid SubmissionId,

    [property: JsonPropertyName("assignmentId")]
    string AssignmentId,

    [property: JsonPropertyName("artifactId")]
    Guid ArtifactId,

    [property: JsonPropertyName("studentId")]
    string StudentId
);