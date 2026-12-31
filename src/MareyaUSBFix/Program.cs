using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MareyaUSBFix.Core;
using MareyaUSBFix.UI;

namespace MareyaUSBFix
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        private static readonly string[] ToolCommands = { "/recover", "/backup", "/cleanup", "/cleanup-run", "/startup", "/startup-off", "/startup-on", "/apply-update", "/parse-release", "/update-now", "/ui-test", "/quarantine-delete", "/win11", "/drives" };

        [STAThread]
        private static int Main(string[] args)
        {
            // MareyaUSBFix.exe /selftest : vérifie les calculs internes (code 0 = tout est juste)
            if (args.Any(a => a.Equals("/selftest", StringComparison.OrdinalIgnoreCase)))
            {
                AttachConsole(-1);
                var failures = HealthScore.SelfTest();
                foreach (var f in failures) Console.WriteLine("ÉCHEC " + f);
                Console.WriteLine(failures.Count == 0 ? "Calcul de la santé : tous les cas sont justes." : $"{failures.Count} cas faux.");
                int logIdx = Array.FindIndex(args, a => a.Equals("/log", StringComparison.OrdinalIgnoreCase));
                if (logIdx >= 0 && logIdx + 1 < args.Length)
                    File.WriteAllLines(args[logIdx + 1], failures.Count == 0 ? new[] { "OK" } : failures.ToArray());
                return failures.Count;
            }

            // MareyaUSBFix.exe /capture dossier : captures d'écran de l'interface (données de démonstration)
            int cap = Array.FindIndex(args, a => a.Equals("/capture", StringComparison.OrdinalIgnoreCase));
            if (cap >= 0 && cap + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                MainForm.CaptureScreens(args[cap + 1]);
                return 0;
            }

            if (args.Any(a => a.Equals("/scan", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/restore", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/health", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/captest", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/battery", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/pcinfo", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/wipe", StringComparison.OrdinalIgnoreCase)
                              || a.Equals("/protection-refresh", StringComparison.OrdinalIgnoreCase)
                              || ToolCommands.Contains(a, StringComparer.OrdinalIgnoreCase)
                              || a.Equals("/stress", StringComparison.OrdinalIgnoreCase)))
                return RunCommandLine(args);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Unexpected(e.Exception);
            bool tray = args.Any(a => a.Equals(AutoProtection.TrayArgument, StringComparison.OrdinalIgnoreCase));
            Application.Run(tray ? (ApplicationContext)new TrayContext() : new ApplicationContext(new MainForm()));
            return 0;
        }

        /// <summary>Erreur imprévue (clé retirée au mauvais moment…) : l'expliquer simplement et garder le détail dans un fichier.</summary>
        private static void Unexpected(Exception ex)
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MareyaUSBFix", "erreurs.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.AppendAllText(file, $"{DateTime.Now:dd/MM/yyyy HH:mm:ss}  version {UI.Theme.Version}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception io) when (io is IOException || io is UnauthorizedAccessException) { file = null; }
            MessageBox.Show("Une erreur inattendue s'est produite : " + ex.Message + "\n\nLe logiciel continue. Si un disque vient d'être retiré, rebranchez-le et recommencez." +
                            (file == null ? "" : "\n\nDétail enregistré dans :\n" + file), "Mareya USB Fix", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>
        /// Outils en ligne de commande :
        ///   /recover E:\ F:\Dossier [/deep]     fichiers supprimés de E: enregistrés dans F:\Dossier
        ///   /backup C:\Users\Awa\Documents F:\  copie vérifiée
        ///   /cleanup | /cleanup-run temp        place récupérable | nettoyage d'une famille
        ///   /startup | /startup-off nom | /startup-on nom
        ///   /apply-update nouveau.exe empreinte | /parse-release reponse.json   (tests)
        /// </summary>
        private static int RunTool(string[] args, Action<string> log, bool deep)
        {
            int at = Array.FindIndex(args, a => ToolCommands.Contains(a, StringComparer.OrdinalIgnoreCase));
            string A(int n) => at + n < args.Length && !args[at + n].StartsWith("/") ? args[at + n] : throw new ArgumentException("argument manquant");
            var none = System.Threading.CancellationToken.None;
            switch (args[at].ToLowerInvariant())
            {
                case "/recover":
                    string root = Path.GetPathRoot(A(1)), folder = Path.GetFullPath(A(2));
                    if (string.Equals(root, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("la destination doit être un autre lecteur");
                    using (var v = new Core.Recovery.RawVolume(root))
                    {
                        var s = Core.Recovery.FileRecovery.Scan(v, deep, null, none, log);
                        foreach (var f in s.Files.Take(200)) log($"  {f.State} {f.Size} {f.FullPath}");
                        var r = Core.Recovery.FileRecovery.Save(v, s.Files, folder, null, none, log, @"\\?\");
                        return r.Failed;
                    }
                case "/backup":
                    var src = new BackupSource { User = "Test", Label = Path.GetFileName(A(1).TrimEnd('\\')), Path = Path.GetFullPath(A(1)) };
                    Backup.Measure(src, none);
                    var b = Backup.Run(new[] { src }, A(2), null, none, log);
                    log("Dossier : " + b.Folder);
                    return b.Errors.Count;
                case "/cleanup":
                    foreach (var i in Cleanup.Scan()) log($"{i.Id} : {i.Files} fichier(s), {i.Bytes / 1e6:0.0} Mo — {i.Title}");
                    return 0;
                case "/cleanup-run":
                    Cleanup.Run(Cleanup.Scan().Where(i => i.Id == A(1)), log);
                    return 0;
                case "/startup":
                    foreach (var i in StartupPrograms.List()) log($"{(i.Enabled ? "activé" : "désactivé")} : {i.Name} — {i.Command}{(i.Security ? " [sécurité]" : "")}");
                    return 0;
                case "/startup-off":
                case "/startup-on":
                    var program = StartupPrograms.List().First(i => i.Name == A(1));
                    StartupPrograms.SetEnabled(program, args[at].EndsWith("on", StringComparison.OrdinalIgnoreCase));
                    return 0;
                case "/apply-update":
                    log("Installé : " + Updater.Install(A(1), A(2), null));
                    return 0;
                case "/quarantine-delete":
                    foreach (var q in QuarantineStore.List(A(1))) { QuarantineStore.Delete(q); log("Supprimé : " + q.OriginalRelative); }
                    return QuarantineStore.List(A(1)).Count;
                case "/drives":
                    foreach (var drive in DriveInfo.GetDrives().Select(MainForm.ReadDrive).Where(x => x != null)) log($"{drive.Letter} {drive.Kind} « {drive.Name} » {drive.Total / 1e6:0} Mo{(drive.Unreadable ? " ILLISIBLE" : "")}");
                    return 0;
                case "/win11":
                    log(Windows11Support.Read()?.ToString() ?? "Windows Server : sans objet");
                    return 0;
                case "/update-now":
                    var latest = UpdateCheck.LatestAsync().Result;
                    if (latest == null) { log("GitHub ne répond pas"); return 2; }
                    string downloaded = Updater.Download(latest, null);
                    try { log($"Version {latest.Version} installée : " + Updater.Install(downloaded, latest.Sha256, latest.Version)); }
                    finally { File.Delete(downloaded); }
                    return 0;
                case "/ui-test":
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    var problems = MainForm.LiveTest(A(1), Path.GetFullPath(A(2)), log);
                    foreach (string p in problems) log("PROBLÈME : " + p);
                    return problems.Count;
                case "/parse-release":
                    var info = Updater.Parse(File.ReadAllText(A(1)));
                    log($"version {info?.Version} | installable {info?.CanInstall} | {info?.Url} | {info?.Sha256}");
                    return info != null && info.CanInstall ? 0 : 1;
            }
            return -1;
        }

        /// <summary>
        /// Mode ligne de commande (pour les techniciens et les tests automatiques) :
        ///   MareyaUSBFix.exe /scan E:\ [/repair] [/all] [/system] [/vaccinate] [/log fichier.txt]
        /// Code de retour : nombre d'éléments malveillants restants (0 = propre).
        /// </summary>
        private static int RunCommandLine(string[] args)
        {
            AttachConsole(-1);
            var lines = new List<string>();
            void Log(string s) { Console.WriteLine(s); lines.Add(s); }

            string Arg(string name)
            {
                int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }
            bool Flag(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

            string target = Arg("/scan");
            string logFile = Arg("/log");
            int remaining;

            // MareyaUSBFix.exe /health E:\ : état de santé du disque (lecture seule)
            string healthRoot = Arg("/health");
            if (healthRoot != null)
            {
                try
                {
                    var h = DiskHealth.Check(healthRoot, Log);
                    Log("Verdict : " + h.VerdictText);
                    Log("Santé : " + (h.Percent.HasValue ? $"{h.Percent} % ({HealthScore.Label(h.Percent.Value)})" : "inconnue"));
                    foreach (var b in h.PercentBreakdown) Log("  " + b);
                    foreach (var r in h.Reasons) Log("  - " + r);
                    foreach (var d in h.Details) Log($"  {d.Key} : {d.Value}");
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
                return 0;
            }

            // MareyaUSBFix.exe /stress 60 : test d'endurance (durée en secondes)
            int si = Array.FindIndex(args, a => a.Equals("/stress", StringComparison.OrdinalIgnoreCase));
            if (si >= 0)
            {
                try
                {
                    int sec = si + 1 < args.Length && int.TryParse(args[si + 1], out int v) ? v : 60;
                    var sr = StressTest.Run(TimeSpan.FromSeconds(sec), null, System.Threading.CancellationToken.None, Log);
                    Log($"Endurance : {sr.Verdict} | erreurs calcul {sr.CpuErrors}, mémoire {sr.RamErrors} sur {sr.RamTestedMB} Mo | vitesse {sr.PerfStart:0} → {sr.PerfEnd:0} % | temp. {sr.MaxTemperatureC?.ToString() ?? "?"}");
                    return sr.Unstable ? 1 : 0;
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /wipe E:\ [/noverify] : effacement définitif (tests automatiques)
            int wi = Array.FindIndex(args, a => a.Equals("/wipe", StringComparison.OrdinalIgnoreCase));
            if (wi >= 0 && wi + 1 < args.Length)
            {
                try
                {
                    var wr = SecureWipe.Run(args[wi + 1], "TESTCAP", !Flag("/noverify"), null, System.Threading.CancellationToken.None, Log);
                    Log($"Effacement : {(wr.Success ? "RÉUSSI" : "ÉCHEC")} — {wr.BytesOverwritten / 1e6:0} Mo écrasés, vérifié : {wr.Verified}, erreurs : {wr.BytesBad}");
                    Log("Certificat : " + string.Join(" | ", MareyaUSBFix.UI.WipePage.BuildCertificate(wr).Rows.Select(r => r.Key + " = " + r.Value)));
                    return wr.Success ? 0 : 1;
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            if (args.Any(a => ToolCommands.Contains(a, StringComparer.OrdinalIgnoreCase)))
            {
                try { return RunTool(args, Log, Flag("/deep")); }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /protection-refresh : met à jour la copie utilisée par la protection automatique
            if (Flag("/protection-refresh"))
            {
                try { Log(AutoProtection.RefreshIfOutdated() ? "Protection mise à jour." : "Protection : rien à mettre à jour."); return 0; }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /pcinfo : fiche technique de l'ordinateur
            if (Flag("/pcinfo"))
            {
                try
                {
                    var pc = PcInfo.Read(Log);
                    Log("Ordinateur : " + pc.Title + (pc.SerialNumber != null ? " (n° " + pc.SerialNumber + ")" : ""));
                    Log("Processeur : " + pc.CpuText); Log("Génération : " + pc.CpuGeneration);
                    Log("Mémoire : " + pc.RamText);
                    foreach (var d in pc.Disks) Log("Disque : " + d);
                    Log("Santé du disque : " + pc.SystemDiskHealth);
                    foreach (var g in pc.Gpus) Log("Carte graphique : " + g);
                    Log("Écran : " + pc.Resolution);
                    Log("Windows : " + pc.Windows + (pc.Activated == true ? " (activé)" : pc.Activated == false ? " (non activé)" : ""));
                    Log("Batterie : " + pc.BatteryText);
                    foreach (var c in PcChecks.Run()) Log("Contrôle " + c);
                    return string.IsNullOrWhiteSpace(pc.Cpu) || pc.RamBytes <= 0 ? 1 : 0;
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /battery : santé de la batterie (0 = lue, 2 = pas de batterie)
            if (Flag("/battery"))
            {
                try
                {
                    var cut = BatteryTest.TakeInterrupted();
                    if (cut != null) Log($"Test interrompu par une coupure : {cut.Verdict} — {cut.Title}. {cut.Detail}");
                    var br = BatteryReport.Read(Log);
                    Log("Ordinateur : " + br.ComputerModel);
                    if (br.Batteries.Count == 0) { Log("Aucune batterie détectée."); return 2; }
                    foreach (var b in br.Batteries)
                        Log($"Batterie {b.Name} : {b.Verdict} — santé {b.HealthPercent?.ToString() ?? "?"} %, {BatteryReport.Wh(b.FullChargeCapacity)} / {BatteryReport.Wh(b.DesignCapacity)}, cycles {b.CycleCount?.ToString() ?? "?"}");
                    return 0;
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /captest E:\ [/speed | /quick] [/limit Mo] : test d'authenticité (0 = authentique, 1 = erreurs)
            string capRoot = Arg("/captest");
            if (capRoot != null)
            {
                try
                {
                    long.TryParse(Arg("/limit"), out long limitMb);
                    var r = CapacityTest.Run(capRoot, Flag("/speed") ? CapacityTestMode.Speed : Flag("/quick") ? CapacityTestMode.Quick : CapacityTestMode.Full,
                        null, System.Threading.CancellationToken.None, Log, limitMb << 20);
                    return r.Authentic ? 0 : 1;
                }
                catch (Exception ex) { Log("Erreur : " + ex.Message); return -1; }
                finally { if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines); }
            }

            // MareyaUSBFix.exe /restore E:\ : remet à leur place tous les éléments de la quarantaine
            string restoreRoot = Arg("/restore");
            if (restoreRoot != null)
            {
                int failed = 0;
                foreach (var entry in QuarantineStore.List(restoreRoot))
                {
                    try { Log("Restauré : " + QuarantineStore.Restore(restoreRoot, entry)); }
                    catch (Exception ex) { failed++; Log($"Échec : {entry.OriginalRelative} ({ex.Message})"); }
                }
                if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines);
                return failed;
            }

            try
            {
                var findings = new List<Finding>();
                if (Flag("/system")) findings.AddRange(new SystemCleaner().Scan(Log));
                var scanner = new DriveScanner(target);
                findings.AddRange(scanner.Scan(Log));
                foreach (var f in findings) Log(f.ToString());

                if (Flag("/all"))
                    foreach (var f in findings) f.Selected = true; // inclut les éléments « à vérifier »

                if (Flag("/repair"))
                {
                    int fixedCount = DriveScanner.Repair(findings, Log);
                    Log($"{fixedCount} correction(s) appliquée(s).");
                    try { Log("Rapport enregistré : " + QuarantineStore.SaveReport(target, lines.ToList())); }
                    catch (Exception ex) { Log("Rapport non enregistré : " + ex.Message); }
                    var after = new DriveScanner(target).Scan(Log);
                    foreach (var f in after) Log("Restant : " + f);
                    remaining = after.Count(f => f.Severity == Severity.Malicious);
                }
                else
                {
                    remaining = findings.Count(f => f.Severity == Severity.Malicious);
                }

                if (Flag("/vaccinate"))
                {
                    Vaccine.Apply(target);
                    Log("Clé vaccinée.");
                }
            }
            catch (Exception ex)
            {
                Log("Erreur : " + ex.Message);
                remaining = -1;
            }

            if (!string.IsNullOrEmpty(logFile))
                File.WriteAllLines(logFile, lines);
            return remaining;
        }
    }
}
