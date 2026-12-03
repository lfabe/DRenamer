namespace DrawingRenamer.Tests;

public sealed class QueueSearchTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("  SCAN-01  ")]
    [InlineData("абвг.123")]
    [InlineData("корпус")]
    [InlineData("NEW-NAME")]
    public void SearchFindsFileNamesAndRecognizedFieldsIgnoringCaseAndOuterSpaces(string query)
    {
        var row = new DocumentRow("scan-01.pdf")
        {
            Designation = "АБВГ.123.001", DocumentName = "Корпус", NewName = "new-name.pdf"
        };
        Assert.True(QueueSearch.Matches(row, query));
    }

    [Fact]
    public void SearchDoesNotMatchParentFoldersOrDiagnosticsAndPreservesRowState()
    {
        var row = new DocumentRow(Path.Combine("secret-folder", "scan.pdf"))
        {
            Designation = "A-01", DocumentName = "Корпус", Diagnostic = "secret-diagnostic", Included = false
        };
        Assert.False(QueueSearch.Matches(row, "secret"));
        Assert.False(QueueSearch.Matches(row, "нет совпадений"));
        Assert.True(QueueSearch.Matches(row, "корпус"));
        Assert.False(row.Included);
        Assert.Equal("A-01", row.Designation);
    }

    [Fact]
    public void GroupSearchKeepsOnlyMatchingMembersInSheetOrder()
    {
        var first = new DocumentRow("match-first.pdf") { SheetNumberText = "1" };
        var second = new DocumentRow("other.pdf") { SheetNumberText = "2" };
        var third = new DocumentRow("match-third.pdf") { SheetNumberText = "3" };
        var group = new MergeProposal("folder", "A-01", [third, second, first]);
        var actual = new HashSet<DocumentRow>(group.Pages);
        Assert.Equal(new[] { first, third }, QueueSearch.MatchingPages(group, actual, "match"));
        Assert.Empty(QueueSearch.MatchingPages(group, actual, "missing"));
        Assert.Equal(new[] { first, second, third }, QueueSearch.MatchingPages(group, actual, "A-01"));
        actual.Remove(first);
        Assert.Equal(new[] { second, third }, QueueSearch.MatchingPages(group, actual, ""));
        Assert.Equal(3, group.Pages.Length);
    }

    [Fact]
    public void SearchUsesTheCurrentValuesAfterEditingOrRenaming()
    {
        var row = new DocumentRow("old.pdf");
        Assert.False(QueueSearch.Matches(row, "корпус"));
        row.DocumentName = "Корпус";
        Assert.True(QueueSearch.Matches(row, "корпус"));
        row.Source = "new.pdf";
        Assert.False(QueueSearch.Matches(row, "old.pdf"));
        Assert.True(QueueSearch.Matches(row, "new.pdf"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchExpansionPreservesTheSavedGroupState(bool expanded)
    {
        var header = new DocumentRow("group") { MergeExpanded = expanded };
        header.SearchExpanded = true;
        Assert.False(header.CanToggleMerge);
        Assert.StartsWith("▾", header.GroupLabel);
        Assert.Equal(expanded, header.MergeExpanded);
        header.SearchExpanded = false;
        Assert.True(header.CanToggleMerge);
        Assert.StartsWith(expanded ? "▾" : "▸", header.GroupLabel);
        Assert.Equal(expanded, header.MergeExpanded);
    }
}
