using Autofix.Application;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Autofix.Tests;

public sealed class ConfigTests
{
    [Fact]
    public void Loads_camel_case_yaml()
    {
        var path = Path.Combine(Path.GetTempPath(), "autofix-config-" + Guid.NewGuid().ToString("N") + ".yaml");
        File.WriteAllText(path, """
        version: 3
        project:
          key: HO
          name: 吉祥收辅
          owners: [alice]
        repos:
          - id: backend
            role: backend
            stack: dotnet
            path: C:/tmp/ho
            defaultBranch: main
            modules:
              - name: 订单
                paths: ["src/Order/**"]
                owners: [alice]
                keywords: [订单, 改签]
        """);

        try
        {
            var config = AutofixConfigLoader.Load(path);
            Assert.Equal("HO", config.Project.Key);
            Assert.Single(config.Repos);
            Assert.Equal("backend", config.Repos[0].Id);
            Assert.Equal("订单", config.Repos[0].Modules[0].Name);
            Assert.Contains("订单", config.Repos[0].Modules[0].Keywords);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Default_config_has_a_demo_project_and_repo()
    {
        var config = AutofixConfigLoader.CreateDefault();
        Assert.Equal("DEMO", config.Project.Key);
        Assert.Single(config.Repos);
        Assert.Equal("demo", config.Repos[0].Id);
        Assert.True(config.Agents.UseFake);
    }

    [Fact]
    public async Task Seeder_creates_project_repo_and_module()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>().UseSqlite(connection).Options;
        await using var db = new AutofixDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var config = new AutofixConfig
        {
            Project = new ProjectConfig { Key = "HO", Name = "吉祥收辅" },
            Repos = new List<RepoConfig>
            {
                new()
                {
                    Id = "backend",
                    Role = "backend",
                    Path = "C:/tmp/ho",
                    Modules = new List<ModuleConfig>
                    {
                        new() { Name = "订单", Keywords = new List<string> { "订单" } }
                    }
                }
            }
        };

        await ConfigSeeder.SeedAsync(db, config);

        Assert.Equal(1, await db.Projects.CountAsync());
        Assert.Equal(1, await db.Repos.CountAsync());
        Assert.Equal(1, await db.Modules.CountAsync());
        var repo = await db.Repos.FirstAsync();
        Assert.Equal("backend", repo.ConfigId);
        Assert.Equal("main", repo.DefaultBranch);
        var module = await db.Modules.FirstAsync();
        Assert.Equal("backend/订单", module.ConfigId);
    }
}
