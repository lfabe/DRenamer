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

    [Theory]
    [InlineData("1.16.0")]
    [InlineData("1.16.1")]
    public async Task PublishedInstallationCanApplyCandidateWithoutChangingUserFiles(string oldVersion)
    {
        var fixtures = Environment.GetEnvironmentVariable("DRENAMER_RELEASE_FIXTURES");
        if (fixtures is null) return; // Runs with real release archives in the Windows packaging job.
        var candidate = Path.Combine(fixtures, Asset);
        var root = Directory.CreateTempSubdirectory("drenamer-upgrade-");
        try
        {
            var previous = Path.Combine(fixtures, oldVersion + ".zip");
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

            using var client = new HttpClient(new ReleaseHandler(candidate, "1.16.2"));
            var updates = new GitHubUpdates(client);
            var release = Assert.IsType<AppRelease>(await updates.CheckAsync(installed, default));
            await updates.DownloadAsync(release, stage, new Progress<int>(), default);
            var source = Path.Combine(stage, GitHubUpdates.Folder);
            var restartRequested = false;
            UpdateInstaller.Install(source, target, stage, () => restartRequested = true);
            Assert.True(restartRequested);
            Assert.Equal("1.16.2", FileVersion(app));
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

    private sealed class ReleaseHandler(string zip, string version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = $"https://github.com/lfabe/DRenamer/releases/download/v{version}/{Asset}";
            HttpContent content;
            if (request.RequestUri!.AbsoluteUri == Latest)
                content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = $"v{version}", draft = false, prerelease = false, body = "",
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
