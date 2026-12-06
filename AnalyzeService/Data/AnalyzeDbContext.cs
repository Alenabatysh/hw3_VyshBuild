using AnalyzeService.Models;
using Microsoft.EntityFrameworkCore;

namespace AnalyzeService.Data;

public class AnalyzeDbContext : DbContext
{
    public AnalyzeDbContext(DbContextOptions<AnalyzeDbContext> options) : base(options) { }

    public DbSet<Report> Reports { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Report>()
            .Property(r => r.Details)
            .HasColumnType("jsonb");
    }
}