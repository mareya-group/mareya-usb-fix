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
        private readonly ModernButton _test = new ModernButton("Test réel", ButtonKind.Primary, Theme.Icons.Health) { Enabled = false };
        private readonly ModernButton _report = new ModernButton("Rapport client", ButtonKind.Secondary, ReportIcon);
        private readonly Banner _banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 14) };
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
            flow.Controls.AddRange(new Control[] { _analyse, _test, _report });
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
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_banner, 0, 1);
            layout.Controls.Add(details, 0, 2);
            Controls.Add(layout);

            _analyse.Click += async (s, e) => await AnalyseAsync();
            _test.Click += (s, e) => RunTest();
            _report.Click += (s, e) => { if (_last != null) ClientReport.Create(FindForm(), BuildReport(_last), _last.ComputerModel); };
            _banner.Set(BannerKind.Info, "Santé de la batterie d'un ordinateur portable",
                "Cliquez sur « Analyser la batterie » : capacité d'origine, capacité réelle et usure, en quelques secondes. Ne modifie rien.");
            _report.Enabled = false;
        }

        private static BatteryInfo Main(BatteryReport r) => r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0) ?? r.Batteries.FirstOrDefault();

        private void RunTest()
        {
            if (_last == null) return;
            // deux batteries (ThinkPad…) : Windows les vide l'une après l'autre, on juge l'ensemble
            var all = new BatteryInfo { FullChargeCapacity = _last.Batteries.Sum(b => b.FullChargeCapacity), DesignCapacity = _last.Batteries.Sum(b => b.DesignCapacity) };
            BatteryTestResult result;
            using (var f = new BatteryTestForm(all)) { f.ShowDialog(FindForm()); result = f.Result; }
            if (result != null) ShowTest(result);
        }

        /// <summary>Affiche le résultat d'un test, y compris celui qui a éteint le PC.</summary>
        internal void ShowTest(BatteryTestResult result)
        {
            WorkshopLog.Add("Test batterie", string.IsNullOrWhiteSpace(_last?.ComputerModel) ? "Ordinateur portable" : _last.ComputerModel, result.Title);
            if (_last != null) { _last.Test = result; Show(_last); }
            else Announce(result); // batterie plus reconnue après la coupure
        }

        private void Announce(BatteryTestResult t) =>
            _banner.Set(t.Verdict == BatteryTestVerdict.Good ? BannerKind.Success : t.Verdict == BatteryTestVerdict.Weak ? BannerKind.Warning : BannerKind.Danger, t.Title, t.Detail);

        internal string BannerTitle => _banner.Text;

        public async Task AnalyseAsync()
        {
            if (Busy) return;
            Busy = true; _analyse.Enabled = _test.Enabled = false; _report.Enabled = false; UseWaitCursor = true;
            _banner.Set(BannerKind.Info, "Lecture de la batterie…", "Quelques secondes.");
            try
            {
                var r = await Task.Run(() => BatteryReport.Read());
                Show(r);
                var b = r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
                if (b != null)
                    WorkshopLog.Add("Batterie", string.IsNullOrWhiteSpace(r.ComputerModel) ? "Ordinateur portable" : r.ComputerModel,
                        (b.HealthPercent.HasValue ? $"{b.HealthPercent} % : {b.Verdict.ToLowerInvariant()}" : b.Verdict) + (r.Test == null ? " (non testée)" : ""));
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
                _last = null; _report.Enabled = _test.Enabled = false; _gaugePanel.Visible = false;
                _banner.Set(BannerKind.Neutral, "Aucune batterie détectée", "Ordinateur de bureau, batterie débranchée ou batterie que ce PC ne reconnaît pas.");
                return;
            }
            _last = r; _report.Enabled = _test.Enabled = true;
            var t = r.Test;
            int? h = t?.MeasuredHealth ?? b.HealthPercent;
            bool declared = t?.MeasuredHealth == null;
            Color? tone = t != null ? BatteryTestForm.ColorOf(t.Verdict) : !h.HasValue ? Theme.Muted : h >= 80 ? Theme.PrimaryDark : h >= 60 ? Theme.Warning : Theme.Danger; // pas de vert sans test

            _gauge.Set(h, !h.HasValue ? "inconnue" : !declared ? "mesurée" : t?.Verdict == BatteryTestVerdict.Bad ? "déclarée à tort" : "déclarée", tone);
            _gaugeTitle.Text = !h.HasValue ? "Santé de la batterie : inconnue" : declared ? $"Santé déclarée : {h} %" : $"Santé mesurée : {h} %";
            _gaugeTitle.ForeColor = tone ?? HealthGauge.ColorFor(h);
            _gaugeText.Text = h.HasValue
                ? $"Sa puce annonce {BatteryReport.Wh(b.FullChargeCapacity)} une fois pleine, sur {BatteryReport.Wh(b.DesignCapacity)} à l'origine.\n" +
                  (b.IsFactoryValue && declared ? "Ces deux chiffres sont identiques : c'est la valeur d'usine, jamais mesurée. Elle ne prouve pas que la batterie marche." : "")
                : "Windows ne donne pas la capacité de cette batterie.";
            _gaugePanel.Visible = true;

            void Tile(string label, string value, string hint = "", Color? c = null)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var t = new StatTile(label); t.Set(value, hint, c); _tiles.Controls.Add(t);
            }
            Tile("Capacité d'origine", BatteryReport.Wh(b.DesignCapacity));
            Tile("Capacité déclarée", BatteryReport.Wh(b.FullChargeCapacity), b.IsFactoryValue ? "valeur d'usine" : "batterie pleine");
            if (t != null)
            {
                Tile("Capacité mesurée", t.MeasuredMwh.HasValue ? BatteryReport.Wh((long)t.MeasuredMwh) : null, "pendant la décharge", tone);
                Tile("Durée du test", BatteryTestResult.Text(t.Duration), t.StartPercent > 0 ? $"{t.StartPercent:0} % → {t.EndPercent:0} %" : "");
                Tile("Énergie fournie", t.DeliveredMwh.HasValue ? BatteryReport.Wh((long)t.DeliveredMwh) : null);
                Tile("Baisse de tension", t.VoltageDrop.HasValue ? $"{t.VoltageDrop:0} %" : null, "quand le PC travaille", t.VoltageDrop >= 12 ? Theme.Warning : (Color?)null);
                Tile("Autonomie, PC à fond", t.FullLoadRuntime.HasValue ? BatteryTestResult.Text(t.FullLoadRuntime.Value) : null, "estimation");
            }
            Tile("Cycles de charge", b.CycleCount?.ToString(), b.CycleCount > 500 ? "élevé" : "");
            Tile("Charge actuelle", r.ChargePercent.HasValue ? $"{r.ChargePercent} %" : null, r.OnPower == true ? "sur secteur" : r.OnPower == false ? "sur batterie" : "");
            Tile("Fabricant", b.Manufacturer);
            Tile("Modèle de batterie", b.Name);
            Tile("Technologie", b.ChemistryText);
            Tile("Ordinateur", r.ComputerModel);

            if (r.Batteries.Count > 1) _reasons.Text = $"Cet ordinateur a {r.Batteries.Count} batteries : la première est affichée.";

            if (t != null) Announce(t);
            else if (r.Alert != null) _banner.Set(BannerKind.Danger, "La batterie ne charge pas", r.Alert);
            else if (!h.HasValue) _banner.Set(BannerKind.Neutral, b.Verdict, "La capacité n'est pas transmise par cette batterie. Lancez le « Test réel ».");
            else if (h >= 80) _banner.Set(BannerKind.Info, $"{b.Verdict} ({h} %) : à confirmer", "Ce chiffre vient de la puce de la batterie. Lancez le « Test réel » pour savoir si elle alimente vraiment le PC.");
            else if (h >= 60) _banner.Set(BannerKind.Warning, $"{b.Verdict} ({h} %)", "Elle fonctionne, mais tient moins longtemps qu'une neuve.");
            else _banner.Set(BannerKind.Danger, $"{b.Verdict} ({h} %)", "Une batterie neuve rendra son autonomie à l'ordinateur.");
        }

        internal static ClientReport BuildReport(BatteryReport r)
        {
            var b = r.Batteries.FirstOrDefault(x => x.DesignCapacity > 0) ?? r.Batteries.First();
            var t = r.Test;
            int? h = t?.MeasuredHealth ?? b.HealthPercent;
            bool bad = t?.Verdict == BatteryTestVerdict.Bad;
            var rep = new ClientReport
            {
                Kind = "Santé de la batterie",
                Device = string.IsNullOrWhiteSpace(r.ComputerModel) ? "Ordinateur portable" : r.ComputerModel,
                Verdict = t != null ? t.Title : h.HasValue ? $"{b.Verdict} — {h} %" : b.Verdict,
                VerdictDetail = t != null ? t.Detail : r.Alert ?? (h.HasValue ? $"Elle déclare {BatteryReport.Wh(b.FullChargeCapacity)} sur {BatteryReport.Wh(b.DesignCapacity)} à l'origine. Batterie non testée en décharge." : ""),
                Tone = t != null ? t.Verdict == BatteryTestVerdict.Good ? ReportTone.Good : t.Verdict == BatteryTestVerdict.Weak ? ReportTone.Warning : ReportTone.Bad
                     : r.Alert != null ? ReportTone.Bad : !h.HasValue ? ReportTone.Neutral : h >= 80 ? ReportTone.Info : h >= 60 ? ReportTone.Warning : ReportTone.Bad,
                Time = r.Time
            };
            rep.Row(t?.MeasuredHealth != null ? "Santé mesurée" : "Santé déclarée", h.HasValue ? $"{h} %" : "inconnue")
               .Row("Test réel", t == null ? "non effectué" : t.StartPercent > 0 ? $"{BatteryTestResult.Text(t.Duration)}, de {t.StartPercent:0} % à {t.EndPercent:0} %" : t.Detail)
               .Row("Capacité d'origine", BatteryReport.Wh(b.DesignCapacity))
               .Row("Capacité déclarée", BatteryReport.Wh(b.FullChargeCapacity))
               .Row("Capacité mesurée", t?.MeasuredMwh != null ? BatteryReport.Wh((long)t.MeasuredMwh) : null)
               .Row("Cycles de charge", b.CycleCount?.ToString())
               .Row("Fabricant", b.Manufacturer)
               .Row("Modèle de batterie", b.Name)
               .Row("Numéro de série", b.Serial);
            if (bad || h < 60) rep.Notes.Add("Remplacez la batterie : nous avons le modèle compatible en boutique.");
            else if (h < 80) rep.Notes.Add("La batterie s'use normalement. Prévoyez son remplacement dans les prochains mois.");
            else if (t?.Verdict == BatteryTestVerdict.Good) rep.Notes.Add("Batterie en bon état. Évitez de la laisser à 0 % et la chaleur excessive.");
            else if (t == null) rep.Notes.Add("La santé déclarée vient de la puce de la batterie. Seul un test en décharge la confirme.");
            rep.Notes.Add("Gardez l'ordinateur sur une surface dure pour qu'il ne chauffe pas.");
            return rep;
        }

        // ---------- Démonstration ----------

        /// <summary>Batterie neuve qui déclare 100 % mais éteint le PC.</summary>
        internal void LoadDemoFaulty()
        {
            var r = new BatteryReport { ComputerModel = "HP EliteBook 840 G5", ChargePercent = 99, OnPower = true };
            r.Batteries.Add(new BatteryInfo { Name = "SS03XL", Manufacturer = "Hewlett-Packard", Chemistry = "LION", DesignCapacity = 50000, FullChargeCapacity = 50000 });
            r.Test = BatteryTestResult.Evaluate(Enumerable.Range(0, 21).Select(i => new BatterySample { Second = i * 2, Percent = 99.5 - i * 0.03, RateMw = 24000, Millivolts = i == 0 ? 12600 : 10700 - i * 20 }).ToList(), 50000, 50000, powerCut: true);
            Show(r);
        }

        internal void LoadDemo()
        {
            var r = new BatteryReport { ComputerName = "PC-CLIENT", ComputerModel = "HP EliteBook 840 G5", ChargePercent = 87, OnPower = true };
            r.Batteries.Add(new BatteryInfo { Name = "HSTNN-DB8K", Manufacturer = "Hewlett-Packard", Chemistry = "LION", DesignCapacity = 50000, FullChargeCapacity = 27800, CycleCount = 612, Serial = "41207 2019/05/14" });
            Show(r);
        }
    }
}
