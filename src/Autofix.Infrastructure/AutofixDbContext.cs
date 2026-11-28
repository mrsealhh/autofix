using Autofix.Application;
using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Autofix.Infrastructure;

public sealed class AutofixDbContext : DbContext, IAutofixDbContext
{
    private readonly IEventPublisher? _events;

    public AutofixDbContext(DbContextOptions<AutofixDbContext> options, IEventPublisher? events = null) : base(options)
    {
        _events = events;
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Repo> Repos => Set<Repo>();
    public DbSet<Module> Modules => Set<Module>();
    public DbSet<Requirement> Requirements => Set<Requirement>();
    public DbSet<WorkTask> Tasks => Set<WorkTask>();
    public DbSet<TaskRepo> TaskRepos => Set<TaskRepo>();
    public DbSet<JobOffer> JobOffers => Set<JobOffer>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<AgentEvent> AgentEvents => Set<AgentEvent>();
    public DbSet<Verification> Verifications => Set<Verification>();
    public DbSet<ChangeSet> ChangeSets => Set<ChangeSet>();
    public DbSet<PullRequest> PullRequests => Set<PullRequest>();
    public DbSet<Runner> Runners => Set<Runner>();
    public DbSet<AgentProfile> AgentProfiles => Set<AgentProfile>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Release> Releases => Set<Release>();
    public DbSet<PublishOrder> PublishOrders => Set<PublishOrder>();
    public DbSet<ScheduledRelease> ScheduledReleases => Set<ScheduledRelease>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var changed = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity.GetType().Name)
            .Where(name => name is "WorkTask" or "Run" or "JobOffer" or "Notification"
                or "Release" or "PublishOrder" or "ScheduledRelease")
            .Distinct()
            .ToList();

        var result = await base.SaveChangesAsync(cancellationToken);
        if (_events is not null)
        {
            foreach (var type in changed)
            {
                _events.Publish("entity.changed", new { entity = type, at = DateTimeOffset.UtcNow });
            }
        }

