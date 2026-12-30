using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace MareyaUSBFix.Core
{
    /// <summary>Fiche technique d'un ordinateur (lecture seule, par WMI) : pour vendre un PC d'occasion en toute transparence.</summary>
    public sealed class PcInfo
    {
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string Cpu { get; set; }
        public int Cores { get; set; }
        public int Threads { get; set; }
        public long RamBytes { get; set; }
        public int RamModules { get; set; }
        public int RamSlots { get; set; }
        public string RamType { get; set; }
        public int RamSpeed { get; set; }
        public List<string> Disks { get; } = new List<string>();
        public string SystemDiskHealth { get; set; }
        public int? SystemDiskPercent { get; set; }
        public List<string> Gpus { get; } = new List<string>();
        public string Resolution { get; set; }
        public string Windows { get; set; }
        /// <summary>« Windows 11 Professionnel 24H2 »</summary>
        public string WindowsName { get; set; }
        /// <summary>« 26100.2605 »</summary>
        public string WindowsBuild { get; set; }
        public bool? Activated { get; set; }
        public BatteryReport Battery { get; set; }
        public List<string> Errors { get; } = new List<string>();

        public string Title => string.Join(" ", new[] { Manufacturer, Model }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();

        public string RamText =>
            RamBytes <= 0 ? null
            : $"{Math.Round(RamBytes / 1073741824.0)} Go" + (string.IsNullOrEmpty(RamType) ? "" : " " + RamType)
              + (RamSpeed > 0 ? $" {RamSpeed} MHz" : "")
              + (RamSlots > 0 ? $" ({RamModules} barrette{(RamModules > 1 ? "s" : "")} sur {RamSlots} emplacement{(RamSlots > 1 ? "s" : "")})" : "");

        public string CpuText => string.IsNullOrWhiteSpace(Cpu) ? null
            : Cpu + (Cores > 0 ? $" ({Cores} cœurs" + (Threads > Cores ? $", {Threads} threads)" : ")") : "");

        /// <summary>« 8e génération (2017) », « Ryzen série 5000 (2021) »… d'après le nom du processeur.</summary>
        public string CpuGeneration => Generation(Cpu);

        /// <summary>Cartes graphiques détaillées : nom, mémoire vidéo, intégrée ou dédiée.</summary>
        public List<GpuInfo> GpuDetails { get; } = new List<GpuInfo>();

        public static string Generation(string cpu)
        {
            if (string.IsNullOrWhiteSpace(cpu)) return null;
            string c = cpu.Replace("(R)", "").Replace("(TM)", "");
            var m = System.Text.RegularExpressions.Regex.Match(c, @"Core\s*Ultra\s*[3579]\s*(\d)(\d{2})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value == "1" ? "Core Ultra série 1 (2023)" : $"Core Ultra série {m.Groups[1].Value} (2024)";
            m = System.Text.RegularExpressions.Regex.Match(c, @"\bi[3579]-(\d{3,5})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string d = m.Groups[1].Value; int gen;
                if (d.Length == 3) gen = 1;
                else if (d.Length == 5 || (d.Length == 4 && d[0] == '1')) gen = int.Parse(d.Substring(0, 2));
                else gen = d[0] - '0';
                int[] year = { 0, 2010, 2011, 2012, 2013, 2015, 2015, 2016, 2017, 2018, 2019, 2020, 2021, 2022, 2023 };
                return gen >= 1 && gen <= 14 ? $"{gen}{(gen == 1 ? "re" : "e")} génération ({year[gen]})" : null;
            }
            m = System.Text.RegularExpressions.Regex.Match(c, @"Ryzen\s*(?:AI\s*)?[3579]\s*(?:PRO\s*)?(\d)(\d{3})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int s = m.Groups[1].Value[0] - '0';
                int[] year = { 0, 2017, 2018, 2019, 2020, 2021, 2022, 2023, 2024, 2025 };
                return s >= 1 && s <= 9 ? $"Ryzen série {s}000 ({year[s]})" : null;
            }
            if (System.Text.RegularExpressions.Regex.IsMatch(c, @"Ryzen\s*AI", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Ryzen AI (2024)";
            m = System.Text.RegularExpressions.Regex.Match(c, @"\b(N\d{3,4})\b");
            if (m.Success)
            {
                string n = m.Groups[1].Value.ToUpperInvariant();
                if (n == "N100" || n == "N200" || n == "N300" || n == "N305") return "Alder Lake-N (2023)";
                if (n == "N4500" || n == "N5100" || n == "N6000" || n == "N4505" || n == "N5105") return "Jasper Lake (2021)";
                if (n == "N4000" || n == "N4020" || n == "N4100" || n == "N5000" || n == "N5030" || n == "N4120") return "Gemini Lake (2017)";
                if (n == "N3350" || n == "N3450" || n == "N4200") return "Apollo Lake (2016)";
                if (n.StartsWith("N2") || n.StartsWith("N35") || n.StartsWith("N37")) return "Bay Trail / Braswell (2014)";
            }
            return null;
        }

        public static PcInfo Read(Action<string> log = null)
        {
            log = log ?? (_ => { });
            var pc = new PcInfo();
            void Try(string what, Action a) { try { a(); } catch (Exception ex) { pc.Errors.Add(what); log($"{what} : {ex.Message}"); } }

            Try("Ordinateur", () =>
            {
                foreach (var o in Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem"))
                {
                    pc.Manufacturer = CleanMaker(S(o, "Manufacturer"));
                    pc.Model = S(o, "Model");
                    pc.RamBytes = Convert.ToInt64(o["TotalPhysicalMemory"] ?? 0L);
                }
                // Lenovo met le vrai nom commercial dans Win32_ComputerSystemProduct.Version
                foreach (var o in Query("SELECT Version, IdentifyingNumber FROM Win32_ComputerSystemProduct"))
                {
                    string v = S(o, "Version");
                    if ((pc.Manufacturer ?? "").StartsWith("Lenovo", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v) && v.Length > 3) pc.Model = v;
                    pc.SerialNumber = Valid(S(o, "IdentifyingNumber"));
                }
                if (pc.SerialNumber == null)
                    foreach (var o in Query("SELECT SerialNumber FROM Win32_BIOS")) pc.SerialNumber = Valid(S(o, "SerialNumber"));
            });
            Try("Processeur", () =>
            {
                foreach (var o in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
                {
                    pc.Cpu = System.Text.RegularExpressions.Regex.Replace(S(o, "Name") ?? "", @"\s+", " ").Replace("(R)", "").Replace("(TM)", "").Replace(" CPU", "").Trim();
                    pc.Cpu = System.Text.RegularExpressions.Regex.Replace(pc.Cpu, @"\s*@\s*([\d.]+)\s*GHz", m => " (" + m.Groups[1].Value.Replace(".", ",") + " GHz)");
                    pc.Cores += Convert.ToInt32(o["NumberOfCores"] ?? 0);
                    pc.Threads += Convert.ToInt32(o["NumberOfLogicalProcessors"] ?? 0);
                }
            });
            Try("Mémoire", () =>
            {
                long total = 0;
                foreach (var o in Query("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
                {
                    total += Convert.ToInt64(o["Capacity"] ?? 0L);
                    pc.RamModules++;
                    int speed = Convert.ToInt32(o["ConfiguredClockSpeed"] ?? o["Speed"] ?? 0);
                    if (speed == 0) speed = Convert.ToInt32(o["Speed"] ?? 0);
                    pc.RamSpeed = Math.Max(pc.RamSpeed, speed);
                    pc.RamType = pc.RamType ?? MemoryType(Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0));
                }
                if (total > 0) pc.RamBytes = total;
                foreach (var o in Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
                    pc.RamSlots += Convert.ToInt32(o["MemoryDevices"] ?? 0);
                if (pc.RamSlots < pc.RamModules) pc.RamSlots = 0; // valeur incohérente : on ne l'affiche pas
            });
            Try("Disques", () =>
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk")))
                    foreach (ManagementObject o in s.Get())
                    {
                        int bus = Convert.ToInt32(o["BusType"] ?? 0), media = Convert.ToInt32(o["MediaType"] ?? 0);
                        if (bus == 7 || bus == 12 || bus == 15) continue; // USB, carte SD, disque virtuel : pas le disque du PC
                        string kind = bus == 17 ? "SSD NVMe" : media == 4 ? "SSD" : media == 3 ? "Disque dur" : "Disque";
                        long size = Convert.ToInt64(o["Size"] ?? 0L);
                        pc.Disks.Add($"{kind} {Capacity(size)}  ({(S(o, "FriendlyName") ?? "").Trim()})");
                    }
            });
            Try("Santé du disque", () =>
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows).Substring(0, 3);
                var h = DiskHealth.Check(sys);
                pc.SystemDiskPercent = h.Percent;
                pc.SystemDiskHealth = h.Percent.HasValue ? $"{h.Percent} % ({h.VerdictText.ToLowerInvariant()})" : h.VerdictText;
            });
            Try("Carte graphique", () =>
            {
                foreach (var o in Query("SELECT Name, AdapterRAM, DriverVersion, CurrentHorizontalResolution, CurrentVerticalResolution FROM Win32_VideoController"))
                {
                    string n = S(o, "Name");
                    if (string.IsNullOrWhiteSpace(n) || n.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Remote", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var g = new GpuInfo { Name = n.Replace("(R)", "").Replace("(TM)", "").Trim(), Driver = S(o, "DriverVersion") };
                    // AdapterRAM plafonne à 4 Go : la vraie taille est dans le registre du pilote
                    long wmiRam = Convert.ToInt64(o["AdapterRAM"] ?? 0L) & 0xFFFFFFFFL;
                    g.VramBytes = Math.Max(wmiRam, GpuInfo.RegistryVram(n));
                    pc.GpuDetails.Add(g);
                    int w = Convert.ToInt32(o["CurrentHorizontalResolution"] ?? 0), hgt = Convert.ToInt32(o["CurrentVerticalResolution"] ?? 0);
                    if (w > 0 && hgt > 0 && pc.Resolution == null) pc.Resolution = $"{w} × {hgt}";
                }
                GpuInfo.ReadNvidiaSmi(pc.GpuDetails, log);
                foreach (var g in pc.GpuDetails) pc.Gpus.Add(g.Text);
            });
            Try("Windows", () =>
            {
                // Version commerciale (22H2, 24H2, 25H2…) et numéro de build exact, dans le registre
                string display = null; int ubr = 0;
                using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    display = (k?.GetValue("DisplayVersion") as string) ?? (k?.GetValue("ReleaseId") as string);
                    if (k?.GetValue("UBR") is int u) ubr = u;
                }
                foreach (var o in Query("SELECT Caption, OSArchitecture, BuildNumber FROM Win32_OperatingSystem"))
                {
                    string cap = (S(o, "Caption") ?? "").Replace("Microsoft ", "").Trim();
                    int.TryParse(S(o, "BuildNumber"), out int build);
                    // Windows 11 se déclare parfois « Windows 10 » : le numéro de build fait foi
                    if (build >= 22000 && cap.StartsWith("Windows 10")) cap = "Windows 11" + cap.Substring(10);
                    string arch = (S(o, "OSArchitecture") ?? "").Replace("-bit", " bits").Replace("64 bits", "64 bits").Trim();
                    pc.WindowsName = (cap + (string.IsNullOrWhiteSpace(display) ? "" : " " + display)).Trim();
                    pc.WindowsBuild = build > 0 ? (ubr > 0 ? $"{build}.{ubr}" : build.ToString()) : null;
                    pc.Windows = pc.WindowsName + (arch.Length > 0 ? $" ({arch})" : "") + (pc.WindowsBuild != null ? $" — build {pc.WindowsBuild}" : "");
                }
            });
            Try("Activation", () =>
            {
                foreach (var o in Query("SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL"))
                {
                    int st = Convert.ToInt32(o["LicenseStatus"] ?? 0);
                    if (st == 1) { pc.Activated = true; break; }
                    pc.Activated = false;
                }
            });
            Try("Batterie", () =>
            {
                var b = BatteryReport.Read(log);
                if (b.Batteries.Count > 0) pc.Battery = b;
            });
            log($"Fiche PC : {pc.Title}");
            return pc;
        }

        public string BatteryText
        {
            get
            {
                var b = Battery?.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
                if (b == null) return Battery == null ? "Pas de batterie" : null;
                string text = b.HealthPercent.HasValue ? $"{b.HealthPercent} % ({b.Verdict.ToLowerInvariant()})" : b.Verdict;
                var t = BatteryTest.Last;
                return t == null ? text + ", non testée" : t.Verdict == BatteryTestVerdict.Good ? text + $", testée {BatteryTestResult.Text(t.Duration)} : tient la charge" : t.Title;
            }
        }

        // ---------- Outils ----------

        private static IEnumerable<ManagementObject> Query(string wql)
        {
            using (var s = new ManagementObjectSearcher(wql))
                foreach (ManagementObject o in s.Get()) yield return o;
        }

        private static string S(ManagementBaseObject o, string p) => (o[p] as string)?.Trim();

        private static string Valid(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return null;
            string s = serial.Trim();
            string up = s.ToUpperInvariant();
            if (up.Contains("O.E.M") || up.Contains("DEFAULT") || up.Contains("TO BE FILLED") || up == "NONE" || up == "0" || s.Distinct().Count() <= 1) return null;
            return s;
        }

        private static string CleanMaker(string m)
        {
            if (string.IsNullOrWhiteSpace(m)) return m;
            string u = m.ToUpperInvariant();
            if (u.StartsWith("HEWLETT") || u == "HP") return "HP";
            if (u.StartsWith("DELL")) return "Dell";
            if (u.StartsWith("LENOVO")) return "Lenovo";
            if (u.StartsWith("ASUSTEK")) return "Asus";
            if (u.StartsWith("ACER")) return "Acer";
            if (u.StartsWith("TOSHIBA")) return "Toshiba";
            if (u.StartsWith("MICRO-STAR")) return "MSI";
            return m;
        }

        private static string MemoryType(int t)
        {
            switch (t)
            {
                case 20: return "DDR";
                case 21: return "DDR2";
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                default: return null;
            }
        }

        /// <summary>Capacité « commerciale » : 256 Go, 512 Go, 1 To…</summary>
        public static string Capacity(long bytes)
        {
            if (bytes <= 0) return "?";
            double gb = bytes / 1e9;
            int[] std = { 32, 64, 120, 128, 240, 250, 256, 320, 480, 500, 512, 640, 750, 960, 1000, 1024, 2000, 2048, 4000 };
            int near = std.OrderBy(x => Math.Abs(x - gb)).First();
            double v = Math.Abs(near - gb) / near < 0.08 ? near : Math.Round(gb);
            return v >= 1000 ? $"{v / 1000:0.#} To" : $"{v:0} Go";
        }
    }

    /// <summary>Une carte graphique : intégrée au processeur (mémoire partagée) ou dédiée (NVIDIA, AMD Radeon RX…).</summary>
    public sealed class GpuInfo
    {
        public string Name { get; set; }
        public long VramBytes { get; set; }
        public string Driver { get; set; }
        public int? TemperatureC { get; set; }

        public bool Dedicated
        {
            get
            {
                string n = (Name ?? "").ToUpperInvariant();
                if (n.Contains("NVIDIA") || n.Contains("GEFORCE") || n.Contains("QUADRO") || n.Contains("RTX") || n.Contains("GTX")) return true;
                if (n.Contains("RADEON") && (n.Contains(" RX ") || n.Contains("RX ") || n.Contains(" PRO W") || n.Contains(" R7 M") || n.Contains(" R5 M") || n.Contains("FIREPRO"))) return true;
                if (n.Contains("INTEL") && n.Contains("ARC") && !n.Contains("GRAPHICS")) return true;
                return false;
            }
        }

        public string Text
        {
            get
            {
                string mem = VramBytes >= 512L * 1024 * 1024
                    ? $"{Math.Round(VramBytes / 1073741824.0 * 2) / 2:0.#} Go"
                    : null;
                if (Dedicated) return Name + (mem != null ? $" — {mem} de mémoire vidéo" : "") + " (carte dédiée)";
                return Name + " (intégrée, mémoire partagée)";
            }
        }

        /// <summary>Mémoire vidéo réelle d'après la clé du pilote (HardwareInformation.qwMemorySize / MemorySize).</summary>
        public static long RegistryVram(string adapterName)
        {
            long best = 0;
            try
            {
                using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var cls = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return 0;
                    foreach (var sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        using (var k = cls.OpenSubKey(sub))
                        {
                            string desc = k?.GetValue("DriverDesc") as string;
                            if (desc == null || !string.Equals(desc.Trim(), adapterName.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                            object q = k.GetValue("HardwareInformation.qwMemorySize");
                            object d = k.GetValue("HardwareInformation.MemorySize");
                            long v = 0;
                            if (q is long l) v = l;
                            else if (q is byte[] qb && qb.Length >= 8) v = BitConverter.ToInt64(qb, 0);
                            else if (d is int i) v = (uint)i;
                            else if (d is byte[] db && db.Length >= 4) v = BitConverter.ToUInt32(db, 0);
                            best = Math.Max(best, v);
                        }
                    }
                }
            }
            catch { }
            return best;
        }

        /// <summary>Cartes NVIDIA : nvidia-smi (installé avec le pilote) donne la mémoire exacte et la température.</summary>
        public static void ReadNvidiaSmi(List<GpuInfo> gpus, Action<string> log)
        {
            if (!gpus.Any(g => (g.Name ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)) return;
            string[] paths =
            {
                System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe")
            };
            string exe = paths.FirstOrDefault(System.IO.File.Exists);
            if (exe == null) return;
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(exe, "--query-gpu=name,memory.total,temperature.gpu --format=csv,noheader,nounits")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    foreach (var line in output.Split('\n'))
                    {
                        var f = line.Split(',').Select(x => x.Trim()).ToArray();
                        if (f.Length < 3) continue;
                        var g = gpus.FirstOrDefault(x => (x.Name ?? "").IndexOf(f[0].Replace("NVIDIA ", ""), StringComparison.OrdinalIgnoreCase) >= 0);
                        if (g == null) continue;
                        if (long.TryParse(f[1], out long mib) && mib > 0) g.VramBytes = mib * 1024 * 1024;
                        if (int.TryParse(f[2], out int t)) g.TemperatureC = t;
                    }
                }
            }
            catch (Exception ex) { log?.Invoke("nvidia-smi : " + ex.Message); }
        }
    }
}
