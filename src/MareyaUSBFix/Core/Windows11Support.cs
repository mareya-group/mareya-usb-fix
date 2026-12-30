using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MareyaUSBFix.Core
{
    /// <summary>
    /// Ce PC peut-il recevoir Windows 11 officiellement ? Windows 10 n'est plus mis à jour gratuitement :
    /// c'est une question clé pour vendre un PC d'occasion.
    /// </summary>
    public static class Windows11Support
    {
        /// <summary>true = pris en charge, false = trop ancien, null = modèle non reconnu.</summary>
        public static bool? Cpu(string name)
        {
            string c = (name ?? "").Replace("(R)", "").Replace("(TM)", "");
            Match M(string p) => Regex.Match(c, p, RegexOptions.IgnoreCase);
            if (M(@"Core\s*Ultra|Core\s*[3579]\s+\d{3}[A-Z]|Ryzen\s*AI").Success) return true;
            var m = M(@"\bi[3579]-(\d{3,5})");
            if (m.Success)
            {
                string d = m.Groups[1].Value;
                int gen = d.Length == 3 ? 1 : d.Length == 5 || d[0] == '1' ? int.Parse(d.Substring(0, 2)) : d[0] - '0';
                return gen >= 8 || d == "7820" && c.IndexOf("7820HQ", StringComparison.OrdinalIgnoreCase) >= 0 ? true : gen == 7 && c.IndexOf("X", StringComparison.Ordinal) > 0 ? (bool?)null : false;
            }
            m = M(@"\b[im][3579]?-(\d)Y"); // basse consommation : m3-7Y30, i5-8200Y…
            if (m.Success) return m.Groups[1].Value[0] >= '8';
            if (M(@"\bi[357]\s+(CPU\s+)?[MQLU]?\s*\d{3}\b").Success) return false; // première génération
            m = M(@"Ryzen\s*(?:Threadripper\s*)?[3579]?\s*(?:PRO\s*)?(\d)\d{3}([A-Z]*)");
            if (m.Success)
            {
                int s = m.Groups[1].Value[0] - '0'; string suffix = m.Groups[2].Value.ToUpperInvariant();
                return s >= 3 ? true : s == 2 && (suffix == "" || suffix == "X" || suffix == "E") ? true : false; // les 2000 U/G sont de la première génération
            }
            if (M(@"\bN(4\d{3}|5\d{3}|6\d{3}|[1-3]\d{2})\b").Success) return !M(@"\bN4200\b").Success; // Gemini Lake et suivants ; N4200 = Apollo Lake
            if (M(@"\bN[23]\d{3}\b|Core.*(Duo|Quad|\bM-)|Atom|\bE[12]-|\bA\d{1,2}-\d{4}|Phenom|Turion|Sempron|\bFX-").Success) return false;
            return null;
        }

        /// <param name="tpm">version de la puce de sécurité (« 2.0 »), null si absente ou désactivée</param>
        /// <param name="uefi">null si inconnu</param>
        public static CheckItem Evaluate(string cpu, long ram, long disk, string tpm, bool? uefi, bool installed)
        {
            bool? known = Cpu(cpu);
            var blocking = new List<string>(); var settings = new List<string>();
            if (known == false) blocking.Add("processeur trop ancien");
            if (ram > 0 && ram < 3_500_000_000) blocking.Add("moins de 4 Go de RAM");
            if (disk > 0 && disk < 60_000_000_000) blocking.Add("disque de moins de 64 Go");
            if (tpm == null) settings.Add("puce TPM à activer dans le BIOS (ou absente)");
            else if (!tpm.StartsWith("2")) blocking.Add("puce TPM " + tpm + " au lieu de 2.0");
            if (uefi == false) settings.Add("Windows démarre en ancien mode (à passer en UEFI)");

            CheckItem Item(string value, string detail, CheckState s) => new CheckItem { Name = "Windows 11", Value = value, Detail = detail, State = s };
            if (installed) return blocking.Count == 0 ? Item("Installé", "", CheckState.Ok) : Item("Installé, non pris en charge", string.Join(", ", blocking) + " : mises à jour non garanties", CheckState.Warning);
            if (blocking.Count > 0) return Item("Non compatible", string.Join(", ", blocking), CheckState.Warning);
            if (settings.Count > 0) return Item("Réglages à faire", string.Join(", ", settings), CheckState.Warning);
            return known == null ? Item("À vérifier", "processeur non reconnu : voir la liste de Microsoft", CheckState.Unknown) : Item("Compatible", "passage gratuit depuis Windows 10", CheckState.Ok);
        }

        public static CheckItem Read()
        {
            string cpu = null, tpm = null; long ram = 0, disk = 0; int build = 0;
            foreach (var o in Query(@"root\cimv2", "SELECT Name FROM Win32_Processor")) cpu = o["Name"] as string;
            foreach (var o in Query(@"root\cimv2", "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem")) ram = Convert.ToInt64(o["TotalPhysicalMemory"] ?? 0L);
            foreach (var o in Query(@"root\cimv2", "SELECT BuildNumber, ProductType FROM Win32_OperatingSystem"))
            {
                if (Convert.ToInt32(o["ProductType"] ?? 1) != 1) return null; // Windows Server : sans objet
                int.TryParse(o["BuildNumber"] as string, out build);
            }
            string sys = System.IO.Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 2);
            foreach (var part in Query(@"root\cimv2", $"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{sys}'}} WHERE AssocClass=Win32_LogicalDiskToPartition"))
                foreach (var o in Query(@"root\cimv2", $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{part["DeviceID"]}'}} WHERE AssocClass=Win32_DiskDriveToDiskPartition")) disk = Convert.ToInt64(o["Size"] ?? 0L);
            try
            {
                foreach (var o in Query(@"root\cimv2\Security\MicrosoftTpm", "SELECT SpecVersion, IsEnabled_InitialValue FROM Win32_Tpm"))
                    if (!(o["IsEnabled_InitialValue"] is bool on) || on) tpm = (o["SpecVersion"] as string)?.Split(',')[0].Trim();
            }
            catch (ManagementException) { /* pas de TPM */ }
            bool? uefi = null;
            try { if (GetFirmwareType(out int type)) uefi = type == 2 ? true : type == 1 ? false : (bool?)null; }
            catch (EntryPointNotFoundException) { /* Windows 7 */ }
            return Evaluate(cpu, ram, disk, tpm, uefi, build >= 22000);
        }

        private static List<ManagementObject> Query(string scope, string wql)
        {
            using (var s = new ManagementObjectSearcher(scope, wql)) return s.Get().Cast<ManagementObject>().ToList();
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFirmwareType(out int type);
    }
}
