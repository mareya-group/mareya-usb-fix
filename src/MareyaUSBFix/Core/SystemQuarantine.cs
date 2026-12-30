using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MareyaUSBFix.Core
{
    /// <summary>
    /// Quarantaine de l'ordinateur : ce que SystemCleaner retire (scripts, lancements automatiques du
    /// registre, tâches planifiées) est rangé dans « Quarantaine Mareya USB Fix » à la racine du disque
    /// concerné, noté dans le même registre que pour les clés, et donc restaurable depuis la page Quarantaine.
    /// </summary>
    public sealed class SystemQuarantine
    {
        public const string RegistryKind = "registre";
        public const string TaskKind = "tache";
        private const string LongPrefix = @"\\?\";

        private readonly string _stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");

        private static string SystemRoot => Path.GetPathRoot(Environment.SystemDirectory);

        private string Box(string root)
        {
            string quarantine = QuarantineStore.QuarantineRoot(root);
            Directory.CreateDirectory(quarantine);
            if (DriveScanner.IsSystemDrive(root)) Protect(quarantine);
            string box = LongPrefix + Path.Combine(quarantine, _stamp);
            Directory.CreateDirectory(box);
            return box;
        }

        /// <summary>
        /// À la racine de C:, un utilisateur ordinaire pourrait modifier les fichiers d'un nouveau dossier.
        /// Une tâche ou une clé de registre restaurée l'est avec les droits administrateur : seuls les
        /// administrateurs doivent donc pouvoir écrire ici.
        /// </summary>
        private static void Protect(string folder)
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var acl = new DirectorySecurity();
            acl.SetOwner(admins);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).SetAccessControl(acl);
        }

        /// <summary>Range un fichier dans la quarantaine de son propre disque (déplacement instantané).</summary>
        public void StoreFile(string path)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) return;
            string root = Path.GetPathRoot(full);
            string relative = full.Substring(root.Length).TrimStart('\\');
            string box = Box(root);
            string dir = Path.Combine(box, Path.GetDirectoryName(relative) ?? "");
            Directory.CreateDirectory(dir);
            string target = FileOps.FreeName(dir, Path.GetFileName(relative) + ".quarantaine", isDirectory: false);
            File.SetAttributes(full, FileAttributes.Normal);
            File.Move(LongPrefix + full, target);
            QuarantineStore.Record(box, relative, target);
        }

        /// <summary>Copie une valeur du registre avant sa suppression.</summary>
        public void StoreRegistryValue(RegistryHive hive, RegistryView view, string keyPath, string name, RegistryKey key)
        {
            object value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return;
            string box = Box(SystemRoot);
            string target = FileOps.FreeName(box, "registre.txt", isDirectory: false);
            File.WriteAllLines(target, new[]
            {
                hive.ToString(), view.ToString(), keyPath, Encode(name), key.GetValueKind(name).ToString(), Encode(Convert.ToString(value))
            }, Encoding.UTF8);
            string shown = $@"{(hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}\{keyPath} → {name}";
            QuarantineStore.Record(box, shown, target, RegistryKind);
        }

        /// <summary>Copie la définition d'une tâche planifiée avant sa suppression.</summary>
        public void StoreTask(string taskName, string xmlPath)
        {
            string box = Box(SystemRoot);
            string target = FileOps.FreeName(box, "tache.xml", isDirectory: false);
            File.Copy(xmlPath, target);
            QuarantineStore.Record(box, taskName, target, TaskKind);
        }

        internal static void RestoreRegistryValue(string storedPath)
        {
            string[] l = File.ReadAllLines(storedPath, Encoding.UTF8);
            if (l.Length < 6) throw new InvalidDataException("Copie du registre incomplète.");
            var hive = (RegistryHive)Enum.Parse(typeof(RegistryHive), l[0]);
            var view = (RegistryView)Enum.Parse(typeof(RegistryView), l[1]);
            var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), l[4]);
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.CreateSubKey(l[2]))
                k.SetValue(Decode(l[3]), Decode(l[5]), kind);
        }

        internal static void RestoreTask(string taskName, string storedPath)
        {
            string plain = storedPath.StartsWith(LongPrefix, StringComparison.Ordinal) ? storedPath.Substring(LongPrefix.Length) : storedPath;
            int code = SystemCleaner.RunQuiet("schtasks.exe", $"/Create /TN \"{taskName}\" /XML \"{plain}\" /F");
            if (code != 0) throw new IOException($"Windows a refusé de recréer la tâche (code {code}). Sa définition reste en quarantaine.");
        }

        private static string Encode(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        private static string Decode(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }
}
