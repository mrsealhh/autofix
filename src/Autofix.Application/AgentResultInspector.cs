using System.Text.Json;

namespace Autofix.Application;

public sealed record AgentResultInspection(string? Status, string? Summary, string? QuestionsJson);

public static class AgentResultInspector
{
    public static AgentResultInspection Inspect(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AgentResultInspection(null, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var status = root.TryGetProperty("status", out var statusNode) ? statusNode.GetString() : null;
            var summary = root.TryGetProperty("summary", out var summaryNode) ? summaryNode.GetString() : null;
            var questions = root.TryGetProperty("questions", out var questionsNode) ? questionsNode.GetRawText() : null;
            return new AgentResultInspection(status, summary, questions);
        }
        catch (JsonException)
        {
            return new AgentResultInspection(null, null, null);
        }
    }
}

public sealed class NeedsInputException : Exception
{
    public NeedsInputException(string message, string? questionsJson = null) : base(message)
    {
        QuestionsJson = questionsJson ?? "[]";
    }

    public string QuestionsJson { get; }
}

public sealed class AnswerRequest
{
    public string Answer { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
}
