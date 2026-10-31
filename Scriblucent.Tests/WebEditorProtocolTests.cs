using System.Reflection;
using System.Text.RegularExpressions;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

/// <summary>The app and the editor page name their messages in WebEditorProtocol.cs and
/// src/protocol.ts. A name on one side only would be a command that silently does nothing.</summary>
public class WebEditorProtocolTests
{
    [Theory]
    [InlineData("HostMessages", typeof(HostMessage))]
    [InlineData("PageMessages", typeof(PageMessage))]
    [InlineData("Commands", typeof(EditorCommand))]
    [InlineData("TableActions", typeof(TableAction))]
    [InlineData("PictureActions", typeof(PictureAction))]
    public void App_and_page_name_the_same_messages(string pageList, Type appList)
    {
        var app = appList.GetFields(BindingFlags.Static | BindingFlags.NonPublic).Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!).Order().ToArray();
        Assert.Equal(PageNames(pageList), app);
    }

    private static string[] PageNames(string list)
    {
        var source = File.ReadAllText(ProtocolSource());
        var match = Regex.Match(source, $@"export const {list} = \[(?<names>[^\]]*)\] as const;");
        Assert.True(match.Success, $"protocol.ts has no {list} list.");
        return Regex.Matches(match.Groups["names"].Value, "'([^']+)'").Select(name => name.Groups[1].Value).Order().ToArray();
    }

    private static string ProtocolSource()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "Scriblucent.EditorWeb", "src", "protocol.ts");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Scriblucent.EditorWeb/src/protocol.ts was not found above the test folder.");
    }
}
