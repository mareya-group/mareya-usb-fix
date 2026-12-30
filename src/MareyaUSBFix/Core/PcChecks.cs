using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;

namespace MareyaUSBFix.Core
{
    public enum CheckState { Ok, Warning, Bad, Unknown }

    /// <summary>Résultat d'un contrôle : « Pilotes : 2 en erreur », « Verrou entreprise : aucun »…</summary>
    public sealed class CheckItem
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public string Detail { get; set; }
        public CheckState State { get; set; }
        public override string ToString() => $"{Name} : {Value}" + (string.IsNullOrEmpty(Detail) ? "" : $" ({Detail})");
    }

    /// <summary>
    /// Contrôles avant vente d'un PC d'occasion (lecture seule) : pilotes en erreur, PC encore géré par une
    /// entreprise (Intune, Autopilot, domaine), BitLocker, mot de passe BIOS, Wi-Fi, Bluetooth, webcam, empreinte.
    /// </summary>
    public static class PcChecks
    {
        public static List<CheckItem> Run(Action<string> log = null)
        {
            log = log ?? (_ => { });
            var list = new List<CheckItem>();
            void Add(Func<CheckItem> f, string what)
            {
                try { var c = f(); if (c != null) list.Add(c); }
                catch (Exception ex) { log($"{what} : {ex.Message}"); list.Add(new CheckItem { Name = what, Value = "Non vérifiable", State = CheckState.Unknown }); }
            }
            List<ManagementObject> devices = null;
            try { devices = Query("SELECT Name, PNPClass, ConfigManagerErrorCode, Present FROM Win32_PnPEntity").ToList(); }
            catch (Exception ex) { log("Périphériques : " + ex.Message); }

            Add(() => Drivers(devices), "Pilotes");
            Add(CorporateLock, "Verrou entreprise");
            Add(Windows11Support.Read, "Windows 11");
            Add(BitLocker, "BitLocker");
            Add(BiosPassword, "Mot de passe BIOS");
            Add(Wifi, "Wi-Fi");
            Add(() => Device(devices, "Bluetooth", new[] { "Bluetooth" }, n => n.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0 && n.IndexOf("Enumerator", StringComparison.OrdinalIgnoreCase) < 0 && n.IndexOf("LE ", StringComparison.Ordinal) < 0), "Bluetooth");
            Add(() => Device(devices, "Webcam", new[] { "Camera", "Image" }, n => n.IndexOf("scan", StringComparison.OrdinalIgnoreCase) < 0), "Webcam");
            Add(() => Device(devices, "Lecteur d'empreintes", new[] { "Biometric" }, n => true, optional: true), "Lecteur d'empreintes");
            foreach (var c in list) log(c.ToString());
            return list;
        }

        // ---------- Pilotes ----------

        private static CheckItem Drivers(List<ManagementObject> devices)
        {
            if (devices == null) return new CheckItem { Name = "Pilotes", Value = "Non vérifiable", State = CheckState.Unknown };
            var bad = devices.Where(d => Convert.ToInt32(d["ConfigManagerErrorCode"] ?? 0) != 0
                                         && !(d["Present"] is bool p && !p)
                                         && Convert.ToInt32(d["ConfigManagerErrorCode"] ?? 0) != 22) // 22 = désactivé volontairement
                             .Select(d => (d["Name"] as string ?? "Périphérique inconnu").Trim())
                             .Distinct().ToList();
            return bad.Count == 0
                ? new CheckItem { Name = "Pilotes", Value = "Tous installés", State = CheckState.Ok }
                : new CheckItem { Name = "Pilotes", Value = $"{bad.Count} en erreur", Detail = string.Join(", ", bad.Take(6)) + (bad.Count > 6 ? "…" : ""), State = CheckState.Bad };
        }

        // ---------- PC géré par une entreprise ----------

        private static CheckItem CorporateLock()
        {
            var found = new List<string>();
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                // Autopilot : après une réinitialisation, le PC exigera le compte de l'entreprise
                using (var ap = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Provisioning\Diagnostics\Autopilot"))
                {
                    string tenant = ap?.GetValue("CloudAssignedTenantDomain") as string;
                    if (!string.IsNullOrWhiteSpace(tenant)) found.Add("Autopilot (" + tenant + ")");
                }
                // Inscription MDM (Intune…)
                using (var en = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments"))
                {
                    if (en != null)
                        foreach (var name in en.GetSubKeyNames())
                            using (var k = en.OpenSubKey(name))
                            {
                                string provider = k?.GetValue("ProviderID") as string;
                                string upn = k?.GetValue("UPN") as string;
                                string url = k?.GetValue("DiscoveryServiceFullURL") as string;
                                object state = k?.GetValue("EnrollmentState");
                                // Une vraie inscription d'entreprise a un serveur (URL) ou un compte (UPN) ;
                                // Windows crée aussi des inscriptions locales sans serveur (ex. « WMI_Bridge_Server ») : ignorées.
                                bool real = !string.IsNullOrWhiteSpace(provider)
                                            && (!string.IsNullOrWhiteSpace(url) || !string.IsNullOrWhiteSpace(upn))
                                            && (state == null || Convert.ToInt32(state) == 1);
                                if (real) found.Add("gestion à distance" + (string.IsNullOrWhiteSpace(upn) ? " (" + provider + ")" : " (" + upn + ")"));
                            }
                }
            }
            // Joint à Azure AD / Entra ID
            try
            {
                string tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "dsregcmd.exe");
                if (!File.Exists(tool)) tool = Path.Combine(Environment.SystemDirectory, "dsregcmd.exe");
                if (File.Exists(tool))
                {
                    var psi = new ProcessStartInfo(tool, "/status") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                    using (var p = Process.Start(psi))
                    {
                        string output = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(15000);
                        string Field(string key) => output.Split('\n').Select(l => l.Trim())
                            .FirstOrDefault(l => l.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase) || l.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
                            ?.Split(new[] { ':' }, 2).ElementAtOrDefault(1)?.Trim();
                        if (string.Equals(Field("AzureAdJoined"), "YES", StringComparison.OrdinalIgnoreCase))
                            found.Add("compte d'entreprise Microsoft" + (string.IsNullOrWhiteSpace(Field("TenantName")) ? "" : " (" + Field("TenantName") + ")"));
                    }
                }
            }
            catch { }
            // Domaine Windows classique
            foreach (var o in Query("SELECT PartOfDomain, Domain FROM Win32_ComputerSystem"))
                if (o["PartOfDomain"] is bool joined && joined) found.Add("domaine " + (o["Domain"] as string));

            found = found.Distinct().ToList();
            return found.Count == 0
                ? new CheckItem { Name = "Verrou entreprise", Value = "Aucun", Detail = "PC libre", State = CheckState.Ok }
                : new CheckItem { Name = "Verrou entreprise", Value = "PC d'entreprise", Detail = string.Join(" ; ", found), State = CheckState.Bad };
        }

        // ---------- BitLocker ----------

        private static CheckItem BitLocker()
        {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows).Substring(0, 2);
            var scope = new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption");
            scope.Connect();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume")))
                foreach (ManagementObject o in s.Get())
                {
                    if (!string.Equals(o["DriveLetter"] as string, sys, StringComparison.OrdinalIgnoreCase)) continue;
                    int st = Convert.ToInt32(o["ProtectionStatus"] ?? 2);
                    if (st == 0) return new CheckItem { Name = "BitLocker", Value = "Désactivé", State = CheckState.Ok };
                    if (st == 1) return new CheckItem { Name = "BitLocker", Value = "Activé", Detail = "sans la clé de récupération, le disque peut se bloquer", State = CheckState.Warning };
                }
            return new CheckItem { Name = "BitLocker", Value = "Non vérifiable", State = CheckState.Unknown };
        }

        // ---------- Mot de passe BIOS (HP, Lenovo, Dell) ----------

        private static CheckItem BiosPassword()
        {
            bool? set = null;
            try
            {
                var scope = new ManagementScope(@"\\.\root\HP\InstrumentedBIOS"); scope.Connect();
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT Name, IsSet FROM HP_BIOSPassword")))
                    foreach (ManagementObject o in s.Get())
                    {
                        set = set ?? false;
                        if (Convert.ToInt32(o["IsSet"] ?? 0) == 1) set = true;
                    }
            }
            catch { }
            if (set == null)
                try
                {
                    var scope = new ManagementScope(@"\\.\root\wmi"); scope.Connect();
                    using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT PasswordState FROM Lenovo_BiosPasswordSettings")))
                        foreach (ManagementObject o in s.Get()) set = Convert.ToInt32(o["PasswordState"] ?? 0) != 0;
                }
                catch { }
            if (set == null)
                try
                {
                    var scope = new ManagementScope(@"\\.\root\dcim\sysman\wmisecurity"); scope.Connect();
                    using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT NameId, IsPasswordSet FROM PasswordObject")))
                        foreach (ManagementObject o in s.Get())
                        {
                            set = set ?? false;
                            if (Convert.ToInt32(o["IsPasswordSet"] ?? 0) == 1) set = true;
                        }
                }
                catch { }
            if (set == null) return new CheckItem { Name = "Mot de passe BIOS", Value = "Non vérifiable", Detail = "à contrôler en entrant dans le BIOS (F2, F10, Échap…)", State = CheckState.Unknown };
            return set.Value
                ? new CheckItem { Name = "Mot de passe BIOS", Value = "Présent", Detail = "à retirer avant la vente", State = CheckState.Bad }
                : new CheckItem { Name = "Mot de passe BIOS", Value = "Aucun", State = CheckState.Ok };
        }

        // ---------- Matériel ----------

        private static CheckItem Wifi()
        {
            foreach (var o in Query("SELECT Name, NetConnectionID, PhysicalAdapter, ConfigManagerErrorCode FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
            {
                string n = (o["Name"] as string ?? "") + " " + (o["NetConnectionID"] as string ?? "");
                if (n.IndexOf("Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Wireless", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("WLAN", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("802.11", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool ok = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0) == 0;
                    return new CheckItem { Name = "Wi-Fi", Value = ok ? "Présent" : "En erreur", Detail = (o["Name"] as string)?.Trim(), State = ok ? CheckState.Ok : CheckState.Bad };
                }
            }
            return new CheckItem { Name = "Wi-Fi", Value = "Absent", Detail = "aucune carte Wi-Fi détectée", State = CheckState.Warning };
        }

        private static CheckItem Device(List<ManagementObject> devices, string label, string[] classes, Func<string, bool> filter, bool optional = false)
        {
            if (devices == null) return new CheckItem { Name = label, Value = "Non vérifiable", State = CheckState.Unknown };
            var matches = devices.Where(d => classes.Contains(d["PNPClass"] as string ?? "", StringComparer.OrdinalIgnoreCase)
                                             && !(d["Present"] is bool p && !p)
                                             && filter((d["Name"] as string) ?? "")).ToList();
            if (matches.Count == 0)
                return optional ? null : new CheckItem { Name = label, Value = "Absent", State = CheckState.Warning };
            var bad = matches.FirstOrDefault(d => Convert.ToInt32(d["ConfigManagerErrorCode"] ?? 0) != 0 && Convert.ToInt32(d["ConfigManagerErrorCode"] ?? 0) != 22);
            var dev = bad ?? matches[0];
            return new CheckItem { Name = label, Value = bad == null ? "Présent" : "En erreur", Detail = (dev["Name"] as string)?.Trim(), State = bad == null ? CheckState.Ok : CheckState.Bad };
        }

        private static IEnumerable<ManagementObject> Query(string wql)
        {
            using (var s = new ManagementObjectSearcher(wql))
                foreach (ManagementObject o in s.Get()) yield return o;
        }
    }
}
