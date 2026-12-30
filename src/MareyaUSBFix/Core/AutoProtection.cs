using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace MareyaUSBFix.Core
{
    /// <summary>
    /// Protection automatique : le logiciel se copie dans Program Files et démarre avec Windows
    /// (tâche planifiée avec droits élevés, sans demande de confirmation à chaque démarrage).
    /// Il surveille alors chaque clé branchée.
    /// </summary>
    public static class AutoProtection
    {
        public const string TrayArgument = "/tray";

        public static string InstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mareya USB Fix");

        public static string InstalledExe => Path.Combine(InstallDir, "MareyaUSBFix.exe");

        private static string TaskFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks", SystemCleaner.OwnTaskName);

        public static bool IsEnabled => File.Exists(TaskFile);

        /// <summary>Ce programme est-il la copie utilisée par la protection ?</summary>
        public static bool IsInstalledCopy => SamePath(Assembly.GetExecutingAssembly().Location, InstalledExe);

        public static void Enable()
        {
            string current = Assembly.GetExecutingAssembly().Location;
            Directory.CreateDirectory(InstallDir);
            StopRunning(Running()); // sinon l'ancienne copie est verrouillée, ou tourne en double
            if (!SamePath(current, InstalledExe))
                File.Copy(current, InstalledExe, overwrite: true);

            int code = SystemCleaner.RunQuiet("schtasks.exe",
                $"/Create /TN \"{SystemCleaner.OwnTaskName}\" /TR \"\\\"{InstalledExe}\\\" {TrayArgument}\" /SC ONLOGON /RL HIGHEST /F");
            if (code != 0)
                throw new InvalidOperationException($"Impossible de créer le lancement automatique (code {code}).");
        }

        public static void Disable()
        {
            SystemCleaner.RunQuiet("schtasks.exe", $"/Delete /TN \"{SystemCleaner.OwnTaskName}\" /F");
            StopRunning(Running()); // effet immédiat, pas seulement au prochain redémarrage
        }

        /// <summary>
        /// La protection tourne depuis une copie dans Program Files, qui ne se mettait jamais à jour.
        /// Quand une version plus récente est lancée, elle remplace cette copie et redémarre la protection.
        /// Retourne vrai si la copie a été mise à jour.
        /// </summary>
        public static bool RefreshIfOutdated()
        {
            string current = Assembly.GetExecutingAssembly().Location;
            if (!IsEnabled || !File.Exists(InstalledExe) || SamePath(current, InstalledExe)) return false;
            if (!UpdateCheck.IsNewer(VersionOf(current), VersionOf(InstalledExe))) return false;

            var running = Running();
            // fenêtre ouverte depuis l'icône : un travail est peut-être en cours, on réessaiera au prochain lancement
            if (running.Any(p => p.MainWindowHandle != IntPtr.Zero)) return false;
            StopRunning(running);
            try { File.Copy(current, InstalledExe, overwrite: true); }
            finally { StartTray(); } // même si la copie échoue, la protection doit repartir
            return true;
        }

        public static void StartTray() =>
            Process.Start(new ProcessStartInfo(InstalledExe, TrayArgument) { UseShellExecute = true })?.Dispose();

        private static string VersionOf(string exe) => FileVersionInfo.GetVersionInfo(exe).FileVersion;

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>Les copies installées en cours d'exécution, sauf nous-mêmes.</summary>
        private static List<Process> Running()
        {
            int self = Process.GetCurrentProcess().Id;
            return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstalledExe)).Where(p =>
            {
                try { return p.Id != self && SamePath(p.MainModule.FileName, InstalledExe); }
                catch { return false; }
            }).ToList();
        }

        private static void StopRunning(List<Process> processes)
        {
            foreach (var p in processes)
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero) continue; // ne jamais couper une fenêtre en plein travail
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch { /* déjà terminé */ }
            }
        }
    }
}
