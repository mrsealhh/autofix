using System.Text.Json;
using Autofix.Agents;
using Autofix.Application;
using Autofix.Domain;
using Xunit;

namespace Autofix.Tests;

public sealed class AgentAdapterTests
{
    [Fact]
    public void Claude_builds_expected_command()
    {
        var adapter = new ClaudeAdapter();
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = AgentKind.Claude,
            WorkingDirectory = "C:/work",
            Prompt = "do it",
            Model = "claude-sonnet",
            OutputSchemaPath = "C:/work/.autofix/result.schema.json"
        });

        Assert.Equal("claude", command.FileName);
        Assert.Contains("--output-format", command.Arguments);
        Assert.Contains("stream-json", command.Arguments);
        Assert.Contains("--json-schema", command.Arguments);
        Assert.Equal("do it", command.Arguments.Last());
    }

    [Fact]
    public void Claude_parses_assistant_text()
    {
        var adapter = new ClaudeAdapter();
        var line = """{"type":"assistant","message":{"content":[{"type":"text","text":"hello"}]}}""";
        var evt = adapter.ParseLine(line);

        Assert.NotNull(evt);
        Assert.Equal("text", evt!.Type);
        Assert.Equal("hello", evt.Text);
    }

    [Fact]
    public void Codex_builds_exec_command()
    {
        var adapter = new CodexAdapter();
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = AgentKind.Codex,
            WorkingDirectory = "C:/work",
            Prompt = "do it",
            ResultPath = "C:/work/.autofix/result.json"
        });

        Assert.Equal("codex", command.FileName);
        Assert.Equal("exec", command.Arguments[0]);
        Assert.Contains("--json", command.Arguments);
        Assert.Contains("--full-auto", command.Arguments);
        Assert.Contains("-o", command.Arguments);
    }

    [Fact]
    public void OpenCode_builds_run_command()
    {
        var adapter = new OpenCodeAdapter();
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = AgentKind.OpenCode,
            WorkingDirectory = "C:/work",
            Prompt = "do it",
            Model = "magpie/opencode-go/deepseek-v4.1-flash"
        });

        Assert.Equal("opencode", command.FileName);
        Assert.Equal("run", command.Arguments[0]);
        Assert.Contains("--format", command.Arguments);
        Assert.Contains("json", command.Arguments);
        Assert.Contains("--model", command.Arguments);
    }

    [Fact]
    public void Claude_resume_uses_resume_flag()
    {
        var adapter = new ClaudeAdapter();
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = AgentKind.Claude,
            Prompt = "continue",
            SessionId = "11111111-1111-1111-1111-111111111111",
            Resume = true
        });

        Assert.Contains("--resume", command.Arguments);
        Assert.DoesNotContain("--session-id", command.Arguments);
    }

    [Fact]
    public void Codex_resume_uses_resume_subcommand()
    {
        var adapter = new CodexAdapter();
        var command = adapter.BuildCommand(new AgentRunRequest
        {
            Kind = AgentKind.Codex,
            WorkingDirectory = "C:/work",
            Prompt = "continue",
            SessionId = "sess-123",
            Resume = true
        });

        Assert.Equal("exec", command.Arguments[0]);
        Assert.Equal("resume", command.Arguments[1]);
        Assert.Equal("sess-123", command.Arguments[2]);
    }

    [Fact]
    public void Codex_parses_item_message()
    {
        var adapter = new CodexAdapter();
        var line = """{"type":"item.completed","item":{"type":"agent_message","text":"hi"}}""";
        var evt = adapter.ParseLine(line);

        Assert.NotNull(evt);
        Assert.Equal("text", evt!.Type);
        Assert.Equal("hi", evt.Text);
    }

    [Fact]
    public async Task Fake_executor_writes_a_change_and_result()
    {
        var root = Path.Combine(Path.GetTempPath(), "autofix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var executor = new FakeAgentExecutor();
            var events = new List<AgentEventData>();
            var result = await executor.ExecuteAsync(new AgentExecutionRequest
            {
                Kind = AgentKind.Fake,
                WorkingDirectory = root,
                Prompt = "test"
            }, evt =>
            {
                events.Add(evt);
                return Task.CompletedTask;
            }, CancellationToken.None);

            Assert.True(result.Success);
            Assert.True(File.Exists(Path.Combine(root, "demo-greeting.txt")));
            Assert.True(File.Exists(Path.Combine(root, ".autofix", "result.json")));
            Assert.True(events.Count >= 2);
            using var document = JsonDocument.Parse(result.StructuredResultJson);
            Assert.Equal("done", document.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
