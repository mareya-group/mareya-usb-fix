using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Xml.Linq;

namespace MareyaUSBFix.Core
{
    /// <summary>Une batterie d'ordinateur portable : capacité d'origine, capacité réelle, usure.</summary>
    public sealed class BatteryInfo
    {
        public string Name { get; set; }
        public string Manufacturer { get; set; }
        public string Serial { get; set; }
        public string Chemistry { get; set; }
        /// <summary>Capacité d'origine (mWh).</summary>
        public long DesignCapacity { get; set; }
        /// <summary>Capacité quand elle est pleine aujourd'hui (mWh).</summary>
        public long FullChargeCapacity { get; set; }
        public int? CycleCount { get; set; }

        /// <summary>Santé = capacité réelle / capacité d'origine (plafonnée à 100 %). null si inconnue.</summary>
        public int? HealthPercent =>
            DesignCapacity > 0 && FullChargeCapacity > 0
                ? (int?)Math.Min(100, (int)Math.Round(FullChargeCapacity * 100.0 / DesignCapacity))
                : null;

        public string Verdict
        {
            get
            {
                int? h = HealthPercent;
                if (!h.HasValue) return "Santé inconnue";
                if (h >= 80) return "Bonne capacité déclarée";
                if (h >= 60) return "Batterie usée : autonomie réduite";
                if (h >= 40) return "Batterie très usée : à remplacer bientôt";
                return "Batterie à remplacer";
            }
        }

        /// <summary>
        /// Capacité pleine exactement égale à la capacité d'origine : c'est la valeur inscrite en usine dans la puce,
        /// que la batterie n'a encore jamais mesurée. Elle ne prouve rien.
        /// </summary>
        public bool IsFactoryValue => DesignCapacity > 0 && FullChargeCapacity == DesignCapacity;

        public string ChemistryText
        {
            get
            {
                switch ((Chemistry ?? "").Trim().ToUpperInvariant())
                {
                    case "LION": case "LI-I": case "LI-ION": return "Lithium-ion";
                    case "LIP": case "LIPO": case "LI-P": return "Lithium-polymère";
                    case "NIMH": return "Nickel-métal hydrure";
                    case "": return null;
                    default: return Chemistry.Trim();
                }
            }
        }
    }

    public sealed class BatteryReport
    {
        public string ComputerName { get; set; }
        public string ComputerModel { get; set; }
        public List<BatteryInfo> Batteries { get; } = new List<BatteryInfo>();
        /// <summary>Charge actuelle en % et état (en charge / sur batterie), si Windows les donne.</summary>
        public int? ChargePercent { get; set; }
        public bool? OnPower { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;
        public BatteryNow Now { get; set; }
        public BatteryTestResult Test { get; set; }

        /// <summary>Problème visible tout de suite, sans test (null si rien d'anormal).</summary>
        public string Alert
        {
            get
            {
                if (Now == null || !Now.OnPower || Now.Charging || !Now.Percent.HasValue) return null;
                // au-dessus de 50 %, beaucoup de PC arrêtent volontairement la charge pour ménager la batterie
                return Now.Percent < 50 ? $"Chargeur branché, mais la batterie ne charge pas ({Now.Percent:0} %) : chargeur, connecteur ou batterie en cause." : null;
            }
        }

        /// <summary>
        /// Lit la batterie : rapport officiel de Windows (powercfg /batteryreport), complété par WMI.
        /// Lecture seule, quelques secondes.
        /// </summary>
        public static BatteryReport Read(Action<string> log = null)
        {
            log = log ?? (_ => { });
            var r = new BatteryReport();
            try { ReadPowercfg(r, log); }
            catch (Exception ex) { log("Rapport de batterie Windows indisponible : " + ex.Message); }
            if (r.Batteries.Count == 0 || r.Batteries.All(b => b.DesignCapacity <= 0))
            {
                try { ReadWmi(r, log); }
                catch (Exception ex) { log("Lecture WMI de la batterie impossible : " + ex.Message); }
            }
            try { ReadCharge(r); } catch { }
            if (r.Batteries.Count > 0) r.Now = BatteryNow.Read(r.Batteries.Sum(b => b.FullChargeCapacity));
            r.Test = BatteryTest.Last;
            try { ReadModel(r); } catch { }
            if (string.IsNullOrEmpty(r.ComputerName)) r.ComputerName = Environment.MachineName;
            return r;
        }

        private static void ReadPowercfg(BatteryReport r, Action<string> log)
        {
            string file = Path.Combine(Path.GetTempPath(), "mareya-batterie-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                var psi = new ProcessStartInfo("powercfg.exe", $"/batteryreport /xml /output \"{file}\" /duration 1")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new TimeoutException("powercfg ne répond pas"); }
                }
                if (!File.Exists(file)) throw new FileNotFoundException("rapport non créé (pas de batterie ?)");
                var doc = XDocument.Load(file);
                string V(XElement e, string name) => e?.Descendants().FirstOrDefault(x => x.Name.LocalName == name)?.Value?.Trim();
                long L(XElement e, string name) => long.TryParse(V(e, name), out long v) ? v : 0;

