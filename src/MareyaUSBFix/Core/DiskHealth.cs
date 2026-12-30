using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace MareyaUSBFix.Core
{
    public enum HealthVerdict { Good, Warning, Critical, Unknown }

    /// <summary>Résultat du diagnostic de santé d'un disque physique.</summary>
    public sealed class DiskHealthReport
    {
        public string DriveRoot { get; set; }
        public string Model { get; set; }
        public string Serial { get; set; }
        public string Firmware { get; set; }
        public string Bus { get; set; }
        public string MediaType { get; set; }
        public ulong SizeBytes { get; set; }
        public HealthVerdict Verdict { get; set; } = HealthVerdict.Unknown;
        public List<string> Reasons { get; } = new List<string>();
        public List<KeyValuePair<string, string>> Details { get; } = new List<KeyValuePair<string, string>>();
        public bool HasSmartData { get; set; }
        /// <summary>Indices de faux disque (numéro de série illisible, modèle du boîtier USB au lieu du disque).</summary>
        public bool Suspicious { get; set; }
        public HealthInputs Inputs { get; } = new HealthInputs();
        /// <summary>Santé estimée en % (null = le disque ne transmet pas assez d'informations).</summary>
        public int? Percent { get; set; }
        public List<string> PercentBreakdown { get; set; } = new List<string>();

        public string VerdictText
        {
            get
            {
                switch (Verdict)
                {
                    case HealthVerdict.Good: return "Bon état";
                    case HealthVerdict.Warning: return "À surveiller";
                    case HealthVerdict.Critical: return "Risque de panne : sauvegardez vos données au plus vite";
                    default: return "État inconnu : ce disque ne transmet pas ses informations de santé";
                }
            }
        }

        public void Raise(HealthVerdict level, string reason)
        {
            if (Verdict == HealthVerdict.Unknown || level > Verdict) Verdict = level;
            Reasons.Add(reason);
        }

        public void Add(string key, string value) => Details.Add(new KeyValuePair<string, string>(key, value));
    }

    /// <summary>
    /// Lit l'état de santé d'un disque, en lecture seule. Deux sources complémentaires :
    /// l'API de stockage de Windows (MSFT_PhysicalDisk / compteurs de fiabilité, y compris NVMe)
    /// et les attributs SMART bruts (MSStorageDriver_*, disques SATA). Les clés USB et beaucoup de
    /// boîtiers externes n'exposent ni l'une ni l'autre : le verdict est alors « inconnu ».
    /// </summary>
    public static class DiskHealth
    {
        public static DiskHealthReport Check(string driveRoot, Action<string> log = null)
        {
            log = log ?? (_ => { });
            var report = new DiskHealthReport { DriveRoot = driveRoot };
            string letter = driveRoot.Substring(0, 2); // « E: »

            // 1. Retrouver le disque physique qui porte ce lecteur
            ManagementObject disk = FindPhysicalDisk(letter);
            if (disk == null)
            {
                report.Raise(HealthVerdict.Unknown, "Disque physique introuvable pour ce lecteur (lecteur virtuel ou réseau ?).");
                return report;
            }

            int index = Convert.ToInt32(disk["Index"]);
            report.Model = (disk["Model"] as string)?.Trim();
            report.Serial = (disk["SerialNumber"] as string)?.Trim();
            report.Firmware = (disk["FirmwareRevision"] as string)?.Trim();
            report.SizeBytes = Convert.ToUInt64(disk["Size"] ?? 0UL);
            string pnp = disk["PNPDeviceID"] as string ?? "";
            report.Bus = disk["InterfaceType"] as string;

            // 2. API de stockage de Windows
            Safe(() => ReadStorageApi(index, report), "API de stockage", log);
            // 3. SMART brut (complète ou remplace)
            Safe(() => ReadSmart(pnp, report), "SMART", log);
            // 4. SSD NVMe : journal de santé lu directement (usure, heures, erreurs) si Windows n'a pas donné l'usure
            if (!report.Inputs.Wear.HasValue && !string.Equals(report.Bus, "USB", StringComparison.OrdinalIgnoreCase))
                Safe(() => ApplyNvme(NvmeHealth.Read(index, log), report), "NVMe", log);

            report.Add("Modèle", report.Model ?? "?");
            bool serialBad = !string.IsNullOrEmpty(report.Serial) && !SerialLooksValid(report.Serial);
            if (serialBad) report.Add("Numéro de série", "Illisible (suspect)");
            else if (!string.IsNullOrEmpty(report.Serial)) report.Add("Numéro de série", report.Serial);
            if (!string.IsNullOrEmpty(report.Firmware)) report.Add("Firmware", report.Firmware);
            report.Add("Capacité annoncée", FormatBytes(report.SizeBytes));
            report.Add("Connexion", report.Bus ?? "?");
            if (!string.IsNullOrEmpty(report.MediaType)) report.Add("Type", report.MediaType);

            // Pourcentage de santé, cohérent avec le verdict
            var (percent, breakdown) = HealthScore.Compute(report.Inputs);
            report.Percent = report.HasSmartData ? percent : null;
            report.PercentBreakdown = breakdown;
            if (report.Percent < 25 && report.Verdict != HealthVerdict.Critical) report.Verdict = HealthVerdict.Critical;
            else if (report.Percent < 50 && (report.Verdict == HealthVerdict.Good || report.Verdict == HealthVerdict.Unknown)) report.Verdict = HealthVerdict.Warning;

            // Indices de faux disque : ils ne prouvent rien seuls, mais imposent le test d'authenticité.
            bool bridge = IsGenericBridge(report.Model);
            if (bridge)
                report.Reasons.Add("Le modèle affiché est celui du boîtier USB, pas du disque : Windows ne voit pas sa vraie santé.");
            if (serialBad)
                report.Reasons.Add("Numéro de série illisible : fréquent sur les faux disques et fausses clés.");
            if (bridge || serialBad)
            {
                report.Suspicious = true;
                report.Reasons.Add("Lancez le « Test rapide » d'authenticité (quelques minutes) pour vérifier la capacité réelle.");
            }

            if (!report.HasSmartData && report.Verdict == HealthVerdict.Unknown)
                report.Reasons.Add("Aucune donnée de santé transmise (fréquent pour les clés USB et boîtiers externes). " +
                                   "Utilisez le test d'authenticité pour vérifier la mémoire elle-même.");
            else if (report.Verdict == HealthVerdict.Unknown)
                report.Verdict = HealthVerdict.Good;
            return report;
        }

        /// <summary>
        /// Type réel d'un lecteur d'après son bus physique (Windows déclare souvent une carte SD ou un
        /// disque USB comme « disque fixe ») : « Carte SD », « Clé USB », « Disque externe USB »,
        /// « SSD interne »… null si inconnu. Lecture seule, rapide.
        /// </summary>
        public static string DescribeKind(string driveRoot, bool removableByWindows)
        {
            try
            {
                var disk = FindPhysicalDisk(driveRoot.Substring(0, 2));
                if (disk == null) return null;
                int index = Convert.ToInt32(disk["Index"]);
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT BusType, MediaType FROM MSFT_PhysicalDisk WHERE DeviceId='{index}'")))
                {
                    foreach (ManagementObject pd in s.Get())
                    {
                        int bus = Convert.ToInt32(pd["BusType"] ?? 0), media = Convert.ToInt32(pd["MediaType"] ?? 0);
                        string medium = media == 4 ? "SSD" : media == 3 ? "disque dur" : null;
                        switch (bus)
                        {
                            // Bus SD/MMC déclaré « fixe » par Windows : puce soudée sur la carte mère (eMMC),
                            // pas une carte qu'on retire.
                            case 12: return removableByWindows ? "Carte SD" : "Mémoire intégrée (eMMC)";
                            case 13: return removableByWindows ? "Carte mémoire (MMC)" : "Mémoire intégrée (eMMC)";
                            case 7: return removableByWindows ? "Clé USB" : "Disque externe USB" + (medium != null ? $" ({medium})" : "");
                            case 17: return "SSD interne (NVMe)";
                            case 11: return medium == "SSD" ? "SSD interne (SATA)" : "Disque dur interne (SATA)";
                            case 15: return "Disque virtuel";
                        }
                    }
                }
            }
            catch { /* type inconnu : on garde la description de Windows */ }
            // Repli : l'interface du disque physique suffit à reconnaître l'USB
            try
            {
                var d = FindPhysicalDisk(driveRoot.Substring(0, 2));
                if (d != null && string.Equals(d["InterfaceType"] as string, "USB", StringComparison.OrdinalIgnoreCase))
                    return removableByWindows ? "Clé USB" : "Disque externe USB";
            }
            catch { }
            return null;
        }

        /// <summary>Un vrai numéro de série : au moins 4 caractères, lettres, chiffres et séparateurs simples.</summary>
        internal static bool SerialLooksValid(string serial)
        {
            string s = (serial ?? "").Trim();
            if (s.Length < 4) return false;
            int alnum = 0;
            foreach (char c in s)
            {
                if (c < 0x20 || c > 0x7E) return false;            // caractères de contrôle ou exotiques
                if (char.IsLetterOrDigit(c)) alnum++;
                else if (c != '-' && c != '_' && c != '.' && c != ' ' && c != '/') return false;
            }
            return alnum >= 4 && s.Distinct().Count() > 1;          // pas « 0000000000 »
        }

        /// <summary>Modèle qui désigne la puce du boîtier USB (JMicron, ASMedia, Realtek…) au lieu du disque.</summary>
        internal static bool IsGenericBridge(string model)
        {
            string m = (model ?? "").ToUpperInvariant();
            string[] marks = { "JMICRON", "ASMEDIA", "ASMT", "REALTEK", "RTL9210", "VLI ", "INITIO", "SCSI DISK", "USB DEVICE", "MASS STORAGE", "GENERIC", "USB3.0 DISK", "USB 3.0 DISK" };
            return marks.Any(x => m.Contains(x));
        }

        private static void ApplyNvme(NvmeHealthLog n, DiskHealthReport r)
        {
            if (n == null) return;
            r.HasSmartData = true;
            r.Inputs.Wear = Math.Min(100, n.PercentageUsed);
            if (n.TemperatureC > 0 && n.TemperatureC < 120)
            {
                r.Inputs.Temperature = n.TemperatureC;
                if (!r.Details.Any(d => d.Key == "Température")) { r.Add("Température", $"{n.TemperatureC} °C"); CheckTemperature(r, n.TemperatureC); }
            }
            if (n.MediaErrors > 0) r.Inputs.ReportedUncorrect = (long)Math.Min(long.MaxValue, n.MediaErrors);
            if (string.IsNullOrEmpty(r.MediaType)) r.MediaType = "SSD NVMe";
            r.Add("Usure (SSD)", $"{n.PercentageUsed} %");
            r.Add("Réserve SSD", $"{n.AvailableSpare} %");
            if (n.PowerOnHours > 0)
                r.Add("Heures d'utilisation", FormatHours((long)Math.Min((ulong)long.MaxValue, n.PowerOnHours)));
            if (n.DataUnitsWritten > 0) r.Add("Données écrites", n.TerabytesWritten >= 1 ? $"{n.TerabytesWritten:0.0} To" : $"{n.TerabytesWritten * 1000:0} Go");
            if (n.PowerCycles > 0) r.Add("Mises sous tension", $"{n.PowerCycles:N0}");
            if (n.UnsafeShutdowns > 0) r.Add("Arrêts brutaux", $"{n.UnsafeShutdowns:N0}");
            r.Add("Erreurs de données", n.MediaErrors == 0 ? "aucune" : $"{n.MediaErrors:N0}");
            if (n.CriticalWarning != 0) r.Raise(HealthVerdict.Critical, "Le SSD signale lui-même un problème : " + n.CriticalText + ".");
            else if (n.AvailableSpareThreshold > 0 && n.AvailableSpare <= n.AvailableSpareThreshold) r.Raise(HealthVerdict.Critical, "Réserve de cellules du SSD épuisée : remplacement conseillé.");
            else if (n.PercentageUsed >= 90) r.Raise(HealthVerdict.Warning, $"Le SSD a consommé {n.PercentageUsed} % de sa durée de vie prévue.");
            if (n.MediaErrors > 0) r.Raise(HealthVerdict.Warning, $"{n.MediaErrors} erreur(s) de données enregistrée(s) par le SSD.");
        }

        /// <summary>Vrai si les deux lecteurs sont sur le même disque physique (deux partitions).</summary>
        public static bool SamePhysicalDisk(string rootA, string rootB)
        {
            try
            {
                object a = FindPhysicalDisk(rootA.Substring(0, 2))?["Index"], b = FindPhysicalDisk(rootB.Substring(0, 2))?["Index"];
                return a != null && b != null && a.Equals(b);
            }
            catch (ManagementException) { return false; }
        }

        /// <summary>Nombre de partitions du disque physique qui porte ce lecteur (0 si inconnu).</summary>
        public static int PartitionCount(string driveRoot) =>
            Convert.ToInt32(FindPhysicalDisk(driveRoot.Substring(0, 2))?["Partitions"] ?? 0);

        private static ManagementObject FindPhysicalDisk(string letter)
        {
            using (var parts = new ManagementObjectSearcher(
                $"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{letter}'}} WHERE AssocClass=Win32_LogicalDiskToPartition"))
            {
                foreach (ManagementObject part in parts.Get())
                {
                    using (var disks = new ManagementObjectSearcher(
                        $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{part["DeviceID"]}'}} WHERE AssocClass=Win32_DiskDriveToDiskPartition"))
                    {
                        foreach (ManagementObject d in disks.Get()) return d;
                    }
                }
            }
            return null;
        }

        // ---------- API de stockage (Windows 8 et plus) ----------

        private static void ReadStorageApi(int index, DiskHealthReport r)
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId='{index}'")))
            {
                foreach (ManagementObject pd in s.Get())
                {
                    r.MediaType = MediaTypeName(Convert.ToInt32(pd["MediaType"] ?? 0));
                    r.Bus = BusTypeName(Convert.ToInt32(pd["BusType"] ?? 0)) ?? r.Bus;
                    int health = Convert.ToInt32(pd["HealthStatus"] ?? 5);
                    if (health <= 2) r.Inputs.WindowsHealth = health;
                    if (health == 0) { r.HasSmartData = true; r.Add("État selon Windows", "Sain"); }
                    else if (health == 1) { r.HasSmartData = true; r.Raise(HealthVerdict.Warning, "Windows signale un avertissement sur ce disque."); }
                    else if (health == 2) { r.HasSmartData = true; r.Raise(HealthVerdict.Critical, "Windows signale ce disque comme défaillant."); }
                }
            }
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_StorageReliabilityCounter WHERE DeviceId='{index}'")))
            {
                foreach (ManagementObject c in s.Get())
                {
                    long? temp = Num(c["Temperature"]), tempMax = Num(c["TemperatureMax"]), wear = Num(c["Wear"]);
                    long? hours = Num(c["PowerOnHours"]), readErr = Num(c["ReadErrorsUncorrected"]), writeErr = Num(c["WriteErrorsUncorrected"]);
                    if (temp > 0) r.Inputs.Temperature = temp;
                    if (readErr.HasValue) r.Inputs.ReadErrors = readErr;
                    if (writeErr.HasValue) r.Inputs.WriteErrors = writeErr;
                    if (wear.HasValue && (wear > 0 || r.MediaType == "SSD")) r.Inputs.Wear = wear;
                    if (temp > 0) { r.HasSmartData = true; r.Add("Température", $"{temp} °C" + (tempMax > 0 ? $" (max. {tempMax} °C)" : "")); CheckTemperature(r, temp.Value); }
                    if (hours > 0) { r.HasSmartData = true; r.Add("Heures d'utilisation", FormatHours(hours.Value)); }
                    if (wear.HasValue && (wear > 0 || r.MediaType == "SSD"))
                    {
                        r.HasSmartData = true;
                        r.Add("Usure (SSD)", $"{wear} %");
                        if (wear >= 90) r.Raise(HealthVerdict.Critical, $"SSD usé à {wear} %.");
                        else if (wear >= 70) r.Raise(HealthVerdict.Warning, $"SSD usé à {wear} %.");
                    }
                    if (readErr > 0) r.Raise(HealthVerdict.Warning, $"{readErr} erreur(s) de lecture non corrigée(s).");
                    if (writeErr > 0) r.Raise(HealthVerdict.Warning, $"{writeErr} erreur(s) d'écriture non corrigée(s).");
                }
            }
        }

        // ---------- SMART brut (disques SATA) ----------

        private static void ReadSmart(string pnp, DiskHealthReport r)
        {
            var scope = new ManagementScope(@"\\.\root\WMI");
            scope.Connect();

            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSStorageDriver_FailurePredictStatus")))
            {
                foreach (ManagementObject o in s.Get())
                {
                    if (!Matches(o, pnp)) continue;
                    r.HasSmartData = true;
                    if (o["PredictFailure"] is bool fail && fail)
                    {
                        r.Inputs.PredictFailure = true;
                        r.Raise(HealthVerdict.Critical, "Le disque lui-même prédit une panne prochaine (SMART).");
                    }
                }
            }

            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSStorageDriver_ATAPISmartData")))
            {
                foreach (ManagementObject o in s.Get())
                {
                    if (!Matches(o, pnp) || !(o["VendorSpecific"] is byte[] data)) continue;
                    r.HasSmartData = true;
                    foreach (var (id, current, raw) in ParseAttributes(data)) Interpret(id, current, raw, r);
                }
            }
        }

        /// <summary>
        /// Attributs SMART : à partir de l'octet 2, 30 entrées de 12 octets
        /// (id, drapeaux sur 2 octets, valeur normalisée actuelle, pire valeur, brut sur 6 octets).
        /// </summary>
        public static IEnumerable<(int id, int current, long raw)> ParseAttributes(byte[] data)
        {
            for (int i = 2; i + 12 <= data.Length && i < 2 + 30 * 12; i += 12)
            {
                int id = data[i];
                if (id == 0) continue;
                long raw = 0;
                for (int b = 0; b < 6; b++) raw |= (long)data[i + 5 + b] << (8 * b);
                yield return (id, data[i + 3], raw);
            }
        }

        private static void Interpret(int id, int current, long raw, DiskHealthReport r)
        {
            switch (id)
            {
                // Durée de vie restante des SSD (valeur normalisée = % restant), selon les fabricants
                case 231: // SSD Life Left
                case 233: // Media Wearout Indicator (Intel…)
                case 177: // Wear Leveling Count (Samsung)
                case 169: // Remaining Life
                    if (current > 0 && current <= 100 && !r.Inputs.LifeLeft.HasValue) r.Inputs.LifeLeft = current;
                    break;
                case 5:
                    r.Inputs.Reallocated = raw;
                    r.Add("Secteurs réalloués", raw.ToString());
                    if (raw > 50) r.Raise(HealthVerdict.Critical, $"{raw} secteurs défectueux remplacés : la surface du disque se dégrade.");
                    else if (raw > 0) r.Raise(HealthVerdict.Warning, $"{raw} secteur(s) défectueux remplacé(s).");
                    break;
                case 197:
                    r.Inputs.Pending = raw;
                    r.Add("Secteurs instables", raw.ToString());
                    if (raw > 0) r.Raise(HealthVerdict.Critical, $"{raw} secteur(s) instable(s) en attente : risque de perte de données.");
                    break;
                case 198:
                    r.Inputs.Uncorrectable = raw;
                    r.Add("Secteurs illisibles", raw.ToString());
                    if (raw > 0) r.Raise(HealthVerdict.Critical, $"{raw} secteur(s) illisible(s).");
                    break;
                case 187:
                    r.Inputs.ReportedUncorrect = raw;
                    if (raw > 0) r.Raise(HealthVerdict.Warning, $"{raw} erreur(s) non corrigible(s) signalée(s).");
                    break;
                case 9:
                    if (!r.Details.Any(d => d.Key == "Heures d'utilisation"))
                        r.Add("Heures d'utilisation", FormatHours(raw & 0xFFFFFFFF));
                    break;
                case 194:
                case 190:
                    if (!r.Details.Any(d => d.Key == "Température"))
                    {
                        long t = raw & 0xFF;
                        if (t > 0 && t < 120) { r.Inputs.Temperature = t; r.Add("Température", $"{t} °C"); CheckTemperature(r, t); }
                    }
                    break;
            }
        }

        private static void CheckTemperature(DiskHealthReport r, long t)
        {
            if (t >= 70) r.Raise(HealthVerdict.Critical, $"Température très élevée ({t} °C).");
            else if (t >= 58) r.Raise(HealthVerdict.Warning, $"Température élevée ({t} °C) : vérifiez l'aération.");
        }

        /// <summary>InstanceName SMART = PNPDeviceID du disque suivi de « _0 ».</summary>
        private static bool Matches(ManagementObject o, string pnp)
        {
            string instance = (o["InstanceName"] as string ?? "").ToUpperInvariant();
            string id = pnp.ToUpperInvariant();
            return id.Length > 0 && instance.StartsWith(id, StringComparison.Ordinal);
        }

        private static string MediaTypeName(int t) => t == 3 ? "Disque dur (HDD)" : t == 4 ? "SSD" : t == 5 ? "SCM" : null;

        private static string BusTypeName(int t)
        {
            switch (t)
            {
                case 7: return "USB";
                case 11: return "SATA";
                case 17: return "NVMe";
                case 8: return "RAID";
                case 10: return "SAS";
                case 12: return "Carte SD";
                case 13: return "Carte MMC";
                case 15: return "Fichier virtuel";
                default: return null;
            }
        }

        private static long? Num(object o)
        {
            if (o == null) return null;
            try { return Convert.ToInt64(o); } catch { return null; }
        }

        public static string FormatBytes(ulong b)
        {
            double gb = b / 1e9;
            return gb >= 1 ? $"{gb:0.#} Go ({b / 1073741824.0:0.#} Gio)" : $"{b / 1e6:0} Mo";
        }

        /// <summary>« 182 h (≈ 8 jours de fonctionnement) », « 9 500 h (≈ 1,1 an de fonctionnement) »…</summary>
        public static string FormatHours(long h)
        {
            string hours = h.ToString("#,0").Replace(",", "\u202F");
            if (h < 24) return $"{hours} h";
            double days = h / 24.0;
            string span;
            if (days < 60) span = $"{Math.Round(days):0} jour{(Math.Round(days) >= 2 ? "s" : "")}";
            else if (days < 365) span = $"{Math.Round(days / 30.44):0} mois";
            else
            {
                double years = days / 365.25;
                span = $"{years:0.#} an{(years >= 2 ? "s" : "")}";
            }
            return $"{hours} h (≈ {span} de fonctionnement)";
        }

        private static void Safe(Action a, string what, Action<string> log)
        {
            try { a(); }
            catch (Exception ex) { log($"({what} indisponible : {ex.Message})"); }
        }
    }
}
