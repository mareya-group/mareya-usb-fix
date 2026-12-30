using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MareyaUSBFix.Core
{
    /// <summary>État instantané de la batterie, demandé à son pilote.</summary>
    public sealed class BatteryNow
    {
        public bool OnPower { get; set; }
        public bool Charging { get; set; }
        public double? Percent { get; set; }
        public double? RateMw { get; set; }
        public double? Millivolts { get; set; }

        public static BatteryNow Read(long fullMwh)
        {
            var ps = SystemInformation.PowerStatus;
            var now = new BatteryNow { OnPower = ps.PowerLineStatus == PowerLineStatus.Online };
            if (ps.BatteryLifePercent >= 0 && ps.BatteryLifePercent <= 1) now.Percent = ps.BatteryLifePercent * 100;
            try
            {
                double remaining = 0, rate = 0; bool allRemaining = true, any = false;
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM BatteryStatus WHERE Active=TRUE"))
                    foreach (ManagementObject o in s.Get())
                    {
                        any = true;
                        long left = Convert.ToInt64(o["RemainingCapacity"] ?? 0), mv = Convert.ToInt64(o["Voltage"] ?? 0), mw = Convert.ToInt64(o["DischargeRate"] ?? 0);
                        if (left <= 0 || left >= uint.MaxValue) allRemaining = false; else remaining += left;
                        if (mw > 0 && mw < 1000000) rate += mw; // les valeurs « inconnu » sont négatives ou énormes
                        now.Charging |= o["Charging"] is bool c && c;
                        if (mv > 1000 && mv < 100000 && (now.Millivolts == null || o["Discharging"] is bool d && d)) now.Millivolts = mv;
                    }
                if (rate > 0) now.RateMw = rate;
                if (any && allRemaining && fullMwh > 0) now.Percent = Math.Min(100, remaining * 100 / fullMwh); // plus fin que le % arrondi de Windows
            }
            catch (Exception ex) when (ex is ManagementException || ex is COMException || ex is UnauthorizedAccessException) { /* le % de Windows suffit */ }
            return now;
        }
    }

    public sealed class BatteryTestProgress
    {
        /// <summary>Vrai tant que le chargeur est encore branché.</summary>
        public bool WaitingUnplug { get; set; }
        public BatterySample Sample { get; set; }
        public double Fraction { get; set; }
    }

    /// <summary>
    /// Test réel : chargeur débranché, processeur à fond, mesures toutes les 2 secondes. Chaque mesure est écrite
    /// aussitôt sur le disque : si la batterie lâche et que le PC s'éteint, on le sait au prochain démarrage.
    /// </summary>
    public static class BatteryTest
    {
        public const int StopPercent = 10;
        private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MareyaUSBFix");
        private static readonly string Journal = Path.Combine(Folder, "test-batterie.txt");

        /// <summary>Dernier test de cette session, repris par la fiche PC.</summary>
        public static BatteryTestResult Last { get; private set; }

        /// <param name="duration">null = décharge complète, jusqu'à 10 %</param>
        public static BatteryTestResult Run(TimeSpan? duration, long fullMwh, long designMwh, IProgress<BatteryTestProgress> progress, CancellationToken token)
        {
            var samples = new List<BatterySample>();
            var stop = new CancellationTokenSource();
            bool asleep = false, plugged = false;
            Directory.CreateDirectory(Folder);
            SetThreadExecutionState(0x80000003); // ni veille ni écran éteint pendant le test
            try
            {
                using (var f = new FileStream(Journal, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete, 4096, FileOptions.WriteThrough))
                {
                    void Write(string line) { var b = Encoding.UTF8.GetBytes(line + "\r\n"); f.Write(b, 0, b.Length); f.Flush(true); }
                    Write($"{DateTime.UtcNow.Ticks};{fullMwh};{designMwh}");

                    // la fiche est déjà sur le disque : une coupure au débranchement sera reconnue
                    var wait = Stopwatch.StartNew();
                    while (BatteryNow.Read(fullMwh).OnPower)
                    {
                        if (token.IsCancellationRequested || wait.Elapsed.TotalMinutes > 3) return Finish(samples, fullMwh, designMwh);
                        progress?.Report(new BatteryTestProgress { WaitingUnplug = true });
                        Thread.Sleep(300);
                    }

                    var clock = Stopwatch.StartNew();
                    Add(BatteryNow.Read(fullMwh)); // au repos, avant la charge
                    for (int i = 0; i < Math.Max(1, Environment.ProcessorCount - 1); i++)
                        new Thread(() => { while (!stop.IsCancellationRequested) StressTest.Work(12345, 200000); }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Batterie " + i }.Start();

                    while (!token.IsCancellationRequested && (duration == null || clock.Elapsed < duration))
                    {
                        double before = clock.Elapsed.TotalSeconds;
                        Thread.Sleep(2000);
                        if (clock.Elapsed.TotalSeconds - before > 90) { asleep = true; break; }
                        var now = BatteryNow.Read(fullMwh);
                        if (now.OnPower) { plugged = true; break; }
                        Add(now);
                        if (now.Percent <= StopPercent) break;
                    }

                    void Add(BatteryNow n)
                    {
                        if (!n.Percent.HasValue) return;
                        var s = new BatterySample { Second = clock.Elapsed.TotalSeconds, Percent = n.Percent.Value, RateMw = n.RateMw, Millivolts = n.Millivolts };
                        samples.Add(s);
                        Write(s.ToString());
                        double fraction = duration.HasValue ? s.Second / duration.Value.TotalSeconds : (samples[0].Percent - s.Percent) / Math.Max(1, samples[0].Percent - StopPercent);
                        progress?.Report(new BatteryTestProgress { Sample = s, Fraction = Math.Max(0, Math.Min(1, fraction)) });
                    }
                }
                var r = Finish(samples, fullMwh, designMwh);
                if (r.Verdict == BatteryTestVerdict.Inconclusive && (asleep || plugged))
                    r.Detail = asleep ? "L'ordinateur s'est mis en veille pendant le test. Relancez-le, capot ouvert." : "Le chargeur a été rebranché trop tôt. Relancez le test.";
                return r;
            }
            finally
            {
                stop.Cancel();
                SetThreadExecutionState(0x80000000);
                Forget();
            }
        }

        private static BatteryTestResult Finish(IList<BatterySample> samples, long full, long design)
        {
            var r = BatteryTestResult.Evaluate(samples, full, design, powerCut: false);
            if (r.Verdict != BatteryTestVerdict.Inconclusive) Last = r;
            return r;
        }

        /// <summary>Oublie le test en cours (fenêtre fermée, Windows arrêté normalement) : ce n'est pas une coupure.</summary>
        internal static void Forget()
        {
            try { File.Delete(Journal); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Un test a-t-il été interrompu par l'extinction du PC ? À appeler au démarrage du logiciel ; le résultat n'est donné qu'une fois.
        /// </summary>
        public static BatteryTestResult TakeInterrupted()
        {
            try
            {
                if (!File.Exists(Journal)) return null;
                string[] lines;
                DateTime written = File.GetLastWriteTimeUtc(Journal);
                try { lines = File.ReadAllLines(Journal); }
                catch (IOException) { return null; } // test en cours dans une autre fenêtre
                Forget();
                var head = lines.Length > 0 ? lines[0].Split(';') : new string[0];
                if (head.Length != 3 || !long.TryParse(head[0], out long ticks) || !long.TryParse(head[1], out long full) || !long.TryParse(head[2], out long design)) return null;
                var samples = lines.Skip(1).Select(BatterySample.Parse).Where(s => s != null).ToList();
                DateTime end = new DateTime(ticks, DateTimeKind.Utc);
                if (written > end) end = written;
                DateTime boot = DateTime.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());
                if (boot < end) return null; // le PC n'a pas redémarré : c'est seulement le logiciel qui a été fermé
                var r = BatteryTestResult.Evaluate(samples, full, design, powerCut: true);
                r.Time = end.ToLocalTime();
                return Last = r;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }
        }

        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    }
}
