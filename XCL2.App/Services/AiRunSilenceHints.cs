using System;

namespace XCL2.App.Services;

/// <summary>
/// Purely local presentation text for a request that has not finished but has not
/// produced NEW user-visible answer text recently. It never claims that a stalled
/// server has made progress and is never sent to an AI provider.
/// </summary>
public sealed class AiRunSilenceHints
{
    public static readonly string[] ChinesePhrases =
    [
        "当前任务仍在进行，暂时没有新的正文…",
        "请求尚未结束，正在等待后续结果…",
        "仍在处理当前任务，新内容出现后会继续显示…",
        "当前操作还没有结束，稍后会展示返回结果…",
        "还在等待本轮任务的下一步结果…",
        "正在处理请求，暂时没有新内容可展示…",
        "本轮流程仍在继续，后续输出会接在这里…",
        "当前任务尚未完成，正在等待可显示的回复…",
        "已经发起的操作仍未结束…",
        "仍在等待工具或模型返回后续内容…",
        "这轮对话仍在运行中…",
        "操作尚未完成，目前没有新的正文…",
        "还有正在进行的步骤，结果会陆续显示…",
        "当前请求仍在处理中，尚无新的可见输出…",
        "还在等待当前操作的结果…",
        "本轮执行仍未结束，暂时没有更新…",
        "正在等待下一段可呈现的回复…",
        "对话还没有结束，当前请求仍在进行…"
    ];

    private int _last = -1;

    /// <summary>Choose a different message on every rotation (when more than one exists).</summary>
    public string Next()
    {
        if (ChinesePhrases.Length == 1) return ChinesePhrases[0];
        var candidate = Random.Shared.Next(ChinesePhrases.Length - 1);
        if (candidate >= _last) candidate++;
        _last = candidate;
        return ChinesePhrases[candidate];
    }

    /// <summary>The request must still be active, not cancelled or waiting for user input.</summary>
    public static bool ShouldShow(long silenceMilliseconds, int configuredDelaySeconds,
        bool requestInFlight, bool awaitingUser)
        => requestInFlight && !awaitingUser
            && silenceMilliseconds >= Math.Max(10, configuredDelaySeconds) * 1000L;
}
