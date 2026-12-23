using DrawingRenamer;

namespace DrawingRenamer.Tests;

public sealed class PpOcrShearTests
{
    [Fact]
    public void SkipsOnlyWhenEvenTheRoundedUpperBoundCannotBeatTheIncumbent()
    {
        var scoreBound = (double)MathF.BitIncrement(MathF.BitIncrement(1f)) - .05;
        Assert.False(PpOcrReader.ShearCannotImprove(.95, true));
        Assert.False(PpOcrReader.ShearCannotImprove(Math.BitDecrement(scoreBound), true));
        Assert.True(PpOcrReader.ShearCannotImprove(scoreBound, true));
        Assert.True(PpOcrReader.ShearCannotImprove(Math.BitIncrement(scoreBound), true));
        Assert.False(PpOcrReader.ShearCannotImprove(double.NaN, true));
    }

    [Fact]
    public void AHighConfidenceWithoutDigitsDoesNotPrecludeAShearRetry()
    {
        const double confidence = .966;
        Assert.True(PpOcrReader.ShearCannotImprove(confidence, true));
        Assert.False(PpOcrReader.ShearCannotImprove(confidence - .12, true));
    }

    [Fact]
    public void AModelWithoutTheReviewedOutputContractKeepsTheOriginalRetries()
    {
        Assert.False(PpOcrReader.ShearCannotImprove(.966, false));
    }

    [Theory]
    [InlineData("eslav")]
    [InlineData("en")]
    public void OnlyTheExactReleasedModelEnablesTheBound(string language)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ppocr", $"{language}_PP-OCRv5_rec_mobile.onnx");
        var bytes = File.ReadAllBytes(path);
        Assert.True(PpOcrReader.IsReleasedModel(language, bytes));
        Assert.False(PpOcrReader.IsReleasedModel("other", bytes));
        Assert.False(PpOcrReader.IsReleasedModel(language == "eslav" ? "en" : "eslav", bytes));
        bytes[bytes.Length / 2] ^= 1;
        Assert.False(PpOcrReader.IsReleasedModel(language, bytes));
    }
}
