using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Nettoyage » : place perdue sur le disque de Windows et programmes lancés au démarrage.</summary>
    public sealed class CleanupPage : ToolPage
    {
        internal const string CleanupIcon = "\uEA99";
        private readonly ModernButton _space = new ModernButton("Espace disque", ButtonKind.Primary, Theme.Icons.Drive);
        private readonly ModernButton _startup = new ModernButton("Démarrage", ButtonKind.Secondary, Theme.Icons.Speed);
        private readonly ModernButton _clean = new ModernButton("Nettoyer la sélection", ButtonKind.Primary, CleanupIcon);
        private readonly ModernButton _off = new ModernButton("Désactiver", ButtonKind.Primary, Theme.Icons.Stop);
        private readonly ModernButton _on = new ModernButton("Réactiver", ButtonKind.Secondary, Theme.Icons.Undo);
        private bool _showStartup;
        private List<CleanupItem> _items = new List<CleanupItem>();

        public CleanupPage()
        {
            _space.Margin = new Padding(0, 0, 4, 0);
            _startup.Margin = new Padding(0, 0, 34, 0);
            Actions.Controls.AddRange(new Control[] { _space, _startup, _clean, _off, _on });
            _space.Click += async (s, e) => { _showStartup = false; await ReloadAsync(); };
            _startup.Click += async (s, e) => { _showStartup = true; await ReloadAsync(); };
            _clean.Click += async (s, e) => await CleanAsync();
            _off.Click += (s, e) => Switch(false);
            _on.Click += (s, e) => Switch(true);
            UpdateButtons();
        }

        public async Task ReloadAsync(bool keepBanner = false)
        {
            if (Busy) return;
            _space.Kind = _showStartup ? ButtonKind.Secondary : ButtonKind.Primary;
            _startup.Kind = _showStartup ? ButtonKind.Primary : ButtonKind.Secondary;
            Content.Title = _showStartup ? "Programmes lancés au démarrage de Windows" : "Ce qui peut être libéré";
            Content.Invalidate();
            List.Clear();
            SetBusy(true);
            Stop.Visible = false;
            Status.Text = "";
            try
            {
                if (_showStartup) ShowStartup(await Task.Run(() => StartupPrograms.List()), keepBanner);
                else
                {
                    Status.Text = "Calcul de la place occupée…";
                    _items = await Task.Run(() => Cleanup.Scan());
                    ShowSpace(keepBanner);
                }
            }
            finally { SetBusy(false); if (!_showStartup) Status.Text = Free(); }
        }

        private static string Free()
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            return $"Disque de Windows : {Size(d.AvailableFreeSpace)} libres sur {Size(d.TotalSize)}.";
        }

        private void ShowSpace(bool keepBanner)
        {
            List.SetRows(_items.Select(i => new CheckRow
            {
                Tag = i, Checkable = i.Files > 0, Checked = i.Recommended && i.Files > 0, Title = i.Title, Subtitle = i.Detail,
                Right = i.Files == 0 ? "Rien" : $"{Size(i.Bytes)}\n{Plural(i.Files, "fichier")}",
                Pill = i.Recommended ? "Sans risque" : "À vérifier", PillFore = i.Recommended ? Theme.Success : Theme.Warning, PillBack = i.Recommended ? Theme.SuccessBack : Theme.WarningBack
            }));
            if (keepBanner) return;
            long safe = _items.Where(i => i.Recommended).Sum(i => i.Bytes);
            Banner.Set(safe > 100_000_000 ? BannerKind.Info : BannerKind.Success, safe > 100_000_000 ? $"{Size(safe)} à libérer sans risque" : "Le disque de Windows est déjà propre",
                "Documents, photos, mots de passe et historique ne sont jamais touchés. Fermez les navigateurs pour tout libérer.");
        }

        private void ShowStartup(List<StartupItem> items, bool keepBanner)
        {
            List.EmptyText = "Aucun programme au démarrage.";
            List.SetRows(items.Select(i => new CheckRow
            {
                Tag = i, Checkable = !i.Security, Title = i.Name, Subtitle = (string.IsNullOrEmpty(i.Publisher) ? "" : i.Publisher + "  ·  ") + i.Command,
                Right = i.Security ? "Antivirus : à garder" : "", Pill = i.Enabled ? "Activé" : "Désactivé",
                PillFore = i.Enabled ? Theme.Success : Theme.Muted, PillBack = i.Enabled ? Theme.SuccessBack : Theme.Surface
            }));
            if (keepBanner) return;
            int on = items.Count(i => i.Enabled);
            Banner.Set(on > 8 ? BannerKind.Warning : BannerKind.Info, $"{Plural(on, "programme")} se lancent avec Windows",
                "Désactiver ne supprime rien : le programme reste utilisable et peut être réactivé ici. Gardez les pilotes (son, pavé tactile, carte graphique).");
        }

        protected override void UpdateButtons()
        {
            _space.Enabled = _startup.Enabled = !Busy;
            _clean.Visible = !_showStartup; _off.Visible = _on.Visible = _showStartup;
            var rows = List.Rows.Where(r => r.Checked).ToList();
            _clean.Enabled = !Busy && !_showStartup && rows.Count > 0;
            _off.Enabled = !Busy && rows.Any(r => r.Tag is StartupItem i && i.Enabled);
            _on.Enabled = !Busy && rows.Any(r => r.Tag is StartupItem i && !i.Enabled);
        }

        private async Task CleanAsync()
        {
            var chosen = List.Rows.Where(r => r.Checked).Select(r => r.Tag).OfType<CleanupItem>().ToList();
            if (Busy || chosen.Count == 0) return;
            var risky = chosen.Where(i => !i.Recommended).ToList();
            if (risky.Count > 0 && MessageBox.Show(FindForm(), $"Vous avez coché : {string.Join(", ", risky.Select(i => i.Title))}.\n\nCes fichiers seront supprimés définitivement. Le client est-il d'accord ?",
                    "Nettoyage", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            SetBusy(true);
            Stop.Visible = false;
            Banner.Set(BannerKind.Info, "Nettoyage en cours…", "");
            long freed;
            try { freed = await Task.Run(() => Cleanup.Run(chosen)); }
            finally { SetBusy(false); }
            Banner.Set(BannerKind.Success, $"{Size(freed)} libérés", "Les fichiers en cours d'utilisation ont été laissés en place.");
            WorkshopLog.Add("Nettoyage", Environment.MachineName, $"{Size(freed)} libérés");
            await ReloadAsync(keepBanner: true);
        }

        private async void Switch(bool on)
        {
            var chosen = List.Rows.Where(r => r.Checked).Select(r => r.Tag).OfType<StartupItem>().Where(i => i.Enabled != on).ToList();
            int done = 0; string error = null;
            foreach (var i in chosen)
                try { StartupPrograms.SetEnabled(i, on); done++; }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is System.Security.SecurityException) { error = $"{i.Name} : {ex.Message}"; }
            Banner.Set(error == null ? BannerKind.Success : BannerKind.Warning, $"{Plural(done, "programme")} {(on ? "réactivé" : "désactivé")}{(done > 1 ? "s" : "")}", error ?? "Effet au prochain démarrage de Windows.");
            if (done > 0) WorkshopLog.Add("Nettoyage", Environment.MachineName, $"{done} programme(s) {(on ? "réactivé(s)" : "désactivé(s)")} au démarrage");
            await ReloadAsync(keepBanner: true);
        }

        internal Task ShowStartupAsync() { _showStartup = true; return ReloadAsync(); }
        internal int RowCount => List.Rows.Count;

        internal void LoadDemo()
        {
            CleanupItem I(string t, string d, bool r, long b, int n) => new CleanupItem { Title = t, Detail = d, Recommended = r, Bytes = b, Files = n };
            Content.Title = "Ce qui peut être libéré";
            _items = new List<CleanupItem>
            {
                I("Fichiers temporaires", "Laissés par Windows et les logiciels, plus vieux que 24 heures", true, 3_420_000_000, 8120), I("Cache des navigateurs", "Chrome, Edge, Firefox. Mots de passe, favoris et historique sont conservés", true, 1_870_000_000, 15230),
                I("Mises à jour Windows déjà téléchargées", "Windows retélécharge ce dont il a besoin", true, 5_100_000_000, 410), I("Rapports de plantage", "Utiles pour chercher la cause d'écrans bleus : gardez-les si le PC plante", false, 640_000_000, 12),
                I("Corbeille", "Demandez d'abord au client : son contenu sera perdu", false, 0, 0)
            };
            ShowSpace(false);
            Status.Text = "Disque de Windows : 22,4 Go libres sur 255,0 Go.";
            UpdateButtons();
        }
    }
}
