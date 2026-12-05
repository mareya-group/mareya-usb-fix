using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Fiche PC » : la configuration complète de l'ordinateur, à imprimer ou envoyer au client.</summary>
    public sealed class PcPage : UserControl
    {
        internal const string PcIcon = "";

        private readonly ModernButton _analyse = new ModernButton("Analyser l'ordinateur", ButtonKind.Primary, PcIcon);
        private readonly ModernButton _sheet = new ModernButton("Fiche à envoyer", ButtonKind.Secondary, BatteryPage.ReportIcon);
        private readonly Banner _banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly FlowLayoutPanel _tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, WrapContents = true };
        private PcInfo _last;

        public bool Busy { get; private set; }

        public PcPage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;

            var actions = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 14) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Color.White };
            flow.Controls.AddRange(new Control[] { _analyse, _sheet });
            actions.Controls.Add(flow);

            var details = new Card { Dock = DockStyle.Fill, Title = "Configuration", Padding = new Padding(16, 46, 16, 14), Margin = new Padding(0) };
            details.Controls.Add(_tiles);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_banner, 0, 1);
            layout.Controls.Add(details, 0, 2);
            Controls.Add(layout);

            _analyse.Click += async (s, e) => await AnalyseAsync();
            _sheet.Click += (s, e) => { if (_last != null) ClientReport.Create(FindForm(), BuildSheet(_last), forSale: true); };
            _sheet.Enabled = false;
            _banner.Set(BannerKind.Info, "Fiche technique de cet ordinateur",
                "Processeur, mémoire, disque et sa santé, batterie, Windows : idéal pour vendre un PC d'occasion. Ne modifie rien.");
        }

        public async Task AnalyseAsync()
        {
            if (Busy) return;
            Busy = true; _analyse.Enabled = false; _sheet.Enabled = false; UseWaitCursor = true;
            _banner.Set(BannerKind.Info, "Lecture de la configuration…", "Une dizaine de secondes.");
            try
            {
                var pc = await Task.Run(() => PcInfo.Read());
                Show(pc);
            }
            catch (Exception ex) { _banner.Set(BannerKind.Danger, "Lecture impossible.", ex.Message); }
            finally { Busy = false; _analyse.Enabled = true; UseWaitCursor = false; }
        }

        private void Show(PcInfo pc)
        {
            _last = pc;
            _sheet.Enabled = true;
            _tiles.SuspendLayout();
            _tiles.Controls.Clear();
            void Tile(string label, string value, string hint = "", Color? c = null, int width = 0)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var t = new StatTile(label);
                if (width > 0) t.Width = width;
                t.Set(value, hint, c);
                _tiles.Controls.Add(t);
            }
            int wide = 2 * 196 + 12;
            Tile("Ordinateur", pc.Title, pc.SerialNumber != null ? "N° de série " + pc.SerialNumber : "", null, wide);
            Tile("Processeur", pc.Cpu, pc.Cores > 0 ? $"{pc.Cores} cœurs, {pc.Threads} threads" : "", null, wide);
            Tile("Mémoire (RAM)", pc.RamBytes > 0 ? $"{Math.Round(pc.RamBytes / 1073741824.0)} Go" : null,
                 string.Join(" · ", new[] { pc.RamType, pc.RamSpeed > 0 ? pc.RamSpeed + " MHz" : null, pc.RamSlots > 0 ? $"{pc.RamModules}/{pc.RamSlots} emplacements" : null }.Where(x => x != null)));
            Tile("Santé du disque", pc.SystemDiskPercent.HasValue ? $"{pc.SystemDiskPercent} %" : pc.SystemDiskHealth, "",
                 pc.SystemDiskPercent.HasValue ? HealthGauge.ColorFor(pc.SystemDiskPercent)
                 : pc.SystemDiskHealth == "Bon état" ? Theme.Success : pc.SystemDiskHealth == "À surveiller" ? Theme.Warning : (Color?)null);
            foreach (var d in pc.Disks) Tile("Disque", d.Split(new[] { "  (" }, StringSplitOptions.None)[0], d.Contains("  (") ? d.Substring(d.IndexOf("  (") + 3).TrimEnd(')') : "", null, wide);
            var bat = pc.Battery?.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
            Tile("Batterie", bat?.HealthPercent != null ? $"{bat.HealthPercent} %" : pc.BatteryText, bat != null ? bat.Verdict : "", HealthGauge.ColorFor(bat?.HealthPercent));
            foreach (var g in pc.Gpus) Tile("Carte graphique", g, "", null, wide);
            Tile("Écran", pc.Resolution, "résolution actuelle");
            {
                string win = pc.Windows ?? "", ver = "";
                int k = win.IndexOf(" (version ", StringComparison.Ordinal);
                if (k > 0) { ver = win.Substring(k + 2).TrimEnd(')'); win = win.Substring(0, k); }
                string act = pc.Activated == true ? "activé" : pc.Activated == false ? "NON activé" : "";
                Tile("Windows", win, string.Join(" · ", new[] { ver, act }.Where(x => x.Length > 0)),
                     pc.Activated == false ? Theme.Danger : (Color?)null, wide);
            }
            _tiles.ResumeLayout();

            if (pc.Activated == false) _banner.Set(BannerKind.Warning, pc.Title, "Windows n'est pas activé : à régler avant la vente.");
            else if (pc.SystemDiskPercent < 50 || bat?.HealthPercent < 60) _banner.Set(BannerKind.Warning, pc.Title, "Un composant est usé (disque ou batterie) : voir les détails.");
            else _banner.Set(BannerKind.Success, pc.Title, "Configuration lue. Cliquez sur « Fiche à envoyer » pour la partager ou l'imprimer.");
        }

        internal static ClientReport BuildSheet(PcInfo pc)
        {
            var bat = pc.Battery?.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
            var rep = new ClientReport
            {
                Kind = "Fiche technique",
                Device = "Ordinateur vérifié par " + ClientReport.ShopName,
                Verdict = string.IsNullOrWhiteSpace(pc.Title) ? "Ordinateur" : pc.Title,
                VerdictDetail = string.Join("  ·  ", new[]
                {
                    pc.Cpu,
                    pc.RamBytes > 0 ? $"{Math.Round(pc.RamBytes / 1073741824.0)} Go de RAM" : null,
                    pc.Disks.Count > 0 ? pc.Disks[0].Split(new[] { "  (" }, StringSplitOptions.None)[0] : null
                }.Where(x => !string.IsNullOrWhiteSpace(x))),
                Tone = ReportTone.Info
            };
            rep.Row("Processeur", pc.CpuText)
               .Row("Mémoire (RAM)", pc.RamText);
            foreach (var d in pc.Disks) rep.Row("Stockage", d.Split(new[] { "  (" }, StringSplitOptions.None)[0]);
            rep.Row("Santé du disque", pc.SystemDiskHealth)
               .Row("Batterie", pc.BatteryText);
            foreach (var g in pc.Gpus) rep.Row("Carte graphique", g);
            rep.Row("Écran", pc.Resolution)
               .Row("Windows", pc.Windows == null ? null : pc.Windows + (pc.Activated == true ? " — activé" : pc.Activated == false ? " — non activé" : ""))
               .Row("N° de série", pc.SerialNumber);
            rep.Notes.Add("Ordinateur testé : disque, batterie et système vérifiés avec Mareya USB Fix.");
            if (bat?.HealthPercent < 60) rep.Notes.Add("Batterie usée : une batterie neuve est disponible en boutique.");
            return rep;
        }

        // ---------- Démonstration ----------

        internal static PcInfo DemoPc()
        {
            var pc = new PcInfo
            {
                Manufacturer = "HP", Model = "EliteBook 840 G5", SerialNumber = "5CG8231XYZ",
                Cpu = "Intel Core i5-8350U (1,70 GHz)", Cores = 4, Threads = 8,
                RamBytes = 16L * 1073741824, RamModules = 2, RamSlots = 2, RamType = "DDR4", RamSpeed = 2400,
                SystemDiskPercent = 96, SystemDiskHealth = "96 % (bon état)", Resolution = "1920 × 1080",
                Windows = "Windows 11 Professionnel 64 bits (version 22631)", Activated = true
            };
            pc.Disks.Add("SSD NVMe 256 Go  (SAMSUNG MZVLB256HAHQ)");
            pc.Gpus.Add("Intel UHD Graphics 620");
            var b = new BatteryReport { ComputerModel = pc.Title };
            b.Batteries.Add(new BatteryInfo { Name = "HSTNN-DB8K", DesignCapacity = 50000, FullChargeCapacity = 44100 });
            pc.Battery = b;
            return pc;
        }

        internal void LoadDemo() => Show(DemoPc());
    }
}
