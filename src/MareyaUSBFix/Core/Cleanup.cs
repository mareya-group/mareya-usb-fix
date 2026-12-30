using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace MareyaUSBFix.Core
{
    /// <summary>Une famille de fichiers inutiles, avec la place qu'elle occupe.</summary>
    public sealed class CleanupItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public bool Recommended { get; set; }
        public TimeSpan MinAge { get; set; }
        public List<string> Folders { get; } = new List<string>();
        public List<string> SingleFiles { get; } = new List<string>();
        public long Bytes { get; set; }
        public int Files { get; set; }
    }

    /// <summary>
    /// Libère de la place sur le disque de Windows. Seuls des dossiers techniques connus sont vidés : jamais
    /// les documents, ni les mots de passe ou l'historique des navigateurs. Les liens ne sont jamais suivis.
    /// </summary>
    public static class Cleanup
    {
        public static List<CleanupItem> Scan()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), root = Path.GetPathRoot(win);
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var temp = new CleanupItem { Id = "temp", Title = "Fichiers temporaires", Detail = "Laissés par Windows et les logiciels, plus vieux que 24 heures", Recommended = true, MinAge = TimeSpan.FromDays(1) };
            var web = new CleanupItem { Id = "web", Title = "Cache des navigateurs", Detail = "Chrome, Edge, Firefox. Mots de passe, favoris et historique sont conservés", Recommended = true };
            var update = new CleanupItem { Id = "update", Title = "Mises à jour Windows déjà téléchargées", Detail = "Windows retélécharge ce dont il a besoin", Recommended = true, MinAge = TimeSpan.FromDays(1) };
            var crash = new CleanupItem { Id = "crash", Title = "Rapports de plantage", Detail = "Utiles pour chercher la cause d'écrans bleus : gardez-les si le PC plante" };
            var bin = new CleanupItem { Id = "bin", Title = "Corbeille", Detail = "Demandez d'abord au client : son contenu sera perdu" };

            temp.Folders.Add(Path.Combine(win, "Temp"));
            update.Folders.Add(Path.Combine(win, "SoftwareDistribution", "Download"));
            crash.Folders.AddRange(new[] { Path.Combine(win, "Minidump"), Path.Combine(data, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(data, @"Microsoft\Windows\WER\ReportQueue") });
            crash.SingleFiles.Add(Path.Combine(win, "MEMORY.DMP"));
            bin.Folders.Add(Path.Combine(root, "$Recycle.Bin"));
            foreach (string profile in Subfolders(Path.Combine(root, "Users")))
            {
                string local = Path.Combine(profile, "AppData", "Local");
                temp.Folders.Add(Path.Combine(local, "Temp"));
                foreach (string browser in new[] { @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data" })
                    foreach (string p in Subfolders(Path.Combine(local, browser)))
                        web.Folders.AddRange(new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(p, c)));
                foreach (string p in Subfolders(Path.Combine(local, @"Mozilla\Firefox\Profiles"))) web.Folders.Add(Path.Combine(p, "cache2"));
            }
            var all = new List<CleanupItem> { temp, web, update, crash, bin };
            foreach (var i in all) Measure(i);
            return all;
        }

        private static void Measure(CleanupItem item)
        {
            item.Bytes = 0; item.Files = 0;
            foreach (var f in Targets(item)) { item.Bytes += f.Length; item.Files++; }
        }

        /// <summary>Vide les éléments choisis. Un fichier utilisé est laissé en place. Retourne la place réellement libérée.</summary>
        public static long Run(IEnumerable<CleanupItem> items, Action<string> log = null)
        {
            log = log ?? (_ => { });
            long freed = 0;
            foreach (var item in items)
            {
                long here = 0; int kept = 0;
                foreach (var f in Targets(item).ToList())
                {
                    long size = f.Length;
                    try { if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); here += size; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { kept++; }
                }
                foreach (string folder in item.Folders) RemoveEmpty(new DirectoryInfo(folder), item.MinAge, keep: true);
                freed += here;
                log($"{item.Title} : {here / 1e6:0.0} Mo libérés" + (kept > 0 ? $", {kept} fichier(s) en cours d'utilisation laissés" : ""));
            }
            return freed;
        }

        private static IEnumerable<FileInfo> Targets(CleanupItem item)
        {
            DateTime limit = DateTime.UtcNow - item.MinAge;
            foreach (string s in item.SingleFiles) { var f = new FileInfo(s); if (f.Exists) yield return f; }
            var stack = new Stack<DirectoryInfo>(item.Folders.Select(x => new DirectoryInfo(x)));
            while (stack.Count > 0)
            {
                FileSystemInfo[] entries;
                var d = stack.Pop();
                try { if (!d.Exists || IsLink(d)) continue; entries = d.GetFileSystemInfos(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                foreach (var e in entries)
                {
                    if (IsLink(e)) continue; // un lien pourrait mener aux documents de l'utilisateur
                    if (e is DirectoryInfo sub) stack.Push(sub);
                    else if (item.Id == "bin" && e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    else if (item.MinAge == TimeSpan.Zero || e.LastWriteTimeUtc < limit && e.CreationTimeUtc < limit) yield return (FileInfo)e;
                }
            }
        }

        private static bool IsLink(FileSystemInfo e) => (e.Attributes & FileAttributes.ReparsePoint) != 0;

        private static void RemoveEmpty(DirectoryInfo d, TimeSpan minAge, bool keep)
        {
            try
            {
                if (!d.Exists || IsLink(d)) return;
                foreach (var sub in d.GetDirectories()) RemoveEmpty(sub, minAge, keep: d.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase));
                if (!keep && d.CreationTimeUtc < DateTime.UtcNow - minAge && !d.EnumerateFileSystemInfos().Any()) d.Delete();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* dossier utilisé : laissé */ }
        }

        private static IEnumerable<string> Subfolders(string path)
        {
            try { return new DirectoryInfo(path).GetDirectories().Where(d => !IsLink(d)).Select(d => d.FullName).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
        }
    }

    /// <summary>Un programme lancé au démarrage de Windows.</summary>
    public sealed class StartupItem
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string Publisher { get; set; }
        public bool Enabled { get; set; }
        /// <summary>Antivirus ou protection : à ne pas désactiver d'ici.</summary>
        public bool Security { get; set; }
        internal RegistryHive Hive;
        internal string ApprovedKey, ApprovedName;
    }

    /// <summary>
    /// Programmes au démarrage. « Désactiver » fait exactement comme le Gestionnaire des tâches : rien n'est
    /// supprimé, et tout peut être réactivé, d'ici ou depuis Windows.
    /// </summary>
    public static class StartupPrograms
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private static readonly System.Text.RegularExpressions.Regex SecurityWords = new System.Text.RegularExpressions.Regex(
            @"securityhealth|\b(defender|avast|avg|kaspersky|eset|bitdefender|norton|mcafee|malwarebytes|avira|sophos|trend micro|panda security|360 ?total security)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static List<StartupItem> List()
        {
            var list = new List<StartupItem>();
            AddRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, "Run");
            AddRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, "Run");
            if (Environment.Is64BitOperatingSystem) AddRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32");
            AddFolder(list, RegistryHive.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            AddFolder(list, RegistryHive.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            foreach (var i in list)
            {
                i.Enabled = ReadEnabled(i);
                i.Security = SecurityWords.IsMatch(i.Name + " " + i.Command + " " + i.Publisher);
            }
            return list.OrderByDescending(i => i.Enabled).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static void AddRun(List<StartupItem> list, RegistryHive hive, RegistryView view, string approved)
        {
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(Run))
                foreach (string name in k?.GetValueNames() ?? new string[0])
                {
                    string command = Convert.ToString(k.GetValue(name));
                    if (string.IsNullOrWhiteSpace(command)) continue;
                    list.Add(new StartupItem { Name = name.Length == 0 ? "(Par défaut)" : name, Command = command, Publisher = PublisherOf(command), Hive = hive, ApprovedKey = approved, ApprovedName = name });
                }
        }

        private static void AddFolder(List<StartupItem> list, RegistryHive hive, string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (string f in Directory.GetFiles(folder).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                list.Add(new StartupItem { Name = Path.GetFileNameWithoutExtension(f), Command = f, Hive = hive, ApprovedKey = "StartupFolder", ApprovedName = Path.GetFileName(f) });
        }

        private static string PublisherOf(string command)
        {
            try
            {
                string c = Environment.ExpandEnvironmentVariables(command.Trim());
                int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                string path = c.StartsWith("\"") ? c.Split('"')[1] : exe > 0 ? c.Substring(0, exe + 4) : c;
                return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException) { return null; }
        }

        private static bool ReadEnabled(StartupItem i)
        {
            using (var b = RegistryKey.OpenBaseKey(i.Hive, RegistryView.Registry64))
            using (var k = b.OpenSubKey(Approved + i.ApprovedKey))
                return !(k?.GetValue(i.ApprovedName) is byte[] v && v.Length > 0 && (v[0] & 1) != 0); // impair = désactivé
        }

        public static void SetEnabled(StartupItem i, bool enabled)
        {
            var v = new byte[12];
            v[0] = (byte)(enabled ? 2 : 3);
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
            using (var b = RegistryKey.OpenBaseKey(i.Hive, RegistryView.Registry64))
            using (var k = b.CreateSubKey(Approved + i.ApprovedKey))
                k.SetValue(i.ApprovedName, v, RegistryValueKind.Binary);
            i.Enabled = enabled;
        }
    }
}
