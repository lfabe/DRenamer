using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DrawingRenamer.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string stage = Directory.CreateTempSubdirectory("drawing-update-").FullName;
    private const string Asset = "DrawingRenamer-win-x64.zip";
    private static readonly Version Current = new(1, 9, 0, 0);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(reply(request));
    }

    private static async Task<AppRelease?> Check(string tag = "v1.10.0", bool draft = false, bool preview = false,
        string asset = Asset, string? digest = null, string? url = null)
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal("https://api.github.com/repos/lfabe/DRenamer/releases/latest", request.RequestUri!.AbsoluteUri);
            Assert.NotEmpty(request.Headers.UserAgent);
            var body = JsonSerializer.Serialize(new
            {
                tag_name = tag, draft, prerelease = preview, body = "Описание",
                assets = new[] { new
                {
                    name = asset, state = "uploaded", size = 123, digest = digest ?? "sha256:" + new string('b', 64),
                    browser_download_url = url ?? $"https://github.com/lfabe/DRenamer/releases/download/{tag}/{asset}"
                } }
            });
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
        return await new GitHubUpdates(client).CheckAsync(Current, default);
    }

    [Fact]
    public async Task SelectsNewerStableWindowsReleaseByNumericVersion()
    {
        var update = Assert.IsType<AppRelease>(await Check());
        Assert.Equal(new Version(1, 10, 0), update.Version);
        Assert.Equal("Описание", update.Notes);
        Assert.Equal(123, update.Size);
        Assert.Equal(new string('b', 64), update.Sha256);
        Assert.Null(await Check("v1.9.0"));
        Assert.Null(await Check("v1.8.99"));
        Assert.Null(await Check(draft: true));
        Assert.Null(await Check(preview: true));
    }

    [Fact]
    public async Task RejectsUnknownAssetsAndMalformedReleases()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(asset: "other.zip"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(digest: "sha256:" + new string('z', 64)));
        await Assert.ThrowsAsync<InvalidDataException>(() => Check(url: "https://example.com/" + Asset));
        await Assert.ThrowsAsync<InvalidDataException>(() => Check("v1.11.0-rc"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task WrongSizeOrDigestStopsBeforeExtraction(int lengthDifference)
    {
        byte[] bytes = "invalid zip"u8.ToArray();
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var release = (await Check())! with { Size = bytes.Length + lengthDifference };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GitHubUpdates(client).DownloadAsync(release, stage, new Progress<int>(), default));
        Assert.Contains("размер", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFileSystemEntries(stage));
    }

    [Theory]
    [InlineData("outside.txt")]
    [InlineData("DrawingRenamer-win-x64/../outside.txt")]
    [InlineData("DrawingRenamer-win-x64/..\\outside.txt")]
    [InlineData("DrawingRenamer-win-x64/data:stream")]
    [InlineData("DrawingRenamer-win-x64/file.txt")]
    public async Task RejectsUnexpectedPathsAndIncompletePackages(string path)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var file = archive.CreateEntry(path).Open();
            file.WriteByte(1);
        }
        var bytes = stream.ToArray();
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var release = (await Check())! with { Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GitHubUpdates(client).DownloadAsync(release, stage, new Progress<int>(), default));
        Assert.Empty(Directory.GetFileSystemEntries(stage));
    }

    private (string Source, string Target) Setup()
    {
        var source = Directory.CreateDirectory(Path.Combine(stage, "new")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(stage, "old")).FullName;
        foreach (var folder in new[] { source, target })
        {
            File.WriteAllText(Path.Combine(folder, "program"), folder);
            File.WriteAllLines(Path.Combine(folder, "release-files.txt"), ["program", "release-files.txt"]);
        }
        File.WriteAllText(Path.Combine(target, "drawing.pdf"), "personal");
        File.WriteAllText(Path.Combine(source, "added"), "new");
        File.AppendAllLines(Path.Combine(source, "release-files.txt"), ["added"]);
        return (source, target);
    }

    [Fact]
    public async Task VerifiedPackageIsExtractedOnlyForMatchingAssemblyVersion()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var assembly = typeof(UpdateTests).Assembly;
            const string root = GitHubUpdates.Folder + "/";
            archive.CreateEntryFromFile(assembly.Location, root + "DrawingRenamer.dll");
            foreach (var name in new[] { "DrawingRenamer.exe", "DrawingRenamer.pri", "DrawingRenamer.Updater.exe",
                "DrawingRenamer.Updater.dll", "DrawingRenamer.Updater.runtimeconfig.json", "release-files.txt",
                "coreclr.dll", "pdfium.dll", "onnxruntime.dll", "ppocr/en_PP-OCRv5_rec_mobile.onnx",
                "ppocr/eslav_PP-OCRv5_rec_mobile.onnx" })
            {
                using var file = archive.CreateEntry(root + name).Open();
                file.WriteByte(1);
            }
        }
        var bytes = stream.ToArray();
        using var client = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var updates = new GitHubUpdates(client);
        var release = (await Check())! with
        {
            Version = new Version(typeof(UpdateTests).Assembly.GetName().Version!.ToString(3)),
            Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
        };
        await updates.DownloadAsync(release, stage, new Progress<int>(), default);
        Assert.True(File.Exists(Path.Combine(stage, GitHubUpdates.Folder, "DrawingRenamer.dll")));
        var other = Directory.CreateDirectory(Path.Combine(stage, "other")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAsync(
            release with { Version = new Version(99, 0, 0) }, other, new Progress<int>(), default));
    }

    [Fact]
    public async Task CancellationLeavesNoDownloadOnDisk()
    {
        using var cancel = new CancellationTokenSource();
        using var client = new HttpClient(new Handler(_ =>
        {
            cancel.Cancel();
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[123]) };
        }));
        var release = (await Check())!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GitHubUpdates(client).DownloadAsync(release, stage, new Progress<int>(), cancel.Token));
        Assert.Empty(Directory.GetFileSystemEntries(stage));
    }

    [Fact]
    public void ReplacesPackageFilesBeforeRestartAndPreservesUserFiles()
    {
        var (source, target) = Setup();
        var restarted = false;
        UpdateInstaller.Install(source, target, stage, () =>
        {
            Assert.Equal(source, File.ReadAllText(Path.Combine(target, "program")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "added")));
            restarted = true;
        });
        Assert.True(restarted);
        Assert.Equal("personal", File.ReadAllText(Path.Combine(target, "drawing.pdf")));
    }

    [Fact]
    public void RollsBackChangedAndNewFilesWhenRestartFails()
    {
        var (source, target) = Setup();
        Assert.Throws<IOException>(() => UpdateInstaller.Install(source, target, stage, () => throw new IOException("restart")));
        AssertOriginal(target);
    }

    [Fact]
    public void LockedFilePreventsRestartAndRestoresEarlierChanges()
    {
        var (source, target) = Setup();
        using (File.Open(Path.Combine(target, "program"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => UpdateInstaller.Install(source, target, stage, () => Assert.Fail()));
        AssertOriginal(target);
    }

    [Fact]
    public void DoesNotOverwriteFileOutsidePreviousManifest()
    {
        var (source, target) = Setup();
        File.WriteAllText(Path.Combine(source, "drawing.pdf"), "package");
        File.AppendAllLines(Path.Combine(source, "release-files.txt"), ["drawing.pdf"]);
        Assert.Throws<IOException>(() => UpdateInstaller.Install(source, target, stage, () => Assert.Fail()));
        AssertOriginal(target);
    }

    private static void AssertOriginal(string target)
    {
        Assert.Equal(target, File.ReadAllText(Path.Combine(target, "program")));
        Assert.Equal("personal", File.ReadAllText(Path.Combine(target, "drawing.pdf")));
        Assert.False(File.Exists(Path.Combine(target, "added")));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(target, "release-files.txt")).Length);
    }

    public void Dispose() => Directory.Delete(stage, recursive: true);
}
