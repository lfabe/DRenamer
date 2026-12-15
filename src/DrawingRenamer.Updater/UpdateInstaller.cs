namespace DrawingRenamer;

internal static class UpdateInstaller
{
    // The old manifest grants permission to replace existing files. Only paths
    // enumerated inside the new package are ever used as destinations.
    internal static void Install(string source, string target, string stage, Action restart)
    {
        const string manifest = "release-files.txt";
        var owned = File.ReadLines(Path.Combine(target, manifest)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(source, path)).ToArray();
        var expected = File.ReadLines(Path.Combine(source, manifest)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!expected.SetEquals(files)) throw new InvalidDataException("Состав выпуска не совпадает со списком файлов.");
        foreach (var name in files)
        {
            var path = target;
            foreach (var part in name.Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, part);
                var attributes = new FileInfo(path).Attributes;
                if ((int)attributes != -1 && attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"В пути есть ссылка: {path}");
            }
            if (File.Exists(path) && !owned.Contains(name))
                throw new IOException($"Уже существует пользовательский файл: {path}");
        }

        var backup = Path.Combine(stage, "backup");
        var temp = Path.Combine(stage, "next.tmp");
        var changes = new Stack<(string Destination, string? Original)>();
        try
        {
            foreach (var name in files)
            {
                var destination = Path.Combine(target, name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(source, name), temp);
                string? original = null;
                if (owned.Contains(name) && File.Exists(destination))
                {
                    original = Path.Combine(backup, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Replace(temp, destination, original);
                }
                else File.Move(temp, destination);
                changes.Push((destination, original));
            }
            restart();
        }
        catch (Exception error)
        {
            List<Exception> failures = [];
            foreach (var (destination, original) in changes)
            {
                try
                {
                    if (original is null) File.Delete(destination);
                    else File.Move(original, destination, overwrite: true);
                }
                catch (Exception ex) { failures.Add(ex); }
            }
            if (failures.Count != 0)
                throw new AggregateException($"Восстановление не завершено. Резервные файлы в {backup}", [error, .. failures]);
            throw;
        }
    }
}
