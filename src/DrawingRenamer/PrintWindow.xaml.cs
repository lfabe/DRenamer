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
    private readonly int initialPage;
    private Dictionary<int, (double Width, double Height)> sizes = [];
    private PrintSheet[] sheets = [];
    private List<(PrintPlacement Placement, SoftwareBitmapSource Bitmap)> images = [];
    private PrintLayoutOptions? layoutOptions;
    private bool landscape;
    private bool displayed;
    private int[] pages = [];
    private int index;
    private bool ready;
    private bool printing;
    private bool closed;
    private (double Width, double Height) pageSize;
    private (double Width, double Height, double X, double Y, double AreaW, double AreaH) paperSize;

    public PrintWindow(string source, ElementTheme theme, int currentPage = 1)
    {
        path = source;
        initialPage = currentPage;
        InitializeComponent();
        Root.RequestedTheme = theme;
        Title = $"Печать — {System.IO.Path.GetFileName(source)}";
        FileLabel.Text = System.IO.Path.GetFileName(source);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DrawingRenamer.ico"));
        AppWindow.Resize(new(1100, 820));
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
                var total = renderer.CountPages(input, lifetime.Token);
                var allSizes = Enumerable.Range(1, total).ToDictionary(n => n, n => renderer.PageSize(input, n, lifetime.Token));
                return (Count: total, Sizes: allSizes);
            });
            count = loaded.Count;
            sizes = loaded.Sizes;
            pageSize = sizes[Math.Clamp(initialPage, 1, count)];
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
            Color.IsChecked = !printer.Color;
            ready = document is not null;
            await RefreshAsync();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private async void OptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        CustomScale.IsEnabled = Scale.SelectedIndex == 3;
        await RefreshAsync();
    }
    private async void ColorChanged(object sender, RoutedEventArgs e) { if (ready) await RefreshAsync(); }
    private async void RangeChanged(object sender, TextChangedEventArgs e) { if (ready && PageMode.SelectedIndex == 2) { index = 0; await RefreshAsync(); } }
    private async void PageModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        Range.IsEnabled = PageMode.SelectedIndex == 2;
        index = 0;
        await RefreshAsync();
    }
    private async void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        AutoRotate.Visibility = Mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        BookletRotate.Visibility = Mode.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        SizeOptions.Visibility = Mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        PosterOptions.Visibility = Mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        MultipleOptions.Visibility = Mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        BookletOptions.Visibility = Mode.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        index = 0;
        await RefreshAsync();
    }
    private async void CustomScaleChanged(NumberBox sender, NumberBoxValueChangedEventArgs e) { if (ready) await RefreshAsync(); }
    private void PreviewZoomChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (ready) LayoutPage(); }
    private void CopiesChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) { if (ready) UpdateSummary(); }
    private async void PreviousPage(object sender, RoutedEventArgs e) { index--; await RefreshAsync(); }
    private async void NextPage(object sender, RoutedEventArgs e) { index++; await RefreshAsync(); }
    private void PreviewSizeChanged(object sender, SizeChangedEventArgs e) { if (ready) LayoutPage(); }

    private async void PrinterProperties(object sender, RoutedEventArgs e)
    {
        if (printer is null || printing) return;
        try
        {
            ready = false;
            if (printer.ShowProperties(WindowNative.GetWindowHandle(this)))
            {
                Paper.SelectedItem = printer.Papers.FirstOrDefault(p => p.Id == printer.DefaultPaper) ?? Paper.SelectedItem;
                Orientation.SelectedIndex = printer.Landscape ? 2 : 1;
                Color.IsChecked = !printer.UseColor;
                Sides.SelectedIndex = printer.Duplex ? Math.Clamp(printer.Sides, 0, 2) : 0;
            }
        }
        catch (Exception ex) { Fail(ex); }
        finally { ready = document is not null; if (ready) await RefreshAsync(); }
    }

    private PrintLayoutOptions ReadLayout()
    {
        static int Whole(double value)
        {
            if (!double.IsFinite(value) || value != Math.Truncate(value)) throw new ArgumentException("Введите целое количество строк и столбцов.");
            return checked((int)value);
        }
        var scaleMode = Scale.SelectedIndex switch { 1 => 2, 2 => 1, var selected => selected };
        return new(Mode.SelectedIndex, scaleMode,
            Mode.SelectedIndex == 1 ? PosterScale.Value / 100 : Scale.SelectedIndex == 3 ? CustomScale.Value / 100 : 1,
            Mode.SelectedIndex == 2 ? Whole(Columns.Value) : 2, Mode.SelectedIndex == 2 ? Whole(Rows.Value) : 2, Order.SelectedIndex == 1,
            Mode.SelectedIndex == 3 && BookletRotate.IsChecked == true ||
            Mode.SelectedIndex == 2 && AutoRotate.IsChecked == true ||
            Mode.SelectedIndex == 0 && Orientation.SelectedIndex == 0,
            Overlap.Value * 72 / 25.4, LargeOnly.IsChecked == true, BookletSide.SelectedIndex, Binding.SelectedIndex == 1,
            Mode.SelectedIndex == 3 ? Whole(BookletFrom.Value) : 1,
            Mode.SelectedIndex == 3 && !double.IsNaN(BookletTo.Value) ? Whole(BookletTo.Value) : int.MaxValue);
    }

    private void UpdateSummary()
    {
        var copies = Copies.Value;
        Print.IsEnabled = ready && !printing && printer is not null && sheets.Length > 0 && displayed &&
            double.IsFinite(copies) && copies is >= 1 and <= 999 && copies == Math.Truncate(copies) ;
        Summary.Text = $"Страниц: {pages.Length} · Сторон к печати: {sheets.Length} × {copies:0} коп.";
    }

    private async Task RefreshAsync()
    {
        preview?.Cancel();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        preview = operation;
        Print.IsEnabled = false;
        displayed = false;
        Loading.IsActive = true;
        try
        {
            if (PageMode.SelectedIndex == 2 && string.IsNullOrWhiteSpace(Range.Text))
                throw new ArgumentException("Введите диапазон страниц или выберите «Все».");
            pages = PageMode.SelectedIndex switch
            {
                1 => [Math.Clamp(initialPage, 1, count)],
                2 => PrintOptions.Pages(Range.Text, count),
                _ => PrintOptions.Pages("", count)
            };
            pages = pages.Where(n => Subset.SelectedIndex == 0 || n % 2 == (Subset.SelectedIndex == 1 ? 1 : 0)).ToArray();
            if (Reverse.IsChecked == true) Array.Reverse(pages);
            if (pages.Length == 0) throw new ArgumentException("В выбранном диапазоне нет таких страниц.");
            if (printer is null || Paper.SelectedItem is not WindowsPrinter.Paper paper) return;
            layoutOptions = ReadLayout();
            var size = sizes[pages[0]];
            landscape = Orientation.SelectedIndex == 2 || Orientation.SelectedIndex == 0 &&
                (layoutOptions.Mode == 3 || size.Width > size.Height);
            var dc = printer.CreateContext(paper, landscape, Color.IsChecked != true, Sides.SelectedIndex);
            try
            {
                var dx = WindowsPrinter.Native.GetDeviceCaps(dc, 88) / 72d;
                var dy = WindowsPrinter.Native.GetDeviceCaps(dc, 90) / 72d;
                paperSize = (WindowsPrinter.Native.GetDeviceCaps(dc, 110) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 111) / dy,
                    WindowsPrinter.Native.GetDeviceCaps(dc, 112) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 113) / dy,
                    WindowsPrinter.Native.GetDeviceCaps(dc, 8) / dx, WindowsPrinter.Native.GetDeviceCaps(dc, 10) / dy);
            }
            finally { WindowsPrinter.Native.DeleteDC(dc); }
            sheets = PrintLayout.Build(pages, sizes, paperSize.Width, paperSize.Height, paperSize.X, paperSize.Y, paperSize.AreaW, paperSize.AreaH, layoutOptions);
            index = Math.Clamp(index, 0, sheets.Length - 1);
            Previous.IsEnabled = index > 0;
            Next.IsEnabled = index < sheets.Length - 1;
            var sheet = sheets[index];
            PageLabel.Text = $"{sheet.Label} · {index + 1} из {sheets.Length}";
            var annotations = Annotations.SelectedIndex == 0;
            var monochrome = Color.IsChecked == true;
            var imagesForSheet = new List<(PrintPlacement, SoftwareBitmapSource)>();
            foreach (var item in sheet.Placements)
            {
                var raster = await Task.Run(() =>
                {
                    using var input = new MemoryStream(document!);
                    var image = renderer.RenderPrintPreview(input, item.Page,
                        Math.Max(256, (int)(1800 / Math.Sqrt(Math.Max(1, sheet.Placements.Length)))), operation.Token, item.Turn, annotations);
                    if (monochrome)
                        for (var p = 0; p < image.Pixels.Length; p += 4)
                            image.Pixels[p] = image.Pixels[p + 1] = image.Pixels[p + 2] =
                                (byte)((image.Pixels[p] * 29 + image.Pixels[p + 1] * 150 + image.Pixels[p + 2] * 77) / 256);
                    return image;
                }, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                using var writer = new DataWriter();
                writer.WriteBytes(raster.Pixels);
                using var buffer = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
                    raster.Width, raster.Height, BitmapAlphaMode.Ignore);
                var bitmap = new SoftwareBitmapSource();
                await bitmap.SetBitmapAsync(buffer);
                operation.Token.ThrowIfCancellationRequested();
                imagesForSheet.Add((item, bitmap));
            }
            images = imagesForSheet;
            Message.Text = layoutOptions.Mode == 3 && layoutOptions.BookletSide == 0 && Sides.SelectedIndex == 0
                ? "Для обеих сторон брошюры включите двустороннюю печать с переворотом по короткому краю." : "";
            LayoutPage();
            displayed = true;
            UpdateSummary();
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException ex) { sheets = []; Message.Text = ex.Message; }
        catch (Exception ex) { sheets = []; Fail(ex); }
        finally { if (ReferenceEquals(preview, operation)) { preview = null; Loading.IsActive = false; } }
    }

    private void LayoutPage()
    {
        if (paperSize.Width <= 0 || !ready || PreviewArea is null) return;
        var scale = Math.Max(.01, Math.Min(PreviewArea.ActualWidth / paperSize.Width, PreviewArea.ActualHeight / paperSize.Height)) *
            (PreviewZoom?.Value ?? 100) / 100;
        PaperCanvas.Width = paperSize.Width * scale;
        PaperCanvas.Height = paperSize.Height * scale;
        PaperClip.Rect = new(0, 0, PaperCanvas.Width, PaperCanvas.Height);
        PaperCanvas.Children.Clear();
        foreach (var (item, bitmap) in images)
        {
            var image = new Image { Source = bitmap, Width = item.Width * scale, Height = item.Height * scale, Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill };
            Canvas.SetLeft(image, item.X * scale);
            Canvas.SetTop(image, item.Y * scale);
            var left = Math.Max(item.X, item.ClipX);
            var top = Math.Max(item.Y, item.ClipY);
            image.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
            {
                Rect = new((left - item.X) * scale, (top - item.Y) * scale,
                    Math.Max(0, Math.Min(item.X + item.Width, item.ClipX + item.ClipWidth) - left) * scale,
                    Math.Max(0, Math.Min(item.Y + item.Height, item.ClipY + item.ClipHeight) - top) * scale)
            };
            PaperCanvas.Children.Add(image);
        }
        foreach (var line in DecorationLines())
        {
            var shape = new Microsoft.UI.Xaml.Shapes.Line { X1 = line.X1 * scale, Y1 = line.Y1 * scale,
                X2 = line.X2 * scale, Y2 = line.Y2 * scale, StrokeThickness = .5,
                Stroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
            PaperCanvas.Children.Add(shape);
        }
        if (Mode.SelectedIndex == 1 && Labels.IsChecked == true && sheets.Length > index)
        {
            var text = new TextBlock { Text = sheets[index].Label, FontSize = Math.Max(8, 8 * scale), Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
            Canvas.SetLeft(text, paperSize.X * scale);
            Canvas.SetTop(text, (paperSize.Y + paperSize.AreaH - 12) * scale);
            PaperCanvas.Children.Add(text);
        }
        PaperLabel.Text = $"{paperSize.Width * 25.4 / 72:0.#} × {paperSize.Height * 25.4 / 72:0.#} мм";
        var first = images.FirstOrDefault().Placement;
        ScaleLabel.Text = first is null ? "Пустая сторона" : $"Масштаб: {first.Width / (first.Turn == 0 ? sizes[first.Page].Width : sizes[first.Page].Height):P0}";
        if (Mode.SelectedIndex == 0 && images.Any(i => i.Placement.X < i.Placement.ClipX - .1 ||
            i.Placement.Y < i.Placement.ClipY - .1 || i.Placement.X + i.Placement.Width > i.Placement.ClipX + i.Placement.ClipWidth + .1 ||
            i.Placement.Y + i.Placement.Height > i.Placement.ClipY + i.Placement.ClipHeight + .1))
            Message.Text = "Часть страницы выходит за область печати.";
    }

    private List<(double X1, double Y1, double X2, double Y2)> DecorationLines()
    {
        var lines = new List<(double, double, double, double)>();
        if (sheets.Length <= index || index < 0) return lines;
        foreach (var item in sheets[index].Placements)
        {
            if (Mode.SelectedIndex == 2 && PageBorders.IsChecked == true)
            {
                var x = item.ClipX; var y = item.ClipY; var r = x + item.ClipWidth; var b = y + item.ClipHeight;
                lines.AddRange([(x,y,r,y),(r,y,r,b),(r,b,x,b),(x,b,x,y)]);
            }
        }
        if (Mode.SelectedIndex == 1 && CutMarks.IsChecked == true)
            foreach (var x in new[] { paperSize.X + 4, paperSize.X + paperSize.AreaW - 4 })
                foreach (var y in new[] { paperSize.Y + 4, paperSize.Y + paperSize.AreaH - 4 })
                    lines.AddRange([(x-3,y,x+3,y),(x,y-3,x,y+3)]);
        return lines;
    }

    private async void StartPrint(object sender, RoutedEventArgs e) => await PrintAsync();

    private async Task PrintAsync()
    {
        if (!Print.IsEnabled || printer is null || Paper.SelectedItem is not WindowsPrinter.Paper paper) return;
        printing = true;
        PageSetup.IsEnabled = Settings.IsEnabled = PrinterSettings.IsEnabled = Previous.IsEnabled = Next.IsEnabled = Print.IsEnabled = false;
        Cancel.Content = "Остановить";
        var useLandscape = landscape;
        var color = Color.IsChecked != true;
        var sides = Sides.SelectedIndex;
        var annotations = Annotations.SelectedIndex == 0;
        var rasterDpi = AsImage.IsChecked == true ? new[] { 150, 300, 600 }[Dpi.SelectedIndex] : 0;
        var printToFile = ToFile.IsChecked == true;
        var plan = sheets.ToArray();
        var decorations = DecorationLines();
        var drawBorders = Mode.SelectedIndex == 2 && PageBorders.IsChecked == true;
        var drawMarks = Mode.SelectedIndex == 1 && CutMarks.IsChecked == true;
        var drawLabels = Mode.SelectedIndex == 1 && Labels.IsChecked == true;
        var copies = (int)Copies.Value;
        var collate = Collate.IsChecked == true;

        var jobPrinter = printer;
        Exception? failure = null;
        try
        {
            string? output = null;
            if (jobPrinter.Name == "Microsoft Print to PDF" || printToFile)
            {
                var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(path) + " — печать" };
                picker.FileTypeChoices.Add(jobPrinter.Name == "Microsoft Print to PDF" ? "PDF" : "Файл печати", jobPrinter.Name == "Microsoft Print to PDF" ? [".pdf"] : [".prn"]);
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var file = await picker.PickSaveFileAsync();
                if (file is null) return;
                if (string.Equals(file.Path, System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выберите другое имя, чтобы сохранить исходный PDF.");
                output = file.Path;
            }
            await Task.Run(() =>
            {
                var dc = jobPrinter.CreateContext(paper, useLandscape, color, sides);
                var started = false;
                try
                {
                    var info = new WindowsPrinter.DocumentInfo { Size = Marshal.SizeOf<WindowsPrinter.DocumentInfo>(),
                        Name = System.IO.Path.GetFileName(path), Output = output };
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (WindowsPrinter.Native.StartDoc(dc, ref info) <= 0) throw new InvalidOperationException("Не удалось создать задание печати.");
                    started = true;
                    var order = collate ? Enumerable.Range(0, copies).SelectMany(_ => plan)
                        : plan.SelectMany(p => Enumerable.Repeat(p, copies));
                    using var input = new MemoryStream(document!);
                    var printed = 0;
                    foreach (var sheet in order)
                    {
                        lifetime.Token.ThrowIfCancellationRequested();
                        var dx = WindowsPrinter.Native.GetDeviceCaps(dc, 88) / 72d;
                        var dy = WindowsPrinter.Native.GetDeviceCaps(dc, 90) / 72d;
                        var ox = WindowsPrinter.Native.GetDeviceCaps(dc, 112);
                        var oy = WindowsPrinter.Native.GetDeviceCaps(dc, 113);
                        if (WindowsPrinter.Native.StartPage(dc) <= 0) throw new IOException("Принтер не принял страницу.");
                        foreach (var item in sheet.Placements)
                        {
                            var saved = WindowsPrinter.Native.SaveDC(dc);
                            if (saved == 0) throw new IOException("Не удалось подготовить графический контекст.");
                            try
                            {
                                WindowsPrinter.Native.IntersectClipRect(dc,
                                    (int)Math.Round(item.ClipX * dx) - ox, (int)Math.Round(item.ClipY * dy) - oy,
                                    (int)Math.Round((item.ClipX + item.ClipWidth) * dx) - ox, (int)Math.Round((item.ClipY + item.ClipHeight) * dy) - oy);
                                renderer.PrintPage(input, item.Page, dc, (int)Math.Round(item.X * dx) - ox,
                                    (int)Math.Round(item.Y * dy) - oy, (int)Math.Round(item.Width * dx), (int)Math.Round(item.Height * dy),
                                    lifetime.Token, item.Turn, annotations, rasterDpi);
                            }
                            finally { WindowsPrinter.Native.RestoreDC(dc, saved); }
                            if (drawBorders)
                            {
                                void Line(double x1, double y1, double x2, double y2)
                                {
                                    WindowsPrinter.Native.MoveToEx(dc, (int)(x1*dx)-ox, (int)(y1*dy)-oy, IntPtr.Zero);
                                    WindowsPrinter.Native.LineTo(dc, (int)(x2*dx)-ox, (int)(y2*dy)-oy);
                                }
                                Line(item.ClipX,item.ClipY,item.ClipX+item.ClipWidth,item.ClipY);
                                Line(item.ClipX+item.ClipWidth,item.ClipY,item.ClipX+item.ClipWidth,item.ClipY+item.ClipHeight);
                                Line(item.ClipX+item.ClipWidth,item.ClipY+item.ClipHeight,item.ClipX,item.ClipY+item.ClipHeight);
                                Line(item.ClipX,item.ClipY+item.ClipHeight,item.ClipX,item.ClipY);
                            }
                        }
                        if (drawMarks)
                            foreach (var line in decorations)
                            {
                                WindowsPrinter.Native.MoveToEx(dc, (int)(line.X1*dx)-ox, (int)(line.Y1*dy)-oy, IntPtr.Zero);
                                WindowsPrinter.Native.LineTo(dc, (int)(line.X2*dx)-ox, (int)(line.Y2*dy)-oy);
                            }
                        if (drawLabels)
                        {
                            var font = WindowsPrinter.Native.CreateFont(-(int)Math.Round(8 * dy), 0, 0, 0, 400,
                                0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");
                            if (font == IntPtr.Zero) throw new IOException("Не удалось создать подпись фрагмента.");
                            var oldFont = WindowsPrinter.Native.SelectObject(dc, font);
                            try
                            {
                                WindowsPrinter.Native.TextOut(dc, 0, WindowsPrinter.Native.GetDeviceCaps(dc, 10) - (int)(12 * dy),
                                    sheet.Label, sheet.Label.Length);
                            }
                            finally
                            {
                                WindowsPrinter.Native.SelectObject(dc, oldFont);
                                WindowsPrinter.Native.DeleteObject(font);
                            }
                        }
                        if (WindowsPrinter.Native.EndPage(dc) <= 0) throw new IOException("Ошибка передачи страницы принтеру.");
                        printed++;
                        if (collate && sides > 0 && plan.Length % 2 == 1 && printed % plan.Length == 0 &&
                            printed < plan.Length * copies)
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
                PageSetup.IsEnabled = Settings.IsEnabled = PrinterSettings.IsEnabled = true;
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
