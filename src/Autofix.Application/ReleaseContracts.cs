namespace Autofix.Application;

public sealed class SkillDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string Kind { get; set; } = "pipeline";
    public List<string> Platforms { get; set; } = new() { "windows", "linux" };
    public List<SkillStep> Steps { get; set; } = new();
    public List<SkillStep> Rollback { get; set; } = new();
    public List<PostCondition> PostConditions { get; set; } = new();
    public string Hash { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
}

public sealed class SkillStep
{
    public string Id { get; set; } = string.Empty;
    public string Run { get; set; } = string.Empty;
    public List<string> Args { get; set; } = new();
    public int TimeoutMinutes { get; set; } = 20;
}

public sealed class PostCondition
{
    public string Url { get; set; } = string.Empty;
    public int ExpectStatus { get; set; } = 200;
    public string? ExpectContains { get; set; }
}

public interface ISkillCatalog
{
    SkillDefinition? Get(string id);
    IReadOnlyList<SkillDefinition> List();
}

public interface IReleaseSigner
{
    string KeyId { get; }
    string PublicKeyBase64 { get; }
    string Sign(string payload);
    bool Verify(string payload, string signature, string publicKeyBase64);
}

public sealed record HealthCheckResult(bool Ok, IReadOnlyList<string> Details);

public interface IHealthChecker
{
    Task<HealthCheckResult> CheckAsync(IEnumerable<PostCondition> conditions, CancellationToken cancellationToken = default);
}

public sealed class PrepareReleaseRequest
{
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string SkillId { get; set; } = "publish-demo";
}

public sealed class PublishOrderView
{
    public Guid OrderId { get; set; }
    public Guid ReleaseId { get; set; }
    public string Project { get; set; } = string.Empty;
    public string Env { get; set; } = "test";
    public string Platform { get; set; } = "windows";
    public string SkillId { get; set; } = string.Empty;
    public string SkillVersion { get; set; } = string.Empty;
    public string SkillHash { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public string Signature { get; set; } = string.Empty;
    public string PublicKeyBase64 { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public Domain.PublishOrderStatus Status { get; set; }
    public bool RequiresApproval { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
}

public sealed class ExecutePublishOrderRequest
{
    public string ExecutedBy { get; set; } = "unknown";
    public bool Success { get; set; }
    public string? LogRef { get; set; }
    public string ResultJson { get; set; } = "{}";
}

public sealed class MergePolicyView
{
    public bool Allowed { get; set; }
    public int Score { get; set; }
    public bool RequiresApproval { get; set; }
    public List<string> Reasons { get; set; } = new();
    public List<string> Blockers { get; set; } = new();
    public int ChangedFiles { get; set; }
    public int DiffLines { get; set; }
}
