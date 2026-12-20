<#
  RTSS 共享内存探针：读 RTSSSharedMemoryV2 头 + 各 OSD 槽的 owner / 文本。
  用法：pwsh -File tools\rtss-probe.ps1 [-Slots 8]
  用途：验证 SysDeck 是否真的把数据写进了 RTSS 的 OSD 槽（RTSS 是否渲染得另开游戏看）。
#>
param([int]$Slots = 8)

Add-Type -TypeDefinition @'
using System;
using System.IO.MemoryMappedFiles;
using System.Text;
public static class RtssProbe {
    public static string Dump(int maxSlots) {
        var sb = new StringBuilder();
        try {
            using (var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.ReadWrite)) {
                using (var v = mmf.CreateViewAccessor(0, 64, MemoryMappedFileAccess.ReadWrite)) {
                    int sig = v.ReadInt32(0), ver = v.ReadInt32(4);
                    int osdEntrySize = v.ReadInt32(20), osdArrOff = v.ReadInt32(24), osdArrSize = v.ReadInt32(28);
                    int frame = v.ReadInt32(32);
                    sb.AppendLine(string.Format("sig=0x{0:X8} ver=0x{1:X8} osdEntrySize={2} off={3} size={4} frame={5}",
                        sig, ver, osdEntrySize, osdArrOff, osdArrSize, frame));
                    if (osdEntrySize <= 0 || osdArrSize <= 0) return sb.ToString();
                    int n = Math.Min(osdArrSize, maxSlots);
                    int need = osdArrOff + osdEntrySize * n;
                    using (var w = mmf.CreateViewAccessor(0, need, MemoryMappedFileAccess.ReadWrite)) {
                        for (int i = 0; i < n; i++) {
                            long b = osdArrOff + (long)osdEntrySize * i;
                            byte[] ob = new byte[256];
                            w.ReadArray(b + 256, ob, 0, 256);
                            string owner = Encoding.ASCII.GetString(ob).TrimEnd('\0');
                            if (owner.Length == 0) continue;
                            byte[] tb = new byte[256];
                            w.ReadArray(b, tb, 0, 256);
                            string text = Encoding.ASCII.GetString(tb).TrimEnd('\0')
                                .Replace("\r\n", " | ").Replace("\n", " | ");
                            sb.AppendLine("  slot[" + i + "] owner=" + owner + " text=" + text);
                        }
                    }
                }
            }
        } catch (Exception ex) { sb.AppendLine("ERR " + ex.GetType().Name + ": " + ex.Message); }
        return sb.ToString();
    }
}
'@ -Language CSharp

[RtssProbe]::Dump($Slots)
