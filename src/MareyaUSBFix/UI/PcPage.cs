using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;
using CheckState = MareyaUSBFix.Core.CheckState;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Fiche PC » : la configuration complète de l'ordinateur, à imprimer ou envoyer au client.</summary>
    public sealed class PcPage : UserControl
    {
        internal const string PcIcon = "";

        private readonly ModernButton _analyse = new ModernButton("Analyser l'ordinateur", ButtonKind.Primary, PcIcon);
        private readonly ModernButton _sheet = new ModernButton("Fiche à envoyer", ButtonKind.Secondary, BatteryPage.ReportIcon);
        private readonly Banner _banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 14) };
        private readonly FlowLayoutPanel _tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, WrapContents = true };
        private PcInfo _last;
        private List<CheckItem> _checks = new List<CheckItem>();
        private readonly Dictionary<string, TestResult> _tests = new Dictionary<string, TestResult>();
        private static readonly string[] TestOrder = { "Endurance", "Mémoire (RAM)", "Clavier", "Écran", "Son", "Micro", "Webcam" };

        public bool Busy { get; private set; }
        /// <summary>Clic sur la tuile Batterie : ouvrir l'onglet Batterie pour le détail.</summary>
        public event Action OpenBattery;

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

            // Tests guidés (le technicien teste, le logiciel note)
            var tests = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 10), Margin = new Padding(0, 0, 0, 14) };
            var tflow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.White };
            var tLabel = new Label { Text = "Tests :", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = new Padding(0, 10, 8, 0) };
            var bKey = new ModernButton("Clavier", ButtonKind.Secondary, "\uE765");
            var bScreen = new ModernButton("Écran", ButtonKind.Secondary, "\uE7F4");
            var bSound = new ModernButton("Son", ButtonKind.Secondary, "\uE767");
            var bStress = new ModernButton("Endurance", ButtonKind.Secondary, Theme.Icons.Speed);
            var bCam = new ModernButton("Webcam", ButtonKind.Secondary, "\uE722");
            tflow.Controls.AddRange(new Control[] { tLabel, bStress, bKey, bScreen, bSound, bCam });
            bStress.Click += (s, e) => { using (var f = new StressTestForm()) { f.ShowDialog(FindForm()); if (f.Cpu != null) { SetTest("Endurance", f.Cpu); if (f.Ram != null) SetTest("Mémoire (RAM)", f.Ram); } } };
            tests.Controls.Add(tflow);
            bKey.Click += (s, e) => { using (var f = new KeyboardTestForm()) { f.ShowDialog(FindForm()); if (f.Result != null) SetTest("Clavier", f.Result); } };
            bScreen.Click += (s, e) => { using (var f = new ScreenTestForm()) { f.ShowDialog(FindForm()); if (f.Result != null) SetTest("Écran", f.Result); } };
            bSound.Click += (s, e) => { using (var f = new SoundTestForm()) { f.ShowDialog(FindForm()); if (f.Sound != null) { SetTest("Son", f.Sound); SetTest("Micro", f.Mic); } } };
            bCam.Click += (s, e) => { var r = WebcamTest.Run(FindForm()); if (r != null) SetTest("Webcam", r); };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_banner, 0, 1);
            layout.Controls.Add(tests, 0, 2);
            layout.Controls.Add(details, 0, 3);
            Controls.Add(layout);

            _analyse.Click += async (s, e) => await AnalyseAsync();
            _sheet.Click += (s, e) => { if (_last != null) ClientReport.Create(FindForm(), BuildSheet(_last, _checks, _tests), forSale: true); };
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
                _checks = await Task.Run(() => PcChecks.Run());
                Show(pc);
                var parts = new List<string> { pc.Cpu, pc.RamBytes > 0 ? $"{Math.Round(pc.RamBytes / 1073741824.0)} Go" : null, pc.Disks.Count > 0 ? pc.Disks[0].Split(new[] { "  (" }, StringSplitOptions.None)[0] : null, pc.BatteryText != null ? "batterie " + pc.BatteryText : null };
                foreach (var c in _checks.Where(c => c.State == CheckState.Bad)) parts.Add(c.Name + " : " + c.Value);
                WorkshopLog.Add("Fiche PC", pc.Title + (pc.SerialNumber != null ? " n° " + pc.SerialNumber : ""), string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x))));
            }
            catch (Exception ex) { _banner.Set(BannerKind.Danger, "Lecture impossible.", ex.Message); }
            finally { Busy = false; _analyse.Enabled = true; UseWaitCursor = false; }
        }

        private void SetTest(string name, TestResult r)
        {
            if (r == null) return;
            _tests[name] = r;
            if (_last != null) Show(_last);
        }

        private static Color? StateColor(CheckState st) =>
            st == CheckState.Ok ? Theme.Success : st == CheckState.Warning ? Theme.Warning : st == CheckState.Bad ? Theme.Danger : (Color?)Theme.Muted;

        private void Section(string title)
        {
            bool first = _tiles.Controls.Count == 0;
            var l = new Label { Text = title, AutoSize = false, Width = Math.Max(300, _tiles.ClientSize.Width - 30), Height = first ? 24 : 34, Font = Theme.Bold, ForeColor = Theme.Text, BackColor = Color.White, Margin = new Padding(2, first ? 0 : 4, 0, 4), TextAlign = ContentAlignment.BottomLeft };
            if (_tiles.Controls.Count > 0) _tiles.SetFlowBreak(_tiles.Controls[_tiles.Controls.Count - 1], true);
            _tiles.Controls.Add(l);
            _tiles.SetFlowBreak(l, true);
        }

        private void Show(PcInfo pc)
        {
            _last = pc;
            _sheet.Enabled = true;
            _tiles.SuspendLayout();
            _tiles.Controls.Clear();
            Section("Matériel");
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
            Tile("Processeur", pc.Cpu, string.Join(" · ", new[] { pc.CpuGeneration, pc.Cores > 0 ? $"{pc.Cores} cœurs, {pc.Threads} threads" : null }.Where(x => !string.IsNullOrEmpty(x))), null, wide);
            Tile("Mémoire (RAM)", pc.RamBytes > 0 ? $"{Math.Round(pc.RamBytes / 1073741824.0)} Go" : null,
                 string.Join(" · ", new[] { (pc.RamType + (pc.RamSpeed > 0 ? $" {pc.RamSpeed} MHz" : "")).Trim(), pc.RamSlots > 0 ? $"{pc.RamModules}/{pc.RamSlots} slots" : null }.Where(x => !string.IsNullOrEmpty(x))));
            Tile("Santé du disque", pc.SystemDiskPercent.HasValue ? $"{pc.SystemDiskPercent} %" : pc.SystemDiskHealth, "",
                 pc.SystemDiskPercent.HasValue ? HealthGauge.ColorFor(pc.SystemDiskPercent)
                 : pc.SystemDiskHealth == "Bon état" ? Theme.Success : pc.SystemDiskHealth == "À surveiller" ? Theme.Warning : (Color?)null);
            foreach (var d in pc.Disks) Tile("Disque", d.Split(new[] { "  (" }, StringSplitOptions.None)[0], d.Contains("  (") ? d.Substring(d.IndexOf("  (") + 3).TrimEnd(')') : "", null, wide);
            var bat = pc.Battery?.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
            var tested = BatteryTest.Last;
            Tile("Batterie", bat?.HealthPercent != null ? $"{bat.HealthPercent} %" : bat != null || pc.Battery == null ? pc.BatteryText : null,
                 tested == null ? bat != null ? "déclarés, non testée ›" : "" : tested.Verdict == BatteryTestVerdict.Good ? "tient la charge ›" : tested.Verdict == BatteryTestVerdict.Weak ? "fragile au test ›" : "DÉFECTUEUSE au test ›",
                 tested != null ? BatteryTestForm.ColorOf(tested.Verdict) : bat?.HealthPercent >= 80 ? Theme.PrimaryDark : HealthGauge.ColorFor(bat?.HealthPercent));
            if (bat != null && _tiles.Controls[_tiles.Controls.Count - 1] is StatTile bt)
            {
                bt.Cursor = Cursors.Hand;
                bt.Click += (s, e) => OpenBattery?.Invoke();
            }
            if (pc.GpuDetails.Count > 0)
                foreach (var g in pc.GpuDetails)
                {
                    string mem = g.VramBytes >= 512L * 1024 * 1024 ? $"{Math.Round(g.VramBytes / 1073741824.0 * 2) / 2:0.#} Go de mémoire vidéo" : null;
                    string hint = g.Dedicated ? string.Join(" · ", new[] { "carte dédiée", mem, g.TemperatureC.HasValue ? $"{g.TemperatureC} °C" : null }.Where(x => x != null)) : "intégrée au processeur";
                    Tile("Carte graphique", g.Name, hint, g.Dedicated ? Theme.Primary : (Color?)null, wide);
                }
            else foreach (var g in pc.Gpus) Tile("Carte graphique", g, "", null, wide);
            Tile("Écran", pc.Resolution, "résolution actuelle");
            {
                string win = pc.WindowsName ?? pc.Windows ?? "", ver = pc.WindowsBuild != null ? "build " + pc.WindowsBuild : "";
                string act = pc.Activated == true ? "activé" : pc.Activated == false ? "NON activé" : "";
                Tile("Windows", win, string.Join(" · ", new[] { ver, act }.Where(x => x.Length > 0)),
                     pc.Activated == false ? Theme.Danger : (Color?)null, wide);
            }
            if (_checks.Count > 0)
            {
                Section("Contrôles avant vente");
                foreach (var c in _checks) Tile(c.Name, c.Value, c.Detail ?? "", StateColor(c.State), c.Name == "Verrou entreprise" || c.Name == "Pilotes" || c.Name == "Windows 11" && c.State != CheckState.Ok ? wide : 0);
            }
            Section("Tests guidés" + (_tests.Count == 0 ? " (boutons ci-dessus)" : ""));
            foreach (var name in TestOrder)
            {
                if (_tests.TryGetValue(name, out var t)) Tile(name, t.Ok ? "OK" : "Défaut", t.Value, t.Ok ? Theme.Success : Theme.Danger, wide);
                else Tile(name, "Non testé", "", Theme.Muted);
            }
            _tiles.ResumeLayout();
            _tiles.AutoScrollPosition = Point.Empty;

            var lockC = _checks.FirstOrDefault(c => c.Name == "Verrou entreprise" && c.State == CheckState.Bad);
            var bios = _checks.FirstOrDefault(c => c.Name == "Mot de passe BIOS" && c.State == CheckState.Bad);
            var drv = _checks.FirstOrDefault(c => c.Name == "Pilotes" && c.State == CheckState.Bad);
            if (lockC != null) _banner.Set(BannerKind.Danger, "PC encore lié à une entreprise : ne pas vendre en l'état", lockC.Detail + ". Après une réinitialisation, il peut exiger le compte de l'entreprise.");
            else if (bios != null) _banner.Set(BannerKind.Warning, pc.Title + " : mot de passe BIOS présent", "Retirez-le avant la vente (sinon le client ne pourra rien régler).");
            else if (drv != null) _banner.Set(BannerKind.Warning, pc.Title + " : pilotes à installer", drv.Detail);
            else if (pc.Activated == false) _banner.Set(BannerKind.Warning, pc.Title, "Windows n'est pas activé : à régler avant la vente.");
            else if (pc.SystemDiskPercent < 50 || bat?.HealthPercent < 60 || BatteryTest.Last?.Verdict == BatteryTestVerdict.Bad) _banner.Set(BannerKind.Warning, pc.Title, "Un composant est usé (disque ou batterie) : voir les détails.");
            else _banner.Set(BannerKind.Success, pc.Title, "Configuration lue. Cliquez sur « Fiche à envoyer » pour la partager ou l'imprimer.");
        }

        internal static ClientReport BuildSheet(PcInfo pc)
        {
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
               .Row("Génération", pc.CpuGeneration)
               .Row("Mémoire (RAM)", pc.RamText);
            foreach (var d in pc.Disks) rep.Row("Stockage", d.Split(new[] { "  (" }, StringSplitOptions.None)[0]);
            rep.Row("Santé du disque", pc.SystemDiskHealth)
               .Row("Batterie", pc.BatteryText);
            foreach (var g in pc.Gpus) rep.Row("Carte graphique", g);
            rep.Row("Écran", pc.Resolution)
               .Row("Windows", (pc.WindowsName ?? pc.Windows) == null ? null : (pc.WindowsName ?? pc.Windows) + (pc.Activated == true ? " — activé" : pc.Activated == false ? " — non activé" : ""))
               .Row("N° de série", pc.SerialNumber);
            AddDefaultNotes(rep, pc);
            return rep;
        }

        internal static ClientReport BuildSheet(PcInfo pc, List<CheckItem> checks, Dictionary<string, TestResult> tests)
        {
            var rep = BuildSheet(pc);
            var notes = rep.Notes.ToList();
            rep.Notes.Clear();
            foreach (var c in checks ?? new List<CheckItem>())
            {
                if (c.State == CheckState.Unknown) continue;
                string v = c.Name == "Verrou entreprise" && c.State == CheckState.Ok ? "Aucun (PC libre)" : c.Value;
                rep.Row(c.Name, v);
            }
            var done = new List<string>();
            foreach (var name in TestOrder)
                if (tests != null && tests.TryGetValue(name, out var t)) { rep.Row(name, t.Value); done.Add(name.ToLowerInvariant()); }
            if (done.Count > 0) rep.Notes.Add("Testé à la main par notre technicien : " + string.Join(", ", done) + ".");
            rep.Notes.AddRange(notes);
            return rep;
        }

        private static void AddDefaultNotes(ClientReport rep, PcInfo pc)
        {
            var bat = pc.Battery?.Batteries.FirstOrDefault(x => x.DesignCapacity > 0);
            rep.Notes.Add("Disque et système vérifiés avec Mareya USB Fix" + (bat == null ? "." : BatteryTest.Last != null ? ", batterie testée." : ". Batterie : capacité déclarée, non testée."));
            if (bat?.HealthPercent < 60 || BatteryTest.Last?.Verdict == BatteryTestVerdict.Bad) rep.Notes.Add("Batterie à remplacer : une batterie neuve est disponible en boutique.");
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
                Windows = "Windows 11 Professionnel 24H2 (64 bits) — build 26100.2605", WindowsName = "Windows 11 Professionnel 24H2", WindowsBuild = "26100.2605", Activated = true
            };
            pc.Disks.Add("SSD NVMe 256 Go  (SAMSUNG MZVLB256HAHQ)");
            pc.GpuDetails.Add(new GpuInfo { Name = "Intel UHD Graphics 620" });
            pc.GpuDetails.Add(new GpuInfo { Name = "NVIDIA GeForce MX150", VramBytes = 2L * 1073741824, TemperatureC = 41 });
            foreach (var g in pc.GpuDetails) pc.Gpus.Add(g.Text);
            var b = new BatteryReport { ComputerModel = pc.Title };
            b.Batteries.Add(new BatteryInfo { Name = "HSTNN-DB8K", DesignCapacity = 50000, FullChargeCapacity = 44100 });
            pc.Battery = b;
            return pc;
        }

        internal static List<CheckItem> DemoChecks() => new List<CheckItem>
        {
            new CheckItem { Name = "Pilotes", Value = "Tous installés", State = CheckState.Ok },
            new CheckItem { Name = "Verrou entreprise", Value = "Aucun", Detail = "PC libre", State = CheckState.Ok },
            new CheckItem { Name = "BitLocker", Value = "Désactivé", State = CheckState.Ok },
            new CheckItem { Name = "Mot de passe BIOS", Value = "Aucun", State = CheckState.Ok },
            new CheckItem { Name = "Wi-Fi", Value = "Présent", Detail = "Intel Wireless-AC 8265", State = CheckState.Ok },
            new CheckItem { Name = "Bluetooth", Value = "Présent", State = CheckState.Ok },
            new CheckItem { Name = "Webcam", Value = "Présent", Detail = "HP HD Camera", State = CheckState.Ok },
        };

        internal static Dictionary<string, TestResult> DemoTests() => new Dictionary<string, TestResult>
        {
            ["Endurance"] = new TestResult { Ok = true, Value = "Stable sous charge (5 min), vitesse 112 % → 108 %, max 78 °C" },
            ["Mémoire (RAM)"] = new TestResult { Ok = true, Value = "9 600 Mo testés sans erreur" },
            ["Clavier"] = new TestResult { Ok = true, Value = "Toutes les touches OK" },
            ["Écran"] = new TestResult { Ok = true, Value = "Aucun défaut (pixels, taches, lignes)" },
            ["Son"] = new TestResult { Ok = true, Value = "Haut-parleurs gauche et droit OK" },
        };

        internal void LoadDemo()
        {
            _checks = DemoChecks();
            foreach (var kv in DemoTests()) _tests[kv.Key] = kv.Value;
            Show(DemoPc());
        }
    }
}
