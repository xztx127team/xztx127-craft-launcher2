using XCL2.App.Models;

namespace XCL2.App.Services;

public partial class AiAssistantService
{
    private AiChatMessage AnswerLocally(AiChatSession session, string text,
        IReadOnlyList<AiAttachment>? attachments, bool isCrashLogContext, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var turn = session.Messages.Count(message => message.Role == AiMessageRole.User);
        var answer = AiOfflineAnswerPolicy.Answer(text, turn, attachments?.Count > 0, isCrashLogContext);
        var user = new AiChatMessage
        {
            Role = AiMessageRole.User, WorkMode = AiWorkMode.Chat, Content = text,
            // No attachment registration or reading occurs in this offline branch.
            EstimatedTokens = 0
        };
        BeginTask(session, user, AiWorkMode.Chat);
        try
        {
            var reply = new AiChatMessage
            {
                Role = AiMessageRole.Assistant, WorkMode = AiWorkMode.Chat,
                Content = answer.DisplayText, ModelUsed = null,
                ModelDisplayName = AiOfflineAnswerPolicy.LocalModelName,
                RouteUsed = AiRoutingMode.SpecificModel, WasAutoRouted = false, EstimatedTokens = 0
            };
            session.Messages.Add(reply);
            if (session.Title == "新对话" && session.Messages.Count <= 3)
                session.Title = text.Length > 16 ? text[..16] + "…" : text;
            SaveSession(session);
            return reply;
        }
        finally { EndTaskRun(session); }
    }
}