                var sys = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "SystemInformation");
                r.ComputerName = V(sys, "ComputerName");
                string maker = V(sys, "SystemManufacturer"), product = V(sys, "SystemProductName");
                r.ComputerModel = string.Join(" ", new[] { maker, product }.Where(s => !string.IsNullOrWhiteSpace(s)));

                foreach (var b in doc.Descendants().Where(x => x.Name.LocalName == "Battery"))
                {
                    var info = new BatteryInfo
                    {
                        Name = V(b, "Id"),
                        Manufacturer = V(b, "Manufacturer"),
                        Serial = V(b, "SerialNumber"),
                        Chemistry = V(b, "Chemistry"),
                        DesignCapacity = L(b, "DesignCapacity"),
                        FullChargeCapacity = L(b, "FullChargeCapacity"),
                    };
                    if (int.TryParse(V(b, "CycleCount"), out int c) && c > 0) info.CycleCount = c;
                    r.Batteries.Add(info);
                }
                log($"Rapport de batterie Windows : {r.Batteries.Count} batterie(s).");
            }
            finally { try { File.Delete(file); } catch { } }
        }

        private static void ReadWmi(BatteryReport r, Action<string> log)
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            var design = new List<long>(); var full = new List<long>(); var cycles = new List<int>();
            var names = new List<string>(); var makers = new List<string>(); var serials = new List<string>();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM BatteryStaticData")))
                foreach (ManagementObject o in s.Get())
                {
                    design.Add(Convert.ToInt64(o["DesignedCapacity"] ?? 0));
                    names.Add((o["DeviceName"] as string)?.Trim());
                    makers.Add((o["ManufactureName"] as string)?.Trim());
                    serials.Add((o["SerialNumber"] as string)?.Trim());
                }
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM BatteryFullChargedCapacity")))
                foreach (ManagementObject o in s.Get()) full.Add(Convert.ToInt64(o["FullChargedCapacity"] ?? 0));
            try
            {
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM BatteryCycleCount")))
                    foreach (ManagementObject o in s.Get()) cycles.Add(Convert.ToInt32(o["CycleCount"] ?? 0));
            }
            catch { }
            if (design.Count == 0) return;
            r.Batteries.Clear();
            for (int i = 0; i < design.Count; i++)
                r.Batteries.Add(new BatteryInfo
                {
                    Name = names[i], Manufacturer = makers[i], Serial = serials[i],
                    DesignCapacity = design[i],
                    FullChargeCapacity = i < full.Count ? full[i] : 0,
                    CycleCount = i < cycles.Count && cycles[i] > 0 ? (int?)cycles[i] : null
                });
            log($"Batterie lue par WMI : {r.Batteries.Count}.");
        }

        private static void ReadCharge(BatteryReport r)
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)) return;
            if (ps.BatteryLifePercent >= 0 && ps.BatteryLifePercent <= 1) r.ChargePercent = (int)Math.Round(ps.BatteryLifePercent * 100);
            r.OnPower = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        }

        private static void ReadModel(BatteryReport r)
        {
            if (!string.IsNullOrWhiteSpace(r.ComputerModel)) return;
            using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
                foreach (ManagementObject o in s.Get())
                    r.ComputerModel = string.Join(" ", new[] { o["Manufacturer"] as string, o["Model"] as string }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
        }

        public static string Wh(long mWh) => mWh <= 0 ? "?" : $"{mWh / 1000.0:0.0} Wh";
    }
}
