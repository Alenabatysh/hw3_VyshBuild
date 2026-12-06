using System.Text.Json.Serialization;

namespace Gateway.DTOs;

public sealed record AnalyzeReportRequest(
    [property: JsonPropertyName("submissionId")]
    Guid SubmissionId,

    [property: JsonPropertyName("assignmentId")]
    string AssignmentId,

    [property: JsonPropertyName("artifactId")]
    Guid ArtifactId
);