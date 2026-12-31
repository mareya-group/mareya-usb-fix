using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>
    /// Fenêtre principale : menu latéral (Réparation, Diagnostic, Quarantaine, À propos),
    /// choix du lecteur en tuiles commun à toutes les pages, et la page active.
    /// </summary>
    public sealed class MainForm : Form
    {
        private readonly RepairPage _repair = new RepairPage();
        private readonly DiagnosticPanel _diagnostic = new DiagnosticPanel();
        private readonly RecoveryPage _recovery = new RecoveryPage();
        private readonly BackupPage _backup = new BackupPage();
        private readonly CleanupPage _cleanup = new CleanupPage();
        private readonly WipePage _wipe = new WipePage();
        private readonly RegistryPage _registry = new RegistryPage();
        private readonly ModernButton _update = new ModernButton("Mise à jour", ButtonKind.Primary, Theme.Icons.Refresh) { Visible = false };
        private readonly BatteryPage _battery = new BatteryPage();
        private readonly PcPage _pc = new PcPage();
        private readonly QuarantinePage _quarantine = new QuarantinePage();
        private readonly AboutPage _about = new AboutPage();
        private readonly List<NavItem> _nav = new List<NavItem>();
        private readonly Panel _host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        private readonly Label _pageTitle = new Label { AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Location = new Point(0, 0), BackColor = Theme.Background };
        private readonly Label _pageSubtitle = new Label { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, Location = new Point(2, 40), BackColor = Theme.Background };
        private readonly Panel _driveStrip = new Panel { Dock = DockStyle.Top, Height = 108, BackColor = Theme.Background, Padding = new Padding(0, 4, 0, 16) };
        private readonly FlowLayoutPanel _tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, BackColor = Theme.Background };
        private readonly ModernButton _refresh = new ModernButton("Actualiser", ButtonKind.Ghost, Theme.Icons.Refresh);
        private readonly ToggleSwitch _autoProtect = new ToggleSwitch("Protection automatique") { TextColor = Color.White, Font = Theme.Bold };
        private readonly bool _demo;
        private DriveEntry _selected;
        private ReleaseInfo _release;
        private DeviceWatcher _watcher;
        private int _page = -1;

        // Ordre du menu : les numéros suivent le tableau Pages
        private const int RepairIndex = 0, RecoveryIndex = 1, BackupIndex = 2, DiagnosticIndex = 3, WipeIndex = 4, CleanupIndex = 5,
                          BatteryIndex = 6, PcIndex = 7, RegistryIndex = 8, QuarantineIndex = 9, AboutIndex = 10;

        private static readonly (string title, string subtitle, string icon)[] Pages =
        {
            ("Réparation", "Supprime le virus « raccourci » et récupère vos fichiers cachés.", Theme.Icons.Shield),
            ("Récupération", "Retrouve les fichiers supprimés d'une clé ou d'un disque, même formaté.", RecoveryPage.RecoveryIcon),
            ("Sauvegarde", "Copie les documents, photos et le bureau du client avant une intervention.", BackupPage.BackupIcon),
            ("Diagnostic", "Santé du disque et test d'authenticité (fausses clés, vitesse réelle).", Theme.Icons.Health),
            ("Effacement", "Efface définitivement une clé ou un disque, avec un certificat pour le client.", WipePage.WipeIcon),
            ("Nettoyage", "Libère de la place et allège le démarrage de ce PC.", CleanupPage.CleanupIcon),
            ("Batterie", "Santé de la batterie d'un ordinateur portable : usure, capacité réelle, cycles.", "\uE83F"),
            ("Fiche PC", "Configuration complète de l'ordinateur, à envoyer ou imprimer pour la vente.", PcPage.PcIcon),
            ("Registre", "Historique de toutes les interventions de l'atelier.", RegistryPage.RegistryIcon),
            ("Quarantaine", "Ce que le logiciel a retiré : tout peut être remis à sa place.", Theme.Icons.Box),
            ("À propos", "Mareya USB Fix, logiciel gratuit de Mareya Group.", Theme.Icons.Info),
        };

        public MainForm() : this(demo: false) { }

        internal MainForm(bool demo)
        {
            _demo = demo;
            Text = "Mareya USB Fix";
            Icon = Theme.AppIcon;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 700);
            Size = new Size(1200, 800);
            // petit écran (1366 × 768, fréquent) : la fenêtre ne tient pas, on l'ouvre en plein écran
            var area = Screen.PrimaryScreen.WorkingArea;
            if (!demo && (area.Width < 1300 || area.Height < 860)) WindowState = FormWindowState.Maximized;
            BackColor = Theme.Background;

            BuildLayout();
            _repair.BusyChanged += OnBusyChanged;
            _diagnostic.BusyChanged += OnBusyChanged;
            _about.UpdateFound += r => { OfferUpdate(r); _ = UpdateAsync(); };
            _pc.OpenBattery += () => ShowPage(BatteryIndex);
            _wipe.BusyChanged += OnBusyChanged;
            _recovery.BusyChanged += OnBusyChanged;
            _backup.BusyChanged += OnBusyChanged;
            _cleanup.BusyChanged += OnBusyChanged;

            if (demo) LoadDemo();
            else
            {
                _tiles.Controls.Add(new Label { Text = "Recherche des disques…", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, Margin = new Padding(4, 30, 0, 0) });
                Load += (s, e) => _ = LoadDrivesAsync();
                _autoProtect.SetSilently(SafeIsAutoEnabled());
                _autoProtect.CheckedChanged += (s, e) => ToggleAutoProtection();
                Load += (s, e) =>
                {
                    _watcher = new DeviceWatcher(this);
                    _watcher.DrivesChanged += () => BeginInvoke(new Action(() => _ = LoadDrivesAsync()));
                    _watcher.DriveArrived += root =>
                    {
                        // pendant un travail, la nouvelle clé s'ajoute à la fin, sans prendre la place du disque en cours
                        if (!AnyBusy) _arrived = root;
                        _ = LoadDrivesAsync();
                    };
                };
                FormClosed += (s, e) => _watcher?.Dispose();
                // Nouvelle version publiée ? (en silence, sans bloquer)
                Shown += async (s, e) =>
                {
                    // la protection installée suit la version lancée (sinon une vieille copie continue de tourner)
                    try { await System.Threading.Tasks.Task.Run(() => AutoProtection.RefreshIfOutdated()); }
                    catch { /* réessayé au prochain lancement */ }
                    await System.Threading.Tasks.Task.Run(() => Updater.RemoveOldVersion());
                    _release = await UpdateCheck.LatestAsync();
                    if (_release != null && UpdateCheck.IsNewer(_release.Version, Theme.Version) && !IsDisposed) OfferUpdate(_release);
                };
            }
            ShowPage(0);
            if (demo) return;
            // un test de batterie a éteint le PC : montrer son résultat dès la réouverture
            var cut = BatteryTest.TakeInterrupted();
            if (cut != null)
                Shown += async (s, e) =>
                {
                    ShowPage(BatteryIndex);
                    while (_battery.Busy && !IsDisposed) await System.Threading.Tasks.Task.Delay(200);
                    if (!IsDisposed) _battery.ShowTest(cut);
                };
        }

        // ---------- Mise en page ----------

        private void BuildLayout()
        {
            // Menu latéral
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 236, BackColor = Theme.Navy };
            var brand = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = Theme.Navy };
            var logo = new PictureBox { Size = new Size(40, 40), Location = new Point(22, 22), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Navy };
            try { logo.Image = new Icon(Theme.AppIcon, 64, 64).ToBitmap(); } catch { }
            brand.Controls.Add(logo);
            brand.Controls.Add(new Label { Text = "Mareya", Font = Theme.Heading, ForeColor = Color.White, AutoSize = true, Location = new Point(72, 20), BackColor = Theme.Navy });
            brand.Controls.Add(new Label { Text = "USB Fix  ·  v" + Theme.Version, Font = Theme.Small, ForeColor = Color.FromArgb(0x9F, 0xB3, 0xD6), AutoSize = true, Location = new Point(73, 44), BackColor = Theme.Navy });

            var navFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Navy, Padding = new Padding(0, 2, 0, 0) };
            for (int i = 0; i < Pages.Length; i++)
            {
                int index = i;
                var item = new NavItem(Pages[i].title, Pages[i].icon) { Dock = DockStyle.None, Width = 236, Height = 38, Margin = new Padding(0, 0, 0, 1) };
                item.Click += (s, e) => ShowPage(index);
                _nav.Add(item);
                navFlow.Controls.Add(item);
            }

            var protect = new Panel { Dock = DockStyle.Bottom, Height = 80, BackColor = Theme.Navy, Padding = new Padding(20, 0, 16, 8) };
            _autoProtect.Location = new Point(18, 6);
            _autoProtect.Width = 216;
            protect.Controls.Add(_autoProtect);
            protect.Controls.Add(new Label
            {
                Text = "Nettoie automatiquement chaque clé dès qu'elle est branchée.",
                Font = Theme.Small, ForeColor = Color.FromArgb(0x9F, 0xB3, 0xD6), BackColor = Theme.Navy,
                Location = new Point(20, 38), Size = new Size(204, 38)
            });

            // Signature, tout en bas du menu
            var sign = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Theme.Navy };
            sign.Paint += (s2, e2) => { using (var p = new Pen(Theme.NavyLight)) e2.Graphics.DrawLine(p, 20, 0, sign.Width - 20, 0); };
            sign.Controls.Add(new Label { Text = "Conçu par Mareya Group", Font = Theme.Bold, ForeColor = Color.White, BackColor = Theme.Navy, AutoSize = true, Location = new Point(20, 10) });
            sign.Controls.Add(new Label { Text = "Sonfonia T7, Conakry · 624 43 30 89", Font = Theme.Small, ForeColor = Color.FromArgb(0x9F, 0xB3, 0xD6), BackColor = Theme.Navy, AutoSize = true, Location = new Point(20, 32) });

            sidebar.Controls.Add(navFlow);
            sidebar.Controls.Add(protect);
            sidebar.Controls.Add(sign);
            sidebar.Controls.Add(brand);

            // Contenu
            var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(30, 24, 30, 24) };
            var header = new Panel { Dock = DockStyle.Top, Height = 76, BackColor = Theme.Background };
            header.Controls.Add(_pageTitle);
            header.Controls.Add(_pageSubtitle);

            // « Actualiser » en haut à droite de l'en-tête : toute la largeur reste aux tuiles
            _refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _refresh.Click += (s, e) => RefreshCurrentPage();
            header.Controls.Add(_refresh);
            header.Controls.Add(_update);
            header.Resize += (s, e) =>
            {
                _refresh.Location = new Point(header.Width - _refresh.Width, 0);
                _update.Location = new Point(_refresh.Left - _update.Width - 10, 0);
            };
            _update.Click += async (s, e) => await UpdateAsync();
            _driveStrip.Controls.Add(_tiles);
            _driveStrip.Resize += (s, e) => LayoutTiles();

            content.Controls.Add(_host);
            content.Controls.Add(_driveStrip);
            content.Controls.Add(header);

            Controls.Add(content);
            Controls.Add(sidebar);
        }

        public void ShowPage(int index)
        {
            if (index == _page) return;
            _page = index;
            for (int i = 0; i < _nav.Count; i++) _nav[i].Selected = i == index;
            _pageTitle.Text = Pages[index].title;
            _pageSubtitle.Text = Pages[index].subtitle;
            _driveStrip.Visible = index <= WipeIndex || index == QuarantineIndex;
            _refresh.Visible = index != AboutIndex; // rien à actualiser sur « À propos »

            Control[] pages = { _repair, _recovery, _backup, _diagnostic, _wipe, _cleanup, _battery, _pc, _registry, _quarantine, _about };
            Control page = pages[index];
            _host.SuspendLayout();
            _host.Controls.Clear();
            _host.Controls.Add(page);
            _host.ResumeLayout();
            if (_demo) return;
            if (index == QuarantineIndex) _quarantine.SetDrive(_selected);
            if (index == RegistryIndex) _registry.Reload();
            if (index == PcIndex && !_pc.Busy) _ = _pc.AnalyseAsync();
            if (index == BatteryIndex && !_battery.Busy) _ = _battery.AnalyseAsync();
            if (index == BackupIndex) _ = _backup.ReloadAsync();
            if (index == CleanupIndex) _ = _cleanup.ReloadAsync();
        }

        // ---------- Lecteurs (tuiles) ----------

        /// <summary>« Actualiser » : agit sur la page affichée et le montre (sinon on croit que rien ne s'est passé).</summary>
        private async void RefreshCurrentPage()
        {
            string done;
            switch (_page)
            {
                case BatteryIndex: if (_battery.Busy) return; _ = _battery.AnalyseAsync(); done = "Analyse de la batterie relancée."; break;
                case PcIndex: if (_pc.Busy) return; _ = _pc.AnalyseAsync(); done = "Analyse du PC relancée."; break;
                case RegistryIndex: _registry.Reload(); done = "Registre rechargé."; break;
                case CleanupIndex: if (_cleanup.Busy) return; _ = _cleanup.ReloadAsync(); done = "Analyse relancée."; break;
                default:
                    if (AnyBusy) return;
                    await LoadDrivesAsync();
                    int n = _tiles.Controls.OfType<DriveTile>().Count();
                    if (_page == QuarantineIndex) _quarantine.Reload();
                    if (_page == BackupIndex) _ = _backup.ReloadAsync();
                    done = n == 0 ? "Aucun disque détecté." : $"Liste actualisée : {n} disque{(n > 1 ? "s" : "")} détecté{(n > 1 ? "s" : "")}.";
                    if (_page == DiagnosticIndex && _diagnostic.RefreshHealth()) done += " Santé vérifiée à nouveau.";
                    break;
            }
            FlashSubtitle("✓ " + done);
        }

        private Timer _flashTimer;
        private void FlashSubtitle(string text)
        {
            int page = _page;
            _pageSubtitle.Text = text;
            _pageSubtitle.ForeColor = Theme.Success;
            _flashTimer?.Dispose();
            _flashTimer = new Timer { Interval = 3000 };
            _flashTimer.Tick += (s, e) =>
            {
                _flashTimer.Stop();
                _pageSubtitle.ForeColor = Theme.Muted;
                if (_page == page) _pageSubtitle.Text = Pages[page].subtitle;
            };
            _flashTimer.Start();
        }

        private int _drivesRun;
        private bool _drivesChanged;   // un disque a été branché ou retiré pendant un travail
        private string _arrived;       // clé qui vient d'être branchée : à sélectionner dès qu'elle est lue

        /// <summary>
        /// Lit la liste des disques sans figer la fenêtre : un disque en panne peut mettre des dizaines de
        /// secondes à répondre. Les autres s'affichent sans l'attendre.
        /// </summary>
        private async System.Threading.Tasks.Task LoadDrivesAsync()
        {
            if (AnyBusy) { _drivesChanged = true; return; }
            int run = ++_drivesRun;
            var reads = DriveInfo.GetDrives().Select(d => System.Threading.Tasks.Task.Run(() => ReadDrive(d))).ToArray();
            var all = System.Threading.Tasks.Task.WhenAll(reads);
            if (await System.Threading.Tasks.Task.WhenAny(all, System.Threading.Tasks.Task.Delay(5000)) != all)
            {
                if (run != _drivesRun || IsDisposed) return;
                if (AnyBusy) { _drivesChanged = true; return; }
                ShowTiles(reads.Where(r => r.IsCompleted && r.Result != null).Select(r => r.Result));
                await all;
            }
            if (run != _drivesRun || IsDisposed) return;
            if (AnyBusy) { _drivesChanged = true; return; }
            ShowTiles(all.Result.Where(d => d != null));
        }

        /// <summary>null si le lecteur n'est pas utilisable (vide, CD, réseau, illisible).</summary>
        internal static DriveEntry ReadDrive(DriveInfo d)
        {
            try
            {
                if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) return null;
                if (!d.IsReady) return ReadUnreadable(d);
                bool sys = DriveScanner.IsSystemDrive(d.RootDirectory.FullName);
                bool removable = d.DriveType == DriveType.Removable;
                string kind = sys ? "Disque de Windows"
                            : DiskHealth.DescribeKind(d.RootDirectory.FullName, removable)
                              ?? (removable ? "Clé USB / carte mémoire" : "Disque dur");
                return new DriveEntry
                {
                    Root = d.RootDirectory.FullName,
                    Name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (sys ? "Windows" : "Sans nom") : d.VolumeLabel,
                    Kind = kind,
                    Total = d.TotalSize, Free = d.AvailableFreeSpace,
                    // carte SD ou clé déclarée « fixe » par Windows : traitée comme un support amovible
                    IsRemovable = removable || kind.StartsWith("Carte") || kind == "Clé USB", IsSystem = sys
                };
            }
            catch { return null; /* lecteur indisponible */ }
        }

        /// <summary>Disque présent mais illisible pour Windows ; null pour un lecteur de cartes vide.</summary>
        internal static DriveEntry ReadUnreadable(DriveInfo d)
        {
            string root = d.RootDirectory.FullName;
            bool locked; long size;
            try
            {
                using (var v = new Core.Recovery.RawVolume(root))
                {
                    var head = new byte[512];
                    v.Read(0, head, 0, head.Length);
                    locked = System.Text.Encoding.ASCII.GetString(head, 3, 8) == "-FVE-FS-";
                    size = v.Length;
                }
            }
            catch (IOException) { return null; }
            bool removable = d.DriveType == DriveType.Removable;
            return new DriveEntry { Root = root, Name = locked ? "Verrouillé (BitLocker)" : "Illisible", Kind = DiskHealth.DescribeKind(root, removable) ?? (removable ? "Clé USB / carte mémoire" : "Disque dur"),
                Total = size, Free = 0, IsRemovable = removable, Unreadable = true };
        }

        private void ShowTiles(IEnumerable<DriveEntry> found)
        {
            // clés USB d'abord, puis disques, le disque de Windows en dernier
            var drives = found.OrderBy(d => d.IsSystem).ThenBy(d => !d.IsRemovable).ThenBy(d => d.Root).ToList();
            string previous = _selected?.Root;
            _tiles.SuspendLayout();
            _tiles.Controls.Clear();
            foreach (var d in drives)
            {
                var tile = new DriveTile(d);
                tile.Click += (s, e) => { if (!AnyBusy) SelectDrive(d.Root); };
                _tiles.Controls.Add(tile);
            }
            if (drives.Count == 0)
                _tiles.Controls.Add(new Label { Text = "Aucun disque détecté : branchez une clé USB.", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, Margin = new Padding(4, 30, 0, 0) });
            _tiles.ResumeLayout();
            LayoutTiles();

            var arrived = drives.FirstOrDefault(d => string.Equals(d.Root, _arrived, StringComparison.OrdinalIgnoreCase));
            if (arrived != null) _arrived = null;
            var keep = arrived ?? drives.FirstOrDefault(d => string.Equals(d.Root, previous, StringComparison.OrdinalIgnoreCase))
                       ?? drives.FirstOrDefault(d => d.IsRemovable) ?? drives.FirstOrDefault(d => !d.IsSystem) ?? drives.FirstOrDefault();
            SelectDrive(keep?.Root, force: true);
            if (arrived != null && _page == RepairIndex && !arrived.Unreadable) _ = _repair.ScanAsync();
        }

        private void SelectDrive(string root, bool force = false)
        {
            var tiles = _tiles.Controls.OfType<DriveTile>().ToList();
            var tile = tiles.FirstOrDefault(t => string.Equals(t.Drive.Root, root, StringComparison.OrdinalIgnoreCase));
            foreach (var t in tiles) t.Selected = t == tile;
            var entry = tile?.Drive;
            if (!force && entry != null && _selected != null && string.Equals(entry.Root, _selected.Root, StringComparison.OrdinalIgnoreCase)) return;
            _selected = entry;
            _repair.SetDrive(entry);
            _diagnostic.SetDrive(entry);
            _wipe.SetDrive(entry);
            _recovery.SetDrive(entry);
            _backup.SetDrive(entry);
            if (_page == QuarantineIndex || force) _quarantine.SetDrive(entry);
        }

        /// <summary>Les tuiles se partagent la largeur disponible ; défilement seulement s'il y a beaucoup de disques.</summary>
        private void LayoutTiles()
        {
            var tiles = _tiles.Controls.OfType<DriveTile>().ToList();
            if (tiles.Count == 0) { _driveStrip.Height = 108; return; }
            int available = _driveStrip.ClientSize.Width - 4;
            int width = Math.Max(176, Math.Min(300, (available - 12 * tiles.Count) / tiles.Count));
            bool overflow = (width + 12) * tiles.Count > available;
            foreach (var t in tiles) t.Width = width;
            _driveStrip.Height = overflow ? 126 : 108;
        }

        private bool AnyBusy => _repair.Busy || _diagnostic.Busy || _wipe.Busy || _recovery.Busy || _backup.Busy;

        private void OnBusyChanged()
        {
            bool busy = AnyBusy;
            if (!_demo) KeepAwake(busy);
            if (!busy && _closing) { BeginInvoke(new Action(Close)); return; }
            if (!busy && _drivesChanged) { _drivesChanged = false; BeginInvoke(new Action(() => _ = LoadDrivesAsync())); }
            _refresh.Enabled = !busy;
            foreach (var t in _tiles.Controls.OfType<DriveTile>()) t.Enabled = !busy || t.Selected;
        }

        // ---------- Travaux longs : ni veille, ni fermeture par erreur ----------

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        /// <summary>Un test, une sauvegarde ou un effacement peut durer des heures : Windows ne doit pas s'endormir au milieu.</summary>
        private static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001u : 0x80000000u);

        private bool _closing;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_demo && AnyBusy && !_closing)
            {
                bool user = e.CloseReason == CloseReason.UserClosing;
                if (user && MessageBox.Show(this, "Un travail est en cours sur un disque.\n\nFermer maintenant l'arrête avant la fin. Fermer quand même ?", "Mareya USB Fix",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { e.Cancel = true; return; }
                _diagnostic.CancelWork(); _wipe.CancelWork(); _recovery.CancelWork(); _backup.CancelWork();
                // laisser le travail s'arrêter proprement (fichiers de test supprimés…) ; la fenêtre se ferme juste après
                if (user && AnyBusy) { _closing = true; e.Cancel = true; Text = "Mareya USB Fix — arrêt en cours…"; return; }
            }
            base.OnFormClosing(e);
        }

        // ---------- Mise à jour en un clic ----------

        private void OfferUpdate(ReleaseInfo release)
        {
            _release = release;
            _update.Text = "Installer la version " + release.Version;
            _update.Visible = true;
            _update.Location = new Point(_refresh.Left - _update.Width - 10, 0);
        }

        private async System.Threading.Tasks.Task UpdateAsync()
        {
            if (AnyBusy || _cleanup.Busy || _pc.Busy)
            {
                MessageBox.Show(this, "Un travail est en cours : attendez qu'il soit terminé avant de mettre à jour.", "Mise à jour", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_release == null || !_release.CanInstall) { OpenReleasePage(); return; }
            if (MessageBox.Show(this, $"Installer la version {_release.Version} ?\n\nLe logiciel se ferme puis se rouvre à jour, au même endroit.", "Mise à jour", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            string label = _update.Text, file = null;
            _update.Enabled = false;
            Enabled = false; // aucun travail ne doit démarrer pendant le remplacement
            try
            {
                var progress = new Progress<int>(p => _update.Text = $"Téléchargement {p} %");
                file = await System.Threading.Tasks.Task.Run(() => Updater.Download(_release, ((IProgress<int>)progress).Report));
                bool fromProtection = AutoProtection.IsEnabled && AutoProtection.IsInstalledCopy;
                string exe = Updater.Install(file, _release.Sha256, _release.Version);
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
                if (fromProtection) AutoProtection.StartTray(); // cette fenêtre appartenait à la protection : la relancer
                Application.Exit();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is System.Net.WebException || ex is System.ComponentModel.Win32Exception)
            {
                Enabled = true; _update.Enabled = true; _update.Text = label;
                if (MessageBox.Show(this, "La mise à jour n'a pas pu s'installer : " + ex.Message + "\n\nVotre version actuelle continue de fonctionner. Ouvrir la page de téléchargement ?", "Mise à jour", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    OpenReleasePage();
            }
            finally { try { if (file != null) File.Delete(file); } catch (IOException) { } }
        }

        private static void OpenReleasePage()
        {
            try { Process.Start(new ProcessStartInfo(AboutPage.ReleasesUrl) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { }
        }

        // ---------- Protection automatique ----------

        private void ToggleAutoProtection()
        {
            try
            {
                if (_autoProtect.Checked)
                {
                    AutoProtection.Enable();
                    AutoProtection.StartTray();
                    MessageBox.Show(this, "Protection automatique activée : Mareya USB Fix démarrera avec Windows et nettoiera chaque clé branchée.",
                        "Protection automatique", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    AutoProtection.Disable();
                }
            }
            catch (Exception ex)
            {
                _autoProtect.SetSilently(SafeIsAutoEnabled());
                MessageBox.Show(this, ex.Message, "Protection automatique", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool SafeIsAutoEnabled()
        {
            try { return AutoProtection.IsEnabled; } catch { return false; }
        }

        // ---------- Démonstration (captures d'écran) ----------

        private void LoadDemo()
        {
            ShowTiles(new List<DriveEntry>
            {
                new DriveEntry { Root = @"E:\", Name = "KINGSTON", Kind = "Clé USB / carte mémoire", Total = 15_500_000_000, Free = 9_100_000_000, IsRemovable = true },
                new DriveEntry { Root = @"F:\", Name = "MES FICHIERS", Kind = "Disque dur", Total = 254_000_000_000, Free = 61_000_000_000 },
                new DriveEntry { Root = @"C:\", Name = "Windows", Kind = "Disque de Windows", Total = 255_000_000_000, Free = 169_600_000_000, IsSystem = true },
            });
            _autoProtect.SetSilently(true);
            _repair.LoadDemo();
            _diagnostic.LoadDemo();
            _battery.LoadDemo();
            _pc.LoadDemo();
            _wipe.LoadDemo();
            _recovery.LoadDemo();
            _backup.LoadDemo();
            _cleanup.LoadDemo();
            _registry.LoadDemo();
            _quarantine.LoadDemo();
        }

        /// <summary>Capture d'écran de la fenêtre (mode démonstration, pour la documentation et les tests visuels).</summary>
        /// <summary>Essai de la vraie fenêtre avec de vraies données (tests automatiques). Retourne les problèmes rencontrés.</summary>
        internal static List<string> LiveTest(string drive, string folder, Action<string> log)
        {
            var problems = new List<string>();
            Application.ThreadException += (s, e) => { problems.Add("exception : " + e.Exception); };
            Directory.CreateDirectory(folder);
            using (var form = new MainForm(demo: false) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) })
            {
                async System.Threading.Tasks.Task Wait(System.Threading.Tasks.Task t, string what)
                {
                    var w = Stopwatch.StartNew();
                    if (await System.Threading.Tasks.Task.WhenAny(t, System.Threading.Tasks.Task.Delay(60000)) != t) problems.Add(what + " : pas terminé en 60 s");
                    else if (t.IsFaulted) problems.Add(what + " : " + t.Exception.InnerException);
                    double seconds = w.Elapsed.TotalSeconds;
                    await System.Threading.Tasks.Task.Delay(200); // laisser l'écran se dessiner
                    // vraie photo de l'écran : DrawToBitmap redessine la fenêtre et cache les défauts d'affichage
                    form.Activate();
                    var area = form.RectangleToScreen(form.ClientRectangle);
                    using (var bmp = new Bitmap(area.Width, area.Height))
                    {
                        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                        bmp.Save(Path.Combine(folder, "reel-" + what + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                        int dark = DarkEdges(form._host, form, bmp);
                        if (dark > 0) problems.Add($"{what} : {dark} pixels sombres au bord des cadres");
                    }
                    foreach (string hidden in Overlaps(form._host)) problems.Add(what + " : " + hidden);
                    log($"{what} : {seconds:0.0} s ; boutons : " + string.Join(", ", form._host.Controls.OfType<ToolPage>().Where(x => x.Visible).Select(x => x.VisibleButtons)));
                    if (seconds > 15) problems.Add(what + " : anormalement lent");
                }
                async System.Threading.Tasks.Task Scenario()
                {
                    await Wait(System.Threading.Tasks.Task.Delay(2500), "ouverture"); // laisse la liste des lecteurs se remplir
                    while (form._battery.Busy) await System.Threading.Tasks.Task.Delay(50);
                    await System.Threading.Tasks.Task.Delay(400);
                    log("bandeau batterie : " + form._battery.BannerTitle);
                    form.SelectDrive(drive, force: true);
                    if (!string.Equals(form._selected?.Root, drive, StringComparison.OrdinalIgnoreCase)) problems.Add("lecteur non proposé : " + drive);

                    form.ShowPage(RecoveryIndex);
                    await Wait(form._recovery.ScanAsync(false), "recuperation");
                    log($"{form._recovery.FoundCount} fichier(s) retrouvé(s)");
                    if (form._recovery.FoundCount == 0) problems.Add("aucun fichier retrouvé");
                    form._recovery.CheckAll();
                    var save = form._recovery.SaveToAsync(folder);
                    await Wait(save, "recuperation-copie");
                    if (!save.IsCompleted || save.IsFaulted || !save.Result) problems.Add("récupération non enregistrée");

                    form.ShowPage(BackupIndex);
                    await Wait(form._backup.ReloadAsync(), "sauvegarde");
                    log("dossier sauvegardé : " + form._backup.KeepSmallest());
                    await Wait(form._backup.RunAsync(), "sauvegarde-copie");
                    if (form._backup.LastResult?.Success != true) problems.Add("sauvegarde non réussie : " + string.Join(" / ", form._backup.LastResult?.Errors ?? new List<string> { "non lancée" }));

                    // registre ouvert dans Excel : rien ne doit se perdre
                    string registry = WorkshopLog.FilePath;
                    WorkshopLog.Add("Essai", "avant", "ok");
                    using (new FileStream(registry, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        WorkshopLog.Add("Essai", "pendant", "ok");
                        WorkshopLog.Add("Essai", "pendant", "ok"); // la même : ignorée
                        if (WorkshopLog.Read().Count(x => x.Device == "pendant") != 1) problems.Add("registre verrouillé : intervention perdue ou en double");
                    }
                    if (WorkshopLog.Read().Count(x => x.Device == "pendant") != 1 || !File.ReadAllText(registry).Contains("pendant")) problems.Add("registre : intervention en attente non rangée");

                    // clé branchée pendant un travail : le disque choisi ne change pas, la liste se met à jour après
                    var scanning = form._recovery.ScanAsync(true);
                    if (form._recovery.Busy)
                    {
                        await form.LoadDrivesAsync();
                        if (!form._drivesChanged || !string.Equals(form._selected?.Root, drive, StringComparison.OrdinalIgnoreCase)) problems.Add("liste des disques modifiée pendant un travail");
                    }
                    else problems.Add("recherche non lancée");
                    await Wait(scanning, "recuperation-approfondie");
                    if (form._drivesChanged) problems.Add("liste des disques non relue après le travail");
                    foreach (var (index, name) in new[] { (RepairIndex, "reparation"), (DiagnosticIndex, "diagnostic"), (WipeIndex, "effacement"), (BatteryIndex, "batterie"), (PcIndex, "fiche-pc"), (RegistryIndex, "registre"), (AboutIndex, "a-propos") })
                    {
                        form.ShowPage(index);
                        for (int k = 0; k < 300 && (form._pc.Busy || form._battery.Busy); k++) await System.Threading.Tasks.Task.Delay(100);
                        await Wait(System.Threading.Tasks.Task.Delay(300), name);
                    }
                    form.ShowPage(QuarantineIndex);
                    await Wait(System.Threading.Tasks.Task.Delay(300), "quarantaine");
                    form.ShowPage(CleanupIndex);
                    while (form._cleanup.Busy) await System.Threading.Tasks.Task.Delay(50);
                    await Wait(form._cleanup.ReloadAsync(), "nettoyage");
                    if (form._cleanup.RowCount != 5) problems.Add("nettoyage : liste incomplète");
                    await Wait(form._cleanup.ShowStartupAsync(), "demarrage");
                    if (form._cleanup.RowCount == 0) problems.Add("démarrage : liste vide");
                }
                form.Shown += async (s, e) =>
                {
                    try { await Scenario(); }
                    catch (Exception ex) { problems.Add("exception : " + ex); }
                    form.Close();
                };
                Application.Run(form); // vraie boucle de messages, comme à l'usage
            }
            // dossiers ajoutés à la main : jamais le disque de Windows entier, jamais deux dossiers mélangés
            string a = Path.Combine(folder, "un", "Compta"), b = Path.Combine(folder, "deux", "Compta");
            var one = Backup.Custom(a, new BackupSource[0]);
            if (Backup.Custom(b, new[] { one }).Label != "Compta (2)") problems.Add("sauvegarde : deux dossiers du même nom mélangés");
            foreach (string refused in new[] { @"C:\", Path.Combine(a, "2026"), @"\\serveur\partage" })
                try { Backup.Custom(refused, new[] { one }); problems.Add("sauvegarde : dossier accepté à tort : " + refused); }
                catch (ArgumentException) { /* refus attendu */ }
            if (WorkshopLog.IsProblem("Aucune erreur · 20 / 30 Mo/s") || !WorkshopLog.IsProblem("FAUX : capacité réelle ≈ 64 Go") || !WorkshopLog.IsProblem("L'ordinateur s'est éteint : batterie défectueuse ou incompatible"))
                problems.Add("registre : mauvaise couleur");
            if (DiskHealth.SamePhysicalDisk(@"C:\", drive)) problems.Add("disques différents pris pour un seul");
            if (!DiskHealth.SamePhysicalDisk(@"C:\", @"C:\")) problems.Add("même disque non reconnu");
            return problems;
        }

        private static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().Where(x => x.Visible).SelectMany(x => new[] { x }.Concat(All(x)));

        /// <summary>Pixels anormalement sombres sur le bord haut et gauche des cadres (mal peints).</summary>
        private static int DarkEdges(Control host, Form form, Bitmap photo)
        {
            int dark = 0;
            foreach (var c in All(host).OfType<Card>())
            {
                var o = form.PointToClient(c.PointToScreen(Point.Empty));
                for (int i = 0; i < c.Width + c.Height; i++)
                {
                    int x = o.X + (i < c.Width ? i : 0), y = o.Y + (i < c.Width ? 0 : i - c.Width);
                    if (x >= 0 && y >= 0 && x < photo.Width && y < photo.Height && photo.GetPixel(x, y).GetBrightness() < 0.7f) dark++;
                }
            }
            return dark;
        }

        /// <summary>Panneaux posés par-dessus une liste.</summary>
        private static IEnumerable<string> Overlaps(Control host) =>
            from list in All(host).OfType<CheckList>()
            from other in list.Parent.Controls.Cast<Control>()
            where other != list && other.Visible && other.Dock == DockStyle.None && other.Bounds.IntersectsWith(list.Bounds)
            select $"{other.GetType().Name} de {other.Height} px recouvre la liste";

        internal static void CaptureScreens(string folder)
        {
            Directory.CreateDirectory(folder);
            using (var form = new MainForm(demo: true) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false })
            {
                form.Show();
                string[] names = { "01-reparation", "02-recuperation", "03-sauvegarde", "04-diagnostic", "05-effacement", "06-nettoyage", "07-batterie", "08-fiche-pc", "09-registre", "10-quarantaine", "11-a-propos" };
                for (int i = 0; i < names.Length; i++)
                {
                    form.ShowPage(i);
                    if (i == DiagnosticIndex) form.SelectDrive(@"C:\", force: false);
                    if (i == WipeIndex) { form.SelectDrive(@"E:\", force: false); form._wipe.LoadDemo(); }
                    if (i == BackupIndex) { form.SelectDrive(@"F:\", force: false); form._backup.LoadDemo(); }
                    for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    if (i == DiagnosticIndex) form._diagnostic.LoadDemo();
                    for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    using (var bmp = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                        bmp.Save(Path.Combine(folder, names[i] + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                form.ShowPage(BatteryIndex);
                form._battery.LoadDemoFaulty();
                for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(Path.Combine(folder, "18-batterie-defectueuse.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Close();
            }
            using (var kb = new KeyboardTestForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false })
            {
                kb.Show();
                kb.DemoAllBut("K", "%\nù", "Entrée");
                for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var bmp = new Bitmap(kb.Width, kb.Height))
                {
                    kb.DrawToBitmap(bmp, new Rectangle(0, 0, kb.Width, kb.Height));
                    bmp.Save(Path.Combine(folder, "15-test-clavier.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                kb.Close();
            }
            using (var bt = new BatteryTestForm(new Core.BatteryInfo()) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false })
            {
                bt.Show();
                bt.LoadDemo();
                for (int k = 0; k < 10; k++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var bmp = new Bitmap(bt.Width, bt.Height))
                {
                    bt.DrawToBitmap(bmp, new Rectangle(0, 0, bt.Width, bt.Height));
                    bmp.Save(Path.Combine(folder, "17-test-batterie.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                bt.Close();
            }
            // Exemples de rapports client
            using (var b = BatteryPage.BuildReport(DemoBattery()).Render()) b.Save(Path.Combine(folder, "12-rapport-batterie.png"), System.Drawing.Imaging.ImageFormat.Png);
            var sheet = PcPage.BuildSheet(PcPage.DemoPc(), PcPage.DemoChecks(), PcPage.DemoTests());
            sheet.Rows.Insert(0, new KeyValuePair<string, string>("Prix", "3 500 000 FG"));
            sheet.Rows.Insert(1, new KeyValuePair<string, string>("Garantie", "3 mois"));
            using (var b = sheet.Render()) b.Save(Path.Combine(folder, "13-fiche-pc.png"), System.Drawing.Imaging.ImageFormat.Png);
            using (var b = WipePage.BuildCertificate(WipePage.DemoResult()).Render()) b.Save(Path.Combine(folder, "14-certificat-effacement.png"), System.Drawing.Imaging.ImageFormat.Png);
            var disk = new ClientReport { Kind = "Test du disque", Device = "Disque externe USB (SSD) E: — 1024 Go annoncés", Tone = ReportTone.Bad, Verdict = "FAUX OU DÉFECTUEUX",
                VerdictDetail = "Des données écrites ont été perdues : la capacité annoncée n'est pas réelle ou la mémoire est défaillante.", Client = "Mamadou Diallo", ClientDevice = "SSD externe 1 To" };
            disk.Row("Test effectué", "Test rapide (zones témoins)").Row("Zones perdues", "871 sur 953").Row("Vitesse d'écriture", "11,2 Mo/s").Row("Modèle", "JMicron SCSI Disk Device").Row("Numéro de série", "Illisible (suspect)");
            disk.Notes.Add("N'y stockez rien d'important : les fichiers peuvent disparaître sans prévenir.");
            disk.Notes.Add("Numéro de série illisible : fréquent sur les faux disques et fausses clés.");
            using (var b = disk.Render()) b.Save(Path.Combine(folder, "16-rapport-disque.png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        private static Core.BatteryReport DemoBattery()
        {
            var r = new Core.BatteryReport { ComputerModel = "HP EliteBook 840 G5" };
            r.Batteries.Add(new Core.BatteryInfo { Name = "HSTNN-DB8K", Manufacturer = "Hewlett-Packard", DesignCapacity = 50000, FullChargeCapacity = 27800, CycleCount = 612, Serial = "41207" });
            return r;
        }
    }
}
