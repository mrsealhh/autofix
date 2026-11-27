using System.Text;
using Autofix.Domain;

namespace Autofix.Application;

public static class AgentPromptBuilder
{
    public const string ResultSchema = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["status", "summary", "changedFiles", "verification", "risks"],
      "properties": {
        "status": { "enum": ["done", "blocked", "needs_input", "failed"] },
        "summary": { "type": "string" },
        "changedFiles": { "type": "array", "items": { "type": "string" } },
        "verification": {
          "type": "array",
          "items": {
            "type": "object",
            "required": ["command", "ok"],
            "properties": {
              "command": { "type": "string" },
              "ok": { "type": "boolean" },
              "note": { "type": "string" }
            }
          }
        },
        "risks": { "type": "array", "items": { "type": "string" } },
        "questions": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "id": { "type": "string" },
              "question": { "type": "string" },
              "options": { "type": "array", "items": { "type": "string" } }
            }
          }
        },
        "remaining": { "type": "array", "items": { "type": "string" } }
      }
    }
    """;

    public static string Build(WorkTask task, Repo repo, TaskRepo taskRepo, RepoConfig repoConfig, Module? module)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Autofix task");
        builder.AppendLine();
        builder.AppendLine($"- Task-Id: `{task.Id}`");
        builder.AppendLine($"- Repo: `{repo.ConfigId}` ({repo.Role}, {repo.Stack})");
        builder.AppendLine($"- Branch: `{taskRepo.Branch}`");
        builder.AppendLine();
        builder.AppendLine("## Goal");
        builder.AppendLine();
        builder.AppendLine(task.Spec);
        builder.AppendLine();
        if (!string.IsNullOrWhiteSpace(task.Acceptance))
        {
            builder.AppendLine("## Acceptance criteria");
            builder.AppendLine();
            builder.AppendLine(task.Acceptance);
            builder.AppendLine();
        }

        if (module is not null)
        {
            builder.AppendLine($"## Module\n\n{module.Name}\n");
        }

        builder.AppendLine("## Constraints");
        builder.AppendLine();
        builder.AppendLine("- Work only inside this repository and worktree.");
        builder.AppendLine("- Do not push, merge, deploy, or modify CI/CD or secrets.");
        builder.AppendLine("- Prefer small, focused changes with tests where appropriate.");
        builder.AppendLine("- If blocked, write a clear question in the result file.");
        builder.AppendLine();
        builder.AppendLine("## Verification");
        builder.AppendLine();
        builder.AppendLine("The platform will run the configured build/test commands after you finish. You may run them yourself as well.");
        builder.AppendLine();
        builder.AppendLine("## Completion contract");
        builder.AppendLine();
        builder.AppendLine("Write the final result to `.autofix/result.json` using `.autofix/result.schema.json`.");
        builder.AppendLine("`status=done` means you believe the work is complete; the platform may still reject it after verification.");
        return builder.ToString();
    }
}

public static class VerificationPlanBuilder
{
    public static List<RunnerVerifyCommand> Resolve(RepoConfig repoConfig, Module? module, string platform)
    {
        VerifyCommands? baseCommands = null;
        if (repoConfig.Verify.TryGetValue(platform, out var platformCommands))
        {
            baseCommands = platformCommands;
        }
        else if (repoConfig.Verify.TryGetValue("default", out var defaultCommands))
        {
            baseCommands = defaultCommands;
        }

        var moduleCommands = module is null ? null : JsonUtil.Deserialize<VerifyCommands>(module.VerifyJson);
        var commands = new List<RunnerVerifyCommand>();
        Add(VerificationKind.Build, moduleCommands?.Build ?? baseCommands?.Build);
        Add(VerificationKind.Test, moduleCommands?.Test ?? baseCommands?.Test);
        Add(VerificationKind.Lint, moduleCommands?.Lint ?? baseCommands?.Lint);
        Add(VerificationKind.Security, moduleCommands?.Security ?? baseCommands?.Security);
        return commands;

        void Add(VerificationKind kind, string? command)
        {
            if (!string.IsNullOrWhiteSpace(command))
            {
                commands.Add(new RunnerVerifyCommand { Kind = kind, Command = command });
            }
        }
    }
}
