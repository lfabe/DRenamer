namespace DrawingRenamer;

internal sealed record PrintPlacement(int Page, int Turn, double X, double Y, double Width, double Height,
    double ClipX, double ClipY, double ClipWidth, double ClipHeight);
internal sealed record PrintSheet(PrintPlacement[] Placements, string Label);
internal sealed record PrintLayoutOptions(int Mode, int ScaleMode, double Scale, int Columns, int Rows,
    bool VerticalOrder, bool AutoRotate, double Overlap, bool LargeOnly, int BookletSide, bool RightBinding,
    int FromSheet = 1, int ToSheet = int.MaxValue);

internal static class PrintLayout
{
    internal static IEnumerable<PrintSheet> Copies(PrintSheet[] plan, int copies, bool collate, bool duplex)
    {
        if (plan.Length == 0 || copies is < 1 or > 999) throw new ArgumentException("Недопустимое число копий или страниц.");
        if (collate)
        {
            for (var copy = 0; copy < copies; copy++)
            {
                foreach (var side in plan) yield return side;
                if (duplex && plan.Length % 2 == 1) yield return new([], "");
            }
        }
        else
        {
            var step = duplex ? 2 : 1;
            for (var index = 0; index < plan.Length; index += step)
                for (var copy = 0; copy < copies; copy++)
                {
                    yield return plan[index];
                    if (duplex) yield return index + 1 < plan.Length ? plan[index + 1] : new([], "");
                }
        }
    }

    internal static PrintSheet[] Build(int[] pages, IReadOnlyDictionary<int, (double Width, double Height)> sizes,
        double paperW, double paperH, double x, double y, double width, double height, PrintLayoutOptions options)
    {
        if (pages.Length == 0) throw new ArgumentException("Нет страниц для печати.");
        if (width <= 0 || height <= 0 || !double.IsFinite(options.Scale) || options.Scale is < .1 or > 10)
            throw new ArgumentException("Недопустимый масштаб или печатная область.");
        var result = new List<PrintSheet>();
        PrintPlacement Fit(int number, double cx, double cy, double cw, double ch, bool fit)
        {
            var size = sizes[number];
            var turn = options.AutoRotate && Math.Min(cw / size.Height, ch / size.Width) > Math.Min(cw / size.Width, ch / size.Height) ? 1 : 0;
            var (pw, ph) = turn == 0 ? size : (size.Height, size.Width);
            var scale = Math.Min(cw / pw, ch / ph);
            if (!fit)
                scale = options.ScaleMode switch { 0 => scale, 1 => 1, 2 => Math.Min(1, scale), _ => options.Scale };
            return new(number, turn, cx + (cw - pw * scale) / 2, cy + (ch - ph * scale) / 2,
                pw * scale, ph * scale, cx, cy, cw, ch);
        }

        switch (options.Mode)
        {
            case 0:
                foreach (var number in pages)
                {
                    var item = Fit(number, x, y, width, height, false);
                    if (options.ScaleMode is 1 or 3)
                        item = item with { X = (paperW - item.Width) / 2, Y = (paperH - item.Height) / 2 };
                    result.Add(new([item], $"Страница {number}"));
                }
                break;
            case 1:
                var overlap = options.Overlap;
                if (!double.IsFinite(overlap) || overlap < 0 || overlap >= Math.Min(width, height) / 2)
                    throw new ArgumentException("Нахлёст должен быть меньше половины печатной области.");
                foreach (var number in pages)
                {
                    var size = sizes[number];
                    var pw = size.Width * options.Scale;
                    var ph = size.Height * options.Scale;
                    if (options.LargeOnly && pw <= width && ph <= height)
                    {
                        result.Add(new([new(number, 0, x + (width-pw)/2, y + (height-ph)/2, pw, ph,
                            x, y, width, height)], $"Страница {number}"));
                        continue;
                    }
                    var cols = Math.Max(1, (int)Math.Ceiling((pw - overlap) / (width - overlap) - 1e-8));
                    var rows = Math.Max(1, (int)Math.Ceiling((ph - overlap) / (height - overlap) - 1e-8));
                    if ((long)cols * rows + result.Count > 10000) throw new ArgumentException("Постер содержит слишком много листов. Уменьшите масштаб.");
                    for (var row = 0; row < rows; row++)
                        for (var col = 0; col < cols; col++)
                            result.Add(new([new(number, 0, x - col * (width - overlap), y - row * (height - overlap),
                                pw, ph, x, y, width, height)], $"Стр. {number} · фрагмент {col + 1}/{cols}, {row + 1}/{rows}"));
                }
                break;
            case 2:
                if (options.Columns is < 1 or > 10 || options.Rows is < 1 or > 10)
                    throw new ArgumentException("Количество строк и столбцов должно быть от 1 до 10.");
                var perSheet = options.Columns * options.Rows;
                foreach (var group in pages.Chunk(perSheet))
                {
                    var placements = new List<PrintPlacement>();
                    for (var i = 0; i < group.Length; i++)
                    {
                        var col = options.VerticalOrder ? i / options.Rows : i % options.Columns;
                        var row = options.VerticalOrder ? i % options.Rows : i / options.Columns;
                        placements.Add(Fit(group[i], x + col * width / options.Columns, y + row * height / options.Rows,
                            width / options.Columns, height / options.Rows, true));
                    }
                    result.Add(new(placements.ToArray(), $"Страницы {string.Join(", ", group)}"));
                }
                break;
            case 3:
                var padded = ((pages.Length + 3) / 4) * 4;
                if (options.FromSheet < 1 || options.ToSheet < options.FromSheet || options.FromSheet > padded / 4)
                    throw new ArgumentException("Укажите допустимый диапазон листов брошюры.");
                for (var sheet = 0; sheet < padded / 4; sheet++)
                    for (var side = 0; side < 2; side++)
                    {
                        if (sheet + 1 < options.FromSheet || sheet + 1 > options.ToSheet) continue;
                        if (options.BookletSide == 1 && side == 1 || options.BookletSide == 2 && side == 0) continue;
                        var pair = side == 0 ? new[] { padded - 1 - sheet * 2, sheet * 2 }
                            : new[] { sheet * 2 + 1, padded - 2 - sheet * 2 };
                        if (options.RightBinding) Array.Reverse(pair);
                        var items = new List<PrintPlacement>();
                        for (var i = 0; i < 2; i++)
                            if (pair[i] < pages.Length)
                                items.Add(Fit(pages[pair[i]], x + i * width / 2, y, width / 2, height, true));
                        result.Add(new(items.ToArray(), $"Лист {sheet + 1} · {(side == 0 ? "лицо" : "оборот")}"));
                    }
                break;
            default: throw new ArgumentException("Выберите режим печати.");
        }
        return result.ToArray();
    }
}
