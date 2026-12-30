using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MareyaUSBFix.Core
{
    public sealed class ReleaseInfo
    {
        public string Version { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public bool CanInstall => Url != null && Sha256 != null;
    }

    /// <summary>
    /// Mise à jour en un clic : télécharge la version publiée, vérifie son empreinte et son numéro, puis remplace
    /// le fichier en place (même nom, même dossier). Au moindre doute, rien n'est remplacé.
    /// </summary>
    public static class Updater
    {
        private const string TrustedPrefix = "https://github.com/mareya-group/mareya-usb-fix/releases/download/";
        private const string OldSuffix = ".ancien";

        /// <summary>Lit la réponse de GitHub (dernière version publiée).</summary>
        public static ReleaseInfo Parse(string json)
        {
            var tag = Regex.Match(json ?? "", "\"tag_name\"\\s*:\\s*\"v?([0-9][0-9.]*)\"");
            if (!tag.Success) return null;
            var r = new ReleaseInfo { Version = tag.Groups[1].Value };
            int asset = Regex.Match(json, "\"name\"\\s*:\\s*\"MareyaUSBFix\\.exe\"") is var m && m.Success ? m.Index : -1;
            if (asset < 0) return r;
            var digest = Regex.Match(json.Substring(asset), "\"digest\"\\s*:\\s*\"sha256:([0-9a-fA-F]{64})\"");
            var url = Regex.Match(json.Substring(asset), "\"browser_download_url\"\\s*:\\s*\"([^\"]+/MareyaUSBFix\\.exe)\"");
            if (digest.Success) r.Sha256 = digest.Groups[1].Value;
            if (url.Success && url.Groups[1].Value.StartsWith(TrustedPrefix, StringComparison.Ordinal)) r.Url = url.Groups[1].Value;
            return r;
        }

        public static string Download(ReleaseInfo release, Action<int> percent)
        {
            string file = Path.Combine(Path.GetTempPath(), $"MareyaUSBFix-{release.Version}-{Guid.NewGuid():N}.exe");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(release.Url);
            req.UserAgent = "MareyaUSBFix"; req.Timeout = 20000; req.ReadWriteTimeout = 30000;
            using (var resp = req.GetResponse())
            using (var i = resp.GetResponseStream())
            using (var o = File.Create(file))
            {
                var b = new byte[32768]; long done = 0;
                for (int n; (n = i.Read(b, 0, b.Length)) > 0;)
                {
                    o.Write(b, 0, n); done += n;
                    if (resp.ContentLength > 0) percent?.Invoke((int)(done * 100 / resp.ContentLength));
                }
            }
            return file;
        }

        /// <summary>Remplace le programme en cours par « newExe » après vérification. Retourne le chemin du programme à jour.</summary>
        public static string Install(string newExe, string sha256, string expectedVersion)
        {
            string current = Assembly.GetExecutingAssembly().Location, old = current + OldSuffix;
            string staged = current + ".nouveau"; // copié d'abord à côté : si le support est protégé ou plein, on n'a encore rien touché
            try
            {
                File.Copy(newExe, staged, overwrite: true);
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(staged))
                    if (!BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").Equals(sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Le fichier téléchargé est abîmé ou modifié : mise à jour refusée.");
                var info = FileVersionInfo.GetVersionInfo(staged);
                if (info.ProductName != "Mareya USB Fix" || expectedVersion != null && UpdateCheck.IsNewer(expectedVersion, info.FileVersion))
                    throw new InvalidDataException("Le fichier téléchargé n'est pas la version annoncée : mise à jour refusée.");
                if (File.Exists(old)) File.Delete(old);
                File.Move(current, old); // Windows permet de renommer un programme en cours, pas de l'écraser
                try { File.Move(staged, current); }
                catch { File.Move(old, current); throw; }
                return current;
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }

        /// <summary>Au lancement suivant : efface l'ancienne version, qui n'est plus utilisée.</summary>
        public static void RemoveOldVersion()
        {
            string old = Assembly.GetExecutingAssembly().Location + OldSuffix;
            try { if (File.Exists(old)) File.Delete(old); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* encore en cours de fermeture : au prochain lancement */ }
        }
    }
}
