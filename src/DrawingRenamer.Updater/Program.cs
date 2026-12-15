using System.Diagnostics;
using System.Runtime.InteropServices;
using DrawingRenamer;

var source = new DirectoryInfo(AppContext.BaseDirectory);
var stage = source.Parent;
if (args.Length != 1 || !int.TryParse(args[0], out var pid) ||
    source.Name != "DrawingRenamer-win-x64" || stage?.Parent is not { } target ||
    !stage.Name.StartsWith(".update-", StringComparison.Ordinal) ||
    !Guid.TryParseExact(stage.Name[8..], "N", out var id)) return 1;

var app = Path.Combine(target.FullName, "DrawingRenamer.exe");
using var parent = Process.GetProcessById(pid);
if (!string.Equals(parent.MainModule?.FileName, app, StringComparison.OrdinalIgnoreCase)) return 1;
using var updateLock = new FileStream(Path.Combine(target.FullName, ".drawingrenamer-update.lock"),
    FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
Console.WriteLine("ready");
if (Console.ReadLine() != "install" || !parent.WaitForExit(60000)) return 1;

try
{
    UpdateInstaller.Install(source.FullName, target.FullName, stage.FullName, () =>
    {
        using var started = Process.Start(new ProcessStartInfo(app)
        {
            WorkingDirectory = target.FullName,
            ArgumentList = { "--updated", id.ToString("N") }
        }) ?? throw new IOException("Не удалось запустить программу.");
    });
    return 0;
}
catch (Exception error)
{
    MessageBox(IntPtr.Zero, $"Не удалось обновить Drawing Renamer.\n{error.Message}\n\nПапка обновления\n{stage.FullName}",
        "Ошибка обновления", 0x10);
    return 1;
}

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern int MessageBox(IntPtr owner, string text, string title, uint type);
