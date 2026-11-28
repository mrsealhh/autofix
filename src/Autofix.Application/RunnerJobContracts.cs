using Autofix.Domain;

namespace Autofix.Application;

public sealed class RunnerJobView
{
    public Guid RunId { get; set; }
    public Guid TaskId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Acceptance { get; set; } = string.Empty;
    public string Mode { get; set; } = "work";
    public string Agent { get; set; } = "fake";
    public string? Model { get; set; }
    public bool UseFake { get; set; }
    public string Platform { get; set; } = "windows";
    public string? SessionId { get; set; }
    public bool Resume { get; set; }
    public int TimeoutMinutes { get; set; } = 45;
    public string Prompt { get; set; } = string.Empty;
    public string ResultSchema { get; set; } = string.Empty;
    public List<RunnerJobRepo> Repos { get; set; } = new();
}

public sealed class RunnerJobRepo
{
    public Guid TaskRepoId { get; set; }
    public string ConfigId { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Remote { get; set; } = "origin";
    public string BaseRef { get; set; } = "main";
    public string Branch { get; set; } = string.Empty;
    public string? WorktreePath { get; set; }
    public string? ScmProject { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public List<string> Bootstrap { get; set; } = new();
    public List<RunnerVerifyCommand> Verify { get; set; } = new();
}

public sealed class RunnerVerifyCommand
{
    public VerificationKind Kind { get; set; }
    public string Command { get; set; } = string.Empty;
}

public sealed class RunnerVerificationResult
{
    public VerificationKind Kind { get; set; }
    public string Command { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public int ExitCode { get; set; }
    public string? Log { get; set; }
}

public sealed class RunnerRepoResult
{
    public Guid TaskRepoId { get; set; }
    public string Branch { get; set; } = string.Empty;
    public string? WorktreePath { get; set; }
    public string? CommitSha { get; set; }
    public string? DiffStat { get; set; }
    public string? DiffText { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public string? SessionId { get; set; }
    public List<string> Files { get; set; } = new();
    public bool Pushed { get; set; }
    public bool Success { get; set; }
    public bool NeedsInput { get; set; }
    public string? QuestionsJson { get; set; }
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public List<RunnerVerificationResult> Verifications { get; set; } = new();
}

public sealed class RunnerJobResultRequest
{
    public bool Success { get; set; }
    public bool NeedsInput { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? Error { get; set; }
    public string? QuestionsJson { get; set; }
    public string? SessionId { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public List<RunnerRepoResult> Repos { get; set; } = new();
}
