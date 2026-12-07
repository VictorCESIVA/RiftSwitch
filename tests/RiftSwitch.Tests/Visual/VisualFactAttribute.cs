using Xunit;

namespace RiftSwitch.Tests.Visual;

/// <summary>
/// Marks an opt-in WPF visual rendering test.
/// Normal <c>dotnet test</c> skips these so CI remains fast and headless-safe;
/// set <c>RIFTSWITCH_SCREENSHOT_DIR</c> (or <c>RIFTSWITCH_RUN_VISUAL=1</c>) to execute them.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class VisualFactAttribute : FactAttribute
{
    public const string ScreenshotDirEnvVar = "RIFTSWITCH_SCREENSHOT_DIR";
    public const string RunVisualEnvVar = "RIFTSWITCH_RUN_VISUAL";

    public VisualFactAttribute()
    {
        var hasDir = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ScreenshotDirEnvVar));
        var runFlag = string.Equals(Environment.GetEnvironmentVariable(RunVisualEnvVar), "1", StringComparison.Ordinal);

        if (!hasDir && !runFlag)
        {
            Skip = $"Opt-in visual test. Set {ScreenshotDirEnvVar} or {RunVisualEnvVar}=1 to run.";
        }
    }
}
