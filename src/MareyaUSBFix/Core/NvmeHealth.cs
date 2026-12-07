using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MareyaUSBFix.Core
{
    /// <summary>Journal de santé d'un SSD NVMe (page « SMART / Health Information », norme NVMe).</summary>
    public sealed class NvmeHealthLog
    {
        public byte CriticalWarning;
        public int TemperatureC;
        public int AvailableSpare;          // %
        public int AvailableSpareThreshold; // %
        public int PercentageUsed;          // % de la durée de vie prévue (peut dépasser 100)
        public ulong DataUnitsRead;         // unités de 512 000 octets
        public ulong DataUnitsWritten;
        public ulong PowerCycles;
        public ulong PowerOnHours;
        public ulong UnsafeShutdowns;
        public ulong MediaErrors;
        public ulong ErrorLogEntries;

        public double TerabytesWritten => DataUnitsWritten * 512000.0 / 1e12;
        public double TerabytesRead => DataUnitsRead * 512000.0 / 1e12;

        public string CriticalText
        {
            get
            {
                if (CriticalWarning == 0) return null;
                var p = new System.Collections.Generic.List<string>();
                if ((CriticalWarning & 0x01) != 0) p.Add("réserve de cellules épuisée");
                if ((CriticalWarning & 0x02) != 0) p.Add("température hors limites");
                if ((CriticalWarning & 0x04) != 0) p.Add("fiabilité dégradée");
                if ((CriticalWarning & 0x08) != 0) p.Add("passé en lecture seule");
                if ((CriticalWarning & 0x10) != 0) p.Add("sauvegarde de secours défaillante");
                return string.Join(", ", p);
            }
        }
    }

    /// <summary>
    /// Lit directement le journal de santé d'un SSD NVMe par le pilote NVMe de Windows
    /// (IOCTL_STORAGE_QUERY_PROPERTY, propriété « protocol specific ») — la méthode de CrystalDiskInfo.
    /// Lecture seule, demande les droits administrateur. null si le disque ou le pilote ne le permet pas.
    /// </summary>
    public static class NvmeHealth
    {
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const int StorageDeviceProtocolSpecificProperty = 50;
        private const int PropertyStandardQuery = 0;
        private const int ProtocolTypeNvme = 3;
        private const int NVMeDataTypeLogPage = 2;
        private const int NVME_LOG_PAGE_HEALTH_INFO = 0x02;
        private const int LogSize = 512;
        private const int SpecificDataSize = 40; // STORAGE_PROTOCOL_SPECIFIC_DATA : 10 × 4 octets

        public static NvmeHealthLog Read(int diskIndex, Action<string> log = null)
        {
            using (var h = CreateFile($@"\\.\PhysicalDrive{diskIndex}", 0xC0000000 /* lecture + écriture */, 3 /* partage */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) { log?.Invoke("NVMe : accès au disque refusé (" + new Win32Exception(Marshal.GetLastWin32Error()).Message + ")"); return null; }

                int size = 8 + SpecificDataSize + LogSize;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
                    // STORAGE_PROPERTY_QUERY
                    Marshal.WriteInt32(buf, 0, StorageDeviceProtocolSpecificProperty);
                    Marshal.WriteInt32(buf, 4, PropertyStandardQuery);
                    // STORAGE_PROTOCOL_SPECIFIC_DATA (dans AdditionalParameters)
                    int p = 8;
                    Marshal.WriteInt32(buf, p + 0, ProtocolTypeNvme);
                    Marshal.WriteInt32(buf, p + 4, NVMeDataTypeLogPage);
                    Marshal.WriteInt32(buf, p + 8, NVME_LOG_PAGE_HEALTH_INFO);   // ProtocolDataRequestValue
                    Marshal.WriteInt32(buf, p + 12, 0);                           // ProtocolDataRequestSubValue
                    Marshal.WriteInt32(buf, p + 16, SpecificDataSize);            // ProtocolDataOffset
                    Marshal.WriteInt32(buf, p + 20, LogSize);                     // ProtocolDataLength

                    if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, size, buf, size, out int returned, IntPtr.Zero))
                    {
                        log?.Invoke("NVMe : journal de santé non disponible (" + new Win32Exception(Marshal.GetLastWin32Error()).Message + ")");
                        return null;
                    }
                    // STORAGE_PROTOCOL_DATA_DESCRIPTOR : Version, Size, puis STORAGE_PROTOCOL_SPECIFIC_DATA
                    int offset = Marshal.ReadInt32(buf, 8 + 16);
                    int length = Marshal.ReadInt32(buf, 8 + 20);
                    if (offset <= 0 || length < LogSize || 8 + offset + LogSize > size) { log?.Invoke("NVMe : réponse inattendue du pilote."); return null; }
                    var d = new byte[LogSize];
                    Marshal.Copy(buf + 8 + offset, d, 0, LogSize);

                    var r = new NvmeHealthLog
                    {
                        CriticalWarning = d[0],
                        TemperatureC = (d[1] | d[2] << 8) - 273,
                        AvailableSpare = d[3],
                        AvailableSpareThreshold = d[4],
                        PercentageUsed = d[5],
                        DataUnitsRead = BitConverter.ToUInt64(d, 32),
                        DataUnitsWritten = BitConverter.ToUInt64(d, 48),
                        PowerCycles = BitConverter.ToUInt64(d, 112),
                        PowerOnHours = BitConverter.ToUInt64(d, 128),
                        UnsafeShutdowns = BitConverter.ToUInt64(d, 144),
                        MediaErrors = BitConverter.ToUInt64(d, 160),
                        ErrorLogEntries = BitConverter.ToUInt64(d, 176),
                    };
                    log?.Invoke($"NVMe : usure {r.PercentageUsed} %, réserve {r.AvailableSpare} %, {r.PowerOnHours} h, {r.TemperatureC} °C, erreurs média {r.MediaErrors}");
                    return r;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
    }
}
