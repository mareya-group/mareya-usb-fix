using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;

namespace MareyaUSBFix.Core
{
    /// <summary>Vérifie sur GitHub si une version plus récente est publiée (au démarrage, en silence, 8 s maximum).</summary>
    public static class UpdateCheck
    {
        public const string ApiUrl = "https://api.github.com/repos/mareya-group/mareya-usb-fix/releases/latest";

        /// <summary>Dernière version publiée, ou null (pas d'Internet, erreur…).</summary>
        public static Task<ReleaseInfo> LatestAsync() => Task.Run<ReleaseInfo>(() =>
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(ApiUrl);
                req.UserAgent = "MareyaUSBFix";
                req.Accept = "application/vnd.github+json";
                req.Timeout = 8000; req.ReadWriteTimeout = 8000;
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream()))
                    return Updater.Parse(r.ReadToEnd());
            }
            catch { return null; }
        });

        /// <summary>Vrai si « latest » (ex. 1.9.1) est plus récente que « current » (ex. 1.9.0).</summary>
        public static bool IsNewer(string latest, string current)
        {
            if (string.IsNullOrWhiteSpace(latest) || string.IsNullOrWhiteSpace(current)) return false;
            return Version.TryParse(Norm(latest), out var a) && Version.TryParse(Norm(current), out var b) && a > b;
        }

        private static string Norm(string v)
        {
            var parts = v.Trim().TrimStart('v').Split('.');
            return string.Join(".", parts.Length >= 3 ? parts : parts.Concat3());
        }

        private static string[] Concat3(this string[] p)
        {
            var r = new string[3];
            for (int i = 0; i < 3; i++) r[i] = i < p.Length ? p[i] : "0";
            return r;
        }
    }
}
