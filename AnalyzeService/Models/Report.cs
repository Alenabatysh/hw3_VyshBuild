namespace AnalyzeService.Models;

public class Report
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubmissionId { get; set; }
    public string AssignmentId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string Status { get; set; } = string.Empty;

    public List<string> Details { get; set; } = new();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}