using System.Text.Json.Serialization;

namespace AnalyzeService.DTOs;

public record AssignmentReportsResponse(
    [property: JsonPropertyName("assignmentId")]
    string AssignmentId,

    [property: JsonPropertyName("total")]
    int Total,

    [property: JsonPropertyName("successful")]
    int Successful,

    [property: JsonPropertyName("failed")]
    int Failed,

    [property: JsonPropertyName("reports")]
    List<ReportResponse> Reports
);