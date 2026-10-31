using System.Text.Json;
using Scriblucent.Models;

namespace Scriblucent.Tests;

public class WebEditorRetirementTests
{
    [Fact]
    public void Former_engine_preference_is_ignored_without_losing_other_settings()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"UseWebEditor":false,"EnableAutoSave":false,"PreferredFontSize":20}""")!;
        Assert.False(settings.EnableAutoSave);
        Assert.Equal(20, settings.PreferredFontSize);
        Assert.DoesNotContain("UseWebEditor", JsonSerializer.Serialize(settings));
    }
}
