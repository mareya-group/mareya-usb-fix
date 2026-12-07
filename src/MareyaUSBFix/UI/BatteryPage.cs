using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Batterie » : santé de la batterie d'un ordinateur portable (usure, capacité réelle, cycles).</summary>
    public sealed class BatteryPage : UserControl
    {
        private const string BatteryIcon = "";
        internal const string ReportIcon = "";

        private readonly ModernButton _analyse = new ModernButton("Analyser la batterie", ButtonKind.Primary, BatteryIcon);
        private readonly ModernButton _report = new ModernButton("Rapport client", ButtonKind.Secondary, ReportIcon);
        private readonly Banner _banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly FlowLayoutPanel _tiles = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White, WrapContents = true };
        private readonly Label _reasons = new Label { Dock = DockStyle.Top, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Color.White, Padding = new Padding(2, 4, 0, 8) };
        private readonly HealthGauge _gauge = new HealthGauge { Location = new Point(0, 4) };
        private readonly Label _gaugeTitle = new Label { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, BackColor = Color.White, Location = new Point(180, 14) };
        private readonly Label _gaugeText = new Label { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, BackColor = Color.White, Location = new Point(181, 46), MaximumSize = new Size(560, 0) };
        private readonly Panel _gaugePanel = new Panel { Dock = DockStyle.Top, Height = 176, BackColor = Color.White, Visible = false };
        private BatteryReport _last;

        public bool Busy { get; private set; }

        public BatteryPage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;

            var actions = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 14) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Color.White };
            flow.Controls.AddRange(new Control[] { _analyse, _report });
            actions.Controls.Add(flow);

            var details = new Card { Dock = DockStyle.Fill, Title = "Détails", Padding = new Padding(16, 46, 16, 14), Margin = new Padding(0) };
            var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
            scroller.Controls.Add(_reasons);
            scroller.Controls.Add(_tiles);
            _gaugePanel.Controls.AddRange(new Control[] { _gauge, _gaugeTitle, _gaugeText });
            scroller.Controls.Add(_gaugePanel);
            scroller.Resize += (s, e) => _gaugeText.MaximumSize = new Size(Math.Max(240, scroller.ClientSize.Width - 200), 0);
            details.Controls.Add(scroller);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_banner, 0, 1);
            layout.Controls.Add(details, 0, 2);
            Controls.Add(layout);

            _analyse.Click += async (s, e) => await AnalyseAsync();
            _report.Click += (s, e) => { if (_last != null) ClientReport.Create(FindForm(), BuildReport(_last), _last.ComputerModel); };
            _banner.Set(BannerKind.Info, "Santé de la batterie d'un ordinateur portable",
                "Cliquez sur « Analyser la batterie » : capacité d'origine, capacité réelle et usure, en quelques secondes. Ne modifie rien.");
            _report.Enabled = false;
        }

        public async Task AnalyseAsync()
        {
            if (Busy) return;
            Busy = true; _analyse.Enabled = false; _report.Enabled = false; UseWaitCursor = true;
            _banner.Set(BannerKind.Info, "Lecture de la batterie…", "Quelques secondes.");
            try
            {
                var r = await Task.Run(() => BatteryReport.Read());
                Show(r);
                var b = r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
                if (b != null)
                    WorkshopLog.Add("Batterie", string.IsNullOrWhiteSpace(r.ComputerModel) ? "Ordinateur portable" : r.ComputerModel,
                        b.HealthPercent.HasValue ? $"{b.HealthPercent} % : {b.Verdict.ToLowerInvariant()}" : b.Verdict);
            }
            catch (Exception ex) { _banner.Set(BannerKind.Danger, "Lecture impossible.", ex.Message); }
            finally { Busy = false; _analyse.Enabled = true; UseWaitCursor = false; }
        }

        private void Show(BatteryReport r)
        {
            _tiles.Controls.Clear();
            _reasons.Text = "";
            var b = r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0) ?? r.Batteries.FirstOrDefault();
            if (b == null)
            {
                _last = null; _report.Enabled = false; _gaugePanel.Visible = false;
                _banner.Set(BannerKind.Neutral, "Aucune batterie détectée", "Cet ordinateur n'a pas de batterie (ordinateur de bureau) ou elle est débranchée.");
                return;
            }
            _last = r; _report.Enabled = true;
            int? h = b.HealthPercent;

            _gauge.Set(h, h.HasValue ? (h >= 80 ? "bonne" : h >= 60 ? "usée" : "à remplacer") : "inconnue");
            _gaugeTitle.Text = h.HasValue ? $"Santé de la batterie : {h} %" : "Santé de la batterie : inconnue";
            _gaugeTitle.ForeColor = HealthGauge.ColorFor(h);
            _gaugeText.Text = h.HasValue
                ? $"Pleine, elle stocke aujourd'hui {BatteryReport.Wh(b.FullChargeCapacity)} sur {BatteryReport.Wh(b.DesignCapacity)} à l'origine.\n" +
                  $"L'autonomie est donc d'environ {h} % de celle d'une batterie neuve."
                : "Windows ne donne pas la capacité de cette batterie.";
            _gaugePanel.Visible = true;

            void Tile(string label, string value, string hint = "", Color? c = null)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var t = new StatTile(label); t.Set(value, hint, c); _tiles.Controls.Add(t);
            }
            Tile("Capacité d'origine", BatteryReport.Wh(b.DesignCapacity));
            Tile("Capacité réelle", BatteryReport.Wh(b.FullChargeCapacity), "batterie pleine aujourd'hui", HealthGauge.ColorFor(h));
            Tile("Cycles de charge", b.CycleCount?.ToString(), b.CycleCount > 500 ? "élevé" : "");
            Tile("Charge actuelle", r.ChargePercent.HasValue ? $"{r.ChargePercent} %" : null, r.OnPower == true ? "sur secteur" : r.OnPower == false ? "sur batterie" : "");
            Tile("Fabricant", b.Manufacturer);
            Tile("Modèle de batterie", b.Name);
            Tile("Technologie", b.ChemistryText);
            Tile("Ordinateur", r.ComputerModel);

            if (r.Batteries.Count > 1) _reasons.Text = $"Cet ordinateur a {r.Batteries.Count} batteries : la première est affichée.";

            if (!h.HasValue) _banner.Set(BannerKind.Neutral, b.Verdict, "La capacité n'est pas transmise par cette batterie.");
            else if (h >= 80) _banner.Set(BannerKind.Success, $"{b.Verdict} ({h} %)", "Aucun remplacement nécessaire.");
            else if (h >= 60) _banner.Set(BannerKind.Warning, $"{b.Verdict} ({h} %)", "Elle fonctionne, mais tient moins longtemps qu'une neuve.");
            else _banner.Set(BannerKind.Danger, $"{b.Verdict} ({h} %)", "Une batterie neuve rendra son autonomie à l'ordinateur.");
        }

        internal static ClientReport BuildReport(BatteryReport r)
        {
            var b = r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0) ?? r.Batteries.First();
            int? h = b.HealthPercent;
            var rep = new ClientReport
            {
                Kind = "Santé de la batterie",
                Device = string.IsNullOrWhiteSpace(r.ComputerModel) ? "Ordinateur portable" : r.ComputerModel,
                Verdict = h.HasValue ? $"{b.Verdict} — {h} %" : b.Verdict,
                VerdictDetail = h.HasValue ? $"Elle stocke {BatteryReport.Wh(b.FullChargeCapacity)} sur {BatteryReport.Wh(b.DesignCapacity)} à l'origine." : "",
                Tone = !h.HasValue ? ReportTone.Neutral : h >= 80 ? ReportTone.Good : h >= 60 ? ReportTone.Warning : ReportTone.Bad,
                Time = r.Time
            };
            rep.Row("Santé de la batterie", h.HasValue ? $"{h} %" : "inconnue")
               .Row("Capacité d'origine", BatteryReport.Wh(b.DesignCapacity))
               .Row("Capacité réelle", BatteryReport.Wh(b.FullChargeCapacity))
               .Row("Cycles de charge", b.CycleCount?.ToString())
               .Row("Fabricant", b.Manufacturer)
               .Row("Modèle de batterie", b.Name)
               .Row("Numéro de série", b.Serial);
            if (h < 60) rep.Notes.Add("Remplacez la batterie : nous avons le modèle compatible en boutique.");
            else if (h < 80) rep.Notes.Add("La batterie s'use normalement. Prévoyez son remplacement dans les prochains mois.");
            else rep.Notes.Add("Batterie en bon état. Évitez de la laisser à 0 % et la chaleur excessive.");
            rep.Notes.Add("Gardez l'ordinateur sur une surface dure pour qu'il ne chauffe pas.");
            return rep;
        }

        // ---------- Démonstration ----------

        internal void LoadDemo()
        {
            var r = new BatteryReport { ComputerName = "PC-CLIENT", ComputerModel = "HP EliteBook 840 G5", ChargePercent = 87, OnPower = true };
            r.Batteries.Add(new BatteryInfo { Name = "HSTNN-DB8K", Manufacturer = "Hewlett-Packard", Chemistry = "LION", DesignCapacity = 50000, FullChargeCapacity = 27800, CycleCount = 612, Serial = "41207 2019/05/14" });
            Show(r);
        }
    }
}
