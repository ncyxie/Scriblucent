using Scriblucent.Services.AI;
using WeCantSpell.Hunspell;

namespace Scriblucent.Tests;

public sealed class LetterRepairTests
{
    private static readonly WordList Words = WordList.CreateFromWords(["žmogaus", "širdis", "varinėja", "kraują", "karštas", "karstas", "per", "visą"]);

    [Theory]
    [InlineData("zmogaus sirdis varineja per", "žmogaus širdis varinėja per")]
    [InlineData("sirdis visa", "širdis visa")] // only the last letter would change
    [InlineData("sirdis karstas", "širdis karstas")] // two readings: left as typed
    [InlineData("Sirdis varineja", "Sirdis varinėja")] // may be a name
    [InlineData("širdis varinėja kraują krauja", "širdis varinėja kraują krauja")] // typed with its letters
    public void Words_get_their_letters_back_when_there_is_one_reading(string typed, string mended)
        => Assert.Equal(mended, new LetterRepair(Words).Mend(typed));

    [Fact]
    public void It_stops_when_told()
        => Assert.ThrowsAny<OperationCanceledException>(() => new LetterRepair(Words, new CancellationToken(true)).Mend("sirdis varineja"));
}
