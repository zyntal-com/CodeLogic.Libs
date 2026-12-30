using System.Globalization;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace CL.DeviceProtocols;

/// <summary>A serial port of this computer, and what USB tells about the device behind it.</summary>
/// <param name="Port">What goes into <see cref="NetworkConfig.Port"/>: COM3, or on Linux the name in <c>/dev/serial/by-id</c>, which stays the same in every socket.</param>
public sealed record SerialPortInfo(string Port)
{
    /// <summary>The short name, e.g. <c>/dev/ttyUSB0</c>; the same as <see cref="Port"/> when there is only one.</summary>
    public string Device { get; init; } = Port;

    /// <summary>USB vendor ID, or null when it is not on USB.</summary>
    public ushort? VendorId { get; init; }

    /// <summary>USB product ID, or null.</summary>
    public ushort? ProductId { get; init; }

    /// <summary>Who made it, as the device says itself, or null.</summary>
    public string? Manufacturer { get; init; }

    /// <summary>What it is, as the device says itself, or null.</summary>
    public string? Product { get; init; }

    /// <summary>Its serial number, or null.</summary>
    public string? SerialNumber { get; init; }

    /// <summary>Whether it is a USB device.</summary>
    public bool IsUsb => VendorId is not null;

    /// <summary>"COM5 (CP2102N USB to UART Bridge Controller)".</summary>
    public override string ToString() => Product is null ? Device : $"{Device} ({Product})";
}

