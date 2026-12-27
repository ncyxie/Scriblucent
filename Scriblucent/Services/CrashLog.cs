using System.IO;

namespace Scriblucent.Services;

internal static class CrashLog
{
    public static void Append(string context, Exception ex)
    {
        if (!DiagnosticLogging.IsEnabled)
            return;

        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scriblucent-crash.log");
            // Messages and full stack traces can contain note text and machine paths: only the methods are named.
            File.AppendAllText(path,
                $"[{DateTimeOffset.UtcNow:O}] META {context}: {ex.GetType().FullName} (0x{ex.HResult:X8}){Where(ex)}{Environment.NewLine}");
        }
        catch
        {
            // Best-effort logging only.
        }
    }

    /// <summary>The method that failed, and the app's own ones that led to it, innermost first.</summary>
    internal static string Where(Exception ex)
    {
        var methods = new System.Diagnostics.StackTrace(ex, false).GetFrames().Select(frame => frame.GetMethod()).OfType<System.Reflection.MethodBase>().ToArray();
        var own = methods.Skip(1).Where(method => method.DeclaringType?.Assembly == typeof(CrashLog).Assembly).Take(5);
        var names = methods.Take(1).Concat(own).Select(method => $"{method.DeclaringType?.Name}.{method.Name}").ToArray();
        return names.Length == 0 ? "" : " in " + string.Join(", ", names);
    }
}
