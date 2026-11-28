using Autofix.Application;
using Autofix.Domain;
using Microsoft.EntityFrameworkCore;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Autofix.Infrastructure;

public static class AutofixConfigLoader
{
    public static AutofixConfig Load(string? path = null)
    {
        var resolved = path;
        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = Environment.GetEnvironmentVariable("AUTOFIX_CONFIG");
        }

        var explicitPath = !string.IsNullOrWhiteSpace(resolved);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = Path.Combine(FindRepositoryRoot(), "autofix.yaml");
        }
        else if (!Path.IsPathRooted(resolved))
        {
            var candidate = Path.Combine(FindRepositoryRoot(), resolved);
            if (File.Exists(candidate))
            {
                resolved = candidate;
            }
            else
            {
                var upwards = FindFileUpwards(resolved);
                if (upwards is not null)
                {
                    resolved = upwards;
                }
            }
        }

        if (!File.Exists(resolved))
        {
            if (explicitPath)
            {
                throw new FileNotFoundException(
                    $"Autofix config file was not found: {resolved} " +
                    $"(base={AppContext.BaseDirectory}, cwd={Directory.GetCurrentDirectory()}, root={FindRepositoryRoot()})");
            }

            return CreateDefault();
        }

        var yaml = File.ReadAllText(resolved);
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        var config = deserializer.Deserialize<AutofixConfig>(yaml) ?? CreateDefault();
        Normalize(config);
        ResolveRelativePaths(config, Path.GetDirectoryName(Path.GetFullPath(resolved)) ?? Directory.GetCurrentDirectory());
        return config;
    }

    public static AutofixConfig CreateDefault()
    {
        var cwd = FindRepositoryRoot();
        var config = new AutofixConfig
        {
            Project = new ProjectConfig
            {
                Key = "DEMO",
                Name = "Autofix Demo",
                Owners = new List<string> { "demo-owner" }
            },
            Repos = new List<RepoConfig>
            {
                new()
                {
                    Id = "demo",
                    Role = "backend",
                    Stack = "dotnet",
                    Path = Path.Combine(cwd, "demo-repo"),
                    DefaultBranch = "main",
                    Verify = new Dictionary<string, VerifyCommands>
                    {
                        ["windows"] = new VerifyCommands { Test = "echo verify-ok" },
                        ["linux"] = new VerifyCommands { Test = "echo verify-ok" }
                    }
                }
            },
            Server = new ServerConfig
            {
                DatabaseProvider = "sqlite",
                ConnectionString = $"Data Source={Path.Combine(cwd, "autofix.db")}",
                ExecutionMode = "local",
                PublicBaseUrl = "http://localhost:5080",
                DataDirectory = Path.Combine(cwd, "data"),
                SkillsDirectory = Path.Combine(cwd, "skills")
            },
            Agents = new AgentConfig
            {
                UseFake = true,
                DefaultAgent = "fake",
                TimeoutMinutes = 10
            },
            Publish = new PublishConfig
            {
                Mode = "assisted",
                Approval = new ApprovalConfig { Default = "none" }
            }
        };
        Normalize(config);
        return config;
    }

    public static string FindRepositoryRoot()
    {
        var starts = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };

        // Prefer the solution file. The Server output directory also contains a
        // copied "skills" folder, so "skills" alone is not a reliable marker.
        foreach (var start in starts)
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Autofix.sln")) ||
                    File.Exists(Path.Combine(directory.FullName, "Autofix.slnx")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        foreach (var start in starts)
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "skills")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private static string? FindFileUpwards(string relativePath)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private static void ResolveRelativePaths(AutofixConfig config, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(config.Server.SkillsDirectory) &&
            !Path.IsPathRooted(config.Server.SkillsDirectory))
        {
            config.Server.SkillsDirectory = Path.GetFullPath(Path.Combine(baseDirectory, config.Server.SkillsDirectory));
        }

        if (!string.IsNullOrWhiteSpace(config.Server.DataDirectory) &&
            !Path.IsPathRooted(config.Server.DataDirectory))
        {
            config.Server.DataDirectory = Path.GetFullPath(Path.Combine(baseDirectory, config.Server.DataDirectory));
        }

        foreach (var repo in config.Repos)
        {
            if (!string.IsNullOrWhiteSpace(repo.Path) && !Path.IsPathRooted(repo.Path))
            {
                repo.Path = Path.GetFullPath(Path.Combine(baseDirectory, repo.Path));
            }
        }

        if (config.Server.ConnectionString.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
        {
            var dataSource = config.Server.ConnectionString["Data Source=".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(dataSource) &&
                !dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
                !Path.IsPathRooted(dataSource))
            {
                config.Server.ConnectionString = "Data Source=" + Path.GetFullPath(Path.Combine(baseDirectory, dataSource));
            }
        }
    }

    private static void Normalize(AutofixConfig config)
    {
        config.Project ??= new ProjectConfig();
        config.Scm ??= new ScmConfig();
        config.Execution ??= new ExecutionConfig();
        config.Publish ??= new PublishConfig();
        config.Delivery ??= new DeliveryConfig();
        config.Server ??= new ServerConfig();
        config.Agents ??= new AgentConfig();
        config.Repos ??= new List<RepoConfig>();
        config.Scm.Providers ??= new Dictionary<string, ScmProviderConfig>();
        config.Execution.Fallback ??= new FallbackConfig();
        config.Publish.Approval ??= new ApprovalConfig();
        config.Delivery.Merge ??= new MergePolicyConfig();
        config.Delivery.Publish ??= new PublishPolicyConfig();
        config.Delivery.Publish.Approval ??= new ApprovalConfig();
        config.Delivery.Merge.Limits ??= new LimitsConfig();
        config.Project.Owners ??= new List<string>();
        config.Project.Members ??= new List<MemberConfig>();
        config.Server.Users ??= new List<ApiUserConfig>();
        config.Server.Auth ??= new AuthConfig();

        if (config.Scm.Providers.Count == 0)
        {
            config.Scm.Providers["gitlab"] = new ScmProviderConfig();
        }

        foreach (var repo in config.Repos)
        {
            repo.Platform ??= new List<string>();
            repo.Requires ??= new List<string>();
            repo.Bootstrap ??= new Dictionary<string, List<string>>();
            repo.Verify ??= new Dictionary<string, VerifyCommands>();
            repo.Modules ??= new List<ModuleConfig>();
            foreach (var module in repo.Modules)
            {
                module.Paths ??= new List<string>();
                module.Owners ??= new List<string>();
                module.Keywords ??= new List<string>();
            }
        }
    }
}

