using Microsoft.EntityFrameworkCore;
using StoreService.Models;

namespace StoreService.Data;

public class StoreDbContext : DbContext
{
    public StoreDbContext(DbContextOptions<StoreDbContext> options) : base(options) { }

    public DbSet<Artifact> Artifacts { get; set; }
    public DbSet<Submission> Submissions { get; set; }
}