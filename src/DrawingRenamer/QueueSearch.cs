namespace DrawingRenamer;

internal static class QueueSearch
{
    public static bool Matches(DocumentRow row, string query)
    {
        query = query.Trim();
        return Contains(row.OriginalName, query) || Contains(row.Designation, query) ||
            Contains(row.DocumentName, query) || Contains(row.NewName, query);
    }

    public static DocumentRow[] MatchingPages(MergeProposal proposal, ISet<DocumentRow> actualRows, string query)
    {
        var groupMatches = Contains(proposal.Label, query.Trim());
        return proposal.Ordered.Where(row => actualRows.Contains(row) &&
            (groupMatches || Matches(row, query))).ToArray();
    }

    private static bool Contains(string value, string query) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
}
