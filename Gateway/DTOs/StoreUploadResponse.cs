using System.Text.Json.Serialization;

namespace Gateway.DTOs;

public sealed record StoreUploadResponse(
    [property: JsonPropertyName("submission_id")]
    Guid SubmissionId,

    [property: JsonPropertyName("artifact_id")]
    Guid ArtifactId,

    [property: JsonPropertyName("message")]
    string Message
);