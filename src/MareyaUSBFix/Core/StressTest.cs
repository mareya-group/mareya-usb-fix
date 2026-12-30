using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace MareyaUSBFix.Core
{
    public sealed class StressProgress
    {
        public TimeSpan Elapsed { get; set; }
        public TimeSpan Total { get; set; }
        public double PerfPercent { get; set; }     // fréquence du processeur en % de sa fréquence nominale
        public int? TemperatureC { get; set; }
        public long CpuErrors { get; set; }
        public long RamErrors { get; set; }
        public long RamTestedMB { get; set; }
    }

    public sealed class StressResult
    {
        public TimeSpan Duration { get; set; }
        public bool Cancelled { get; set; }
        public long CpuErrors { get; set; }
        public long RamErrors { get; set; }
        public long RamTestedMB { get; set; }
        public double PerfStart { get; set; }
        public double PerfEnd { get; set; }
        public int? MaxTemperatureC { get; set; }
        public int Threads { get; set; }

        /// <summary>Baisse de fréquence entre le début et la fin du test (en %).</summary>
        public double PerfDrop => PerfStart > 1 ? Math.Max(0, (PerfStart - PerfEnd) * 100 / PerfStart) : 0;

        public bool Unstable => CpuErrors > 0 || RamErrors > 0;
        public bool Throttles => PerfStart > 1 && PerfDrop >= 30 || MaxTemperatureC >= 95;

        public string Verdict =>
            Unstable ? "Instable : erreurs de calcul" + (RamErrors > 0 ? " et de mémoire" : "")
            : Throttles ? "Surchauffe : le processeur ralentit sous charge"
            : "Stable sous charge";

        public string Detail
        {
            get
            {
                var p = new List<string>();
                if (CpuErrors > 0) p.Add($"{CpuErrors} erreur(s) de calcul : processeur ou mémoire défaillants");
                if (RamErrors > 0) p.Add($"{RamErrors} erreur(s) en mémoire sur {RamTestedMB} Mo testés : barrette de RAM à vérifier");
                if (PerfStart > 1) p.Add($"vitesse du processeur : {PerfStart:0} % au début, {PerfEnd:0} % à la fin" + (PerfDrop >= 30 ? " (forte baisse : nettoyer le ventilateur, changer la pâte thermique)" : ""));
                if (MaxTemperatureC.HasValue) p.Add($"température maximale : {MaxTemperatureC} °C");
                if (RamTestedMB > 0 && RamErrors == 0) p.Add($"{RamTestedMB} Mo de mémoire testés sans erreur");
                return string.Join(" ; ", p);
            }
        }
    }

    /// <summary>
    /// Test d'endurance : tous les cœurs du processeur à 100 % pendant quelques minutes, avec vérification des
    /// calculs (un processeur ou une RAM instable donne de faux résultats), test d'une grande partie de la mémoire
    /// libre, et suivi de la fréquence (une forte baisse = surchauffe) et de la température quand Windows la donne.
    /// </summary>
    public static class StressTest
    {
        public static StressResult Run(TimeSpan duration, IProgress<StressProgress> progress, CancellationToken token, Action<string> log = null)
        {
            log = log ?? (_ => { });
            var r = new StressResult { Threads = Environment.ProcessorCount };
            var sw = Stopwatch.StartNew();
            long cpuErrors = 0, ramErrors = 0;
            var stop = new CancellationTokenSource();
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token))
            {
                var t = linked.Token;
                ulong reference = Work(12345, 200000);

                // Mesures préparées AVANT la charge : sous 100 % de CPU, Windows répond lentement (WMI, compteurs)
                PerformanceCounter perf = null;
                try { perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total"); perf.NextValue(); } catch { perf = null; }
                var tw = Stopwatch.StartNew();
                int? firstTemp = Temperature();
                bool tempOk = firstTemp.HasValue && tw.ElapsedMilliseconds < 1500;
                long freeRam = FreeRamBytes();
                sw.Restart();

                // 1. Calcul intensif sur chaque cœur (sauf un pour la RAM et l'affichage)
                int workers = Math.Max(1, Environment.ProcessorCount - 1);
                var threads = new List<Thread>();
                for (int i = 0; i < workers; i++)
                {
                    var th = new Thread(() =>
                    {
                        while (!t.IsCancellationRequested)
                            if (Work(12345, 200000) != reference) Interlocked.Increment(ref cpuErrors);
                    }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Endurance " + i };
                    th.Start(); threads.Add(th);
                }

                // 2. Mémoire : 45 % de la RAM libre, 4 Go max (1,2 Go en 32 bits), motif écrit puis relu en boucle
                long ramTested = 0;
                var ramThread = new Thread(() =>
                {
                    var blocks = new List<ulong[]>();
                    try
                    {
                        long free = freeRam;
                        // 45 % de la RAM libre, 4 Go maximum : assez pour trouver une barrette défaillante sans faire ramer Windows
                        long target = Math.Min((long)(free * 0.45), 4096L << 20);
                        if (!Environment.Is64BitProcess) target = Math.Min(target, 1200L << 20);
                        const int blockWords = 8 << 20; // 64 Mo
                        for (long done = 0; done + blockWords * 8L <= target && !t.IsCancellationRequested; done += blockWords * 8L)
                        {
                            try { blocks.Add(new ulong[blockWords]); } catch (OutOfMemoryException) { break; }
                        }
                        ramTested = blocks.Count * 64L;
                        log($"Mémoire : {ramTested} Mo réservés pour le test.");
                        ulong pass = 1;
                        while (!t.IsCancellationRequested)
                        {
                            for (int b = 0; b < blocks.Count && !t.IsCancellationRequested; b++)
                            {
                                var a = blocks[b];
                                ulong seed = pass * 0x9E3779B97F4A7C15UL ^ (ulong)b;
                                for (int i = 0; i < a.Length; i++) a[i] = seed ^ (ulong)i * 0xBF58476D1CE4E5B9UL;
                            }
                            for (int b = 0; b < blocks.Count && !t.IsCancellationRequested; b++)
                            {
                                var a = blocks[b];
                                ulong seed = pass * 0x9E3779B97F4A7C15UL ^ (ulong)b;
                                for (int i = 0; i < a.Length; i++)
                                    if (a[i] != (seed ^ (ulong)i * 0xBF58476D1CE4E5B9UL)) Interlocked.Increment(ref ramErrors);
                            }
                            pass++;
                        }
                    }
                    catch (Exception ex) { log("Mémoire : " + ex.Message); }
                    finally { blocks.Clear(); GC.Collect(); }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Endurance RAM" };
                ramThread.Start(); threads.Add(ramThread);

                // 3. Suivi : fréquence et température toutes les 2 s (ce fil garde la priorité normale)
                Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
                var samples = new List<(double sec, double perf)>();
                while (sw.Elapsed < duration && !token.IsCancellationRequested)
                {
                    Thread.Sleep(1000);
                    double pv = 0;
                    try { if (perf != null) pv = perf.NextValue(); } catch { }
                    int? temp = null;
                    if (tempOk)
                    {
                        var tt = Stopwatch.StartNew();
                        temp = Temperature();
                        if (tt.ElapsedMilliseconds > 3000) tempOk = false; // trop lent sous charge : on arrête de la lire
                    }
                    if (temp.HasValue) r.MaxTemperatureC = Math.Max(r.MaxTemperatureC ?? 0, temp.Value);
                    if (pv > 0) samples.Add((sw.Elapsed.TotalSeconds, pv));
                    progress?.Report(new StressProgress
                    {
                        Elapsed = sw.Elapsed, Total = duration, PerfPercent = pv, TemperatureC = temp,
                        CpuErrors = Interlocked.Read(ref cpuErrors), RamErrors = Interlocked.Read(ref ramErrors), RamTestedMB = ramTested
                    });
                }
                stop.Cancel();
                foreach (var th in threads) th.Join(15000);
                perf?.Dispose();
                Thread.CurrentThread.Priority = ThreadPriority.Normal;

                // Début = 10 à 30 s (après la montée en charge) ; fin = dernier tiers du test
                var first = samples.Where(x => x.sec >= 8 && x.sec <= 30).Select(x => x.perf).ToList();
                double total = sw.Elapsed.TotalSeconds;
                var last = samples.Where(x => x.sec >= total * 2 / 3).Select(x => x.perf).ToList();
                if (first.Count > 0 && last.Count > 0) { r.PerfStart = first.Average(); r.PerfEnd = last.Average(); }
                r.RamTestedMB = ramTested;
            }
            r.Duration = sw.Elapsed;
            r.Cancelled = token.IsCancellationRequested;
            r.CpuErrors = Interlocked.Read(ref cpuErrors);
            r.RamErrors = Interlocked.Read(ref ramErrors);
            log($"Endurance : {r.Verdict} — {r.Detail}");
            return r;
        }

        /// <summary>Calcul déterministe (mélange d'entiers et de virgule flottante) : même résultat à chaque fois sur une machine saine.</summary>
        internal static ulong Work(ulong seed, int n)
        {
            ulong x = seed;
            double f = 1.0;
            for (int i = 1; i <= n; i++)
            {
                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                f = f * 1.0000001 + Math.Sqrt(i) / (i + 1.0);
                x += (ulong)(f * 1000) & 0xFFFF;
            }
            return x;
        }

        private static long FreeRamBytes()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT FreePhysicalMemory FROM Win32_OperatingSystem"))
                    foreach (ManagementObject o in s.Get()) return Convert.ToInt64(o["FreePhysicalMemory"] ?? 0L) * 1024;
            }
            catch { }
            return 512L << 20;
        }

        /// <summary>Température (°C) des zones thermiques ACPI, si l'ordinateur la fournit à Windows.</summary>
        public static int? Temperature()
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi"); scope.Connect();
                int? max = null;
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature")))
                    foreach (ManagementObject o in s.Get())
                    {
                        double k = Convert.ToDouble(o["CurrentTemperature"] ?? 0) / 10.0;
                        int c = (int)Math.Round(k - 273.15);
                        if (c > 5 && c < 125) max = Math.Max(max ?? 0, c);
                    }
                return max;
            }
            catch { return null; }
        }
    }
}
