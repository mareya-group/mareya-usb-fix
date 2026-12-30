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
    /// <summary>Page « Registre » : historique de toutes les interventions de l'atelier.</summary>
    public sealed class RegistryPage : UserControl
    {
        internal const string RegistryIcon = "";

        private readonly TextBox _search = new TextBox { Width = 180, Font = Theme.Body };
        private readonly ModernButton _add = new ModernButton("Ajouter", ButtonKind.Primary, "\uE710");
        private readonly ModernButton _excel = new ModernButton("Ouvrir dans Excel", ButtonKind.Secondary, Theme.Icons.Folder);
        private readonly ModernButton _folder = new ModernButton("Dossier", ButtonKind.Ghost, Theme.Icons.Folder);
        private readonly Label _stats = new Label { AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, BackColor = Color.White, Margin = new Padding(14, 10, 0, 0) };
        private readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, Font = Theme.Body, BackColor = Color.White
        };
        private readonly Label _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, Font = Theme.Body, BackColor = Color.White, Visible = false,
            Text = "Aucune intervention pour l'instant.\nChaque désinfection, diagnostic, analyse de batterie, fiche PC et effacement s'inscrit ici automatiquement." };
        private List<WorkshopEntry> _all = new List<WorkshopEntry>();
        private Card _listCard;

        public RegistryPage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;

            var actions = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 14) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.White };
            var lbl = new Label { Text = "Rechercher :", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, BackColor = Color.White, Margin = new Padding(0, 12, 6, 0) };
            _search.Margin = new Padding(0, 8, 12, 0);
            flow.Controls.AddRange(new Control[] { lbl, _search, _add, _excel, _folder });
            actions.Controls.Add(flow);

            _listCard = new Card { Dock = DockStyle.Fill, Title = "Interventions", Padding = new Padding(14, 46, 14, 12), Margin = new Padding(0) };
            _list.Columns.Add("Date", 118);
            _list.Columns.Add("Intervention", 112);
            _list.Columns.Add("Appareil", 260);
            _list.Columns.Add("Client", 120);
            _list.Columns.Add("Résultat", 240);
            _listCard.Controls.Add(_list);
            _listCard.Controls.Add(_empty);
            _list.ShowItemToolTips = true;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_listCard, 0, 1);
            Controls.Add(layout);

            _search.TextChanged += (s, e) => Fill();
            _add.Click += (s, e) => AddManually();
            _excel.Click += (s, e) =>
            {
                string p = WorkshopLog.FilePath;
                if (!File.Exists(p)) { MessageBox.Show(FindForm(), "Le registre est encore vide.", "Registre", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); }
                catch { MessageBox.Show(FindForm(), "Aucun logiciel pour ouvrir un fichier CSV (Excel). Le fichier est ici :\n" + p, "Registre", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            _folder.Click += (s, e) =>
            {
                string p = WorkshopLog.FilePath;
                try { Process.Start(new ProcessStartInfo("explorer.exe", File.Exists(p) ? $"/select,\"{p}\"" : $"\"{Path.GetDirectoryName(p)}\"") { UseShellExecute = true }); } catch { }
            };
            _list.Resize += (s, e) => FitColumns();
        }

        /// <summary>Note une intervention faite à la main (écran changé, Windows installé…).</summary>
        private void AddManually()
        {
            using (var dlg = new Form
            {
                Text = "Ajouter une intervention", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, ClientSize = new Size(460, 350), Font = Theme.Body, BackColor = Color.White
            })
            {
                int y = 16;
                T Field<T>(string label, T c) where T : Control
                {
                    dlg.Controls.Add(new Label { Text = label, AutoSize = true, Font = Theme.Bold, Location = new Point(20, y) });
                    c.Location = new Point(20, y + 24); c.Width = 420; dlg.Controls.Add(c); y += 66;
                    return c;
                }
                var type = Field("Intervention", new ComboBox());
                type.Items.AddRange(new object[] { "Installation Windows", "Remplacement écran", "Remplacement batterie", "Remplacement disque", "Ajout de mémoire", "Remplacement clavier", "Nettoyage ventilateur", "Réparation", "Vente" });
                var device = Field("Appareil (ex. HP EliteBook 840 G5)", new TextBox());
                var client = Field("Client (facultatif)", new TextBox());
                var result = Field("Résultat, prix (ex. écran neuf, 850 000 FG)", new TextBox());
                var ok = new Button { Text = "Ajouter", DialogResult = DialogResult.OK, Location = new Point(290, 296), Size = new Size(150, 38), FlatStyle = FlatStyle.Flat, Enabled = false };
                var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, Location = new Point(170, 296), Size = new Size(110, 38), FlatStyle = FlatStyle.Flat };
                Theme.GreyWhenDisabled(ok, primary: true);
                Theme.GreyWhenDisabled(cancel, primary: false);
                type.TextChanged += (s, e) => ok.Enabled = type.Text.Trim().Length > 0;
                dlg.Controls.AddRange(new Control[] { ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                WorkshopLog.Add(type.Text.Trim(), device.Text.Trim(), result.Text.Trim(), client.Text.Trim());
                Reload();
            }
        }

        public void Reload()
        {
            _all = WorkshopLog.Read();
            Fill();
        }

        private void Fill()
        {
            string q = _search.Text.Trim();
            var rows = string.IsNullOrEmpty(q) ? _all
                : _all.Where(e => new[] { e.Type, e.Device, e.Client, e.Result, e.Computer }.Any(x => (x ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var e in rows.Take(2000))
            {
                var it = new ListViewItem(e.Date == default(DateTime) ? "" : e.Date.ToString("dd/MM/yyyy HH:mm")) { ToolTipText = $"{e.Type} · {e.Device}\n{e.Result}" + (string.IsNullOrWhiteSpace(e.Client) ? "" : $"\nClient : {e.Client}") };
                it.SubItems.Add(e.Type); it.SubItems.Add(e.Device); it.SubItems.Add(e.Client); it.SubItems.Add(e.Result);
                if (WorkshopLog.IsProblem(e.Result)) it.ForeColor = Theme.Danger;
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            _empty.Visible = _all.Count == 0;
            _list.Visible = _all.Count > 0;
            var month = _all.Count(e => e.Date.Year == DateTime.Now.Year && e.Date.Month == DateTime.Now.Month);
            _listCard.Title = _all.Count == 0 ? "Interventions" : $"Interventions — {month} ce mois · {_all.Count} au total";
            _listCard.Invalidate();
            FitColumns();
        }

        private void FitColumns()
        {
            if (_list.Columns.Count < 5) return;
            int w = _list.ClientSize.Width - 118 - 112 - 120 - 4;
            if (w < 240) w = 240;
            _list.Columns[2].Width = (int)(w * 0.5);
            _list.Columns[4].Width = w - _list.Columns[2].Width;
        }

        internal void LoadDemo()
        {
            var d = DateTime.Now;
            _all = new List<WorkshopEntry>
            {
                new WorkshopEntry { Date = d.AddMinutes(-10), Type = "Effacement", Device = "Clé USB E: « KINGSTON » 64 Go", Client = "Mamadou Diallo", Result = "Effacé (61,7 Go écrasés, vérifié)" },
                new WorkshopEntry { Date = d.AddHours(-2), Type = "Fiche PC", Device = "Dell Wyse 5470 n° 3976JW2", Result = "Celeron N4000 · 8 Go · SSD NVMe 256 Go · batterie 66 %" },
                new WorkshopEntry { Date = d.AddHours(-3), Type = "Batterie", Device = "HP EliteBook 840 G5", Client = "Aïssatou Bah", Result = "56 % : à remplacer" },
                new WorkshopEntry { Date = d.AddHours(-26), Type = "Test rapide", Device = "Disque externe USB (SSD) E: 1024 Go", Result = "FAUX : capacité réelle ≈ 64 Go" },
                new WorkshopEntry { Date = d.AddHours(-27), Type = "Désinfection", Device = "Clé USB F: « DOCS » 16 Go", Client = "Imprimerie Kaloum", Result = "12 éléments retirés, fichiers récupérés" },
            };
            Fill();
        }
    }
}
