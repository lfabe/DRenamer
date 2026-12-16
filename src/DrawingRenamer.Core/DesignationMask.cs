using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DrawingRenamer;

public sealed record DesignationMask(string Example, bool FixedPrefix)
{
    // A code is optional only after a space. Extra spaces and other separators remain significant.
    private static readonly Regex DocumentCode = new(
        @" (?:СБ|ВО|ТЧ|ГЧ|МЧ|УЧ|ЭЧ|ПЗ|ТУ|ПМ|РЭ|ИМ|ФО|ПС|ЭТ|ВП|ВД|ВМ|ВЭ|ВС|ВТ|ДП|ДЭ|ТО|ТБ|РР|БЧ|СМ|ТК|И|Р|П?[ЭГПКВЛРОЕС][1-7])\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Russian(char c) => c is >= 'А' and <= 'Я' or >= 'а' and <= 'я' or 'Ё' or 'ё';

    private static bool HasExecution(string text) => text.Length >= 4 && text[^3] == '-' &&
        char.IsAsciiDigit(text[^4]) && char.IsAsciiDigit(text[^2]) && char.IsAsciiDigit(text[^1]);

    private static string BasePart(string example)
    {
        var text = DocumentCode.Replace(example, "");
        return HasExecution(text) ? text[..^3] : text;
    }

    public static string? Error(string? example)
    {
        if (string.IsNullOrWhiteSpace(example)) return "Введите образец обозначения.";
        if (example.Length > 120) return "Допустимо до 120 символов.";
        if (example.Any(c => !Russian(c) && !char.IsAsciiDigit(c) && c is not (' ' or '.' or '-')))
            return "Используйте кириллицу, цифры, пробел, точку и дефис.";
        if (!char.IsLetterOrDigit(example[0]) || !char.IsLetterOrDigit(example[^1]) ||
            Regex.IsMatch(example, @"[ .-]{2}")) return "Между группами нужен один разделитель.";
        return null;
    }

    private readonly string body = BasePart(Example ?? "");
    private readonly int prefixLength = FixedPrefix ? (Example ?? "").TakeWhile(c => !char.IsAsciiDigit(c)).Count() : 0;

    [JsonIgnore]
    public string Pattern => string.Concat(body.Select((c, i) =>
        char.IsAsciiDigit(c) ? 'Ц' : Russian(c) && i >= prefixLength ? 'Б' : c));

    public static string? Warning(string value, IReadOnlyList<DesignationMask> masks)
    {
        if (masks.Count == 0 || string.IsNullOrWhiteSpace(value)) return null;
        var text = DocumentCode.Replace(value, "");
        var longest = -1;
        string? warning = null;
        foreach (var mask in masks)
        {
            var i = 0;
            while (i < text.Length && i < mask.body.Length && mask.Accepts(i, text[i])) i++;
            if (i == mask.body.Length && (i == text.Length || i == text.Length - 3 && HasExecution(text))) return null;
            if (i <= longest) continue;
            longest = i;
            var problem = i == mask.body.Length ? "лишние символы или неизвестный код документа" :
                mask.body[i] switch
                {
                    ' ' => "ожидается пробел",
                    '.' => "ожидается точка",
                    '-' => "ожидается дефис",
                    var c when char.IsAsciiDigit(c) => "ожидается цифра",
                    var c when i < mask.prefixLength => $"ожидается «{c}»",
                    _ => "ожидается буква кириллицы"
                };
            warning = $"Проверьте обозначение. Позиция {i + 1} — {problem}. Образец — {mask.Example}.";
        }
        return warning;
    }

    private bool Accepts(int index, char actual)
    {
        var expected = body[index];
        if (char.IsAsciiDigit(expected)) return char.IsAsciiDigit(actual);
        if (Russian(expected) && index >= prefixLength) return Russian(actual);
        return char.ToUpperInvariant(actual) == char.ToUpperInvariant(expected);
    }
}