        return result;
    }

    public override int SaveChanges()
    {
        var changed = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity.GetType().Name)
            .Where(name => name is "WorkTask" or "Run" or "JobOffer" or "Notification"
                or "Release" or "PublishOrder" or "ScheduledRelease")
            .Distinct()
            .ToList();

        var result = base.SaveChanges();
        if (_events is not null)
        {
            foreach (var type in changed)
            {
                _events.Publish("entity.changed", new { entity = type, at = DateTimeOffset.UtcNow });
            }
        }

        return result;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // SQLite cannot ORDER BY or compare DateTimeOffset. Store it as Unix
        // milliseconds so ordering/comparison work; PostgreSQL keeps timestamptz.
        if (Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(new ValueConverter<DateTimeOffset?, long?>(
                            value => value.HasValue ? value.Value.ToUnixTimeMilliseconds() : null,
                            value => value.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value) : null));
                    }
                }
            }
        }

        modelBuilder.Entity<Project>().HasIndex(p => p.Key).IsUnique();
        modelBuilder.Entity<Repo>().HasIndex(r => new { r.ProjectId, r.ConfigId });
        modelBuilder.Entity<Module>().HasIndex(m => new { m.RepoId, m.ConfigId });
        modelBuilder.Entity<WorkTask>().HasIndex(t => t.Status);
        modelBuilder.Entity<TaskRepo>().HasIndex(t => new { t.TaskId, t.RepoId }).IsUnique();
        modelBuilder.Entity<JobOffer>().HasIndex(o => new { o.Status, o.ExpiresAt });
        modelBuilder.Entity<JobOffer>().HasIndex(o => o.TaskId);
        modelBuilder.Entity<AgentEvent>().HasIndex(e => new { e.RunId, e.Seq }).IsUnique();
        modelBuilder.Entity<Verification>().HasIndex(v => v.RunId);
        modelBuilder.Entity<ChangeSet>().HasIndex(c => c.TaskRepoId);
        modelBuilder.Entity<PullRequest>().HasIndex(p => new { p.Provider, p.Number });
        modelBuilder.Entity<PullRequest>().HasIndex(p => p.TaskRepoId);
        modelBuilder.Entity<Run>().HasIndex(r => new { r.TaskId, r.StartedAt });
        modelBuilder.Entity<Run>().HasIndex(r => new { r.Status, r.StartedAt });
        modelBuilder.Entity<Runner>().HasIndex(r => r.Name).IsUnique();
        modelBuilder.Entity<User>().HasIndex(u => u.Name).IsUnique();
        modelBuilder.Entity<ProjectMember>().HasIndex(m => new { m.ProjectId, m.UserId }).IsUnique();
        modelBuilder.Entity<Notification>().HasIndex(n => n.Status);
        modelBuilder.Entity<AuditEvent>().HasIndex(a => a.CreatedAt);
        modelBuilder.Entity<Release>().HasIndex(r => new { r.ProjectId, r.Env });
        modelBuilder.Entity<ScheduledRelease>().HasIndex(r => new { r.ProjectId, r.Env, r.Status });
        modelBuilder.Entity<ScheduledRelease>().HasIndex(r => r.DueAt);

        modelBuilder.Entity<Project>()
            .HasMany(p => p.Repos)
            .WithOne(r => r.Project)
            .HasForeignKey(r => r.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Repo>()
            .HasMany(r => r.Modules)
            .WithOne(m => m.Repo)
            .HasForeignKey(m => m.RepoId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<WorkTask>()
            .HasOne(t => t.Project)
            .WithMany()
            .HasForeignKey(t => t.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<WorkTask>()
            .HasOne(t => t.Requirement)
            .WithMany(r => r.Tasks)
            .HasForeignKey(t => t.RequirementId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<TaskRepo>()
            .HasOne(t => t.Task)
            .WithMany(t => t.TaskRepos)
            .HasForeignKey(t => t.TaskId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TaskRepo>()
            .HasOne(t => t.Repo)
            .WithMany()
            .HasForeignKey(t => t.RepoId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<JobOffer>()
            .HasOne(o => o.Task)
            .WithMany(t => t.Offers)
            .HasForeignKey(o => o.TaskId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Run>()
            .HasOne(r => r.Task)
            .WithMany(t => t.Runs)
            .HasForeignKey(r => r.TaskId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<AgentEvent>()
            .HasOne<Run>()
            .WithMany(r => r.Events)
            .HasForeignKey(e => e.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Verification>()
            .HasOne<Run>()
            .WithMany(r => r.Verifications)
            .HasForeignKey(v => v.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<PullRequest>()
            .HasOne<TaskRepo>()
            .WithMany()
            .HasForeignKey(p => p.TaskRepoId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ChangeSet>()
            .HasOne<TaskRepo>()
            .WithMany()
            .HasForeignKey(c => c.TaskRepoId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AutofixDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AutofixDbContext>
{
    public AutofixDbContext CreateDbContext(string[] args)
    {
        var provider = Environment.GetEnvironmentVariable("AUTOFIX_DESIGN_PROVIDER") ?? "sqlite";
        var builder = new DbContextOptionsBuilder<AutofixDbContext>();
        if (string.Equals(provider, "postgres", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(provider, "postgresql", StringComparison.OrdinalIgnoreCase))
        {
            var connection = Environment.GetEnvironmentVariable("AUTOFIX_DESIGN_CONNECTION")
                ?? "Host=localhost;Port=5432;Database=autofix;Username=autofix;Password=autofix";
            builder.UseNpgsql(connection);
        }
        else
        {
            builder.UseSqlite(Environment.GetEnvironmentVariable("AUTOFIX_DESIGN_CONNECTION") ?? "Data Source=autofix-design.db");
        }

        return new AutofixDbContext(builder.Options);
    }
}
