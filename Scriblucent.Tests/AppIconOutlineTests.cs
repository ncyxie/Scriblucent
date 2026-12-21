using Scriblucent.Icons;

namespace Scriblucent.Tests;

public sealed class AppIconOutlineTests
{
    // An icon added to AppIconKind without running tools/IconOutlines would draw nothing.
    [Fact]
    public void Every_icon_has_its_outline_and_it_draws()
    {
        var missing = new List<AppIconKind>();
        foreach (var kind in Enum.GetValues<AppIconKind>().Where(kind => kind != AppIconKind.None))
            if (LucideGeometryCache.Get(kind) is not { Bounds: { Width: > 0, Height: > 0 } }) missing.Add(kind);

        Assert.True(missing.Count == 0, "Run `dotnet run --project tools/IconOutlines` for: " + string.Join(", ", missing));
        Assert.Null(AppIconOutlines.Data(AppIconKind.None));
    }
}
