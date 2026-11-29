using System;
using System.Linq;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;
using XCL2.App.Views;

/// <summary>Offline presentation contract tests; no network, desktop automation or user files.</summary>
internal static class AiConversationPresentationSmoke
{
    internal static void Run()
    {
        static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException("FAILED: " + description);
        }
        Check(AiRunSilenceHints.ChinesePhrases.Length >= 15, "at least fifteen Chinese waiting notices");
        Check(AiRunSilenceHints.ChinesePhrases.Distinct(StringComparer.Ordinal).Count()
            == AiRunSilenceHints.ChinesePhrases.Length, "every notice is unique");
        Check(AiRunSilenceHints.ChinesePhrases.All(p => p.Any(c => c is >= '\u4e00' and <= '\u9fff')),
            "notices contain Chinese UI text");
        var hints = new AiRunSilenceHints();
        var previous = hints.Next();
        for (int i = 0; i < 2000; i++)
        {
            var next = hints.Next();
            Check(next != previous, "adjacent random notices never repeat");
            previous = next;
        }
        Check(!AiRunSilenceHints.ShouldShow(50000, 45, false, false), "no hint after completion");
        Check(!AiRunSilenceHints.ShouldShow(50000, 45, true, true), "no hint while awaiting user");
        Check(!AiRunSilenceHints.ShouldShow(40000, 45, true, false), "no hint before configured silence");
        Check(AiRunSilenceHints.ShouldShow(45000, 45, true, false), "long active silence shows hint");
        Check(AiVisibleReplyText.ForSilenceDetection("已说明。<<XCL2_ACCESS:{bad}>>") == "已说明。",
            "streamed tool syntax is not visible answer text");
        Check(AiVisibleReplyText.ForSilenceDetection("已说明。<<XCL2_ACESS:{bad}") == "已说明。",
            "misspelled control header cannot pollute stream");
        foreach (var partial in new[] { "<", "<<", "<<X", "<<XC", "<<XCL", "<<XCL2" })
            Check(AiVisibleReplyText.ForSilenceDetection("正文" + partial) == "正文",
                "partial control marker is hidden from streamed reply: " + partial);
        var silence = new AiRunSilenceTracker();
        Check(silence.Observe("第一段", 2000) && silence.LastVisibleOutputMilliseconds == 2000,
            "first visible answer starts silence clock");
        Check(!silence.Observe("第一段", 60000) && silence.LastVisibleOutputMilliseconds == 2000,
            "a repeated provider snapshot is not new output");
        Check(!silence.Observe("第一段<<XCL2_ACCESS:{bad}", 70000),
            "only a control frame arrived, silence continues");
        Check(silence.Observe("第一段后续", 80000) && silence.LastVisibleOutputMilliseconds == 80000,
            "new visible prose resets the silence clock");
        Check(!silence.Observe("第一段", 83000),
            "truncation after a protocol change must not reset the timer");
        Check(silence.Observe("新的文本", 90000), "a new replacement paragraph is visible output");

        var first = "先解释目标。";
        var middle = "随后读取结果。";
        var last = "任务完成。";
        var content = first + "\n\n" + middle + "\n\n" + last;
        var command = new AiAssistantActivity
        {
            Kind = AiActivityKind.Command, Title = "执行命令", Command = "echo safe",
            Status = AiActivityStatus.Running, ReplyTextOffset = first.Length
        };
        var repair = new AiAssistantActivity
        {
            Kind = AiActivityKind.ParameterCorrection, Title = "自动参数修正", Details = "请求已拒绝并修正",
            Status = AiActivityStatus.Completed, ReplyTextOffset = first.Length + 2 + middle.Length,
            CompletedUtc = DateTime.UtcNow
        };
        var bubble = BubbleVm.AssistantBubble(content, "offline-test-model");
        // Intentionally reverse arrival order: timeline sorts by the recorded text boundary.
        bubble.LoadActivities(new[] { repair, command }, new AiAssistantConfig());
        Check(bubble.ReplyParts.Count == 5, "interleaved content includes two collapsed operations");
        Check(bubble.ReplyParts[0] is AiReplyTextVm { Text: var a } && a == first, "intro comes before command");
        Check(bubble.ReplyParts[1] is AiExecutionGroupVm { IsExpanded: false } commandGroup
            && commandGroup.Activities.Single() is AiActivityVm { KindLabel: var cmdType, IsExpanded: false }
            && cmdType.Length > 0, "command group and individual command are collapsed immediately after intro");
        Check(bubble.ReplyParts[2] is AiReplyTextVm { Text: var b } && b == "\n\n" + middle,
            "text resumes after command");
        Check(bubble.ReplyParts[3] is AiExecutionGroupVm { IsExpanded: false } correctionGroup
            && correctionGroup.Activities.Single() is AiActivityVm { IsExpanded: false },
            "parameter correction is collapsed in a separate group inside timeline");
        Check(bubble.ReplyParts[4] is AiReplyTextVm { Text: var c } && c == "\n\n" + last,
            "final answer follows correction");
        var executionGroup = (AiExecutionGroupVm)bubble.ReplyParts[1];
        executionGroup.IsExpanded = true;
        var commandVm = executionGroup.Activities.Single();
        commandVm.IsExpanded = true;
        command.Status = AiActivityStatus.Completed;
        bubble.UpdateActivity(command, new AiAssistantConfig(), refresh: true);
        Check(ReferenceEquals(executionGroup, bubble.ReplyParts[1]) && executionGroup.IsExpanded
            && ReferenceEquals(commandVm, executionGroup.Activities.Single()) && commandVm.IsExpanded,
            "refreshing a running tool does not reset either user-expanded state");
        executionGroup.IsExpanded = false;
        Check(commandVm.IsExpanded && string.Concat(bubble.ReplyParts.OfType<AiReplyTextVm>().Select(t => t.Text)) == content,
            "collapsing the group preserves the inner disclosure and all visible answer text");
        bubble.IsGenerating = true;
        bubble.SetQuietRunHint(hints.Next());
        Check(bubble.QuietRunHintVisibility == Visibility.Visible, "active assistant shows quiet hint");
        bubble.IsGenerating = false;
        Check(bubble.QuietRunHintVisibility == Visibility.Collapsed, "finished assistant hides quiet hint");
        bubble.SetQuietRunHint(null);
        Check(bubble.QuietRunHint.Length == 0, "hint removed from final conversation");

        var historical = BubbleVm.AssistantBubble("旧对话回复", null);
        historical.LoadActivities(new[] { new AiAssistantActivity {
            Kind = AiActivityKind.Command, Title = "历史执行", Status = AiActivityStatus.Completed
        } }, new AiAssistantConfig());
        Check(historical.ReplyParts.Count == 2 && historical.ReplyParts[0] is AiReplyTextVm
            && historical.ReplyParts[1] is AiExecutionGroupVm { IsExpanded: false } historyGroup
            && historyGroup.Activities.Single() is AiActivityVm { IsExpanded: false },
            "legacy activities without positions appear after the reply, not above it");
    }
}