public static class ConfigSeeder
{
    public static async Task SeedAsync(AutofixDbContext db, AutofixConfig config, CancellationToken cancellationToken = default)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == config.Project.Key, cancellationToken);
        if (project is null)
        {
            project = new Project
            {
                Key = config.Project.Key,
                Name = config.Project.Name,
                OwnersJson = JsonUtil.Serialize(config.Project.Owners),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            db.Projects.Add(project);
        }
        else
        {
            project.Name = config.Project.Name;
            project.OwnersJson = JsonUtil.Serialize(config.Project.Owners);
            project.UpdatedAt = DateTimeOffset.UtcNow;
        }

        foreach (var repoConfig in config.Repos)
        {
            if (!repoConfig.Enabled)
            {
                continue;
            }

            var repo = await db.Repos.FirstOrDefaultAsync(
                r => r.ProjectId == project.Id && r.ConfigId == repoConfig.Id,
                cancellationToken);

            if (repo is null)
            {
                repo = new Repo
                {
                    ProjectId = project.Id,
                    ConfigId = repoConfig.Id
                };
                db.Repos.Add(repo);
            }

            repo.Role = Enum.TryParse<RepoRole>(repoConfig.Role, true, out var role) ? role : RepoRole.Other;
            repo.Stack = repoConfig.Stack;
            repo.PlatformJson = JsonUtil.Serialize(repoConfig.Platform);
            repo.Path = repoConfig.Path;
            repo.Remote = repoConfig.Remote;
            repo.DefaultBranch = repoConfig.DefaultBranch;
            repo.ScmProject = repoConfig.ScmProject;
            repo.RequiresJson = JsonUtil.Serialize(repoConfig.Requires);
            repo.BootstrapJson = JsonUtil.Serialize(repoConfig.Bootstrap);
            repo.VerifyJson = JsonUtil.Serialize(repoConfig.Verify);
            repo.PublishPipelineId = repoConfig.PublishPipelineId;
            repo.Enabled = repoConfig.Enabled;

            foreach (var moduleConfig in repoConfig.Modules)
            {
                var configId = $"{repoConfig.Id}/{moduleConfig.Name}";
                var module = await db.Modules.FirstOrDefaultAsync(
                    m => m.RepoId == repo.Id && m.ConfigId == configId,
                    cancellationToken);
                if (module is null)
                {
                    module = new Module
                    {
                        ProjectId = project.Id,
                        RepoId = repo.Id,
                        ConfigId = configId
                    };
                    db.Modules.Add(module);
                }

                module.Name = moduleConfig.Name;
                module.PathGlobsJson = JsonUtil.Serialize(moduleConfig.Paths);
                module.OwnersJson = JsonUtil.Serialize(moduleConfig.Owners);
                module.KeywordsJson = JsonUtil.Serialize(moduleConfig.Keywords);
                module.VerifyJson = JsonUtil.Serialize(moduleConfig.Verify ?? new VerifyCommands());
                module.PublishPipelineId = moduleConfig.Publish;
            }
        }

        var members = new Dictionary<string, ProjectRole>(StringComparer.OrdinalIgnoreCase);
        foreach (var owner in config.Project.Owners)
        {
            if (!string.IsNullOrWhiteSpace(owner))
            {
                members[owner] = ProjectRole.Maintainer;
            }
        }

        foreach (var member in config.Project.Members)
        {
            if (string.IsNullOrWhiteSpace(member.User))
            {
                continue;
            }

            members[member.User] = Enum.TryParse<ProjectRole>(member.Role, true, out var role)
                ? role
                : ProjectRole.Developer;
        }

        foreach (var (name, role) in members)
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Name == name, cancellationToken);
            if (user is null)
            {
                user = new User { Name = name, Email = name + "@local", Role = role };
                db.Users.Add(user);
            }
            else
            {
                user.Role = role;
            }

            var membership = await db.ProjectMembers
                .FirstOrDefaultAsync(m => m.ProjectId == project.Id && m.UserId == user.Id, cancellationToken);
            if (membership is null)
            {
                db.ProjectMembers.Add(new ProjectMember
                {
                    ProjectId = project.Id,
                    UserId = user.Id,
                    Role = role
                });
            }
            else
            {
                membership.Role = role;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
