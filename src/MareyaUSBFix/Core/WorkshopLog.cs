using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace MareyaUSBFix.Core
{
    public sealed class WorkshopEntry
    {
        public DateTime Date { get; set; }
        public string Type { get; set; }
        public string Device { get; set; }
        public string Client { get; set; }
        public string Result { get; set; }
        public string Computer { get; set; }
    }

    /// <summary>
    /// Registre de l'atelier : chaque intervention (désinfection, diagnostic, batterie, fiche PC, effacement)
    /// ajoutée à un fichier CSV lisible dans Excel. Le fichier est rangé À CÔTÉ du logiciel (la clé technicien
    /// le transporte d'un PC à l'autre) ; si ce dossier est en lecture seule, dans le profil Windows.
    /// </summary>
    public static class WorkshopLog
    {
        private const string FileName = "Registre atelier Mareya.csv";
        private static readonly object Gate = new object();
        private static string _path;

        public static string FilePath
        {
            get
            {
                if (_path != null) return _path;
                string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
                string candidate = Path.Combine(exeDir ?? "", FileName);
                if (CanWrite(candidate)) return _path = candidate;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MareyaUSBFix");
                Directory.CreateDirectory(dir);
                return _path = Path.Combine(dir, FileName);
            }
        }

        private static bool CanWrite(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                // Pas dans Program Files ni dans un dossier système
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(pf) && dir.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) return false;
                using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                return true;
            }
            catch { return false; }
        }

        // Excel verrouille le fichier tant qu'il est ouvert : les interventions attendent ici, puis rejoignent le registre
        private static string PendingPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MareyaUSBFix", "registre-en-attente.csv");
        private static readonly Dictionary<string, DateTime> Recent = new Dictionary<string, DateTime>();

        private static void Append(string path, IEnumerable<string> rows)
        {
            bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
            using (var w = new StreamWriter(path, append: true, encoding: new UTF8Encoding(isNew)))
            {
                if (isNew) w.WriteLine(string.Join(";", Header));
                foreach (string r in rows) w.WriteLine(r);
            }
        }

        /// <summary>Range dans le registre les interventions notées pendant qu'Excel le bloquait.</summary>
        private static void FlushPending()
        {
            if (!File.Exists(PendingPath)) return;
            var rows = File.ReadAllLines(PendingPath, Encoding.UTF8).Skip(1).Where(l => l.Length > 0).ToList();
            if (rows.Count > 0) Append(FilePath, rows);
            File.Delete(PendingPath);
        }

        /// <summary>Un résultat à surligner en rouge dans la liste.</summary>
        public static bool IsProblem(string result)
        {
            string r = " " + (result ?? "").ToLowerInvariant();
            if (r.Contains("aucune erreur")) r = r.Replace("aucune erreur", "");
            return new[] { "faux", "erreur", "remplacer", "verrou", "défaut", "défectueu", "risque de panne", "n'alimente pas", "vide beaucoup trop vite", "incompl", "encore présent", "instable", "capacité réelle : ", "arrêté" }.Any(r.Contains);
        }

        private static readonly string[] Header = { "Date", "Heure", "Intervention", "Appareil", "Client", "Résultat", "Ordinateur" };

        public static void Add(string type, string device, string result, string client = null)
        {
            try
            {
                lock (Gate)
                {
                    var now = DateTime.Now;
                    // rouvrir une page relance l'analyse : ne pas inscrire dix fois la même chose
                    string key = type + "|" + device + "|" + result;
                    if (client == null && Recent.TryGetValue(key, out var before) && (now - before).TotalMinutes < 60) return;
                    Recent[key] = now;
                    var cols = new[] { now.ToString("dd/MM/yyyy"), now.ToString("HH:mm"), type, device, client ?? "", result, Environment.MachineName };
                    string row = string.Join(";", cols.Select(Csv));
                    try { FlushPending(); Append(FilePath, new[] { row }); }
                    catch (IOException)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(PendingPath));
                        Append(PendingPath, new[] { row });
                    }
                }
            }
            catch { /* le registre ne doit jamais bloquer une intervention */ }
        }

        /// <summary>Le client saisi pour un rapport s'ajoute à la dernière intervention (si elle date de moins de 3 h).</summary>
        public static void SetClientOnLast(string client)
        {
            if (string.IsNullOrWhiteSpace(client)) return;
            try
            {
                lock (Gate)
                {
                    try { FlushPending(); } catch (IOException) { /* registre ouvert dans Excel */ }
                    string path = File.Exists(PendingPath) ? PendingPath : FilePath;
                    if (!File.Exists(path)) return;
                    var lines = File.ReadAllLines(path, Encoding.UTF8).ToList();
                    if (lines.Count < 2) return;
                    var last = Parse(lines[lines.Count - 1]);
                    if (last.Count < 7) return;
                    if (!DateTime.TryParseExact(last[0] + " " + last[1], "dd/MM/yyyy HH:mm", null, System.Globalization.DateTimeStyles.None, out var d)) return;
                    if ((DateTime.Now - d).TotalHours > 3 || !string.IsNullOrWhiteSpace(last[4])) return;
                    last[4] = client.Trim();
                    lines[lines.Count - 1] = string.Join(";", last.Select(Csv));
                    File.WriteAllLines(path, lines, new UTF8Encoding(true));
                }
            }
            catch { }
        }

        public static List<WorkshopEntry> Read()
        {
            var list = new List<WorkshopEntry>();
            try
            {
                lock (Gate) { try { FlushPending(); } catch (IOException) { /* toujours ouvert dans Excel */ } }
                var lines = new List<string>();
                foreach (string path in new[] { FilePath, PendingPath }.Where(File.Exists))
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var r = new StreamReader(fs, Encoding.UTF8))
                        lines.AddRange(r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Skip(1));
                foreach (var line in lines)
                {
                    var c = Parse(line);
                    if (c.Count < 6) continue;
                    DateTime.TryParseExact(c[0] + " " + c[1], "dd/MM/yyyy HH:mm", null, System.Globalization.DateTimeStyles.None, out var d);
                    list.Add(new WorkshopEntry { Date = d, Type = c[2], Device = c[3], Client = c[4], Result = c[5], Computer = c.Count > 6 ? c[6] : "" });
                }
            }
            catch { }
            list.Reverse(); // les plus récentes en premier
            return list;
        }

        private static string Csv(string v)
        {
            v = (v ?? "").Replace("\r", " ").Replace("\n", " ");
            return v.IndexOfAny(new[] { ';', '"' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        private static List<string> Parse(string line)
        {
            var cols = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (q)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') q = false;
                    else sb.Append(ch);
                }
                else if (ch == '"') q = true;
                else if (ch == ';') { cols.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            cols.Add(sb.ToString());
            return cols;
        }
    }
}
