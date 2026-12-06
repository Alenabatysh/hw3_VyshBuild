using System.Text.Json.Serialization;

namespace AnalyzeService.DTOs;

public record ReportRequest(
    [property: JsonPropertyName("submissionId")]
    Guid SubmissionId,

    [property: JsonPropertyName("assignmentId")]
    string AssignmentId,

    [property: JsonPropertyName("artifactId")]
    Guid ArtifactId
);