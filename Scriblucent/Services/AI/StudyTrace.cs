using System.IO;
using System.Text;

namespace Scriblucent.Services.AI;

/// <summary>For finding out what went wrong: the note, every prompt and every answer of one run in a file. Only
/// when the person switched it on in the settings, and only for a week.</summary>
internal sealed class StudyTrace : IDisposable
{
    private readonly StreamWriter _file;

    private StudyTrace(StreamWriter file) => _file = file;

    public static StudyTrace? Begin(StudyKind kind, AiModel model, uint seed, string note)
    {
        if (!DiagnosticLogging.IsEnabled || !AppSettingsService.Load().EnableAiContentDiagnostics) return null;
        try
        {
            var folder = Directory.CreateDirectory(DiagnosticLogging.GetAiDiagnosticsDirectory());
            foreach (var old in folder.EnumerateFiles("*.log").Where(file => file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7))) old.Delete();
            var trace = new StudyTrace(new(Path.Combine(folder.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss}-{kind}.log")));
            trace.Write($"{kind}, {model.Key}, seed {seed}\n=== NOTE\n{note}");
            return trace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string line) { lock (_file) _file.WriteLine(line); }

    public void Dispose() { lock (_file) _file.Dispose(); }

    public IStudyModel Around(IStudyModel model) => new Listener(this, model);

    private sealed class Listener(StudyTrace trace, IStudyModel model) : IStudyModel
    {
        public async Task<StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel)
        {
            trace.Write($"=== PROMPT, seed {ask.Seed}\n{ask.Prompt}\n=== FORM\n{ask.Form}\n=== ANSWER");
            var answer = await model.AskAsync(ask, text => { trace.Write("> " + text); return line(text); }, cancel);
            trace.Write(answer.Cut ? "=== CUT" : "=== END");
            return answer;
        }
    }
}
