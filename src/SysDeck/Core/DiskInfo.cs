using System;
using System.IO;

namespace SysDeck.Core
{
    public readonly struct DiskUsage
    {
        public double UsedGb { get; init; }
        public double TotalGb { get; init; }
        public double Percent { get; init; }
        public string DriveLetter { get; init; }
    }

    public static class DiskInfo
    {
        public static DiskUsage SystemDrive()
        {
            try
            {
                var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                var drive = new DriveInfo(root);
                var total = drive.TotalSize / 1024d / 1024d / 1024d;
                var free = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
                return new DiskUsage
                {
                    UsedGb = total - free,
                    TotalGb = total,
                    Percent = total > 0 ? (total - free) / total * 100d : 0,
                    DriveLetter = root.TrimEnd('\\', ':')
                };
            }
            catch
            {
                return new DiskUsage { DriveLetter = "C" };
            }
        }
    }
}


