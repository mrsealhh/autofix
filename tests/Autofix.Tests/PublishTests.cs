using Autofix.Application;
using Autofix.Infrastructure;
using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class PublishTests
{
    [Fact]
    public void Ed25519_signs_and_verifies_payload()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "autofix-key-" + Guid.NewGuid().ToString("N"));
        try
        {
            var signer = new Ed25519ReleaseSigner(new AutofixConfig
            {
                Server = new ServerConfig { DataDirectory = dataDir }
            });

            var signature = signer.Sign("""{"order":"1"}""");
            Assert.True(signer.Verify("""{"order":"1"}""", signature, signer.PublicKeyBase64));
            Assert.False(signer.Verify("""{"order":"2"}""", signature, signer.PublicKeyBase64));
            Assert.Equal(8, signer.KeyId.Length);
        }
        finally
        {
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public void Skill_catalog_loads_manifest_and_computes_hash()
    {
        var root = Path.Combine(Path.GetTempPath(), "autofix-skills-" + Guid.NewGuid().ToString("N"));
        var skillDir = Path.Combine(root, "publish-test");
        Directory.CreateDirectory(Path.Combine(skillDir, "scripts"));
        File.WriteAllText(Path.Combine(skillDir, "skill.yaml"), """
        id: publish-test
        version: 1.2.3
        kind: pipeline
        platforms: [windows, linux]
        steps:
          - id: marker
            run: scripts/publish.sh
            timeoutMinutes: 3
            args: ["--env", "{env}"]
        postconditions:
          - url: http://localhost:5080/healthz
            expectStatus: 200
        """);
        File.WriteAllText(Path.Combine(skillDir, "scripts", "publish.sh"), "echo ok\n");

        try
        {
            var catalog = new SkillCatalog(new AutofixConfig
            {
                Server = new ServerConfig { SkillsDirectory = root }
            }, NullLogger<SkillCatalog>.Instance);

            var skill = catalog.Get("publish-test");
            Assert.NotNull(skill);
            Assert.Equal("1.2.3", skill!.Version);
            Assert.Single(skill.Steps);
            Assert.Equal(64, skill.Hash.Length);
            Assert.Single(catalog.List());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Merge_policy_blocks_protected_paths()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<AutofixDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var task = new WorkTask { ProjectId = project.Id, Title = "change", Status = TaskLifecycleStatus.Review };
        var repo = new Repo { ProjectId = project.Id, ConfigId = "backend", Path = "C:/tmp/ho", DefaultBranch = "main" };
        var taskRepo = new TaskRepo { TaskId = task.Id, RepoId = repo.Id, Branch = "autofix/1" };
        db.AddRange(project, repo, task, taskRepo);
        await db.SaveChangesAsync();

        db.ChangeSets.Add(new ChangeSet
        {
            RunId = Guid.NewGuid(),
            TaskRepoId = taskRepo.Id,
            CommitSha = "abc",
            FilesJson = "[\"src/appsettings.json\"]",
            DiffStat = "src/appsettings.json | 10 +-"
        });
        await db.SaveChangesAsync();

        var service = new MergePolicyService(
            db,
            new AutofixConfig(),
            new SystemClock(),
            NullLogger<MergePolicyService>.Instance);

        var decision = await service.EvaluateAsync(task.Id);
        Assert.False(decision.Allowed);
        Assert.Contains(decision.Blockers, b => b.Contains("protected path"));
    }

    [Fact]
    public async Task Merge_policy_allows_small_change_with_verification()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<AutofixDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var project = new Project { Key = "HO", Name = "HO" };
        var task = new WorkTask { ProjectId = project.Id, Title = "change", Status = TaskLifecycleStatus.Review };
        var repo = new Repo { ProjectId = project.Id, ConfigId = "backend", Path = "C:/tmp/ho", DefaultBranch = "main" };
        var taskRepo = new TaskRepo { TaskId = task.Id, RepoId = repo.Id, Branch = "autofix/1" };
        var run = new Run { TaskId = task.Id, RunnerId = Guid.NewGuid(), Status = RunStatus.Succeeded };
        db.AddRange(project, repo, task, taskRepo, run);
        await db.SaveChangesAsync();

        db.ChangeSets.Add(new ChangeSet
        {
            RunId = run.Id,
            TaskRepoId = taskRepo.Id,
            CommitSha = "abc",
            FilesJson = "[\"src/OrderService.cs\"]",
            DiffStat = "src/OrderService.cs | 12 +-"
        });
        db.Verifications.Add(new Verification
        {
            RunId = run.Id,
            Kind = VerificationKind.Test,
            Command = "dotnet test",
            Status = VerificationStatus.Passed
        });
        await db.SaveChangesAsync();

        var service = new MergePolicyService(
            db,
            new AutofixConfig(),
            new SystemClock(),
            NullLogger<MergePolicyService>.Instance);

        var decision = await service.EvaluateAsync(task.Id);
        Assert.True(decision.Allowed);
        Assert.Equal(0, decision.Score);
    }
}
