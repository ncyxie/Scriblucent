using System.IO;
using System.Runtime.CompilerServices;
using Scriblucent.Services;
using Xunit;

namespace Scriblucent.Tests;

/// <summary>
/// The whole test run keeps its settings in a folder of its own. A view model saves them when its
/// sort order or a section changes, and without this that went to the settings of whoever runs the
/// tests (a sort test left their notes sorted by title, descending). Tests that set a folder of
/// their own put this one back.
/// </summary>
internal static class TestSettings
{
    internal static string Directory { get; } = Path.Combine(Path.GetTempPath(), "Scriblucent.Tests-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Isolate()
    {
        AppSettingsService.SettingsDirectoryOverride = Directory;
        EditorWorkspaceWindow.SavesByItself = false;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { AppSettingsService.Flush(); if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

public class TestSettingsTests
{
    [Fact]
    public void Settings_saved_by_a_test_never_reach_the_users_own()
        => Assert.Equal(TestSettings.Directory, AppSettingsService.SettingsDirectoryOverride);
}
