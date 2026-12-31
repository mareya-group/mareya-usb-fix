using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MareyaUSBFix.Core.Recovery
{
    public sealed class RecoveryResult
    {
        public int Saved { get; set; }
        /// <summary>Copiés, mais le contenu ne correspond pas au type du fichier : probablement écrasé.</summary>
        public int Doubtful { get; set; }
        /// <summary>Contenu entièrement à zéro : effacé par le SSD, rien à sauver.</summary>
        public int Empty { get; set; }
        public int Failed { get; set; }
        public long Bytes { get; set; }
        public bool Cancelled { get; set; }
        public string Folder { get; set; }
    }

    /// <summary>
    /// Récupération de fichiers supprimés. Le lecteur analysé est ouvert en lecture seule ; les fichiers
    /// retrouvés sont toujours enregistrés sur un AUTRE lecteur.
    /// </summary>
    public static class FileRecovery
    {
        public static RecoveryScan Scan(IVolumeReader volume, bool deep, IProgress<RecoveryProgress> progress, CancellationToken token, Action<string> log = null, bool everything = false)
        {
            log = log ?? (_ => { });
            var boot = new byte[4096];
            volume.Read(0, boot, 0, boot.Length);
            RecoveryScan scan;
            if (Known(boot)) scan = ReadTables(volume, boot, everything, progress, token, log);
            else
            {
                // une ancienne copie, d'un formatage précédent, peut subsister : garder celle qui donne le plus de fichiers
                scan = null;
                foreach (byte[] copy in BackupBoots(volume))
                {
                    var attempt = ReadTables(volume, copy, true, progress, token, _ => { });
                    if (attempt.Layout != null && (scan == null || attempt.Files.Count > scan.Files.Count)) scan = attempt;
                }
                if (scan != null) log("Début du disque abîmé : copie de secours utilisée.");
                else
                {
                    scan = new RecoveryScan { Everything = everything };
                    log("Système de fichiers illisible ou inconnu : seule la recherche approfondie est possible.");
                }
            }
            if (scan.Layout != null) log($"{scan.FileSystem} : {scan.Files.Count} fichier(s) {(scan.Everything ? "" : "supprimé(s) ")}retrouvé(s), {scan.LostCount} déjà écrasé(s).");
            if (deep && !scan.Cancelled)
            {
                int before = scan.Files.Count;
                new Carver(volume).Scan(scan, progress, token);
                log($"Recherche approfondie : {scan.Files.Count - before} fichier(s) de plus, reconnus à leur contenu.");
            }
            return scan;
        }

        private static bool Known(byte[] boot) => NtfsScanner.Detect(boot) || FatScanner.Detect(boot);

        /// <summary>
        /// Une clé que Windows veut « formater » a souvent seulement son premier secteur abîmé. Chaque format en garde
        /// une copie : dernier secteur (NTFS), secteur 6 (FAT32), secteur 12 (exFAT).
        /// </summary>
        private static IEnumerable<byte[]> BackupBoots(IVolumeReader volume)
        {
            foreach (int sector in new[] { 512, 4096 })
                foreach (long at in new[] { 6L * sector, 12L * sector, volume.Length - sector })
                {
                    if (at <= 0 || at + sector > volume.Length) continue;
                    var copy = new byte[4096];
                    volume.Read(at, copy, 0, sector);
                    if (Known(copy)) yield return copy;
                }
        }

        /// <summary>Lit les tables du système de fichiers. Layout reste null si elles sont inutilisables.</summary>
        private static RecoveryScan ReadTables(IVolumeReader volume, byte[] boot, bool everything, IProgress<RecoveryProgress> progress, CancellationToken token, Action<string> log)
        {
            var scan = new RecoveryScan { Everything = everything };
            try
            {
                if (NtfsScanner.Detect(boot)) new NtfsScanner(volume, boot).Scan(scan, progress, token);
                else new FatScanner(volume, boot).Scan(scan, progress, token);
            }
            catch (InvalidOperationException ex)
            {
                scan.Layout = null; scan.Files.Clear(); scan.LostCount = 0;
                log(ex.Message);
            }
            return scan;
        }

        public static RecoveryResult Save(IVolumeReader volume, IEnumerable<RecoverableFile> files, string folder, IProgress<RecoveryProgress> progress,
            CancellationToken token, Action<string> log = null, string pathPrefix = "")
        {
            log = log ?? (_ => { });
            var list = files.ToList();
            var r = new RecoveryResult { Folder = folder };
            long total = Math.Max(1, list.Sum(f => f.Size)), done = 0;
            var buffer = new byte[1 << 20];
            foreach (var f in list)
            {
                if (token.IsCancellationRequested) { r.Cancelled = true; break; }
                string target = null;
                try
                {
                    string dir = pathPrefix + f.Folder.Split('\\').Select(SafeName).Where(p => p.Length > 0).Aggregate(folder, Path.Combine);
                    Directory.CreateDirectory(dir);
                    target = FreeName(dir, SafeName(f.Name));
                    bool any = false, headChecked = false; bool? header = null;
                    long left = f.Size;
                    using (var o = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        void Put(byte[] data, int n)
                        {
                            if (!headChecked) { header = FileKinds.HeaderMatches(f.Extension, data, n); headChecked = true; }
                            if (!any) for (int i = 0; i < n; i++) if (data[i] != 0) { any = true; break; }
                            o.Write(data, 0, n);
                            left -= n; done += n;
                        }
                        if (f.Resident != null) Put(f.Resident, f.Resident.Length);
                        else
                            foreach (var e in f.Extents)
                                for (long p = 0; p < e.Length && left > 0 && !token.IsCancellationRequested;)
                                {
                                    int n = (int)Math.Min(Math.Min(buffer.Length, e.Length - p), left);
                                    if (e.Offset < 0) Array.Clear(buffer, 0, n); else volume.Read(e.Offset + p, buffer, 0, n);
                                    Put(buffer, n);
                                    p += n;
                                    progress?.Report(new RecoveryProgress { Phase = "Copie", Done = done, Total = total, Found = r.Saved });
                                }
                    }
                    if (token.IsCancellationRequested && left > 0) { File.Delete(target); r.Cancelled = true; break; }
                    if (!any) { File.Delete(target); r.Empty++; log($"Vide (déjà effacé par le disque) : {f.FullPath}"); continue; }
                    if (f.Modified.HasValue) try { File.SetLastWriteTime(target, f.Modified.Value); } catch (Exception ex) when (ex is IOException || ex is ArgumentException) { }
                    r.Bytes += f.Size - left;
                    if (header == false) { r.Doubtful++; log($"Douteux (le contenu ne correspond pas au type) : {f.FullPath}"); }
                    else r.Saved++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    r.Failed++;
                    log($"Échec : {f.FullPath} ({ex.Message})");
                    if ((ex.HResult & 0xFFFF) == 112) { log("Le disque de destination est plein."); try { File.Delete(target); } catch (IOException) { } break; }
                }
            }
            log($"{r.Saved} fichier(s) récupéré(s), {r.Doubtful} douteux, {r.Empty} vide(s), {r.Failed} échec(s).");
            return r;
        }

        private static readonly char[] Forbidden = "<>:\"/|?*".ToCharArray();

        internal static string SafeName(string name)
        {
            var c = (name ?? "").Select(x => x < 32 || Array.IndexOf(Forbidden, x) >= 0 ? '_' : x).ToArray();
            string s = new string(c).TrimEnd(' ', '.');
            if (s.Length > 200) { string e = FileKinds.ExtensionOf(s); s = s.Substring(0, 200 - Math.Min(20, e.Length)) + (e.Length <= 20 ? e : ""); }
            string stem = s.Split('.')[0].ToUpperInvariant();
            bool reserved = stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
            return reserved ? "_" + s : s;
        }

        private static string FreeName(string dir, string name)
        {
            if (name.Length == 0) name = "Sans nom";
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name), p = Path.Combine(dir, name);
            for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(dir, $"{stem} ({i}){ext}");
            return p;
        }
    }
}
