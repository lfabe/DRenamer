namespace DrawingRenamer.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("drawing-settings-").FullName;
    private string SettingsFile => Path.Combine(folder, "settings.json");

    [Fact]
    public async Task SaveRestoresAllSettingsInANewSession()
    {
        var templatePath = Path.Combine(folder, "templates.json");
        (TitleTemplate.Defaults[0] with { Name = "Saved template" }).Save(templatePath, newFile: true);
        var first = new MainViewModel(SettingsFile) { ThemeIndex = 2, SeparatorInput = " - ", OcrEnabled = false, Languages = "eng" };
        first.SetTemplates(templatePath);
        first.SetScannerFolder(folder);
        first.ScannerWatchEnabled = true;
        first.ScannerCreatedAfter = DateTimeOffset.Now.AddHours(-3);
        first.SplitScanBatches = true;
        Assert.True(first.ParallelPdfAnalysis);
        first.ParallelPdfAnalysis = false;
        first.AutoPrepareScans = true;
        first.RequireName = true;
        first.CheckDesignations = true;
        first.DesignationMasks.Add(new("КК ВМ 01.02.03.00.000", true));
        first.CheckUpdatesOnStartup = false;
        await first.SaveSettingsAsync();
        Assert.True(File.Exists(SettingsFile));

        var restored = new MainViewModel(SettingsFile);
        await restored.LoadSettingsAsync();
        Assert.Equal(2, restored.ThemeIndex);
        Assert.Equal(" - ", restored.SeparatorInput);
        Assert.False(restored.OcrEnabled);
        Assert.Equal("eng", restored.Languages);
        Assert.Equal(2, restored.LanguageIndex);
        Assert.Equal(templatePath, restored.TemplatePath);
        Assert.Equal(folder, restored.ScannerFolderLabel);
        Assert.True(restored.ScannerWatchEnabled);
        Assert.Equal(first.ScannerCreatedAfter, restored.ScannerCreatedAfter);
        Assert.True(restored.SplitScanBatches);
        Assert.True(restored.AutoPrepareScans);
        Assert.False(restored.ParallelPdfAnalysis);
        Assert.True(restored.RequireName);
        Assert.True(restored.CheckDesignations);
        Assert.Equal("КК ВМ ЦЦ.ЦЦ.ЦЦ.ЦЦ.ЦЦЦ", Assert.Single(restored.DesignationMasks).Pattern);
        Assert.False(restored.CheckUpdatesOnStartup);
        Assert.Contains("Saved template", (await restored.LoadRecognitionOptionsAsync()).Templates!.Select(t => t.Name));
    }

    [Theory]
    [InlineData("{}", 2)]
    [InlineData("{\"ParallelPdfAnalysis\":false}", 1)]
    [InlineData("{\"ParallelPdfAnalysis\":true}", 2)]
    [InlineData("{\"ParallelPdfAnalysis\":false,\"PdfWorkerLimit\":16}", 16)]
    [InlineData("{\"ParallelPdfAnalysis\":false,\"PdfWorkerLimit\":3}", 1)]
    [InlineData("{\"PdfWorkerLimit\":99}", 2)]
    public async Task LegacySettingsMigrateAndInvalidLimitsDoNotEnableHighParallelism(string json, int expected)
    {
        File.WriteAllText(SettingsFile, json);
        var model = new MainViewModel(SettingsFile);
        await model.LoadSettingsAsync();
        Assert.Equal(expected, model.PdfWorkerLimit);
        model.PdfWorkerIndex = -1; // An unselected ComboBox must not change the setting.
        model.PdfWorkerLimit = 12;
        Assert.Equal(expected, model.PdfWorkerLimit);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 0)]
    public async Task EveryListedWorkerModeRoundTripsThroughSettings(int index, int limit)
    {
        var model = new MainViewModel(SettingsFile) { PdfWorkerIndex = index };
        Assert.Equal(limit, model.PdfWorkerLimit);
        await model.SaveSettingsAsync();
        var restored = new MainViewModel(SettingsFile);
        await restored.LoadSettingsAsync();
        Assert.Equal(index, restored.PdfWorkerIndex);
        Assert.Equal(limit, restored.PdfWorkerLimit);
        Assert.Equal(limit != 1, AppSettingsStore.Load(SettingsFile).ParallelPdfAnalysis); // Older preview can still read it.
    }

    [Fact]
    public async Task EditsAreNotPersistedUntilSaveIsPressed()
    {
        var first = new MainViewModel(SettingsFile) { SeparatorInput = "   ", Languages = "rus+eng" };
        await first.SaveSettingsAsync();
        first.SeparatorInput = "#";
        first.Languages = "eng";
        var restored = new MainViewModel(SettingsFile);
        await restored.LoadSettingsAsync();
        Assert.Equal("   ", restored.SeparatorInput);
        Assert.Equal("rus+eng", restored.Languages);
    }

    [Fact]
    public async Task InvalidSeparatorCannotOverwriteSavedSettings()
    {
        var model = new MainViewModel(SettingsFile) { SeparatorInput = "#" };
        await model.SaveSettingsAsync();
        var saved = File.ReadAllBytes(SettingsFile);
        model.SeparatorInput = "_уу";
        await model.SaveSettingsAsync();
        Assert.Equal(saved, File.ReadAllBytes(SettingsFile));
        Assert.Equal(model.SeparatorError, model.SettingsMessage);
    }

    [Fact]
    public async Task ResetClearsInvalidInputAndPersistsEveryDefault()
    {
        var templatePath = Path.Combine(folder, "templates.json");
        TitleTemplate.Defaults[0].Save(templatePath, newFile: true);
        var model = new MainViewModel(SettingsFile) { ThemeIndex = 1, SeparatorInput = "#", OcrEnabled = false, Languages = "rus+eng" };
        model.SetTemplates(templatePath);
        model.SetScannerFolder(folder);
        model.ScannerWatchEnabled = true;
        model.AutoPrepareScans = true;
        model.RequireName = true;
        model.CheckUpdatesOnStartup = false;
        await model.SaveSettingsAsync();
        model.SeparatorInput = "_уу";
        await model.ResetSettingsAsync();
        AssertDefaults(model);
        Assert.True(File.Exists(templatePath));
        var restored = new MainViewModel(SettingsFile);
        await restored.LoadSettingsAsync();
        AssertDefaults(restored);
    }

    [Fact]
    public async Task CorruptSettingsUseDefaultsAndReportTheProblem()
    {
        File.WriteAllText(SettingsFile, "{broken json");
        var model = new MainViewModel(SettingsFile);
        await model.LoadSettingsAsync();
        AssertDefaults(model);
        Assert.Contains("по умолчанию", model.SettingsMessage);
    }

    [Fact]
    public async Task MissingCustomTemplateDoesNotDiscardOtherSavedSettings()
    {
        var templatePath = Path.Combine(folder, "templates.json");
        TitleTemplate.Defaults[0].Save(templatePath, newFile: true);
        var model = new MainViewModel(SettingsFile) { SeparatorInput = " - ", ThemeIndex = 2 };
        model.SetTemplates(templatePath);
        await model.SaveSettingsAsync();
        File.Delete(templatePath);
        var restored = new MainViewModel(SettingsFile);
        await restored.LoadSettingsAsync();
        Assert.Equal(" - ", restored.SeparatorInput);
        Assert.Equal(2, restored.ThemeIndex);
        Assert.Null(restored.TemplatePath);
        Assert.Contains("шаблон", restored.SettingsMessage);
    }

    [Fact]
    public async Task OversizedMasksLeaveLastSavedSettingsReadable()
    {
        var model = new MainViewModel(SettingsFile) { ThemeIndex = 2 };
        await model.SaveSettingsAsync();
        for (var i = 1; i <= 150; i++)
            model.DesignationMasks.Add(new(new string('А', 100) + i, true));
        await model.SaveSettingsAsync();
        Assert.Contains("слишком велик", model.SettingsMessage);
        Assert.Equal(2, AppSettingsStore.Load(SettingsFile).ThemeIndex);
    }

    [Fact]
    public async Task SaveFailureIsVisibleAndDoesNotReportSuccess()
    {
        var model = new MainViewModel(folder) { SeparatorInput = "#" };
        await model.SaveSettingsAsync();
        Assert.Contains("Не удалось сохранить", model.SettingsMessage);
        Assert.False(model.Busy);
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task InvalidSavedValuesUseSafeDefaultsWithoutDiscardingValidOptions()
    {
        File.WriteAllText(SettingsFile, "{\"ThemeIndex\":99,\"Separator\":\"_уу\",\"Languages\":\"unknown\",\"OcrEnabled\":false}");
        var model = new MainViewModel(SettingsFile);
        await model.LoadSettingsAsync();
        Assert.True(model.CheckUpdatesOnStartup);
        Assert.Equal(0, model.ThemeIndex);
        Assert.Equal("_", model.SeparatorInput);
        Assert.Equal("rus", model.Languages);
        Assert.False(model.OcrEnabled);
    }

    [Fact]
    public async Task MissingSettingsFileStartsWithDefaults()
    {
        var model = new MainViewModel(SettingsFile);
        await model.LoadSettingsAsync();
        AssertDefaults(model);
        Assert.False(File.Exists(SettingsFile));
    }

    private static void AssertDefaults(MainViewModel model)
    {
        Assert.Equal(2, model.PdfWorkerLimit);
        Assert.False(model.AutoPrepareScans);
        Assert.False(model.RequireName);
        Assert.False(model.CheckDesignations);
        Assert.Empty(model.DesignationMasks);
        Assert.True(model.CheckUpdatesOnStartup);
        Assert.Equal(0, model.ThemeIndex);
        Assert.Equal("_", model.SeparatorInput);
        Assert.Null(model.SeparatorError);
        Assert.True(model.OcrEnabled);
        Assert.Equal("rus", model.Languages);
        Assert.Equal(0, model.LanguageIndex);
        Assert.Null(model.TemplatePath);
        Assert.Equal("Встроенные шаблоны ЕСКД", model.TemplateLabel);
        Assert.False(model.HasScannerFolder);
        Assert.False(model.ScannerWatchEnabled);
    }

    public void Dispose() => Directory.Delete(folder, true);
}
