using XCL2.App.Models;
namespace XCL2.App.Services;
public sealed partial record MigrationValidationResult
{
    /// <summary>The precise validated session, including embedded-session identity; never identify it by host PID.</summary>
    public GameProcessInfo? Session { get; init; }
}
