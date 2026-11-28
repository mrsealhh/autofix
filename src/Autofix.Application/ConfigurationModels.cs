using Autofix.Domain;

namespace Autofix.Application;

public sealed class AutofixConfig
{
    public int Version { get; set; } = 3;
    public ProjectConfig Project { get; set; } = new();
    public ScmConfig Scm { get; set; } = new();
    public ExecutionConfig Execution { get; set; } = new();
    public PublishConfig Publish { get; set; } = new();
    public DeliveryConfig Delivery { get; set; } = new();
    public ServerConfig Server { get; set; } = new();
    public AgentConfig Agents { get; set; } = new();
    public List<RepoConfig> Repos { get; set; } = new();
}

public sealed class ProjectConfig
{
    public string Key { get; set; } = "DEMO";
    public string Name { get; set; } = "Demo Project";
    public List<string> Owners { get; set; } = new();
    public List<MemberConfig> Members { get; set; } = new();
    public TrackerConfig Tracker { get; set; } = new();
}

public sealed class MemberConfig
{
    public string User { get; set; } = string.Empty;
    public string Role { get; set; } = "developer";
}

public sealed class TrackerConfig
{
    public string Kind { get; set; } = "gitlab";
    public string Project { get; set; } = string.Empty;
    public bool Enable { get; set; }
}

