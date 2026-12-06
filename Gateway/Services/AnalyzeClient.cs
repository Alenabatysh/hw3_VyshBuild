using System.Net.Http.Json;
using System.Text.Json;
using Gateway.DTOs;

namespace Gateway.Services;

public sealed class AnalyzeClient
{
    private readonly HttpClient _httpClient;

    public AnalyzeClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<ReportResponse> AnalyzeSubmissionAsync(
        AnalyzeReportRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            "reports",
            request,
            cancellationToken);

        await EnsureSuccessAsync(
            response,
            "creating report",
            cancellationToken);

        var report = await ReadRequiredJsonAsync<ReportResponse>(
            response,
            "creating report",
            cancellationToken);

        if (report.Id == Guid.Empty ||
            report.SubmissionId != request.SubmissionId ||
            !string.Equals(
                report.AssignmentId,
                request.AssignmentId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Analyze Service returned inconsistent report data.");
        }

        return report;
    }

    public async Task<ReportResponse> GetReportAsync(
        Guid reportId,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            $"reports/{reportId}",
            cancellationToken);

        await EnsureSuccessAsync(
            response,
            "getting report",
            cancellationToken);

        var report = await ReadRequiredJsonAsync<ReportResponse>(
            response,
            "getting report",
            cancellationToken);

        if (report.Id != reportId)
        {
            throw new InvalidDataException(
                "Analyze Service returned a different report.");
        }

        return report;
    }

    public async Task<AssignmentReportsResponse> GetAssignmentReportsAsync(
        string assignmentId,
        CancellationToken cancellationToken)
    {
        var normalizedAssignmentId = assignmentId.Trim();

        var encodedAssignmentId =
            Uri.EscapeDataString(normalizedAssignmentId);

        using var response = await _httpClient.GetAsync(
            $"assignments/{encodedAssignmentId}/reports",
            cancellationToken);

        await EnsureSuccessAsync(
            response,
            "getting assignment reports",
            cancellationToken);

        var result =
            await ReadRequiredJsonAsync<AssignmentReportsResponse>(
                response,
                "getting assignment reports",
                cancellationToken);

        if (!string.Equals(
                result.AssignmentId,
                normalizedAssignmentId,
                StringComparison.Ordinal) ||
            result.Reports is null)
        {
            throw new InvalidDataException(
                "Analyze Service returned inconsistent assignment report data.");
        }

        return result;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var errorBody = await response.Content.ReadAsStringAsync(
            cancellationToken);

        throw new HttpRequestException(
            $"Analyze Service returned HTTP {(int)response.StatusCode} " +
            $"while {operation}. Response: {errorBody}",
            null,
            response.StatusCode);
    }

    private static async Task<T> ReadRequiredJsonAsync<T>(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var result = await response.Content.ReadFromJsonAsync<T>(
                cancellationToken: cancellationToken);

            return result ?? throw new InvalidDataException(
                $"Analyze Service returned an empty response while {operation}.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Analyze Service returned invalid JSON while {operation}.",
                ex);
        }
    }
}
