using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;
using MareyaUSBFix.Core.Recovery;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Récupération » : retrouve les fichiers supprimés d'une clé ou d'un disque.</summary>
    public sealed class RecoveryPage : ToolPage
    {
        internal const string RecoveryIcon = "\uE777";
        private const int MaxShown = 20000;

        private readonly ModernButton _quick = new ModernButton("Rechercher", ButtonKind.Primary, Theme.Icons.Search);
        private readonly ModernButton _deep = new ModernButton("Recherche approfondie", ButtonKind.Secondary, Theme.Icons.Drive);
        private readonly ModernButton _save = new ModernButton("Récupérer la sélection", ButtonKind.Primary, RecoveryIcon);
        private readonly ComboBox _kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body, Width = 150 };
        private readonly TextBox _filter = new TextBox { Font = Theme.Body, Width = 190 };
        private readonly CheckBox _all = new CheckBox { Text = "Tout cocher", AutoSize = true, Font = Theme.Body, BackColor = Color.White };

        private DriveEntry _drive;
        private List<Entry> _files = new List<Entry>();

        private sealed class Entry { public RecoverableFile File; public bool Checked; }

        public RecoveryPage()
        {
            Actions.Controls.AddRange(new Control[] { _quick, _deep, _save, Stop });
            Content.Title = "Fichiers retrouvés";
            List.EmptyText = "Les fichiers supprimés retrouvés s'afficheront ici.";
            _kind.Items.AddRange(new object[] { "Tous les types", "Photos", "Documents", "Vidéos", "Musique", "Archives", "Programmes", "Autres" });
            _kind.SelectedIndex = 0;

            var tools = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Size = new Size(0, 0), WrapContents = false, BackColor = Color.White, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _all.Margin = new Padding(0, 5, 14, 0);
            tools.Controls.AddRange(new Control[] { _all, _kind, new Label { Text = "Nom :", AutoSize = true, Font = Theme.Body, BackColor = Color.White, Margin = new Padding(12, 6, 4, 0) }, _filter });
            Content.Controls.Add(tools);
            tools.BringToFront();
            void Place() => tools.Location = new Point(Content.Width - tools.Width - 16, 9);
            Content.Resize += (s, e) => Place();
            tools.SizeChanged += (s, e) => Place();

            _quick.Click += async (s, e) => await ScanAsync(false);
            _deep.Click += async (s, e) => await ScanAsync(true);
            _save.Click += async (s, e) => await SaveAsync();
            _kind.SelectedIndexChanged += (s, e) => ShowFiles();
            _filter.TextChanged += (s, e) => ShowFiles();
            _all.Click += (s, e) => { foreach (var f in Visible()) f.Checked = _all.Checked; ShowFiles(); };
            List.RowChecked += r => { if (r.Tag is Entry f) f.Checked = r.Checked; UpdateButtons(); };
            Reset();
        }

        public void SetDrive(DriveEntry drive)
        {
            if (Busy) return;
            bool same = string.Equals(drive?.Root, _drive?.Root, StringComparison.OrdinalIgnoreCase);
            _drive = drive;
            if (!same) Reset(); else UpdateButtons();
        }

        private void Reset()
        {
            _files = new List<Entry>();
            Status.Text = "";
            ShowFiles();
            if (_drive == null) Banner.Set(BannerKind.Info, "Choisissez la clé ou le disque où étaient les fichiers", "Le disque est seulement lu : rien n'y est écrit.");
            else if (_drive.Unreadable) Banner.Set(BannerKind.Warning, $"{_drive.Letter} : Windows ne peut plus lire ce disque", _drive.Name.StartsWith("Verrouillé")
                ? "Il est protégé par BitLocker : déverrouillez-le d'abord dans l'Explorateur avec son mot de passe."
                : "Ne le formatez pas. « Rechercher » relève tous ses fichiers ; sinon, la « Recherche approfondie » les reconnaît à leur contenu.");
            else if (_drive.IsSystem) Banner.Set(BannerKind.Warning, $"Rechercher sur {_drive.Letter} (disque de Windows)",
                "Windows y écrit sans cesse : les chances baissent chaque minute. L'idéal : éteindre le PC et brancher son disque sur un autre.");
            else Banner.Set(BannerKind.Info, $"Rechercher les fichiers supprimés de {_drive.Letter} « {_drive.Name} »",
                "N'enregistrez plus rien sur ce disque : chaque nouveau fichier peut écraser ceux que vous cherchez.");
        }

        private IEnumerable<Entry> Visible()
        {
            string text = _filter.Text.Trim();
            int kind = _kind.SelectedIndex;
            return _files.Where(f => (kind <= 0 || (int)FileKinds.Of(f.File.Extension) == kind - 1)
                                     && (text.Length == 0 || f.File.FullPath.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0));
        }

        private void ShowFiles()
        {
            var shown = Visible().ToList();
            List.SetRows(shown.Take(MaxShown).Select(f => new CheckRow
            {
                Tag = f, Checked = f.Checked, Title = f.File.Name, Subtitle = f.File.Folder.Length == 0 ? "Racine du disque" : f.File.Folder,
                Right = Size(f.File.Size) + (f.File.Modified.HasValue ? "\n" + f.File.Modified.Value.ToString("dd/MM/yyyy") : ""),
                Pill = f.File.State == RecoveryState.Partial ? "Abîmé" : f.File.Guessed ? "Probable" : "Bon",
                PillFore = f.File.State == RecoveryState.Partial ? Theme.Warning : f.File.Guessed ? Theme.PrimaryDark : Theme.Success,
                PillBack = f.File.State == RecoveryState.Partial ? Theme.WarningBack : f.File.Guessed ? Theme.PrimaryLight : Theme.SuccessBack
            }));
            _all.Checked = shown.Count > 0 && shown.All(f => f.Checked);
            if (_files.Count > 0 && !Busy)
                Status.Text = $"{Plural(shown.Count, "fichier affiché")}" +
                              (shown.Count > MaxShown ? $" (les {MaxShown:N0} premiers dans la liste ; « Tout cocher » les prend tous)" : "") + ".";
            UpdateButtons();
        }

        protected override void UpdateButtons()
        {
            _quick.Enabled = _deep.Enabled = !Busy && _drive != null;
            var chosen = _files.Where(f => f.Checked).ToList();
            _save.Enabled = !Busy && chosen.Count > 0;
            _save.Visible = _files.Count > 0;
            _save.Text = chosen.Count > 0 ? $"Récupérer ({chosen.Count:N0} · {Size(chosen.Sum(f => f.File.Size))})" : "Récupérer la sélection";
            _all.Enabled = _kind.Enabled = _filter.Enabled = !Busy && _files.Count > 0;
        }

        internal async Task ScanAsync(bool deep)
        {
            var d = _drive;
            if (d == null || Busy) return;
            _files = new List<Entry>(); ShowFiles();
            SetBusy(true);
            Banner.Set(BannerKind.Info, $"Recherche {(deep ? "approfondie " : "")}sur {d.Letter}…",
                deep ? "Tout l'espace libre est lu : comptez 10 à 30 minutes pour 100 Go. Ne débranchez pas le disque." : "Lecture de la table des fichiers.");
            var progress = new Progress<RecoveryProgress>(p =>
            {
                Progress.Value = p.Total > 0 ? (int)(p.Done * 1000 / p.Total) : -1;
                Status.Text = $"{p.Phase}{(p.Total > 0 ? $" : {p.Done * 100 / p.Total} %" : "")} · {Plural(p.Found, "fichier")}";
            });
            string note = null;
            try
            {
                var token = Cancel.Token;
                var r = await Task.Run(() =>
                {
                    using (var v = new RawVolume(d.Root))
                    {
                        var s = FileRecovery.Scan(v, deep, progress, token, everything: d.Unreadable);
                        if (v.BadReads > 0) note = $"{v.BadReads} zone(s) illisible(s) : ce disque s'abîme, récupérez l'essentiel en premier.";
                        return s;
                    }
                });
                _files = r.Files.OrderBy(f => f.State).ThenBy(f => f.FullPath, StringComparer.CurrentCultureIgnoreCase).Select(f => new Entry { File = f }).ToList();
                string lost = r.LostCount > 0 ? $"{Plural(r.LostCount, "autre")} déjà écrasé{(r.LostCount > 1 ? "s" : "")}. " : "";
                if (r.FileSystem == null && !deep)
                    Banner.Set(BannerKind.Warning, "Le système de fichiers est illisible", "Lancez la « Recherche approfondie » : elle reconnaît les fichiers à leur contenu.");
                else if (_files.Count == 0)
                    Banner.Set(BannerKind.Warning, "Aucun fichier supprimé retrouvé", lost + (deep ? "Sur un SSD, Windows efface réellement les fichiers supprimés en quelques minutes." : "Essayez la « Recherche approfondie »."));
                else
                    Banner.Set(note == null ? BannerKind.Success : BannerKind.Warning, $"{Plural(_files.Count, "fichier retrouvé")}{(r.Cancelled ? " (recherche arrêtée)" : "")}",
                        note ?? lost + "Cochez ceux que vous voulez, puis « Récupérer » vers un autre disque.");
                WorkshopLog.Add("Récupération", $"{d.Kind} {d.Letter} « {d.Name} »", $"{_files.Count} fichier(s) retrouvé(s)");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                Banner.Set(BannerKind.Danger, "Recherche impossible", ex.Message);
            }
            finally { SetBusy(false); ShowFiles(); }
        }

        private async Task SaveAsync()
        {
            var d = _drive;
            if (d == null || Busy || !_files.Any(f => f.Checked)) return;
            string folder;
            using (var dlg = new FolderBrowserDialog { Description = $"Où enregistrer les fichiers ? Choisissez un AUTRE disque que {d.Letter}, sinon vous écraseriez les fichiers à récupérer.", ShowNewFolderButton = true })
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                folder = dlg.SelectedPath;
            }
            if (string.Equals(Path.GetPathRoot(folder), d.Root, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(FindForm(), $"Choisissez un autre disque que {d.Letter} : enregistrer sur le même disque détruirait les fichiers à récupérer.", "Récupération", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (await SaveToAsync(folder)) System.Diagnostics.Process.Start("explorer.exe", "\"" + _savedTo + "\"");
        }

        private string _savedTo;

        /// <summary>Enregistre les fichiers cochés dans un sous-dossier daté de « folder ». Vrai si des fichiers ont été enregistrés.</summary>
        internal async Task<bool> SaveToAsync(string folder)
        {
            var d = _drive;
            var chosen = _files.Where(f => f.Checked).Select(f => f.File).ToList();
            long needed = chosen.Sum(f => f.Size);
            try
            {
                long free = new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace;
                if (free < needed)
                {
                    MessageBox.Show(FindForm(), $"Pas assez de place : il faut {Size(needed)}, il reste {Size(free)}.", "Récupération", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch (ArgumentException) { /* dossier réseau : place inconnue */ }

            _savedTo = folder = Path.Combine(folder, $"Récupération Mareya {DateTime.Now:yyyy-MM-dd HH-mm-ss}");
            SetBusy(true);
            Banner.Set(BannerKind.Info, "Récupération en cours…", "Ne débranchez aucun des deux disques.");
            var progress = new Progress<RecoveryProgress>(p =>
            {
                Progress.Value = (int)(p.Done * 1000 / Math.Max(1, p.Total));
                Status.Text = $"{Size(p.Done)} sur {Size(p.Total)} · {Plural(p.Found, "fichier")}";
            });
            try
            {
                var token = Cancel.Token;
                var log = new List<string>();
                var r = await Task.Run(() =>
                {
                    using (var v = new RawVolume(d.Root))
                    {
                        var x = FileRecovery.Save(v, chosen, folder, progress, token, log.Add, folder.StartsWith(@"\\") ? "" : @"\\?\");
                        File.WriteAllLines(Path.Combine(folder, "Rapport de récupération.txt"), log);
                        return x;
                    }
                });
                string detail = string.Join(" ", new[]
                {
                    r.Doubtful > 0 ? $"{r.Doubtful} douteux (contenu sans doute écrasé)." : null, r.Empty > 0 ? $"{r.Empty} vides, déjà effacés par le disque." : null,
                    r.Failed > 0 ? $"{r.Failed} non enregistrés." : null, "Ouvrez-en quelques-uns pour vérifier avant de réutiliser le disque."
                }.Where(x => x != null));
                Banner.Set(r.Cancelled || r.Failed > 0 || r.Saved == 0 ? BannerKind.Warning : BannerKind.Success, $"{Plural(r.Saved, "fichier récupéré")}{(r.Cancelled ? " (arrêté)" : "")}", detail);
                WorkshopLog.Add("Récupération", $"{d.Kind} {d.Letter} « {d.Name} »", $"{r.Saved} fichier(s) récupéré(s), {Size(r.Bytes)}");
                return r.Saved + r.Doubtful > 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
            {
                Banner.Set(BannerKind.Danger, "Récupération interrompue", ex.Message);
                return false;
            }
            finally { SetBusy(false); ShowFiles(); }
        }

        internal int FoundCount => _files.Count;
        internal void CheckAll() { foreach (var f in _files) f.Checked = true; ShowFiles(); }

        internal void LoadDemo()
        {
            Entry E(string folder, string name, long size, RecoveryState s, bool on, bool guess = false) =>
                new Entry { Checked = on, File = new RecoverableFile { Folder = folder, Name = name, Size = size, State = s, Guessed = guess, Modified = new DateTime(2026, 12, 12) } };
            _files = new List<Entry>
            {
                E(@"Photos\Mariage Fatou", "IMG_2041.jpg", 4_812_000, RecoveryState.Good, true), E(@"Photos\Mariage Fatou", "IMG_2042.jpg", 5_130_000, RecoveryState.Good, true),
                E("Documents", "Contrat de bail.docx", 96_000, RecoveryState.Good, true), E("Documents", "Comptabilité 2026.xlsx", 412_000, RecoveryState.Good, false, guess: true),
                E(@"Photos\Mariage Fatou", "VID_0007.mp4", 386_000_000, RecoveryState.Partial, false),
            };
            Banner.Set(BannerKind.Success, "5 fichiers retrouvés", "12 autres déjà écrasés. Cochez ceux que vous voulez, puis « Récupérer » vers un autre disque.");
            ShowFiles();
        }
    }
}
