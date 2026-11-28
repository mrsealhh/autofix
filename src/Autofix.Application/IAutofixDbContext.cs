using Autofix.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autofix.Application;

public interface IAutofixDbContext
{
    DbSet<User> Users { get; }
    DbSet<Project> Projects { get; }
    DbSet<ProjectMember> ProjectMembers { get; }
    DbSet<Repo> Repos { get; }
    DbSet<Module> Modules { get; }
    DbSet<Requirement> Requirements { get; }
    DbSet<WorkTask> Tasks { get; }
    DbSet<TaskRepo> TaskRepos { get; }
    DbSet<JobOffer> JobOffers { get; }
    DbSet<Run> Runs { get; }
    DbSet<AgentEvent> AgentEvents { get; }
    DbSet<Verification> Verifications { get; }
    DbSet<ChangeSet> ChangeSets { get; }
    DbSet<PullRequest> PullRequests { get; }
    DbSet<Runner> Runners { get; }
    DbSet<AgentProfile> AgentProfiles { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<AuditEvent> AuditEvents { get; }
    DbSet<Release> Releases { get; }
    DbSet<PublishOrder> PublishOrders { get; }
    DbSet<ScheduledRelease> ScheduledReleases { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
