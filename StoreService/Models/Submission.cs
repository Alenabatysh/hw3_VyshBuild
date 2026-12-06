namespace StoreService.Models;

public class Submission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string StudentId { get; set; } = string.Empty;
    public string AssignmentId { get; set; } = string.Empty;
    public Guid ArtifactId { get; set; }
    public Artifact? Artifact { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}