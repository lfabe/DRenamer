using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DrawingRenamer.Tests;

public sealed class ReleaseUpgradeTests
{
    private const string Asset = GitHubUpdates.Folder + ".zip";
    private const string Latest = "https://api.github.com/repos/lfabe/DRenamer/releases/latest";

    // Discovery must report a skip when real archives were not supplied, rather than a false pass.
    private sealed class FixtureTheoryAttribute : TheoryAttribute
    {
        public FixtureTheoryAttribute(string variable)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
                Skip = $"{variable} not set; real Windows release archives are required.";
        }
    }

    [FixtureTheory("DRENAMER_RELEASE_FIXTURES")]
    [InlineData("1.16.0")]
    [InlineData("1.16.1")]
    public Task PublishedInstallationCanApplyCandidateWithoutChangingUserFiles(string oldVersion) =>
        VerifyUpgrade(oldVersion, "DRENAMER_RELEASE_FIXTURES", preview: false);

    [FixtureTheory("DRENAMER_PREVIEW_FIXTURES")]
    [InlineData("1.16.0")]
    [InlineData("1.16.1")]
    public Task PreviewIsNotAnAutomaticUpdateButItsPortableFilesCanBeInstalledOnACopy(string oldVersion) =>
        VerifyUpgrade(oldVersion, "DRENAMER_PREVIEW_FIXTURES", preview: true);

    private static async Task VerifyUpgrade(string oldVersion, string variable, bool preview)
    {
        var fixtures = Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException(variable);
        var candidateVersion = preview ? "1.17.0-preview.2" : "1.16.2";
        var candidate = Path.Combine(fixtures, Asset);
        var root = Directory.CreateTempSubdirectory("drenamer-upgrade-");
        try
        {
            var previous = Path.Combine(fixtures, oldVersion + ".zip");
            var previousDigest = oldVersion == "1.16.0"
                ? "516ac8cc07cf1a503c51a635506cce20574e7504b33380deea4c137bdd27c881"
                : "5dcef67cea70e49e7be98e0955246e097a916285c802e56757ee796273cf9704";
            Assert.Equal(previousDigest, Hash(previous));
            ZipFile.ExtractToDirectory(previous, root.FullName);
            var target = oldVersion == "1.16.0" ? Path.Combine(root.FullName, GitHubUpdates.Folder) : root.FullName;
            var app = Path.Combine(target, "DrawingRenamer.dll");
            Assert.Equal(oldVersion, FileVersion(app));
            var userFile = Path.Combine(target, "my-drawing.pdf");
            File.WriteAllText(userFile, "user data");
            var stage = Directory.CreateDirectory(Path.Combine(target, $".update-{Guid.NewGuid():N}")).FullName;
            var installed = Version.Parse(oldVersion + ".0");

            if (oldVersion == "1.16.0")
            {
                using var broken = new HttpClient(new ReleaseHandler(Path.Combine(fixtures, "1.16.1.zip"), "1.16.1"));
                var updater = new GitHubUpdates(broken);
                var update = Assert.IsType<AppRelease>(await updater.CheckAsync(installed, default));
                var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                    updater.DownloadAsync(update, stage, new Progress<int>(), default));
                Assert.Contains("Неожиданная структура", error.Message);
                Assert.Empty(Directory.GetFileSystemEntries(stage));
            }

            using var client = new HttpClient(new ReleaseHandler(candidate, candidateVersion, preview));
            var updates = new GitHubUpdates(client);
            var discovered = await updates.CheckAsync(installed, default);
            AppRelease release;
            if (preview)
            {
                // A prerelease MUST NOT be offered to an installed stable app. Test the real download and
                // installation primitives separately against this intentionally chosen offline test asset.
                Assert.Null(discovered);
                release = new(new Version(1, 17, 0), "", AssetUri(candidateVersion), new FileInfo(candidate).Length, Hash(candidate));
            }
            else release = Assert.IsType<AppRelease>(discovered);
            await updates.DownloadAsync(release, stage, new Progress<int>(), default);
            var source = Path.Combine(stage, GitHubUpdates.Folder);
            var restartRequested = false;
            UpdateInstaller.Install(source, target, stage, () => restartRequested = true);
            Assert.True(restartRequested);
            Assert.Equal(preview ? "1.17.0" : "1.16.2", FileVersion(app));
            Assert.Equal(candidateVersion, FileVersionInfo.GetVersionInfo(app).ProductVersion?.Split('+')[0]);
            Assert.Equal(preview, File.Exists(Path.Combine(target, "DrawingRenamer.preview")));
            if (preview) Assert.True(File.Exists(Path.Combine(target, "docs", "auto-pdf-workers.md")));
            Assert.Equal("user data", File.ReadAllText(userFile));
            foreach (var path in File.ReadLines(Path.Combine(source, "release-files.txt")))
                Assert.Equal(Hash(Path.Combine(source, path)), Hash(Path.Combine(target, path)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static string FileVersion(string path)
    {
        var v = FileVersionInfo.GetVersionInfo(path);
        return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static Uri AssetUri(string version) =>
        new($"https://github.com/lfabe/DRenamer/releases/download/v{version}/{Asset}");

    private sealed class ReleaseHandler(string zip, string version, bool preview = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = AssetUri(version).AbsoluteUri;
            HttpContent content;
            if (request.RequestUri!.AbsoluteUri == Latest)
                content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = $"v{version}", draft = false, prerelease = preview, body = "",
                    assets = new[] { new
                    {
                        name = Asset, state = "uploaded", browser_download_url = url,
                        size = new FileInfo(zip).Length, digest = "sha256:" + Hash(zip)
                    } }
                }));
            else
            {
                Assert.Equal(url, request.RequestUri.AbsoluteUri);
                content = new StreamContent(File.OpenRead(zip));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
