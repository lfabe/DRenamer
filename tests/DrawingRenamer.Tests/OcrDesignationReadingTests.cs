using Xunit;

namespace DrawingRenamer.Tests;

public sealed class OcrDesignationReadingTests
{
    [Theory]
    [InlineData("AB-12", true)]
    [InlineData("AB-А12", false)]
    [InlineData("АБ-12", false)]
    [InlineData("12.34", false)]
    public void NameRefitRetainsDesignationEvidence(string designation, bool prefersEnglish)
    {
        var evidence = DesignationReading.FromOcr(designation, .45, .33);
        var original = new Candidate(designation, "Имя", 1, 0, default, "OCR", .45)
        {
            DesignationFromOcr = true,
            OcrDesignationReading = evidence,
            OcrScore = .33 + .80,
            NameOcrScore = .80,
        };

        var retry = original with { Name = "" };
        Assert.Equal(designation, retry.Designation);
        Assert.Equal(.45, retry.OcrDesignationReading?.Confidence);
        Assert.Equal(.33, retry.OcrDesignationReading?.Score);
        Assert.Equal(prefersEnglish, retry.OcrDesignationReading?.PreferEnglish);
    }

    [Fact]
    public void PdfDesignationHasNoInventedOcrEvidence()
    {
        var original = new Candidate("AB-12", "", 1, 0, default, "PDF", Verified: true);
        Assert.Null(original.OcrDesignationReading);
    }
}
