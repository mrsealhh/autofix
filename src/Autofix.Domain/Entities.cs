namespace Autofix.Domain;

public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public ProjectRole Role { get; set; } = ProjectRole.Developer;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Project
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string OwnersJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<Repo> Repos { get; set; } = new();
    public List<Module> Modules { get; set; } = new();
}

public sealed class ProjectMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public ProjectRole Role { get; set; } = ProjectRole.Developer;
}

public sealed class Repo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string ConfigId { get; set; } = string.Empty;
    public RepoRole Role { get; set; } = RepoRole.Other;
    public string Stack { get; set; } = string.Empty;
    public string PlatformJson { get; set; } = "[]";
    public string Path { get; set; } = string.Empty;
    public string Remote { get; set; } = "origin";
    public string DefaultBranch { get; set; } = "main";
    public string? ScmProject { get; set; }
    public string RequiresJson { get; set; } = "[]";
    public string BootstrapJson { get; set; } = "{}";
    public string VerifyJson { get; set; } = "{}";
    public string? PublishPipelineId { get; set; }
    public bool Enabled { get; set; } = true;

    public Project? Project { get; set; }
    public List<Module> Modules { get; set; } = new();
}

public sealed class Module
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid RepoId { get; set; }
    public string ConfigId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PathGlobsJson { get; set; } = "[]";
    public string OwnersJson { get; set; } = "[]";
    public string KeywordsJson { get; set; } = "[]";
    public string VerifyJson { get; set; } = "{}";
    public string? PublishPipelineId { get; set; }

    public Repo? Repo { get; set; }
}

public sealed class Requirement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ProjectId { get; set; }
    public RequirementSource Source { get; set; } = RequirementSource.Inbox;
    public string? ExternalId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public int Priority { get; set; } = 3;
    public string Reporter { get; set; } = string.Empty;
    public RequirementStatus Status { get; set; } = RequirementStatus.New;
    public string DedupeHash { get; set; } = string.Empty;
    public double RoutingConfidence { get; set; }
    public string RoutingReason { get; set; } = string.Empty;
    public Guid? RoutedProjectId { get; set; }
    public Guid? RoutedModuleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<WorkTask> Tasks { get; set; } = new();
}

public sealed class WorkTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? RequirementId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ModuleId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Acceptance { get; set; } = string.Empty;
    public TaskLifecycleStatus Status { get; set; } = TaskLifecycleStatus.New;
    public int Priority { get; set; } = 3;
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string PolicyJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Requirement? Requirement { get; set; }
    public Project? Project { get; set; }
    public List<TaskRepo> TaskRepos { get; set; } = new();
    public List<JobOffer> Offers { get; set; } = new();
    public List<Run> Runs { get; set; } = new();
}

public sealed class TaskRepo
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskId { get; set; }
    public Guid RepoId { get; set; }
    public Guid? ModuleId { get; set; }
    public string Branch { get; set; } = string.Empty;
    public string? WorktreePath { get; set; }
    public TaskRepoStatus Status { get; set; } = TaskRepoStatus.Pending;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public WorkTask? Task { get; set; }
    public Repo? Repo { get; set; }
    public List<Run> Runs { get; set; } = new();
}

public sealed class JobOffer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskId { get; set; }
    public Guid RunnerId { get; set; }
    public Guid? UserId { get; set; }
    public JobOfferStatus Status { get; set; } = JobOfferStatus.Offered;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(30);
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcceptedAt { get; set; }
    public string? DeclineReason { get; set; }

    public WorkTask? Task { get; set; }
}

public sealed class Run
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskId { get; set; }
    public Guid? TaskRepoId { get; set; }
    public Guid? AgentProfileId { get; set; }
    public Guid RunnerId { get; set; }
    public Guid? OfferId { get; set; }
    public RunKind Kind { get; set; } = RunKind.Work;
    public string? CommitSha { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Pending;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int? ExitCode { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string ResultJson { get; set; } = "{}";
    public string? SessionId { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public decimal CostUsd { get; set; }
    public Guid? AffinityRunnerId { get; set; }

    public WorkTask? Task { get; set; }
    public List<AgentEvent> Events { get; set; } = new();
    public List<Verification> Verifications { get; set; } = new();
}

public sealed class AgentEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public long Seq { get; set; }
    public string Type { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Verification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public Guid? TaskRepoId { get; set; }
    public VerificationKind Kind { get; set; }
    public string Command { get; set; } = string.Empty;
    public VerificationStatus Status { get; set; } = VerificationStatus.Pending;
    public int? ExitCode { get; set; }
    public string? LogRef { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ChangeSet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public Guid TaskRepoId { get; set; }
    public string CommitSha { get; set; } = string.Empty;
    public string FilesJson { get; set; } = "[]";
    public string DiffStat { get; set; } = string.Empty;
    public string DiffText { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PullRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TaskRepoId { get; set; }
    public string Provider { get; set; } = "gitlab";
    public int Number { get; set; }
    public string Url { get; set; } = string.Empty;
    public string State { get; set; } = "opened";
    public string ChecksJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Runner
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public RunnerKind Kind { get; set; } = RunnerKind.Personal;
    public Guid? OwnerUserId { get; set; }
    public string OwnerName { get; set; } = string.Empty;
    public string Platform { get; set; } = "windows";
    public string LabelsJson { get; set; } = "{}";
    public RunnerStatus Status { get; set; } = RunnerStatus.Offline;
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public string Version { get; set; } = "0.1.0";
    public bool AutoAccept { get; set; }
    public bool Paused { get; set; }
    public int MaxSlots { get; set; } = 1;
    public string WorkspaceRoot { get; set; } = string.Empty;
    public bool AllowPublish { get; set; }
    public DateTimeOffset RegisteredAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AgentProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AgentKind Agent { get; set; } = AgentKind.Fake;
    public string Model { get; set; } = string.Empty;
    public string AccountRef { get; set; } = string.Empty;
    public Guid? OwnerUserId { get; set; }
    public decimal BudgetPerTask { get; set; } = 5m;
    public int MaxConcurrent { get; set; } = 1;
}

public sealed class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Event { get; set; } = string.Empty;
    public Guid? TargetUserId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; } = NotificationChannel.InApp;
    public string PayloadJson { get; set; } = "{}";
    public NotificationStatus Status { get; set; } = NotificationStatus.Pending;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAt { get; set; }
}

public sealed class AuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ActorType ActorType { get; set; } = ActorType.System;
    public string Actor { get; set; } = "system";
    public string Action { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string BeforeJson { get; set; } = "{}";
    public string AfterJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Release
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string ManifestJson { get; set; } = "{}";
    public string TaskIdsJson { get; set; } = "[]";
    public ReleaseStatus Status { get; set; } = ReleaseStatus.Prepared;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ScheduledRelease
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string SkillId { get; set; } = string.Empty;
    public string TaskIdsJson { get; set; } = "[]";
    public DateTimeOffset DueAt { get; set; } = DateTimeOffset.UtcNow;
    public ScheduledReleaseStatus Status { get; set; } = ScheduledReleaseStatus.Pending;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? LastError { get; set; }
}

public sealed class PublishOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReleaseId { get; set; }
    public string SkillId { get; set; } = string.Empty;
    public string SkillVersion { get; set; } = string.Empty;
    public string SkillHash { get; set; } = string.Empty;
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string PayloadJson { get; set; } = "{}";
    public string Signature { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(24);
    public PublishOrderStatus Status { get; set; } = PublishOrderStatus.Ready;
    public bool RequiresApproval { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? ExecutedBy { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
    public string? LogRef { get; set; }
}
