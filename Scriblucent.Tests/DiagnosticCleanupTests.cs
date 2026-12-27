using Scriblucent.Services;

namespace Scriblucent.Tests;

public sealed class DiagnosticCleanupTests
{
    [Fact]
    public void CrashLogCleanup_RetainsOnlyRecentMetadataAndDropsLegacyContent()
    {
        var now = DateTimeOffset.UtcNow;
        var recent = $"[{now:O}] META AutoSave: System.InvalidOperationException (0x80131509)";
        var expired = $"[{now.AddDays(-31):O}] META AutoSave: System.InvalidOperationException (0x80131509)";
        var legacy = $"[{now:O}] AutoSave: System.InvalidOperationException: private note content";

        var retained = DiagnosticCleanup.RetainCrashMetadataLines(
            [recent, expired, legacy, "   at Save(private note content)"],
            now.AddDays(-30));

        Assert.Equal([recent], retained);
    }

    [Fact]
    public void CrashLog_NamesTheMethodsAndNothingElse_AndItsLinesAreKept()
    {
        var error = Record.Exception(() => DiagnosticCleanup.RetainCrashMetadataLines(null!, default));
        var where = CrashLog.Where(error!);
        var now = DateTimeOffset.UtcNow;
        var line = $"[{now:O}] META Unhandled: {error!.GetType().FullName} (0x{error.HResult:X8}){where}";

        Assert.Contains("DiagnosticCleanup.RetainCrashMetadataLines", where);
        Assert.DoesNotContain("private", where);
        Assert.DoesNotContain("\\", where);
        Assert.Equal([line], DiagnosticCleanup.RetainCrashMetadataLines([line], now.AddDays(-30)));
        Assert.Equal("", CrashLog.Where(new InvalidOperationException("private")));
    }
}
