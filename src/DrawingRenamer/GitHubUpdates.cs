using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace DrawingRenamer;

internal sealed record AppRelease(Version Version, string Notes, Uri Download, long Size, string Sha256);

internal sealed class GitHubUpdates(HttpClient client)
{
    internal const string Folder = "DrawingRenamer-win-x64";
    private const string Asset = Folder + ".zip";
    private const string Latest = "https://api.github.com/repos/lfabe/DRenamer/releases/latest";

    public async Task<AppRelease?> CheckAsync(Version installed, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd($"DrawingRenamer/{installed}");
        using var response = await client.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        var release = json.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is not ['v', ..] || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("Не удалось определить версию выпуска.");
        if (version <= installed) return null;

        var url = $"https://github.com/lfabe/DRenamer/releases/download/{tag}/{Asset}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset || asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("browser_download_url").GetString() != url) continue;
            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.GetProperty("digest").GetString();
            if (size is <= 0 or > 512 * 1024 * 1024 || digest is not { Length: 71 } ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit)) break;
            return new(version, release.GetProperty("body").GetString() ?? "", new(url), size, digest[7..]);
        }
        throw new InvalidDataException("В выпуске отсутствует готовый архив Windows x64 с контрольной суммой SHA-256.");
    }

    public async Task DownloadAsync(AppRelease release, string stage, IProgress<int> progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        token = timeout.Token;
        using var response = await client.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var file = new FileStream(Path.Combine(stage, Asset), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        var buffer = new byte[81920];
        var percent = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (file.Length + count > release.Size) throw new InvalidDataException("Размер архива больше заявленного.");
            await file.WriteAsync(buffer.AsMemory(0, count), token);
            var current = (int)(100 * file.Length / release.Size);
            if (current != percent) progress.Report(percent = current);
        }
        file.Position = 0;
        if (file.Length != release.Size ||
            !Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Размер или контрольная сумма архива не совпадает с данными GitHub.");
        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        Extract(archive, stage, token);
        var dll = Path.Combine(stage, Folder, "DrawingRenamer.dll");
        var version = FileVersionInfo.GetVersionInfo(dll);
        if (new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) != release.Version)
            throw new InvalidDataException("Версия приложения в архиве не совпадает с версией выпуска.");
    }

    private static void Extract(ZipArchive archive, string stage, CancellationToken token)
    {
        const string prefix = Folder + "/";
        long total = 0;
        if (archive.Entries.Count > 10000) throw new InvalidDataException("Слишком много файлов в архиве.");
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(s => s.EndsWith('.') || s.EndsWith(' ')) ||
                entry.Length > 1024L * 1024 * 1024 - total)
                throw new InvalidDataException("Неожиданная структура или размер архива.");
            total += entry.Length;
        }
        foreach (var required in new[] { "DrawingRenamer.exe", "DrawingRenamer.dll", "DrawingRenamer.pri",
            "DrawingRenamer.Updater.exe", "DrawingRenamer.Updater.dll", "DrawingRenamer.Updater.runtimeconfig.json",
            "release-files.txt", "coreclr.dll", "pdfium.dll", "onnxruntime.dll",
            "ppocr/en_PP-OCRv5_rec_mobile.onnx", "ppocr/eslav_PP-OCRv5_rec_mobile.onnx" })
            if (archive.GetEntry(prefix + required) is not { Length: > 0 })
                throw new InvalidDataException($"В архиве отсутствует {required}.");
        token.ThrowIfCancellationRequested();
        archive.ExtractToDirectory(stage);
        token.ThrowIfCancellationRequested();
    }
}
