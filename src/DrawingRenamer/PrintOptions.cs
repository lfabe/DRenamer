namespace DrawingRenamer;

internal static class PrintOptions
{
    internal static int[] Pages(string text, int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        if (string.IsNullOrWhiteSpace(text)) return Enumerable.Range(1, count).ToArray();
        var result = new SortedSet<int>();
        foreach (var part in text.Split(','))
        {
            var range = part.Trim().Split('-');
            if (range.Length is < 1 or > 2 || !int.TryParse(range[0], out var first) ||
                !int.TryParse(range[^1], out var last) || first < 1 || last < first || last > count)
                throw new ArgumentException($"Укажите страницы от 1 до {count}, например 1-3, 5.");
            for (var page = first; page <= last; page++) result.Add(page);
        }
        return result.ToArray();
    }

    internal static (double X, double Y, double Width, double Height) Place(
        double pageW, double pageH, double paperW, double paperH,
        double printableX, double printableY, double printableW, double printableH, bool fit)
    {
        var scale = fit ? Math.Min(printableW / pageW, printableH / pageH) : 1;
        return fit
            ? (printableX + (printableW - pageW * scale) / 2, printableY + (printableH - pageH * scale) / 2, pageW * scale, pageH * scale)
            : ((paperW - pageW) / 2, (paperH - pageH) / 2, pageW, pageH);
    }
}
