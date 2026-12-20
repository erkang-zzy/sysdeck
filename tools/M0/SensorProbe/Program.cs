using System.Globalization;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace SensorProbe;

// 只读探针：打开 LHM 全部硬件类别，逐项 Update 后把传感器树原样倒出来。
// 不写注册表、不装服务、不改任何设置；需要管理员只是为了读 MSR / SMART / EC。
internal static class Program
{
    private sealed class Updater : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            try { hardware.Update(); }
            catch (Exception ex) { Console.WriteLine("  ! update failed: " + ex.GetType().Name + " " + ex.Message); }

            foreach (var sub in hardware.SubHardware)
                sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    private static int Main(string[] args)
    {
        var outPath = args.Length > 0
            ? args[0]
            : Path.Combine(Path.GetTempPath(), "sysdeck-sensors.txt");

        var sb = new StringBuilder();
        void W(string line = "") => sb.AppendLine(line);

        var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        var admin = principal.IsInRole(WindowsBuiltInRole.Administrator);

        W("SysDeck sensor probe");
        W("time      : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        W("admin     : " + admin);
        W("user      : " + identity.Name);
        W("os        : " + Environment.OSVersion.VersionString + " (build " + Environment.OSVersion.Version.Build + ")");
        W("lhm       : 0.9.6");
        W("64bit     : " + Environment.Is64BitProcess);
        W();

        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            IsControllerEnabled = true,
        };

        var openError = "";
        try
        {
            computer.Open();
        }
        catch (Exception ex)
        {
            openError = ex.GetType().Name + ": " + ex.Message;
        }

        W("open      : " + (openError.Length == 0 ? "ok" : "FAILED " + openError));
        W();

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var hardwareCount = 0;
        var updater = new Updater();

        foreach (var hw in computer.Hardware)
        {
            hardwareCount++;
            W("=== " + hw.HardwareType + " | " + hw.Name + " | " + hw.Identifier);

            try
            {
                hw.Accept(updater);
            }
            catch (Exception ex)
            {
                W("  ! traverse failed: " + ex.GetType().Name + " " + ex.Message);
            }

            DumpSensors(hw, "  ", W, counts);

            foreach (var sub in hw.SubHardware)
            {
                W("  --- sub: " + sub.HardwareType + " | " + sub.Name + " | " + sub.Identifier);
                try { sub.Update(); }
                catch (Exception ex) { W("    ! update failed: " + ex.GetType().Name + " " + ex.Message); }
                DumpSensors(sub, "    ", W, counts);
            }

            W();
        }

        W("=== summary");
        W("hardware  : " + hardwareCount);
        foreach (var kv in counts)
            W("sensor    : " + kv.Key.PadRight(12) + kv.Value);

        try { computer.Close(); } catch { }

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine(sb.ToString());
        Console.WriteLine("[written] " + outPath);
        return 0;
    }

    private static void DumpSensors(IHardware hw, string indent, Action<string> w, IDictionary<string, int> counts)
    {
        foreach (var sensor in hw.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Index))
        {
            var type = sensor.SensorType.ToString();
            counts[type] = counts.TryGetValue(type, out var n) ? n + 1 : 1;

            var value = sensor.Value.HasValue
                ? sensor.Value.Value.ToString("0.###", CultureInfo.InvariantCulture)
                : "n/a";

            var min = sensor.Min.HasValue ? sensor.Min.Value.ToString("0.###", CultureInfo.InvariantCulture) : "-";
            var max = sensor.Max.HasValue ? sensor.Max.Value.ToString("0.###", CultureInfo.InvariantCulture) : "-";

            w(indent + "[" + type + "] " + sensor.Name + " = " + value + " (min " + min + ", max " + max + ")");
        }
    }
}
