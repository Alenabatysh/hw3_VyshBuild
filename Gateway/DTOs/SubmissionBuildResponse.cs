using System.Text.Json.Serialization;

namespace Gateway.DTOs;

public sealed record SubmissionBuildResponse(
    [property: JsonPropertyName("submissionId")]
    Guid SubmissionId,

    [property: JsonPropertyName("artifactId")]
    Guid ArtifactId,

    [property: JsonPropertyName("report")]
    ReportResponse Report
);