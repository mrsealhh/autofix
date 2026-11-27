using Autofix.Application;
using Autofix.Domain;
using Autofix.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Autofix.Tests;

public sealed class RoutingServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AutofixDbContext _db;
    private readonly RoutingService _routing;

    public RoutingServiceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AutofixDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new AutofixDbContext(options);
        _db.Database.EnsureCreated();

        var project = new Project { Key = "HO", Name = "吉祥收辅" };
        var repo = new Repo
        {
            ProjectId = project.Id,
            ConfigId = "backend",
            Role = RepoRole.Backend,
            Path = "C:/tmp/ho",
            DefaultBranch = "main"
        };
        _db.Projects.Add(project);
        _db.Repos.Add(repo);
        _db.Modules.AddRange(
            new Module
            {
                ProjectId = project.Id,
                RepoId = repo.Id,
                ConfigId = "backend/订单",
                Name = "订单",
                KeywordsJson = "[\"订单\",\"改签\"]",
                PathGlobsJson = "[\"src/Order/**\"]"
            },
            new Module
            {
                ProjectId = project.Id,
                RepoId = repo.Id,
                ConfigId = "backend/航班",
                Name = "航班",
                KeywordsJson = "[\"航班\",\"舱位\"]",
                PathGlobsJson = "[\"src/Flight/**\"]"
            });
        _db.SaveChanges();

        _routing = new RoutingService(
            _db,
            new AutofixConfig(),
            NullLogger<RoutingService>.Instance);
    }

    [Fact]
    public async Task Explicit_module_wins()
    {
        var result = await _routing.RouteAsync(new CreateRequirementRequest
        {
            ProjectKey = "HO",
            Module = "订单",
            Title = "anything"
        });

        Assert.Equal(1.0, result.Confidence);
        Assert.Equal("explicit-module", result.Reason);
        Assert.NotNull(result.ModuleId);
    }

    [Fact]
    public async Task Keyword_routes_to_matching_module()
    {
        var result = await _routing.RouteAsync(new CreateRequirementRequest
        {
            Title = "订单超时后需要自动改签",
            Body = "用户反馈订单支付后一直超时"
        });

        Assert.Equal(0.85, result.Confidence);
        Assert.Contains("keyword", result.Reason);
        var module = await _db.Modules.FindAsync(result.ModuleId);
        Assert.Equal("订单", module!.Name);
    }

    [Fact]
    public async Task Single_project_is_the_fallback()
    {
        var result = await _routing.RouteAsync(new CreateRequirementRequest
        {
            Title = "upgrade dependencies"
        });

        Assert.Equal(0.60, result.Confidence);
        Assert.Equal("single-project-fallback", result.Reason);
    }

    [Fact]
    public async Task Unknown_project_throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _routing.RouteAsync(new CreateRequirementRequest
            {
                ProjectKey = "NOPE",
                Title = "anything"
            }));
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
