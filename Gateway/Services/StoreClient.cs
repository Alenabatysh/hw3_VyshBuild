using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gateway.DTOs;

namespace Gateway.Services;

public sealed class StoreClient
{
    private readonly HttpClient _httpClient;

    public StoreClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<StoreUploadResponse> UploadSubmissionAsync(
        string studentId,
        string assignmentId,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        using var form = new MultipartFormDataContent();

        form.Add(
            new StringContent(studentId),
            "student_id");

        form.Add(
            new StringContent(assignmentId),
            "assignment_id");

        var fileContent = new StreamContent(file.OpenReadStream());

        fileContent.Headers.ContentType =
            new MediaTypeHeaderValue("application/zip");

        var fileName = Path.GetFileName(
            file.FileName.Replace('\\', '/'));

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException(
                "File name is required.",
                nameof(file));
        }

        form.Add(fileContent, "file", fileName);

        using var response = await _httpClient.PostAsync(
            "submissions",
            form,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content
                .ReadAsStringAsync(cancellationToken);

            throw new HttpRequestException(
                $"Store Service returned HTTP {(int)response.StatusCode}. " +
                $"Response: {errorBody}",
                null,
                response.StatusCode);
        }

        StoreUploadResponse? result;

        try
        {
            result = await response.Content
                .ReadFromJsonAsync<StoreUploadResponse>(
                    cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                "Store Service returned invalid JSON.",
                ex);
        }

        if (result is null ||
            result.SubmissionId == Guid.Empty ||
            result.ArtifactId == Guid.Empty)
        {
            throw new InvalidDataException(
                "Store Service returned incomplete submission data.");
        }

        return result;
    }
}
