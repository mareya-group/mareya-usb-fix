using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MareyaUSBFix.Core
{
    /// <summary>Un dossier personnel à sauvegarder (Bureau de Fatou, Images de Mamadou…).</summary>
    public sealed class BackupSource
    {
        public string User { get; set; }
        public string Label { get; set; }
        public string Path { get; set; }
        public long Bytes { get; set; }
        public int Files { get; set; }
        /// <summary>Fichiers OneDrive présents seulement en ligne : les lire les téléchargerait.</summary>
        public int OnlineOnly { get; set; }
        public string Root => System.IO.Path.GetPathRoot(Path);
    }

    public sealed class BackupProgress
    {
        public long Done { get; set; }
        public long Total { get; set; }
        public string File { get; set; }
        public double MBps { get; set; }
    }

    public sealed class BackupResult
    {
        public string Folder { get; set; }
        public int Copied { get; set; }
        public long Bytes { get; set; }
        public int OnlineOnly { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public bool Cancelled { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public bool Success => !Cancelled && Errors.Count == 0;
    }

    /// <summary>
    /// Sauvegarde des dossiers personnels vers un autre disque avant une intervention. Chaque fichier copié est
    /// relu sur le disque de destination (sans le cache de Windows) et comparé à l'original. La source n'est que lue.
    /// </summary>
    public static class Backup
    {
        public const string FolderName = "Sauvegarde Mareya";
        private const string LongPrefix = @"\\?\";
        private const int Offline = 0x1000, RecallOnOpen = 0x40000, RecallOnRead = 0x400000;

        private static readonly (string folder, string label)[] Known =
        {
            ("Desktop", "Bureau"), ("Documents", "Documents"), ("Pictures", "Images"),
            ("Videos", "Vidéos"), ("Music", "Musique"), ("Downloads", "Téléchargements"),
        };

        /// <summary>
        /// Dossiers personnels de tous les disques branchés : ceux de ce PC, mais aussi ceux du disque d'un
        /// client dont l'ordinateur ne démarre plus.
        /// </summary>
        public static List<BackupSource> FindSources()
        {
            ReadEverything();
            var list = new List<BackupSource>();
            foreach (var d in DriveInfo.GetDrives().Where(IsUsable))
            {
                string users = Path.Combine(d.RootDirectory.FullName, "Users");
                if (!Directory.Exists(users)) continue;
                foreach (var profile in Folders(users))
                {
                    if (new[] { "Public", "Default", "Default User", "All Users", "WDAGUtilityAccount" }.Contains(profile.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    foreach (var sub in Folders(profile.FullName))
                    {
                        string label = Known.FirstOrDefault(k => k.folder.Equals(sub.Name, StringComparison.OrdinalIgnoreCase)).label
                                       ?? (sub.Name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? sub.Name : null);
                        if (label != null) list.Add(new BackupSource { User = profile.Name, Label = label, Path = sub.FullName });
                    }
                }
            }
            return list;
        }

        public const string OtherFolders = "Autres dossiers";

        /// <summary>Dossier choisi à la main (comptabilité, logiciel métier…). Lève une exception explicative s'il ne convient pas.</summary>
        public static BackupSource Custom(string path, IEnumerable<BackupSource> existing)
        {
            path = Path.GetFullPath(path);
            if (path.StartsWith(@"\\")) throw new ArgumentException("Les dossiers réseau ne sont pas pris en charge.");
            bool whole = path.TrimEnd('\\').Length == 2;
            if (whole && string.Equals(path.Substring(0, 2), Environment.SystemDirectory.Substring(0, 2), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choisissez un dossier : le disque de Windows entier ne peut pas être sauvegardé d'ici.");
            string Slash(string p) => p.TrimEnd('\\') + "\\";
            var parent = existing.FirstOrDefault(s => Slash(path).StartsWith(Slash(s.Path), StringComparison.OrdinalIgnoreCase));
            if (parent != null) throw new ArgumentException($"Ce dossier est déjà dans la liste, avec « {parent.Label} » de {parent.User}.");
            string name = whole ? "Disque " + path[0] : Path.GetFileName(path.TrimEnd('\\')), label = name;
            // deux dossiers du même nom ne doivent jamais se mélanger dans la sauvegarde
            for (int i = 2; existing.Any(s => s.User == OtherFolders && s.Label.Equals(label, StringComparison.OrdinalIgnoreCase)); i++) label = $"{name} ({i})";
            return new BackupSource { User = OtherFolders, Label = label, Path = path };
        }

        public static void Measure(BackupSource s, CancellationToken token)
        {
            s.Bytes = 0; s.Files = 0; s.OnlineOnly = 0;
            foreach (var f in Files(s.Path, null))
            {
                token.ThrowIfCancellationRequested();
                if (IsOnlineOnly(f)) s.OnlineOnly++; else { s.Files++; s.Bytes += f.Length; }
            }
        }

        public static BackupResult Run(IList<BackupSource> sources, string destinationRoot, IProgress<BackupProgress> progress, CancellationToken token, Action<string> log = null)
        {
            log = log ?? (_ => { });
            if (sources.Any(s => string.Equals(s.Root, Path.GetPathRoot(destinationRoot), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("La sauvegarde doit aller sur un autre disque que celui des fichiers.");
            ReadEverything();
            long total = Math.Max(1, sources.Sum(s => s.Bytes)), done = 0;
            long free = new DriveInfo(destinationRoot).AvailableFreeSpace;
            if (free < total + (64L << 20))
                throw new IOException($"Pas assez de place : il faut {total / 1e9:0.0} Go, il reste {free / 1e9:0.0} Go sur {destinationRoot.TrimEnd('\\')}.");

            bool fat32 = new DriveInfo(destinationRoot).DriveFormat.StartsWith("FAT");

            var r = new BackupResult { Start = DateTime.Now };
            string final = Path.Combine(destinationRoot, FolderName, $"{r.Start:yyyy-MM-dd HH-mm-ss} {Environment.MachineName}");
            string work = final + " (en cours)"; // le nom définitif n'est donné qu'à une sauvegarde terminée
            Directory.CreateDirectory(LongPrefix + work);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string system = Path.GetPathRoot(Environment.SystemDirectory);
            foreach (var s in sources)
            {
                string owner = s.User + (string.Equals(s.Root, system, StringComparison.OrdinalIgnoreCase) ? "" : $" (disque {s.Root[0]})");
                string target = LongPrefix + Path.Combine(work, owner, s.Label), source = LongPrefix + s.Path.TrimEnd('\\');
                log($"{s.User} — {s.Label}");
                foreach (var f in Files(s.Path, e => { r.Errors.Add(e); log("Illisible : " + e); }))
                {
                    if (token.IsCancellationRequested) { r.Cancelled = true; break; }
                    if (IsOnlineOnly(f)) { r.OnlineOnly++; continue; }
                    string relative = f.FullName.Substring(source.Length + 1), copy = Path.Combine(target, relative);
                    try
                    {
                        if (fat32 && f.Length > uint.MaxValue) throw new IOException("fichier de plus de 4 Go : le disque de destination est en FAT32, qui ne l'accepte pas");
                        CopyVerified(f, copy, n =>
                        {
                            done += n;
                            progress?.Report(new BackupProgress { Done = done, Total = total, File = relative, MBps = done / 1e6 / Math.Max(0.5, watch.Elapsed.TotalSeconds) });
                        }, token);
                        r.Copied++; r.Bytes += f.Length;
                    }
                    catch (OperationCanceledException) { r.Cancelled = true; break; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Win32Exception)
                    {
                        string e = $"{s.User}\\{s.Label}\\{relative} : {ex.Message}";
                        r.Errors.Add(e); log("Non copié : " + e);
                    }
                }
                if (r.Cancelled) break;
            }
            r.End = DateTime.Now;
            r.Folder = r.Cancelled ? final + " (INCOMPLÈTE)" : final;
            WriteReport(LongPrefix + work, r, sources);
            Directory.Move(LongPrefix + work, LongPrefix + r.Folder);
            log(r.Cancelled ? "Sauvegarde arrêtée avant la fin." : $"{r.Copied} fichier(s) copiés et vérifiés, {r.Errors.Count} non copié(s).");
            return r;
        }

        private static void WriteReport(string folder, BackupResult r, IEnumerable<BackupSource> sources)
        {
            var l = new List<string>
            {
                "Mareya USB Fix — rapport de sauvegarde", $"Ordinateur : {Environment.MachineName}", $"Début : {r.Start:dd/MM/yyyy HH:mm}    Fin : {r.End:dd/MM/yyyy HH:mm}",
                r.Cancelled ? "SAUVEGARDE INCOMPLÈTE : arrêtée avant la fin." : $"{r.Copied} fichier(s) copiés, relus et identiques à l'original ({r.Bytes / 1e9:0.00} Go)."
            };
            l.AddRange(sources.Select(s => $"  - {s.User} : {s.Label} ({s.Path})"));
            if (r.OnlineOnly > 0) l.Add($"{r.OnlineOnly} fichier(s) OneDrive existent seulement en ligne : non copiés.");
            if (r.Errors.Count > 0) { l.Add(""); l.Add($"NON COPIÉS ({r.Errors.Count}) :"); l.AddRange(r.Errors); }
            File.WriteAllLines(Path.Combine(folder, "Rapport de sauvegarde.txt"), l, Encoding.UTF8);
        }

        // ---------- Copie vérifiée ----------

        private static void CopyVerified(FileInfo f, string target, Action<int> copied, CancellationToken token)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            byte[] expected;
            var buffer = new byte[1 << 20];
            try
            {
                using (var h = CreateFile(f.FullName, 0x80000000, 7, IntPtr.Zero, 3, 0x02000000 | 0x08000000, IntPtr.Zero)) // droits de sauvegarde, lecture en continu
                {
                    if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                    using (var i = new FileStream(h, FileAccess.Read, 4096))
                    using (var o = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var sha = SHA256.Create())
                    {
                        for (int n; (n = i.Read(buffer, 0, buffer.Length)) > 0;)
                        {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, n, null, 0);
                            o.Write(buffer, 0, n);
                            copied(n);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        expected = sha.Hash;
                        o.Flush(true);
                    }
                }
                if (!expected.SequenceEqual(HashFromDisk(target, token))) throw new IOException("la copie relue est différente de l'original (disque de destination défaillant ?)");
            }
            catch { try { File.Delete(target); } catch (IOException) { } throw; }
            try { File.SetCreationTimeUtc(target, f.CreationTimeUtc); File.SetLastWriteTimeUtc(target, f.LastWriteTimeUtc); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException) { /* date non reprise : sans gravité */ }
        }

        /// <summary>Empreinte du fichier réellement écrit : lecture sans le cache de Windows.</summary>
        private static byte[] HashFromDisk(string path, CancellationToken token)
        {
            const int size = 1 << 20;
            IntPtr native = VirtualAlloc(IntPtr.Zero, (UIntPtr)size, 0x3000, 4);
            if (native == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                using (var h = CreateFile(path, 0x80000000, 1, IntPtr.Zero, 3, 0x20000000, IntPtr.Zero))
                using (var sha = SHA256.Create())
                {
                    if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                    var buffer = new byte[size];
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!ReadFile(h, native, size, out int n, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        if (n == 0) break;
                        Marshal.Copy(native, buffer, 0, n);
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        if (n < size) break;
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    return sha.Hash;
                }
            }
            finally { VirtualFree(native, UIntPtr.Zero, 0x8000); }
        }

        // ---------- Parcours ----------

        private static bool IsUsable(DriveInfo d)
        {
            try { return d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable); }
            catch (IOException) { return false; }
        }

        private static bool IsOnlineOnly(FileInfo f) => ((int)f.Attributes & (Offline | RecallOnOpen | RecallOnRead)) != 0;

        private static IEnumerable<DirectoryInfo> Folders(string path)
        {
            DirectoryInfo[] all;
            try { all = new DirectoryInfo(path).GetDirectories(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { yield break; }
            foreach (var d in all) if ((d.Attributes & FileAttributes.ReparsePoint) == 0) yield return d;
        }

        private static IEnumerable<FileInfo> Files(string root, Action<string> unreadable)
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(LongPrefix + root));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = d.GetFileSystemInfos(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { unreadable?.Invoke($"{d.FullName.Substring(LongPrefix.Length)} : {ex.Message}"); continue; }
                foreach (var e in entries)
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue; // liens (« Ma musique »…) : déjà copiés à leur vraie place
                    if (e is DirectoryInfo sub)
                    {
                        if (!sub.Name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) && !sub.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) stack.Push(sub);
                    }
                    else if (!e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) && !e.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) yield return (FileInfo)e;
                }
            }
        }

        /// <summary>Droit de lire les dossiers des autres utilisateurs, réservé aux sauvegardes.</summary>
        private static void ReadEverything()
        {
            try { Ownership.EnablePrivilege("SeBackupPrivilege"); } catch (Win32Exception) { /* on lira ce qui est permis */ }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out int read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
    }
}
