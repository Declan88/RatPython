using System.Runtime.CompilerServices;
using Rat.Game;

namespace Rat.Game.Tests;

static class TestSetup
{
    /// <summary>Tests never read or write the player's own settings file.</summary>
    [ModuleInitializer]
    internal static void UseScratchSettings()
    {
        RatSettings.FilePath = Path.Combine(Path.GetTempPath(), $"rat_test_settings_{Environment.ProcessId}.json");
        RatSettings.Reset();
    }
}
