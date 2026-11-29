using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

internal static class MigrationValidationReport
{
    internal static string Write(MigrationTestWorldPlan plan, MigrationValidationSnapshot state, string? output,
        bool keepRunning, int? exitCode, string? detail = null)
    {
        ArchiveImportSafety.CheckLinks(plan.SessionDirectory);
        var report = ArchiveImportSafety.Resolve(plan.SessionDirectory, "validation-report.json");
        var temporary = report + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new
            {
                SchemaVersion = 1, plan.SessionId, plan.Target.VersionId, plan.WorldName, plan.Seed,
                CreatedUtc = plan.CreatedUtc, RecordedUtc = DateTimeOffset.UtcNow, Phase = state.Phase.ToString(),
                state.HasWorldFile, state.HasJoinEvidence, state.SeedMatches, Message = DiagnosticRedactionService.Sanitize(state.Message, 4000), state.HumanVerifiedSeed, state.ManuallyConfirmedEntry,
                HumanConfirmedNormal = state.Phase is MigrationValidationPhase.HumanApproved or MigrationValidationPhase.Completed,
                KeepRunning = keepRunning, ExitCode = exitCode,
                Detail = DiagnosticRedactionService.Sanitize(detail, 4000),
                SessionOutput = DiagnosticRedactionService.Sanitize(output, 96000),
                Scope = "This test session and human visual judgement; not a guarantee for all worlds or mods.",
                WorldCreation = state.HasWorldFile ? "A fresh test save was observed; see SeedMatches or explicit human seed confirmation." :
                    "Not yet observed. Manual in-game creation using the generated TEST name and seed is required."
            }, new JsonSerializerOptions { WriteIndented = true }));
            ArchiveImportSafety.CheckLinks(report); File.Move(temporary, report, true); return report;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
