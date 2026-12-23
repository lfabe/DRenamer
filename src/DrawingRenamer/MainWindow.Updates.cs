using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DrawingRenamer;

public sealed partial class MainWindow
{
    private static readonly Version Installed = typeof(MainWindow).Assembly.GetName().Version!;
    private static readonly GitHubUpdates Updates = new(new HttpClient { MaxResponseContentBufferSize = 1024 * 1024 });
    private readonly CancellationTokenSource updateLifetime = new();
    private AppRelease? availableUpdate;
    private bool checkingUpdates;
    private bool installing;

    private void StartUpdates()
    {
        if (AppStorage.IsPreview) return;
        if (Environment.GetCommandLineArgs() is [_, "--updated", var value] &&
            Guid.TryParseExact(value, "N", out var id) &&
            File.Exists(Path.Combine(StagePath(id), "backup", "release-files.txt")))
        {
            ViewModel.Message = $"Drawing Renamer обновлён до версии {Installed.ToString(3)}.";
            _ = Task.Run(() => CleanStage(StagePath(id)));
        }
        if (ViewModel.CheckUpdatesOnStartup) _ = CheckUpdatesAsync(automatic: true);
    }

    private async Task CheckUpdatesAsync(bool automatic)
    {
        if (AppStorage.IsPreview) return;
        checkingUpdates = true;
        UpdatesButton.Content = "Проверка обновлений…";
        UpdateCommands();
        try
        {
            availableUpdate = await Updates.CheckAsync(Installed, updateLifetime.Token);
            if (!closing && !automatic)
                ViewModel.Message = availableUpdate is null
                    ? $"Установлена актуальная версия Drawing Renamer {Installed.ToString(3)}."
                    : $"Доступна версия {availableUpdate.Version}. Нажмите «Обновить до {availableUpdate.Version}», чтобы посмотреть изменения.";
        }
        catch (Exception error)
        {
            App.Log.Warning("Update", "GitHub release check failed.", error);
            if (!automatic && !closing)
                ViewModel.Message = error is InvalidDataException ? error.Message :
                    "Не удалось проверить обновления. Проверьте подключение к GitHub и повторите позже.";
        }
        finally
        {
            checkingUpdates = false;
            if (!closing)
            {
                UpdatesButton.Content = availableUpdate is null ? "Обновления" : $"Обновить до {availableUpdate.Version}";
                UpdateCommands();
            }
        }
    }

    private async void UpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (AppStorage.IsPreview || !CanChangeDocuments || printWindow is not null || checkingUpdates || cropSearch is not null) return;
        if (availableUpdate is not { } release)
        {
            await CheckUpdatesAsync(automatic: false);
            return;
        }

        installing = true;
        UpdateCommands();
        var stage = StagePath(Guid.NewGuid());
        var handedOff = false;
        try
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "release-files.txt")))
            {
                ViewModel.Message = "Обновление доступно для переносимой версии. Распакуйте полный ZIP из GitHub Releases.";
                return;
            }
            if (!await ConfirmDialog($"Обновление до {release.Version}",
                $"Установлена версия {Installed.ToString(3)}. Программа скачает с GitHub {release.Size / 1048576d:F1} МБ, " +
                "проверит архив и перезапустится. Очередь, несохранённые правки и возможность отменить последнюю операцию будут потеряны." +
                $"\n\n{release.Notes}", "Установить") || closing) return;

            Directory.CreateDirectory(stage);
            if (!await PrepareUpdateAsync(release, stage) || closing) return;
            var source = Path.Combine(stage, GitHubUpdates.Folder);
            using var helper = Process.Start(new ProcessStartInfo(Path.Combine(source, "DrawingRenamer.Updater.exe"))
            {
                UseShellExecute = false, WorkingDirectory = source, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardInput = true,
                ArgumentList = { Environment.ProcessId.ToString() }
            }) ?? throw new IOException("Не удалось запустить модуль обновления.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if (await helper.StandardOutput.ReadLineAsync(timeout.Token) != "ready" || closing || ViewModel.Busy)
                throw new IOException("Модуль обновления не готов.");
            helper.StandardInput.WriteLine("install");
            handedOff = true;
            Close();
        }
        catch (Exception error)
        {
            App.Log.Error("Update", "Update preparation failed.", error);
            availableUpdate = null;
            if (!closing)
            {
                UpdatesButton.Content = "Обновления";
                ViewModel.Message = error is InvalidDataException ? error.Message :
                    "Не удалось подготовить обновление. Проверьте доступ к GitHub, свободное место и права записи в папку программы.";
            }
        }
        finally
        {
            if (!handedOff) _ = Task.Run(() => CleanStage(stage));
            installing = false;
            if (!closing) UpdateCommands();
        }
    }

    private async Task<bool> PrepareUpdateAsync(AppRelease release, string stage)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        var bar = new ProgressBar { Maximum = 100, Minimum = 0 };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Загрузка обновления…", Content = bar, CloseButtonText = "Отмена"
        };
        var ready = false;
        dialog.Closing += (_, _) => { if (!ready) cancel.Cancel(); };
        var shown = dialog.ShowAsync();
        var progress = new Progress<int>(value =>
        {
            if (closing || cancel.IsCancellationRequested) return;
            bar.Value = value;
            dialog.Title = value == 100 ? "Проверка и распаковка…" : $"Загрузка обновления · {value}%";
        });
        try
        {
            await Task.Run(() => Updates.DownloadAsync(release, stage, progress, cancel.Token));
            ready = !cancel.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            if (!closing)
            {
                dialog.Hide();
                await shown;
            }
        }
        return ready;
    }

    private static string StagePath(Guid id) => Path.Combine(AppContext.BaseDirectory, $".update-{id:N}");

    private static async Task CleanStage(string stage)
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(stage); attempt++)
        {
            try { Directory.Delete(stage, recursive: true); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9) App.Log.Warning("Update", "Could not remove temporary update files.", error);
                else await Task.Delay(500);
            }
        }
    }
}
