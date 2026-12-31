using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Sauvegarde » : copie vérifiée des dossiers du client avant une intervention.</summary>
    public sealed class BackupPage : ToolPage
    {
        internal const string BackupIcon = "\uE74E";
        private readonly ModernButton _run = new ModernButton("Sauvegarder", ButtonKind.Primary, BackupIcon);
        private readonly ModernButton _add = new ModernButton("Ajouter un dossier", ButtonKind.Secondary, Theme.Icons.Folder);
        private readonly List<BackupSource> _custom = new List<BackupSource>();
        private readonly ModernButton _open = new ModernButton("Ouvrir la sauvegarde", ButtonKind.Secondary, Theme.Icons.Folder) { Visible = false };
        private DriveEntry _drive;
        private List<BackupSource> _sources = new List<BackupSource>();
        private readonly HashSet<string> _unchecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private BackupResult _last;
        private int _loading;

        public BackupPage()
        {
            Actions.Controls.AddRange(new Control[] { _run, Stop, _add, _open });
            Content.Title = "Dossiers à sauvegarder";
            List.EmptyText = "Recherche des dossiers personnels…";
            _add.Click += (s, e) => AddFolder();
            _run.Click += async (s, e) => await RunAsync();
            _open.Click += (s, e) => { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + _last.Folder + "\""); } catch (System.ComponentModel.Win32Exception) { } };
            List.RowChecked += r => { string p = ((BackupSource)r.Tag).Path; if (r.Checked) _unchecked.Remove(p); else _unchecked.Add(p); };
            UpdateButtons();
        }

        public void SetDrive(DriveEntry drive)
        {
            if (Busy) return;
            if (!string.Equals(drive?.Root, _drive?.Root, StringComparison.OrdinalIgnoreCase)) { _last = null; _open.Visible = false; }
            _drive = drive;
            ShowSources();
        }

        /// <summary>Cherche et mesure les dossiers (en arrière-plan : l'affichage se complète au fur et à mesure).</summary>
        public async Task ReloadAsync()
        {
            if (Busy) return;
            int run = ++_loading;
            var found = await Task.Run(() => Backup.FindSources());
            if (run != _loading || Busy) return;
            found.AddRange(_custom.Where(c => System.IO.Directory.Exists(c.Path)));
            _sources = found;
            foreach (var s in found) s.Files = -1; // pas encore mesuré
            ShowSources();
            foreach (var s in found)
            {
                var m = new BackupSource { Path = s.Path };
                await Task.Run(() => Backup.Measure(m, System.Threading.CancellationToken.None));
                if (run != _loading || Busy || IsDisposed) return;
                s.Bytes = m.Bytes; s.Files = m.Files; s.OnlineOnly = m.OnlineOnly;
                ShowSources();
            }
        }

        private void AddFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choisissez un dossier à ajouter à la sauvegarde (comptabilité, logiciel métier, disque de données…).", ShowNewFolderButton = false })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                try { _custom.Add(Backup.Custom(dlg.SelectedPath, _sources)); }
                catch (ArgumentException ex) { MessageBox.Show(FindForm(), ex.Message, "Sauvegarde", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            }
            _ = ReloadAsync();
        }

        private bool Usable(BackupSource s) => s.Files > 0 && !string.Equals(s.Root, _drive?.Root, StringComparison.OrdinalIgnoreCase);
        private List<BackupSource> Chosen() => _sources.Where(s => Usable(s) && !_unchecked.Contains(s.Path)).ToList();

        private void ShowSources()
        {
            string system = Path.GetPathRoot(Environment.SystemDirectory);
            List.EmptyText = _loading == 0 ? "Recherche des dossiers personnels…" : "Aucun dossier personnel trouvé.";
            List.SetRows(_sources.OrderBy(s => s.Files == 0).Select(s => // dossiers vides en dernier
                 new CheckRow
            {
                Tag = s, Checkable = Usable(s), Checked = Usable(s) && !_unchecked.Contains(s.Path), Title = s.Label,
                Subtitle = s.Path + (s.OnlineOnly > 0 ? $"  ·  {s.OnlineOnly} fichier(s) seulement en ligne, non copiés" : ""),
                Right = s.Files < 0 ? "Calcul…" : s.Files == 0 ? "Vide" : $"{Size(s.Bytes)}\n{Plural(s.Files, "fichier")}",
                Pill = s.User + (string.Equals(s.Root, system, StringComparison.OrdinalIgnoreCase) ? "" : $" ({s.Root[0]}:)"), PillFore = Theme.PrimaryDark, PillBack = Theme.PrimaryLight
            }));
            UpdateButtons();
            if (Busy || _last != null) return;
            var chosen = Chosen(); long need = chosen.Sum(s => s.Bytes);
            Status.Text = _sources.Any(s => s.Files < 0) ? "Calcul de la taille des dossiers…" : chosen.Count == 0 ? "" : $"{Size(need)} à copier.";
            if (_drive == null) Banner.Set(BannerKind.Info, "Choisissez le disque qui recevra la sauvegarde", "Branchez un disque externe ou une grande clé.");
            else if (_drive.Unreadable) Banner.Set(BannerKind.Warning, $"{_drive.Letter} est illisible", "Il ne peut pas recevoir la sauvegarde. Pour sauver SES fichiers, utilisez la page « Récupération ».");
            else if (_drive.IsSystem) Banner.Set(BannerKind.Neutral, $"Destination : {_drive.Letter}, le disque de Windows", "Utile seulement pour sauver les fichiers d'un autre disque. Sinon, choisissez un disque externe.");
            else if (need > _drive.Free) Banner.Set(BannerKind.Warning, $"Pas assez de place sur {_drive.Letter} « {_drive.Name} »", $"Il faut {Size(need)}, il reste {Size(_drive.Free)}. Décochez des dossiers ou changez de disque.");
            else Banner.Set(BannerKind.Info, $"Destination : {_drive.Letter} « {_drive.Name} » ({Size(_drive.Free)} libres)", "Chaque fichier copié est relu et comparé à l'original. Les originaux ne sont pas touchés.");
        }

        protected override void UpdateButtons()
        {
            var chosen = Chosen();
            _run.Enabled = !Busy && _drive != null && !_drive.Unreadable && chosen.Count > 0 && !_sources.Any(s => s.Files < 0) && chosen.Sum(s => s.Bytes) < _drive.Free;
            _add.Enabled = !Busy;
            if (Busy) _open.Visible = false;
        }

        internal async Task RunAsync()
        {
            var d = _drive; var chosen = Chosen();
            if (d == null || Busy || chosen.Count == 0) return;
            bool same = await Task.Run(() => chosen.Select(s => s.Root).Distinct().Any(r => DiskHealth.SamePhysicalDisk(r, d.Root)));
            if (Busy || _drive != d) return;
            if (same && MessageBox.Show(FindForm(), $"{d.Letter} est une partition du MÊME disque que les fichiers.\n\nSi ce disque tombe en panne, vous perdez aussi la sauvegarde. Un disque externe est bien plus sûr.\n\nContinuer quand même ?",
                    "Sauvegarde", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _last = null;
            SetBusy(true);
            Banner.Set(BannerKind.Info, $"Sauvegarde vers {d.Letter} en cours…", "Fermez Word, Excel et Outlook : un fichier ouvert peut être refusé. Ne débranchez pas le disque.");
            var progress = new Progress<BackupProgress>(p =>
            {
                if (!Busy) return;
                Progress.Value = (int)Math.Min(1000, p.Done * 1000 / p.Total);
                double minutes = p.MBps > 0.1 ? (p.Total - p.Done) / 1e6 / p.MBps / 60 : 0;
                Status.Text = $"{Size(p.Done)} sur {Size(p.Total)} · {(minutes >= 60 ? $"reste {(int)minutes / 60} h {(int)minutes % 60:00}" : $"reste {Math.Max(1, (int)minutes)} min")} · {p.File}";
            });
            try
            {
                var token = Cancel.Token;
                var r = await Task.Run(() => Backup.Run(chosen, d.Root, progress, token));
                _last = r;
                if (r.Cancelled) Banner.Set(BannerKind.Warning, "Sauvegarde arrêtée : elle est INCOMPLÈTE", $"{Plural(r.Copied, "fichier copié")}. Ne commencez pas l'intervention sans une sauvegarde complète.");
                else if (r.Errors.Count > 0) Banner.Set(BannerKind.Warning, $"{Plural(r.Copied, "fichier sauvegardé")}, {r.Errors.Count} NON copié(s)", "La liste est dans « Rapport de sauvegarde.txt ». Vérifiez-la avant d'intervenir.");
                else Banner.Set(BannerKind.Success, $"Sauvegarde terminée : {Plural(r.Copied, "fichier copié et vérifié")}", $"{Size(r.Bytes)} dans « {Backup.FolderName} »." + (r.OnlineOnly > 0 ? $" {r.OnlineOnly} fichier(s) OneDrive seulement en ligne, non copiés." : ""));
                WorkshopLog.Add("Sauvegarde", string.Join(", ", chosen.Select(s => s.User).Distinct()) + $" → {d.Letter} « {d.Name} »", r.Cancelled ? "Arrêtée, incomplète" : $"{r.Copied} fichier(s) vérifiés, {Size(r.Bytes)}, {r.Errors.Count} non copié(s)");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Banner.Set(BannerKind.Danger, "Sauvegarde impossible", ex.Message);
            }
            finally { SetBusy(false); _open.Visible = _last != null; Status.Text = ""; }
        }

        internal BackupResult LastResult => _last;

        /// <summary>Test : ne garder que le plus petit dossier. Retourne son chemin.</summary>
        internal string KeepSmallest()
        {
            var keep = _sources.Where(Usable).OrderBy(s => s.Bytes).FirstOrDefault();
            _unchecked.Clear();
            foreach (var s in _sources.Where(s => s != keep)) _unchecked.Add(s.Path);
            ShowSources();
            return keep?.Path;
        }

        internal void LoadDemo()
        {
            _loading = 1;
            _drive = new DriveEntry { Root = @"F:\", Name = "MES FICHIERS", Kind = "Disque dur", Total = 254_000_000_000, Free = 61_000_000_000 };
            BackupSource S(string u, string l, string f, long b, int n) => new BackupSource { User = u, Label = l, Path = $@"C:\Users\{u}\{f}", Bytes = b, Files = n };
            _sources = new List<BackupSource> { S("Aissatou", "Bureau", "Desktop", 1_240_000_000, 86), S("Aissatou", "Documents", "Documents", 3_810_000_000, 1204), S("Aissatou", "Images", "Pictures", 18_400_000_000, 5231), S("Aissatou", "Téléchargements", "Downloads", 6_100_000_000, 312) };
            _unchecked.Add(@"C:\Users\Aissatou\Downloads");
            ShowSources();
        }
    }
}
