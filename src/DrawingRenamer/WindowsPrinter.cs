using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DrawingRenamer;

internal sealed class WindowsPrinter : IDisposable
{
    internal sealed record Paper(short Id, string Name, double WidthMm, double HeightMm);
    internal string Name { get; }
    internal List<Paper> Papers { get; } = [];
    internal bool Duplex { get; }
    internal bool Color { get; }
    internal short DefaultPaper => Marshal.ReadInt16(mode, 78);
    private IntPtr printer;
    private IntPtr mode;

    internal static string[] Names()
    {
        Native.EnumPrinters(6, null, 4, IntPtr.Zero, 0, out var size, out _);
        if (size == 0) return [];
        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (!Native.EnumPrinters(6, null, 4, buffer, size, out _, out var count)) throw new Win32Exception();
            var stride = Marshal.SizeOf<PrinterInfo>();
            return Enumerable.Range(0, checked((int)count))
                .Select(i => Marshal.PtrToStructure<PrinterInfo>(buffer + i * stride).Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().Order().ToArray()!;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static string DefaultName()
    {
        var size = 0;
        Native.GetDefaultPrinter(null, ref size);
        var text = new StringBuilder(Math.Max(1, size));
        return Native.GetDefaultPrinter(text, ref size) ? text.ToString() : "";
    }

    internal WindowsPrinter(string name)
    {
        Name = name;
        if (!Native.OpenPrinter(name, out printer, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            var size = Native.DocumentProperties(IntPtr.Zero, printer, name, IntPtr.Zero, IntPtr.Zero, 0);
            if (size < 102) throw new InvalidOperationException("Драйвер не вернул параметры принтера.");
            mode = Marshal.AllocHGlobal(size);
            if (Native.DocumentProperties(IntPtr.Zero, printer, name, mode, IntPtr.Zero, 2) != 1)
                throw new InvalidOperationException("Не удалось прочитать параметры принтера.");
            Duplex = Native.DeviceCapabilities(name, null, 7, IntPtr.Zero, mode) == 1;
            Color = Native.DeviceCapabilities(name, null, 32, IntPtr.Zero, mode) == 1;
            var count = Native.DeviceCapabilities(name, null, 2, IntPtr.Zero, mode);
            if (count < 1 || count > 10000) throw new InvalidOperationException("Драйвер не вернул форматы бумаги.");
            var ids = Marshal.AllocHGlobal(count * 2);
            var names = Marshal.AllocHGlobal(count * 128);
            var sizes = Marshal.AllocHGlobal(count * 8);
            try
            {
                if (Native.DeviceCapabilities(name, null, 2, ids, mode) != count ||
                    Native.DeviceCapabilities(name, null, 16, names, mode) != count ||
                    Native.DeviceCapabilities(name, null, 3, sizes, mode) != count)
                    throw new InvalidOperationException("Список бумаги изменился. Выберите принтер повторно.");
                for (var i = 0; i < count; i++)
                    Papers.Add(new(Marshal.ReadInt16(ids, i * 2),
                        Marshal.PtrToStringUni(names + i * 128, 64)!.TrimEnd('\0'),
                        Marshal.ReadInt32(sizes, i * 8) / 10d, Marshal.ReadInt32(sizes, i * 8 + 4) / 10d));
            }
            finally { Marshal.FreeHGlobal(ids); Marshal.FreeHGlobal(names); Marshal.FreeHGlobal(sizes); }
        }
        catch { Dispose(); throw; }
    }

    internal IntPtr CreateContext(Paper paper, bool landscape, bool color, int duplex)
    {
        // DEVMODEW has a fixed public prefix followed by driver-owned private bytes.
        var fields = Marshal.ReadInt32(mode, 72) | 1 | 2 | 0x10 | 0x100 | 0x8000;
        if (Color) fields |= 0x800;
        if (Duplex) fields |= 0x1000;
        Marshal.WriteInt32(mode, 72, fields & ~(4 | 8));
        Marshal.WriteInt16(mode, 76, (short)(landscape ? 2 : 1));
        Marshal.WriteInt16(mode, 78, paper.Id);
        Marshal.WriteInt16(mode, 84, 100);
        Marshal.WriteInt16(mode, 86, 1);
        Marshal.WriteInt16(mode, 100, 0);
        if (Color) Marshal.WriteInt16(mode, 92, (short)(color ? 2 : 1));
        if (Duplex) Marshal.WriteInt16(mode, 94, (short)(duplex + 1));
        if (Native.DocumentProperties(IntPtr.Zero, printer, Name, mode, mode, 10) != 1)
            throw new InvalidOperationException("Драйвер отклонил параметры печати.");
        if (Marshal.ReadInt16(mode, 76) != (landscape ? 2 : 1) || Marshal.ReadInt16(mode, 78) != paper.Id)
            throw new InvalidOperationException("Принтер не принял формат или ориентацию бумаги.");
        var dc = Native.CreateDC("WINSPOOL", Name, null, mode);
        return dc != IntPtr.Zero ? dc : throw new Win32Exception();
    }

    public void Dispose()
    {
        if (mode != IntPtr.Zero) { Marshal.FreeHGlobal(mode); mode = IntPtr.Zero; }
        if (printer != IntPtr.Zero) { Native.ClosePrinter(printer); printer = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo { [MarshalAs(UnmanagedType.LPWStr)] public string Name; public IntPtr Server; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DocumentInfo
    {
        public int Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Output;
        public IntPtr DataType;
        public uint Type;
    }

    internal static class Native
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint size, out uint needed, out uint count);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool GetDefaultPrinter(StringBuilder? name, ref int size);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);
        [DllImport("winspool.drv")] internal static extern bool ClosePrinter(IntPtr printer);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode)] internal static extern int DocumentProperties(IntPtr owner, IntPtr printer, string name, IntPtr output, IntPtr input, int flags);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode)] internal static extern int DeviceCapabilities(string name, string? port, short capability, IntPtr output, IntPtr mode);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CreateDC(string driver, string device, string? output, IntPtr mode);
        [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int StartDoc(IntPtr dc, ref DocumentInfo info);
        [DllImport("gdi32.dll")] internal static extern int StartPage(IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern int EndPage(IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern int EndDoc(IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern int AbortDoc(IntPtr dc);
    }
}
