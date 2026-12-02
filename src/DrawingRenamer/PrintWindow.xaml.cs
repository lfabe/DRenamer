using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace DrawingRenamer;

public sealed partial class PrintWindow : Window
{
    private readonly string path;
    private readonly PdfRenderer renderer = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? preview;
    private byte[]? document;
    private WindowsPrinter? printer;
    private int count;
    private int[] pages = [];
    private int index;
    private bool ready;
    private bool printing;
    private bool closed;
    private (double Width, double Height) pageSize;
    private (double Width, double Height, double X, double Y, double AreaW, double AreaH) paperSize;

    public PrintWindow(string source, ElementTheme theme)
    {
        path = source;
        InitializeComponent();
        Root.RequestedTheme = theme;
        Title = $"Печать — {System.IO.Path.GetFileName(source)}";
        FileLabel.Text = System.IO.Path.GetFileName(source);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DrawingRenamer.ico"));
        AppWindow.Resize(new(1060, 850));
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            preview?.Cancel();
            if (!printing) printer?.Dispose();
        };
        Root.Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            document = await File.ReadAllBytesAsync(path, lifetime.Token);
            var loaded = await Task.Run(() =>
            {
                using var input = new MemoryStream(document);
                renderer.ValidatePrinting(input, lifetime.Token);
                return (Count: renderer.CountPages(input, lifetime.Token), Size: renderer.PageSize(input, 1, lifetime.Token));
            });
            count = loaded.Count;
            pageSize = loaded.Size;
            Orientation.SelectedIndex = pageSize.Width > pageSize.Height ? 1 : 0;
            var names = await Task.Run(WindowsPrinter.Names);
            if (closed) return;
            Printers.ItemsSource = names;
            var defaultName = WindowsPrinter.DefaultName();
            Printers.SelectedItem = names.Contains(defaultName) ? defaultName : names.FirstOrDefault();
            ready = true;
            if (names.Length == 0) Message.Text = "Принтеры не найдены. Добавьте принтер в параметрах Windows и откройте окно повторно.";
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail(ex); }
    }

    private async void PrinterChanged(object sender, SelectionChangedEventArgs e)
    {
        ready = false;
        printer?.Dispose();
        printer = null;
        try
        {
            if (Printers.SelectedItem is not string name) return;
            printer = new WindowsPrinter(name);
            Paper.ItemsSource = printer.Papers;
            var widthMm = Math.Min(pageSize.Width, pageSize.Height) * 25.4 / 72;
            var heightMm = Math.Max(pageSize.Width, pageSize.Height) * 25.4 / 72;
            Paper.SelectedItem = printer.Papers.FirstOrDefault(p =>
                Math.Abs(Math.Min(p.WidthMm, p.HeightMm) - widthMm) < 1 &&
                Math.Abs(Math.Max(p.WidthMm, p.HeightMm) - heightMm) < 1)
                ?? printer.Papers.FirstOrDefault(p => p.Id == printer.DefaultPaper) ?? printer.Papers.First();
            Sides.IsEnabled = printer.Duplex;
            Sides.SelectedIndex = 0;
            Color.IsEnabled = printer.Color;
            Color.IsChecked = printer.Color;
            ready = document is not null;
            await RefreshAsync();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private async void OptionsChanged(object sender, SelectionChangedEventArgs e) { if (ready) await RefreshAsync(); }
    private async void ColorChanged(object sender, RoutedEventArgs e) { if (ready) await RefreshAsync(); }
    private async void RangeChanged(object sender, TextChangedEventArgs e) { if (ready) { index = 0; await RefreshAsync(); } }
    private void CopiesChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) { if (ready) UpdateSummary(); }
    private async void PreviousPage(object sender, RoutedEventArgs e) { index--; await RefreshAsync(); }
    private async void NextPage(object sender, RoutedEventArgs e) { index++; await RefreshAsync(); }
    private void PreviewSizeChanged(object sender, SizeChangedEventArgs e) => LayoutPage();

    private void UpdateSummary()
    {
        var copies = Copies.Value;
        Print.IsEnabled = ready && !printing && printer is not null && pages.Length > 0 &&
            double.IsFinite(copies) && copies is >= 1 and <= 999 && copies == Math.Truncate(copies) && PageImage.Source is not null;
        Summary.Text = $"{pages.Length} стр. × {copies:0} коп.";
    }

    private async Task RefreshAsync()
    {
        preview?.Cancel();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        preview = operation;
        Print.IsEnabled = false;
        PageImage.Source = null;
        Loading.IsActive = true;
        try
        {
            pages = PrintOptions.Pages(Range.Text, count);
            index = Math.Clamp(index, 0, pages.Length - 1);
            Previous.IsEnabled = index > 0;
            Next.IsEnabled = index < pages.Length - 1;
            PageLabel.Text = $"Страница {pages[index]} из {count}";
            if (printer is null || Paper.SelectedItem is not WindowsPrinter.Paper paper) return;
            var dc = printer.CreateContext(paper, Orientation.SelectedIndex == 1, Color.IsChecked == true, Sides.SelectedIndex);
            try
            {
                var dx = WindowsPrinter.Native.GetDeviceCaps(dc, 88) / 72d;
                var dy = WindowsPrinter.Native.GetDeviceCaps(dc, 90) / 72d;
                paperSize = (WindowsPrinter.Native.GetDeviceCaps(dc, 110) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 111) / dy,
                    WindowsPrinter.Native.GetDeviceCaps(dc, 112) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 113) / dy,
                    WindowsPrinter.Native.GetDeviceCaps(dc, 8) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 10) / dy);
            }
            finally { WindowsPrinter.Native.DeleteDC(dc); }
            var number = pages[index];
            var result = await Task.Run(() =>
            {
                using var input = new MemoryStream(document!);
                var size = renderer.PageSize(input, number, operation.Token);
                var image = renderer.RenderPrintPreview(input, number, 1800, operation.Token);
                return (size, image);
            }, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            using var writer = new DataWriter();
            var pixels = result.image.Pixels;
            if (Color.IsChecked != true)
                for (var p = 0; p < pixels.Length; p += 4)
                    pixels[p] = pixels[p + 1] = pixels[p + 2] =
                        (byte)((pixels[p] * 29 + pixels[p + 1] * 150 + pixels[p + 2] * 77) / 256);
            writer.WriteBytes(pixels);
            using var buffer = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
                result.image.Width, result.image.Height, BitmapAlphaMode.Ignore);
            var bitmap = new SoftwareBitmapSource();
            await bitmap.SetBitmapAsync(buffer);
            operation.Token.ThrowIfCancellationRequested();
            pageSize = result.size;
            PageImage.Source = bitmap;
            Message.Text = "";
            LayoutPage();
            UpdateSummary();
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException ex) { pages = []; Message.Text = ex.Message; }
        catch (Exception ex) { pages = []; Fail(ex); }
        finally { if (ReferenceEquals(preview, operation)) { preview = null; Loading.IsActive = false; } }
    }

    private void LayoutPage()
    {
        if (paperSize.Width <= 0 || pageSize.Width <= 0) return;
        var scale = Math.Max(.01, Math.Min(PreviewArea.ActualWidth / paperSize.Width, PreviewArea.ActualHeight / paperSize.Height));
        PaperCanvas.Width = paperSize.Width * scale;
        PaperCanvas.Height = paperSize.Height * scale;
        PaperClip.Rect = new(0, 0, PaperCanvas.Width, PaperCanvas.Height);
        var rect = PrintOptions.Place(pageSize.Width, pageSize.Height, paperSize.Width, paperSize.Height,
            paperSize.X, paperSize.Y, paperSize.AreaW, paperSize.AreaH, Scale.SelectedIndex == 0);
        PageImage.Width = rect.Width * scale;
        PageImage.Height = rect.Height * scale;
        Canvas.SetLeft(PageImage, rect.X * scale);
        Canvas.SetTop(PageImage, rect.Y * scale);
        var left = Math.Max(rect.X, paperSize.X);
        var top = Math.Max(rect.Y, paperSize.Y);
        PageImage.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new((left - rect.X) * scale, (top - rect.Y) * scale,
                Math.Max(0, Math.Min(rect.X + rect.Width, paperSize.X + paperSize.AreaW) - left) * scale,
                Math.Max(0, Math.Min(rect.Y + rect.Height, paperSize.Y + paperSize.AreaH) - top) * scale)
        };
        if (Scale.SelectedIndex == 1 && (rect.X < paperSize.X - .1 || rect.Y < paperSize.Y - .1 ||
            rect.X + rect.Width > paperSize.X + paperSize.AreaW + .1 || rect.Y + rect.Height > paperSize.Y + paperSize.AreaH + .1))
            Message.Text = "Часть листа выходит за область печати. Выберите «Вписать», чтобы напечатать лист целиком.";
    }

    private async void StartPrint(object sender, RoutedEventArgs e)
    {
        if (!Print.IsEnabled || printer is null || Paper.SelectedItem is not WindowsPrinter.Paper paper) return;
        printing = true;
        Settings.IsEnabled = Previous.IsEnabled = Next.IsEnabled = Print.IsEnabled = false;
        Cancel.Content = "Остановить";
        var landscape = Orientation.SelectedIndex == 1;
        var color = Color.IsChecked == true;
        var sides = Sides.SelectedIndex;
        var fit = Scale.SelectedIndex == 0;
        var copies = (int)Copies.Value;
        var collate = Collate.IsChecked == true;
        var selected = pages.ToArray();
        var jobPrinter = printer;
        Exception? failure = null;
        try
        {
            string? output = null;
            if (jobPrinter.Name == "Microsoft Print to PDF")
            {
                var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(path) + " — печать" };
                picker.FileTypeChoices.Add("PDF", [".pdf"]);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                if (string.Equals(file.Path, System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выберите другое имя, чтобы сохранить исходный PDF.");
                output = file.Path;
            }
            await Task.Run(() =>
            {
                var dc = jobPrinter.CreateContext(paper, landscape, color, sides);
                var started = false;
                try
                {
                    var info = new WindowsPrinter.DocumentInfo { Size = Marshal.SizeOf<WindowsPrinter.DocumentInfo>(),
                        Name = System.IO.Path.GetFileName(path), Output = output };
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (WindowsPrinter.Native.StartDoc(dc, ref info) <= 0) throw new InvalidOperationException("Не удалось создать задание печати.");
                    started = true;
                    var order = collate ? Enumerable.Range(0, copies).SelectMany(_ => selected)
                        : selected.SelectMany(p => Enumerable.Repeat(p, copies));
                    using var input = new MemoryStream(document!);
                    var printed = 0;
                    foreach (var number in order)
                    {
                        lifetime.Token.ThrowIfCancellationRequested();
                        var size = renderer.PageSize(input, number, lifetime.Token);
                        var dx = WindowsPrinter.Native.GetDeviceCaps(dc, 88) / 72d;
                        var dy = WindowsPrinter.Native.GetDeviceCaps(dc, 90) / 72d;
                        var ox = WindowsPrinter.Native.GetDeviceCaps(dc, 112);
                        var oy = WindowsPrinter.Native.GetDeviceCaps(dc, 113);
                        var rect = PrintOptions.Place(size.Width, size.Height,
                            WindowsPrinter.Native.GetDeviceCaps(dc, 110) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 111) / dy,
                            ox / dx, oy / dy, WindowsPrinter.Native.GetDeviceCaps(dc, 8) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 10) / dy, fit);
                        if (WindowsPrinter.Native.StartPage(dc) <= 0) throw new IOException("Принтер не принял страницу.");
                        renderer.PrintPage(input, number, dc, (int)Math.Round(rect.X * dx) - ox,
                            (int)Math.Round(rect.Y * dy) - oy, (int)Math.Round(rect.Width * dx), (int)Math.Round(rect.Height * dy), lifetime.Token);
                        if (WindowsPrinter.Native.EndPage(dc) <= 0) throw new IOException("Ошибка передачи страницы принтеру.");
                        printed++;
                        if (collate && sides > 0 && selected.Length % 2 == 1 && printed % selected.Length == 0 &&
                            printed < selected.Length * copies)
                        {
                            if (WindowsPrinter.Native.StartPage(dc) <= 0 || WindowsPrinter.Native.EndPage(dc) <= 0)
                                throw new IOException("Не удалось разделить двусторонние копии.");
                        }
                    }
                    if (WindowsPrinter.Native.EndDoc(dc) <= 0) throw new IOException("Ошибка завершения задания печати.");
                    started = false;
                }
                finally
                {
                    if (started) WindowsPrinter.Native.AbortDoc(dc);
                    WindowsPrinter.Native.DeleteDC(dc);
                }
            });
            Summary.Text = "Задание передано принтеру.";
            Close();
        }
        catch (OperationCanceledException) { if (!closed) Close(); }
        catch (Exception ex) { failure = ex; }
        finally
        {
            printing = false;
            if (closed) jobPrinter.Dispose();
            else
            {
                Settings.IsEnabled = true;
                Cancel.Content = "Отмена";
                await RefreshAsync();
                if (failure is not null) Fail(failure);
            }
        }
    }

    private void CancelPrint(object sender, RoutedEventArgs e)
    {
        if (printing) { lifetime.Cancel(); Cancel.IsEnabled = false; Message.Text = "Останавливаем задание… Уже напечатанные страницы вернуть невозможно."; }
        else Close();
    }

    private void Fail(Exception ex)
    {
        if (closed) return;
        App.Log.Error("Print", "Print window operation failed.", ex);
        Message.Text = $"Не удалось выполнить действие. {ex.Message}";
        Print.IsEnabled = false;
    }
}
