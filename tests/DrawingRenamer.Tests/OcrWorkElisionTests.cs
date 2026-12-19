namespace DrawingRenamer.Tests;

public sealed class OcrWorkElisionTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("Крепеж", false)]
    [InlineData("В ДОПУСКЕ / Latin O", false)]
    [InlineData("о\u0308", false)]
    [InlineData("  Певеход\n", true)]
    [InlineData("Ось поиводная", true)]
    public void OnlyEligibleLettersCanTriggerDescenderRetry(string reading, bool expected) =>
        Assert.Equal(expected, DrawingAnalyzer.MayRestoreCyrillicR(DrawingAnalyzer.NormalizeName(reading)));

    [Theory]
    [InlineData("в", "р")]
    [InlineData("о", "р")]
    [InlineData("Певеход", "Переход")]
    [InlineData("Ось поиводная", "Ось приводная")]
    public void AcceptedDescenderRestorationsRemainEligible(string original, string restored)
    {
        Assert.True(DrawingAnalyzer.RestoresCyrillicR(original, restored));
        Assert.True(DrawingAnalyzer.MayRestoreCyrillicR(original));
    }
}
