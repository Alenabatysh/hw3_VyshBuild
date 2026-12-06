namespace StoreService.Models;

public class Artifact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OriginalFilename { get; set; } = string.Empty;
    public string StoredPath { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}