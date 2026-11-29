namespace XCL2.App.Views;

public partial class AiAssistantPanel
{
    /// <summary>Update the live service before any UI refresh can fail.</summary>
    internal void ApplyLocalAnswerPreferences(bool tokenSaver, bool pseudoAi)
    {
        var wasOffline = _config.EffectivePseudoAiMode;
        _config.TokenSaverMode = tokenSaver;
        _config.PseudoAiMode = pseudoAi;
        _service?.UpdateConfig(_config);
        if (!wasOffline && _config.EffectivePseudoAiMode)
        {
            _uploadCts?.Cancel();
            foreach (var activeRun in _runningSessions.Values.Where(item => !item.Completed).ToList())
                activeRun.Cancellation.Cancel();
        }
        if (tokenSaver && !_prewarmTask.IsCompleted) _prewarmCancellation.Cancel();
    }
}
