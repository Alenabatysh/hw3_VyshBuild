using System.Text.Json.Serialization;

namespace Gateway.DTOs;

public sealed record ReportResponse(
    [property: JsonPropertyName("id")]
    Guid Id,

    [property: JsonPropertyName("submissionId")]
    Guid SubmissionId,

    [property: JsonPropertyName("assignmentId")]
    string AssignmentId,

    [property: JsonPropertyName("success")]
    bool Success,

    [property: JsonPropertyName("status")]
    string Status,

    [property: JsonPropertyName("details")]
    List<string> Details,

    [property: JsonPropertyName("createdAt")]
    DateTime CreatedAt
);