/// <summary>The serial ports of this computer. Looking at them opens none.</summary>
public static class SerialPorts
{
    /// <summary>The ports that are there now, those on USB first.</summary>
    public static IReadOnlyList<SerialPortInfo> List()
    {
        try
        {
            var all = OperatingSystem.IsWindows() ? OnWindows() : OperatingSystem.IsLinux() ? OnLinux("/sys/class/tty", "/dev") : Names().Where(n => !n.StartsWith("/dev/tty.", StringComparison.Ordinal)).Select(n => new SerialPortInfo(n));
            return [.. all.OrderByDescending(p => p.IsUsb).ThenBy(p => p.Device, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException) { return [.. Names().Select(n => new SerialPortInfo(n))]; }
    }

    private static IEnumerable<string> Names()
    {
        try { return SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return []; }
    }

    // ── Windows: the registry has every USB device that was ever plugged in, with its port ──

    [SupportedOSPlatform("windows")]
    private static List<SerialPortInfo> OnWindows()
    {
        var present = Names().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, SerialPortInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var bus in (string[])["USB", "FTDIBUS"])
        {
            using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{bus}");
            foreach (var id in root?.GetSubKeyNames() ?? [])
            {
                if (ParseId(id) is not { } usb) continue;
                using var device = root!.OpenSubKey(id);
                foreach (var instance in device?.GetSubKeyNames() ?? [])
                {
                    using var parameters = OpenOrNull(device!, $@"{instance}\Device Parameters");
                    if (parameters?.GetValue("PortName") is not string port || !present.Contains(port)) continue;
                    // The same port number can belong to several devices over the years; only one of them is plugged in.
                    if (!IsPresent($@"{bus}\{id}\{instance}", out var node)) continue;
                    var composite = id.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
                    found[port] = new SerialPortInfo(port)
                    {
                        VendorId = usb.Vendor, ProductId = usb.Product,
                        Product = Text(node, BusReportedName) ?? (composite && CM_Get_Parent(out var parent, node, 0) == 0 ? Text(parent, BusReportedName) : null) ?? WithoutPort(Text(node, FriendlyName)),
                        Manufacturer = Text(node, MadeBy) is { } m && !m.StartsWith('(') && !m.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ? m : null,
                        // Windows makes up an instance with & when the device has no serial number.
                        SerialNumber = instance.Contains('&') ? null : instance,
                    };
                }
            }
        }
        return [.. present.Select(p => found.GetValueOrDefault(p) ?? new SerialPortInfo(p))];
    }

    /// <summary>The IDs in "VID_0658&amp;PID_0200" or "VID_0403+PID_6015+A1".</summary>
    internal static (ushort Vendor, ushort Product)? ParseId(string id)
    {
        static ushort? After(string s, string what) => s.IndexOf(what, StringComparison.OrdinalIgnoreCase) is >= 0 and var i && i + what.Length + 4 <= s.Length
            && ushort.TryParse(s.AsSpan(i + what.Length, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : null;
        return After(id, "VID_") is { } v && After(id, "PID_") is { } p ? (v, p) : null;
    }

    [SupportedOSPlatform("windows")]
    private static RegistryKey? OpenOrNull(RegistryKey key, string name)
    {
        try { return key.OpenSubKey(name); }
        catch (System.Security.SecurityException) { return null; }
    }

    private static string? WithoutPort(string? name) => name is null ? null : name.LastIndexOf(" (COM", StringComparison.Ordinal) is > 0 and var i ? name[..i] : name;

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid category, uint id)
    {
        public Guid Category = category;
        public uint Id = id;
    }

    private static readonly PropertyKey BusReportedName = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b94cbda96"), 4);
    private static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly PropertyKey MadeBy = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 13);

    // Finds only what is plugged in now.
    [SupportedOSPlatform("windows")]
    private static bool IsPresent(string instance, out uint node) => CM_Locate_DevNodeW(out node, instance, 0) == 0;

    [SupportedOSPlatform("windows")]
    private static string? Text(uint node, PropertyKey key)
    {
        var buffer = new byte[1024];
        var size = (uint)buffer.Length;
        return CM_Get_DevNode_PropertyW(node, in key, out _, buffer, ref size, 0) == 0 && size > 2 ? Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0').Trim() is { Length: > 0 } s ? s : null : null;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

    // ── Linux: /sys says which USB device has the port ──────────────────────

    /// <summary>The ports with a device behind them.</summary>
    /// <param name="sys">/sys/class/tty; another folder in tests.</param>
    /// <param name="dev">/dev; another folder in tests.</param>
    internal static List<SerialPortInfo> OnLinux(string sys, string dev)
    {
        var stable = new Dictionary<string, string>(StringComparer.Ordinal);
        var byId = Path.Combine(dev, "serial", "by-id");
        if (Directory.Exists(byId))
        {
            foreach (var link in Directory.GetFiles(byId))
                if (File.ResolveLinkTarget(link, true) is { } target) stable[target.FullName] = link;
        }
        List<SerialPortInfo> found = [];
        foreach (var tty in Directory.Exists(sys) ? Directory.GetDirectories(sys) : [])
        {
            var name = Path.GetFileName(tty);
            if (!name.StartsWith("ttyUSB", StringComparison.Ordinal) && !name.StartsWith("ttyACM", StringComparison.Ordinal) && !name.StartsWith("ttyAMA", StringComparison.Ordinal)) continue;
            var path = Path.Combine(dev, name);
            var info = new SerialPortInfo(stable.GetValueOrDefault(path, path)) { Device = path };
            var real = Directory.ResolveLinkTarget(tty, true)?.FullName ?? tty;
            for (var folder = new DirectoryInfo(real); folder is not null; folder = folder.Parent)
            {
                if (Read(folder, "idVendor") is not { } vendor || Read(folder, "idProduct") is not { } product) continue;
                info = info with
                {
                    VendorId = ushort.TryParse(vendor, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null,
                    ProductId = ushort.TryParse(product, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var p) ? p : null,
                    Manufacturer = Read(folder, "manufacturer"), Product = Read(folder, "product"), SerialNumber = Read(folder, "serial"),
                };
                break;
            }
            found.Add(info);
        }
        return found;

        static string? Read(DirectoryInfo folder, string file)
        {
            var path = Path.Combine(folder.FullName, file);
            try { return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } s ? s : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }
}
