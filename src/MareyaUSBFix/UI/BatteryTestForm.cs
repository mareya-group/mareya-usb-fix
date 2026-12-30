using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Test réel de la batterie : chargeur débranché, PC à fond.</summary>
    public sealed class BatteryTestForm : Form
    {
        private readonly RadioButton _quick = new RadioButton { Text = "Test de 10 minutes : la batterie alimente-t-elle vraiment le PC ?", Checked = true, AutoSize = true };
        private readonly RadioButton _full = new RadioButton { Text = "Décharge complète (1 à 4 heures) : mesure sa capacité réelle", AutoSize = true };
        private readonly CheckBox _saved = new CheckBox { Text = "Mes documents sont enregistrés et fermés", AutoSize = true };
        private readonly ModernButton _start = new ModernButton("Démarrer le test", ButtonKind.Primary, Theme.Icons.Health) { Enabled = false };
        private readonly ModernButton _stop = new ModernButton("Arrêter", ButtonKind.Secondary, Theme.Icons.Stop) { Visible = false };
        private readonly SlimProgress _bar = new SlimProgress { Width = 560, Visible = false };
        private readonly Label _live = new Label { AutoSize = true, MaximumSize = new Size(560, 0) };
        private readonly Label _detail = new Label { AutoSize = true, MaximumSize = new Size(560, 0) };
        private readonly BatteryInfo _battery;
        private CancellationTokenSource _cancel;

        public BatteryTestResult Result { get; private set; }

        public BatteryTestForm(BatteryInfo battery)
        {
            _battery = battery;
            Text = "Test réel de la batterie";
            Font = Theme.Body; BackColor = Color.White; ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(610, 390);
            Controls.Add(new Label
            {
                Text = "La santé en % est ce que la puce de la batterie déclare. Ce test vérifie ce que la batterie fournit vraiment : " +
                       "vous débranchez le chargeur et l'ordinateur travaille à fond.\n\n" +
                       "Si la batterie est défectueuse, l'ordinateur peut s'éteindre d'un coup. Dans ce cas, rebranchez le chargeur, " +
                       "rallumez-le et rouvrez ce logiciel : il affichera le résultat.",
                Location = new Point(24, 16), MaximumSize = new Size(560, 0), AutoSize = true, ForeColor = Theme.Muted
            });
            _quick.Location = new Point(24, 136); _full.Location = new Point(24, 162); _saved.Location = new Point(24, 198);
            _start.Location = _stop.Location = new Point(24, 232);
            _bar.Location = new Point(24, 288); _live.Location = new Point(24, 304); _detail.Location = new Point(24, 330);
            Controls.AddRange(new Control[] { _quick, _full, _saved, _start, _stop, _bar, _live, _detail });
            _saved.CheckedChanged += (s, e) => _start.Enabled = _saved.Checked;
            _start.Click += async (s, e) => await RunAsync();
            _stop.Click += (s, e) => _cancel?.Cancel();
            FormClosing += (s, e) => { if (_cancel == null) return; _cancel.Cancel(); BatteryTest.Forget(); };
        }

        private void Say(string title, string detail, Color color)
        {
            _live.Font = Theme.Bold; _live.ForeColor = color; _live.Text = title; _detail.Text = detail;
        }

        private async Task RunAsync()
        {
            var now = BatteryNow.Read(_battery.FullChargeCapacity);
            if (now.Percent < 30)
            {
                Say("Batterie trop déchargée pour le test", now.Charging ? "Laissez-la charger jusqu'à 50 % au moins." : now.OnPower
                    ? "Et elle ne charge pas alors que le chargeur est branché : vérifiez le chargeur, puis la batterie." : "Branchez le chargeur jusqu'à 50 % au moins.", Theme.Warning);
                return;
            }
            if (_full.Checked && now.Percent < 80)
            {
                Say("Chargez d'abord la batterie à 80 % au moins", "La décharge complète part d'une batterie pleine pour bien mesurer sa capacité.", Theme.Warning);
                return;
            }
            TimeSpan? duration = _quick.Checked ? TimeSpan.FromMinutes(10) : (TimeSpan?)null;
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _start.Visible = false; _stop.Visible = true; _quick.Enabled = _full.Enabled = _saved.Enabled = false;
            _bar.Visible = true; _bar.Value = 0;
            var progress = new Progress<BatteryTestProgress>(p =>
            {
                if (!_stop.Visible) return;
                if (p.WaitingUnplug) { Say("Débranchez le chargeur maintenant", "Le test démarre tout seul.", Theme.PrimaryDark); return; }
                _bar.Value = (int)(p.Fraction * 1000);
                Say($"{p.Sample.Percent:0} %  ·  {BatteryTestResult.Text(TimeSpan.FromSeconds(p.Sample.Second))}",
                    (p.Sample.RateMw.HasValue ? $"Puissance fournie : {p.Sample.RateMw / 1000:0.0} W   ·   " : "") + (p.Sample.Millivolts.HasValue ? $"Tension : {p.Sample.Millivolts / 1000:0.00} V   ·   " : "") + "Ne rebranchez pas le chargeur.", Theme.Text);
            });
            BatteryTestResult r = null; string error = null;
            try { r = await Task.Run(() => BatteryTest.Run(duration, _battery.FullChargeCapacity, _battery.DesignCapacity, progress, token)); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { error = ex.Message; }
            if (IsDisposed) return;
            _stop.Visible = false; _start.Visible = true; _start.Text = "Relancer"; _quick.Enabled = _full.Enabled = _saved.Enabled = true; _bar.Visible = false;
            if (r == null) { Say("Test impossible", error, Theme.Danger); return; }
            if (r.Verdict != BatteryTestVerdict.Inconclusive) Result = r;
            Say(r.Title, r.Detail + "\nVous pouvez rebrancher le chargeur.", ColorOf(r.Verdict));
        }

        internal static Color ColorOf(BatteryTestVerdict v) =>
            v == BatteryTestVerdict.Good ? Theme.Success : v == BatteryTestVerdict.Weak ? Theme.Warning : v == BatteryTestVerdict.Bad ? Theme.Danger : Theme.Muted;

        internal void LoadDemo()
        {
            _saved.Checked = true; _start.Visible = false; _stop.Visible = true; _bar.Visible = true; _bar.Value = 420;
            Say("93 %  ·  4 min", "Puissance fournie : 24,6 W   ·   Tension : 11,72 V   ·   Ne rebranchez pas le chargeur.", Theme.Text);
        }
    }
}
