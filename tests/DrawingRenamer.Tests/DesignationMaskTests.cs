namespace DrawingRenamer.Tests;

public sealed class DesignationMaskTests
{
    private const string Sample = "ПЭ.ВП-0711.130.06.100";
    private static readonly DesignationMask Mask = new(Sample, false);

    [Theory]
    [InlineData(Sample)]
    [InlineData("КК.ВМ-0102.123.99.000-01 СБ")]
    [InlineData(Sample + " Э3")]
    [InlineData(Sample + "-12")]
    [InlineData(Sample + " ГЧ")]
    [InlineData(Sample + " С3")]
    public void AllowsVariationsAndOptionalSuffixes(string value)
    {
        var fromExecution = new DesignationMask(Sample + "-01 СБ", false);
        Assert.Equal("ББ.ББ-ЦЦЦЦ.ЦЦЦ.ЦЦ.ЦЦЦ", fromExecution.Pattern);
        Assert.Null(DesignationMask.Warning(value, [fromExecution]));
    }

    [Theory]
    [InlineData("7Э.ВП-0711.130.06.100", "1 — ожидается буква")]
    [InlineData("ПЭ.BП-0711.130.06.100", "4 — ожидается буква")]
    [InlineData("ПЭ.ВП-0711.13О.06.100", "14 — ожидается цифра")]
    [InlineData("ПЭ.ВП-0711.130.6.100", "17 — ожидается цифра")]
    [InlineData("ПЭ.ВП 0711.130.06.100", "6 — ожидается дефис")]
    [InlineData("ПЭ.ВП-0711130.06.100", "11 — ожидается точка")]
    [InlineData(Sample + " ХХ", "неизвестный код")]
    [InlineData(Sample + "-1", "лишние символы")]
    [InlineData(Sample + "  СБ", "лишние символы")]
    public void ExplainsFirstMismatch(string value, string reason) =>
        Assert.Contains(reason, DesignationMask.Warning(value, [Mask]));

    [Fact]
    public void PrefixAndSpaceAreCheckedAgainstTheClosestExample()
    {
        DesignationMask[] masks = [new(Sample, true), new("КК ВМ 01.02.03.00.000", true)];
        Assert.Null(DesignationMask.Warning("КК ВМ 01.02.03.01.000 СБ", masks));
        Assert.Contains("ожидается пробел", DesignationMask.Warning("КК.ВМ 01.02.03.01.000", masks));
        Assert.Contains("ожидается «П»", DesignationMask.Warning("НЭ.ВП-0711.130.06.100", masks));
    }

    [Theory]
    [InlineData("")]
    [InlineData("АБ..001")]
    [InlineData("АБ/001")]
    [InlineData("AB.001")]
    [InlineData("АБ-")]
    public void RejectsInvalidExamples(string example) => Assert.NotNull(DesignationMask.Error(example));

    [Fact]
    public void WarningsTrackEditsAndSettingsWithoutChangingConfirmationOrText()
    {
        var model = new MainViewModel();
        var row = new DocumentRow("one.pdf") { Designation = "7Э.ВП-0711.130.06.100", Confirmed = true };
        model.Rows.Add(row);
        model.DesignationMasks.Add(Mask);
        Assert.False(row.HasDesignationWarning);
        model.CheckDesignations = true;
        Assert.True(row.HasDesignationWarning);
        Assert.True(row.Confirmed);
        Assert.Equal("7Э.ВП-0711.130.06.100", row.Designation);
        row.Designation = Sample;
        Assert.False(row.HasDesignationWarning);
        var other = new DocumentRow("two.pdf");
        model.Rows.Add(other);
        Assert.False(other.HasDesignationWarning);
        other.Designation = "ГСДФ.123456.001";
        Assert.True(other.HasDesignationWarning);
        model.DesignationMasks.Add(new(other.Designation, false));
        Assert.False(other.HasDesignationWarning);
        model.DesignationMasks.RemoveAt(1);
        Assert.True(other.HasDesignationWarning);
        model.CheckDesignations = false;
        Assert.False(other.HasDesignationWarning);
    }
}
