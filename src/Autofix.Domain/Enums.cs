namespace Autofix.Domain;

public enum ProjectRole
{
    Admin = 0,
    Maintainer = 1,
    Developer = 2,
    Viewer = 3
}

public enum RepoRole
{
    Backend = 0,
    Web = 1,
    H5 = 2,
    Mobile = 3,
    Shared = 4,
    Other = 5
}

public enum RequirementSource
{
    Inbox = 0,
    GitLab = 1,
    GitHub = 2,
    Gitee = 3,
    Api = 4,
    Email = 5
}

public enum RequirementStatus
{
    New = 0,
    Triaged = 1,
    Accepted = 2,
    Converted = 3,
    Rejected = 4,
    Duplicate = 5
}

public enum TaskLifecycleStatus
{
    New = 0,
    Triaged = 1,
    Planned = 2,
    Queued = 3,
    Offered = 4,
    Accepted = 5,
    Running = 6,
    NeedsInput = 7,
    Verifying = 8,
    Review = 9,
    Merged = 10,
    PartiallyMerged = 11,
    Deploying = 12,
    Deployed = 13,
    Verified = 14,
    Done = 15,
    Blocked = 16,
    Failed = 17,
    Cancelled = 18
}

public enum TaskRepoStatus
{
    Pending = 0,
    Ready = 1,
    Running = 2,
    Verifying = 3,
    ReadyToMerge = 4,
    Merged = 5,
    Failed = 6,
    Cancelled = 7
}

public enum JobOfferStatus
{
    Offered = 0,
    Accepted = 1,
    Declined = 2,
    Expired = 3,
    Cancelled = 4
}

public enum RunStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    Unknown = 5
}

public enum RunKind
{
    Work = 0,
    MergePrecheck = 1
}

public enum RunnerKind
{
    Personal = 0,
    Shared = 1
}

public enum RunnerStatus
{
    Offline = 0,
    Online = 1,
    Busy = 2,
    Paused = 3
}

public enum AgentKind
{
    Fake = 0,
    OpenCode = 1,
    Claude = 2,
    Codex = 3
}

public enum VerificationKind
{
    Build = 0,
    Test = 1,
    Lint = 2,
    Security = 3,
    AiReview = 4,
    Smoke = 5
}

public enum VerificationStatus
{
    Pending = 0,
    Running = 1,
    Passed = 2,
    Failed = 3,
    Skipped = 4
}

public enum PublishMode
{
    Runner = 0,
    Assisted = 1,
    Manual = 2
}

public enum MergeMode
{
    Auto = 0,
    AutoWithRestrictions = 1,
    Human = 2,
    Disabled = 3
}

public enum NotificationChannel
{
    InApp = 0,
    Webhook = 1,
    Email = 2
}

public enum NotificationStatus
{
    Pending = 0,
    Sent = 1,
    Failed = 2
}

public enum ActorType
{
    System = 0,
    User = 1,
    Agent = 2,
    Runner = 3
}

public enum ReleaseStatus
{
    Prepared = 0,
    OrderReady = 1,
    Executing = 2,
    Executed = 3,
    Verified = 4,
    Failed = 5,
    RolledBack = 6
}

public enum PublishOrderStatus
{
    Ready = 0,
    Executing = 1,
    Executed = 2,
    Failed = 3,
    Expired = 4,
    RolledBack = 5
}

public enum ScheduledReleaseStatus
{
    Pending = 0,
    Preparing = 1,
    Prepared = 2,
    Cancelled = 3,
    Failed = 4
}