public sealed class RepoConfig
{
    public string Id { get; set; } = "repo";
    public string Role { get; set; } = "backend";
    public string Stack { get; set; } = "dotnet";
    public List<string> Platform { get; set; } = new() { "windows", "linux" };
    public string Path { get; set; } = string.Empty;
    public string Remote { get; set; } = "origin";
    public string DefaultBranch { get; set; } = "main";
    public string? ScmProject { get; set; }
    public List<string> Requires { get; set; } = new();
    public Dictionary<string, List<string>> Bootstrap { get; set; } = new();
    public Dictionary<string, VerifyCommands> Verify { get; set; } = new();
    public List<ModuleConfig> Modules { get; set; } = new();
    public string? PublishPipelineId { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class VerifyCommands
{
    public string? Build { get; set; }
    public string? Test { get; set; }
    public string? Lint { get; set; }
    public string? Security { get; set; }
}

public sealed class ModuleConfig
{
    public string Name { get; set; } = string.Empty;
    public List<string> Paths { get; set; } = new();
    public List<string> Owners { get; set; } = new();
    public List<string> Keywords { get; set; } = new();
    public VerifyCommands? Verify { get; set; }
    public string? Publish { get; set; }
}

public sealed class ScmConfig
{
    public string Default { get; set; } = "gitlab";
    public Dictionary<string, ScmProviderConfig> Providers { get; set; } = new();
}

public sealed class ScmProviderConfig
{
    public string BaseUrl { get; set; } = "https://gitlab.com";
    public string Api { get; set; } = "v4";
    public string BotUser { get; set; } = "autofix-bot";
    public string Group { get; set; } = string.Empty;
    public string? TokenRef { get; set; }
    public Dictionary<string, string> Tokens { get; set; } = new();
    public string? WebhookSecretRef { get; set; }
    public string Mode { get; set; } = "bot";
}

public sealed class ExecutionConfig
{
    public string Mode { get; set; } = "owner";
    public bool AutoAccept { get; set; }
    public int OfferTtlMinutes { get; set; } = 30;
    public int MaxConcurrentPerUser { get; set; } = 1;
    public int MaxRunMinutes { get; set; } = 120;
    public FallbackConfig Fallback { get; set; } = new();
}

public sealed class FallbackConfig
{
    public int AfterMinutes { get; set; }
    public string To { get; set; } = "none";
}

public sealed class PublishConfig
{
    public string Mode { get; set; } = "assisted";
    public int OrderTtlHours { get; set; } = 24;
    public string DefaultSkill { get; set; } = "publish-noop";
    public ApprovalConfig Approval { get; set; } = new();
}

public sealed class ApprovalConfig
{
    public string Default { get; set; } = "owner";
    public Dictionary<string, string> Overrides { get; set; } = new();
}

public sealed class DeliveryConfig
{
    public MergePolicyConfig Merge { get; set; } = new();
    public PublishPolicyConfig Publish { get; set; } = new();
}

public sealed class MergePolicyConfig
{
    public string Mode { get; set; } = "auto_with_restrictions";
    public List<string> RequireChecks { get; set; } = new() { "build", "unit", "lint" };
    public List<string> HardBlock { get; set; } = new() { "protectedPath", "migration", "breakingApi", "secretChange", "dependencyChange" };
    public List<string> ProtectedPaths { get; set; } = new() { "**/appsettings*.json", "**/Migrations/**", "**/*.csproj", "**/*.sln" };
    public LimitsConfig Limits { get; set; } = new();
    public string MergeQueue { get; set; } = "per_repo";
    public bool Precheck { get; set; }
    public bool RevalidateAfterRebase { get; set; } = true;
}

public sealed class LimitsConfig
{
    public int MaxDiffLines { get; set; } = 800;
    public int MaxFiles { get; set; } = 40;
}

public sealed class PublishPolicyConfig
{
    public string Mode { get; set; } = "auto_after_merge";
    public List<string> Require { get; set; } = new() { "merged", "reviewVerdictAvailable", "healthCheckDefined" };
    public ApprovalConfig Approval { get; set; } = new();
    public string BatchWindow { get; set; } = "0";
}

public sealed class ServerConfig
{
    public string DatabaseProvider { get; set; } = "sqlite";
    public string ConnectionString { get; set; } = "Data Source=autofix.db";
    public string ApiToken { get; set; } = string.Empty;
    public string DataDirectory { get; set; } = "data";
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public string ExecutionMode { get; set; } = "local";
    public string NotificationWebhookUrl { get; set; } = string.Empty;
    public string SkillsDirectory { get; set; } = "skills";
    public string ReleaseKeyFile { get; set; } = "release-ed25519.key";
    public List<ApiUserConfig> Users { get; set; } = new();
    public AuthConfig Auth { get; set; } = new();
}

public sealed class AuthConfig
{
    public string Mode { get; set; } = "token"; // token | oidc
    public string Authority { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public bool RequireHttpsMetadata { get; set; } = true;
    public string RoleClaimType { get; set; } = "roles";
    public string NameClaimType { get; set; } = "name";
}

public sealed class ApiUserConfig
{
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Role { get; set; } = "Developer";
    public string? TokenRef { get; set; }
    public string? Token { get; set; }
}

public sealed record AutofixUser(string Name, string Email, string Role);

public sealed class AgentConfig
{
    public bool UseFake { get; set; } = true;
    public string DefaultAgent { get; set; } = "fake";
    public string DefaultModel { get; set; } = string.Empty;
    public int TimeoutMinutes { get; set; } = 45;
    public int MaxAttempts { get; set; } = 2;
    public int RetryBaseDelaySeconds { get; set; } = 30;
    public int RetryMaxDelaySeconds { get; set; } = 1800;
}

public sealed class CreateRequirementRequest
{
    public string? ProjectKey { get; set; }
    public string? Module { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? Acceptance { get; set; }
    public int Priority { get; set; } = 3;
    public string Reporter { get; set; } = "anonymous";
    public RequirementSource Source { get; set; } = RequirementSource.Inbox;
    public string? ExternalId { get; set; }
}

public sealed class CreateOfferRequest
{
    public Guid RunnerId { get; set; }
    public Guid? UserId { get; set; }
    public int? TtlMinutes { get; set; }
}

public sealed class RegisterRunnerRequest
{
    public string Name { get; set; } = string.Empty;
    public RunnerKind Kind { get; set; } = RunnerKind.Personal;
    public Guid? OwnerUserId { get; set; }
    public string OwnerName { get; set; } = string.Empty;
    public string Platform { get; set; } = "windows";
    public Dictionary<string, string> Labels { get; set; } = new();
    public string WorkspaceRoot { get; set; } = string.Empty;
    public int MaxSlots { get; set; } = 1;
    public bool AllowPublish { get; set; }
    public bool AutoAccept { get; set; }
    public string Version { get; set; } = "0.1.0";
}

public sealed class RunnerHeartbeatRequest
{
    public RunnerStatus Status { get; set; } = RunnerStatus.Online;
    public string? Version { get; set; }
}

public sealed class ReportEventRequest
{
    public long Seq { get; set; }
    public string Type { get; set; } = "text";
    public string PayloadJson { get; set; } = "{}";
}

public sealed class ReportRunResultRequest
{
    public RunStatus Status { get; set; } = RunStatus.Succeeded;
    public int? ExitCode { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string ResultJson { get; set; } = "{}";
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public decimal CostUsd { get; set; }
}

public sealed record RoutingResult(Guid ProjectId, Guid? ModuleId, double Confidence, string Reason);

public sealed class TaskView
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Acceptance { get; set; } = string.Empty;
    public TaskLifecycleStatus Status { get; set; }
    public int Priority { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public Guid ProjectId { get; set; }
    public string ProjectKey { get; set; } = string.Empty;
    public Guid? ModuleId { get; set; }
    public string? ModuleName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<TaskRepoView> Repos { get; set; } = new();
    public List<OfferView> Offers { get; set; } = new();
    public List<RunView> Runs { get; set; } = new();
    public List<NotificationView> Notifications { get; set; } = new();
}

public sealed class TaskRepoView
{
    public Guid Id { get; set; }
    public Guid RepoId { get; set; }
    public string RepoName { get; set; } = string.Empty;
    public string RepoRole { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string? WorktreePath { get; set; }
    public TaskRepoStatus Status { get; set; }
    public string? CommitSha { get; set; }
    public string? PullRequestUrl { get; set; }
    public bool HasDiff { get; set; }
}

public sealed class OfferView
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public string TaskTitle { get; set; } = string.Empty;
    public Guid RunnerId { get; set; }
    public string RunnerName { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public JobOfferStatus Status { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public string? DeclineReason { get; set; }
}

public sealed class RunnerView
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public RunnerKind Kind { get; set; }
    public string OwnerName { get; set; } = string.Empty;
    public string Platform { get; set; } = "windows";
    public RunnerStatus Status { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public string WorkspaceRoot { get; set; } = string.Empty;
    public int MaxSlots { get; set; }
    public bool AllowPublish { get; set; }
    public bool AutoAccept { get; set; }
    public bool Paused { get; set; }
}

public sealed class RunView
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public Guid RunnerId { get; set; }
    public RunStatus Status { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int? ExitCode { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public List<AgentEventView> Events { get; set; } = new();
    public List<VerificationView> Verifications { get; set; } = new();
}

public sealed class AgentEventView
{
    public Guid RunId { get; set; }
    public long Seq { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class VerificationView
{
    public Guid Id { get; set; }
    public VerificationKind Kind { get; set; }
    public string Command { get; set; } = string.Empty;
    public VerificationStatus Status { get; set; }
    public int? ExitCode { get; set; }
    public string? LogRef { get; set; }
}

public sealed class NotificationView
{
    public Guid Id { get; set; }
    public string Event { get; set; } = string.Empty;
    public Guid? TargetUserId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; }
    public NotificationStatus Status { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProjectView
{
    public Guid Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<RepoView> Repos { get; set; } = new();
}

public sealed class RepoView
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Stack { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string DefaultBranch { get; set; } = string.Empty;
    public List<ModuleView> Modules { get; set; } = new();
}

public sealed class ModuleView
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<string> Paths { get; set; } = new();
    public List<string> Owners { get; set; } = new();
}
