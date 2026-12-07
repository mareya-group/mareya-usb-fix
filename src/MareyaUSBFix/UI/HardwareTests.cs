using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MareyaUSBFix.UI
{
    /// <summary>Résultat d'un test guidé : « Toutes les touches OK », « Aucun défaut »…</summary>
    public sealed class TestResult
    {
        public string Value { get; set; }
        public bool Ok { get; set; }
    }

    // =====================================================================================
    // Test du clavier : chaque touche pressée s'allume (positions physiques, clavier AZERTY)
    // =====================================================================================
    public sealed class KeyboardTestForm : Form, IMessageFilter
    {
        private sealed class Key
        {
            public string Label; public int Code; public float X, Y, W; public bool Pressed, Down;
        }

        private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        private readonly List<Key> _keys = new List<Key>();
        private readonly Label _count = new Label { AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, BackColor = Color.White };
        public TestResult Result { get; private set; }

        public KeyboardTestForm()
        {
            Text = "Test du clavier";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1180, 640);
            MinimumSize = new Size(900, 520);
            BackColor = Color.White;
            Font = Theme.Body;
            DoubleBuffered = true;
            Icon = Theme.AppIcon;
            BuildLayout();

            var intro = new Label
            {
                Text = "Appuyez sur chaque touche du clavier : elle devient verte. Les touches restées grises ne répondent pas.\n" +
                       "(La touche Windows peut ouvrir le menu Démarrer : refermez-le. La touche Fn ne se teste pas seule.)",
                AutoSize = true, Location = new Point(24, 16), ForeColor = Theme.Muted, BackColor = Color.White
            };
            Controls.Add(intro);
            _count.Location = new Point(24, 58);
            Controls.Add(_count);

            var ok = new ModernButton("Toutes les touches marchent", ButtonKind.Primary, Theme.Icons.Check);
            var ko = new ModernButton("Des touches ne marchent pas", ButtonKind.Danger, Theme.Icons.Warning);
            var reset = new ModernButton("Recommencer", ButtonKind.Secondary, Theme.Icons.Refresh);
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(20, 12, 20, 8), BackColor = Color.White };
            flow.Controls.AddRange(new Control[] { ok, ko, reset });
            Controls.Add(flow);
            foreach (Control c in flow.Controls) c.TabStop = false;

            ok.Click += (s, e) => { Result = new TestResult { Ok = true, Value = "Toutes les touches OK" }; Close(); };
            ko.Click += (s, e) =>
            {
                var missing = _keys.Where(k => !k.Pressed).Select(k => k.Label.Replace("\n", " ")).ToList();
                Result = new TestResult { Ok = false, Value = missing.Count > 0 && missing.Count <= 12 ? "Touches défectueuses : " + string.Join(", ", missing) : "Touches défectueuses" };
                Close();
            };
            reset.Click += (s, e) => { foreach (var k in _keys) { k.Pressed = false; k.Down = false; } UpdateCount(); Invalidate(); };

            Application.AddMessageFilter(this);
            FormClosed += (s, e) => Application.RemoveMessageFilter(this);
            UpdateCount();
        }

        // Codes = scancode (+0x100 pour les touches « étendues ») : indépendants de la langue du clavier
        private void BuildLayout()
        {
            var rows = new List<(string label, int code, float w)[]>
            {
                new[] { ("Échap",0x01,1f), ("F1",0x3B,1f), ("F2",0x3C,1f), ("F3",0x3D,1f), ("F4",0x3E,1f), ("F5",0x3F,1f), ("F6",0x40,1f), ("F7",0x41,1f), ("F8",0x42,1f), ("F9",0x43,1f), ("F10",0x44,1f), ("F11",0x57,1f), ("F12",0x58,1f), ("Impr",0x137,1f), ("Suppr",0x153,1f) },
                new[] { ("²",0x29,1f), ("1\n&",0x02,1f), ("2\né",0x03,1f), ("3\n\"",0x04,1f), ("4\n'",0x05,1f), ("5\n(",0x06,1f), ("6\n-",0x07,1f), ("7\nè",0x08,1f), ("8\n_",0x09,1f), ("9\nç",0x0A,1f), ("0\nà",0x0B,1f), ("°\n)",0x0C,1f), ("+\n=",0x0D,1f), ("Retour",0x0E,2f) },
                new[] { ("Tab",0x0F,1.5f), ("A",0x10,1f), ("Z",0x11,1f), ("E",0x12,1f), ("R",0x13,1f), ("T",0x14,1f), ("Y",0x15,1f), ("U",0x16,1f), ("I",0x17,1f), ("O",0x18,1f), ("P",0x19,1f), ("¨\n^",0x1A,1f), ("£\n$",0x1B,1f), ("Entrée",0x1C,1.5f) },
                new[] { ("Verr. Maj",0x3A,1.75f), ("Q",0x1E,1f), ("S",0x1F,1f), ("D",0x20,1f), ("F",0x21,1f), ("G",0x22,1f), ("H",0x23,1f), ("J",0x24,1f), ("K",0x25,1f), ("L",0x26,1f), ("M",0x27,1f), ("%\nù",0x28,1f), ("µ\n*",0x2B,1f), ("",0,1.25f) },
                new[] { ("Maj",0x2A,1.25f), (">\n<",0x56,1f), ("W",0x2C,1f), ("X",0x2D,1f), ("C",0x2E,1f), ("V",0x2F,1f), ("B",0x30,1f), ("N",0x31,1f), ("?\n,",0x32,1f), (".\n;",0x33,1f), ("/\n:",0x34,1f), ("§\n!",0x35,1f), ("Maj",0x36,2.75f) },
                new[] { ("Ctrl",0x1D,1.5f), ("Win",0x15B,1.25f), ("Alt",0x38,1.25f), ("Espace",0x39,4.5f), ("Alt Gr",0x138,1.25f), ("Ctrl",0x11D,1.25f), ("←",0x14B,1f), ("↑",0x148,1f), ("↓",0x150,1f), ("→",0x14D,1f) },
            };
            for (int r = 0; r < rows.Count; r++)
            {
                float x = 0;
                foreach (var (label, code, w) in rows[r])
                {
                    if (code != 0) _keys.Add(new Key { Label = label, Code = code, X = x, Y = r, W = w });
                    x += w;
                }
            }
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (!ContainsFocus && Form.ActiveForm != this) return false;
            int msg = m.Msg;
            if (msg != WM_KEYDOWN && msg != WM_SYSKEYDOWN && msg != WM_KEYUP && msg != WM_SYSKEYUP) return false;
            long lp = m.LParam.ToInt64();
            int scan = (int)((lp >> 16) & 0xFF);
            bool ext = ((lp >> 24) & 1) == 1;
            int code = scan | (ext ? 0x100 : 0);
            if ((int)m.WParam == 0x2C) code = 0x137; // Impr. écran
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            foreach (var k in _keys.Where(k => k.Code == code))
            {
                if (down) k.Pressed = true;
                k.Down = down;
            }
            UpdateCount();
            Invalidate();
            return true; // la touche ne déclenche rien d'autre (ni bouton, ni Alt+F4)
        }

        /// <summary>Démonstration (captures) : marque toutes les touches sauf celles indiquées.</summary>
        internal void DemoAllBut(params string[] missing)
        {
            foreach (var k in _keys) k.Pressed = !missing.Contains(k.Label);
            UpdateCount(); Invalidate();
        }

        private void UpdateCount() => _count.Text = $"{_keys.Count(k => k.Pressed)} / {_keys.Count} touches testées";

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            const float units = 15f;
            float left = 24, top = 92;
            float unit = (ClientSize.Width - 2 * left) / units;
            float rowH = Math.Min(unit, (ClientSize.Height - top - 80) / 6f);
            using (var f = new Font(Theme.Body.FontFamily, Math.Max(8f, rowH / 5f), FontStyle.Bold))
                foreach (var k in _keys)
                {
                    var rect = new RectangleF(left + k.X * unit + 3, top + k.Y * rowH + 3, k.W * unit - 6, rowH - 6);
                    Color back = k.Down ? Theme.Primary : k.Pressed ? Theme.Success : Theme.Surface;
                    Color fore = k.Pressed || k.Down ? Color.White : Theme.Text;
                    using (var path = Theme.Rounded(rect, 8))
                    {
                        using (var b = new SolidBrush(back)) g.FillPath(b, path);
                        using (var p = new Pen(k.Pressed ? back : Theme.Border, 1.5f)) g.DrawPath(p, path);
                    }
                    TextRenderer.DrawText(g, k.Label, f, Rectangle.Round(rect), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }

    // =====================================================================================
    // Test de l'écran : couleurs unies en plein écran pour repérer pixels morts, taches, lignes
    // =====================================================================================
    public sealed class ScreenTestForm : Form
    {
        private static readonly (Color c, string name)[] Steps =
        {
            (Color.White, "blanc"), (Color.Black, "noir"), (Color.Red, "rouge"), (Color.Lime, "vert"), (Color.Blue, "bleu"), (Color.FromArgb(128, 128, 128), "gris")
        };
        private int _step = -1;
        public TestResult Result { get; private set; }

        public ScreenTestForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            TopMost = true;
            KeyPreview = true;
            BackColor = Color.Black;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
            Click += (s, e) => Next();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Finish(); else Next(); };
        }

        private void Next()
        {
            _step++;
            if (_step >= Steps.Length) { Finish(); return; }
            BackColor = Steps[_step].c;
            Invalidate();
        }

        private void Finish()
        {
            Hide();
            var answer = MessageBox.Show("L'écran est-il parfait ?\n\nOui : aucun pixel mort, aucune tache, aucune ligne.\nNon : un défaut est visible.",
                "Test de l'écran", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) Result = new TestResult { Ok = true, Value = "Aucun défaut (pixels, taches, lignes)" };
            else if (answer == DialogResult.No) Result = new TestResult { Ok = false, Value = "Défaut visible à l'écran" };
            Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            string text = _step < 0
                ? "Test de l'écran\n\nCliquez ou appuyez sur une touche pour passer à la couleur suivante.\nCherchez les points qui ne changent pas de couleur, les taches et les lignes.\n\nÉchap : terminer"
                : $"{_step + 1}/{Steps.Length}";
            Color fore = _step < 0 ? Color.White : Steps[_step].c.GetBrightness() > 0.5f ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(70, 255, 255, 255);
            var flags = TextFormatFlags.HorizontalCenter | (_step < 0 ? TextFormatFlags.VerticalCenter : TextFormatFlags.Bottom) | TextFormatFlags.WordBreak;
            var rect = _step < 0 ? ClientRectangle : new Rectangle(0, 0, ClientSize.Width, ClientSize.Height - 20);
            TextRenderer.DrawText(e.Graphics, text, _step < 0 ? Theme.Heading : Theme.Small, rect, fore, flags);
        }
    }

    // =====================================================================================
    // Test du son : haut-parleur gauche, droit, puis micro (enregistrement de 3 s réécouté)
    // =====================================================================================
    public sealed class SoundTestForm : Form
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendString(string command, StringBuilder ret, int retLen, IntPtr callback);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern bool mciGetErrorString(int error, StringBuilder text, int len);
        [DllImport("winmm.dll")] private static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll")] private static extern int waveInGetNumDevs();

        private readonly CheckBox _left = new CheckBox { Text = "J'entends le son à GAUCHE", AutoSize = true };
        private readonly CheckBox _right = new CheckBox { Text = "J'entends le son à DROITE", AutoSize = true };
        private readonly CheckBox _mic = new CheckBox { Text = "J'entends ma voix (micro OK)", AutoSize = true };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(510, 0) };
        public TestResult Sound { get; private set; }
        public TestResult Mic { get; private set; }

        public SoundTestForm()
        {
            Text = "Test du son et du micro";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 380);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Color.White; Font = Theme.Body; Icon = Theme.AppIcon;

            var bL = new ModernButton("Son à gauche", ButtonKind.Secondary, Theme.Icons.Speed);
            var bR = new ModernButton("Son à droite", ButtonKind.Secondary, Theme.Icons.Speed);
            var bM = new ModernButton("Tester le micro (3 s)", ButtonKind.Secondary, Theme.Icons.Search);
            var done = new ModernButton("Enregistrer le résultat", ButtonKind.Primary, Theme.Icons.Check);
            Controls.Add(new Label { Text = "Montez le volume, puis lancez chaque test.", AutoSize = true, Location = new Point(24, 18), ForeColor = Theme.Muted });
            bL.Location = new Point(24, 52); _left.Location = new Point(250, 60);
            bR.Location = new Point(24, 108); _right.Location = new Point(250, 116);
            bM.Location = new Point(24, 176); _mic.Location = new Point(250, 184);
            _status.Location = new Point(24, 236);
            done.Location = new Point(24, 300);
            Controls.AddRange(new Control[] { bL, _left, bR, _right, bM, _mic, _status, done });

            bL.Click += (s, e) => Play(left: true);
            bR.Click += (s, e) => Play(left: false);
            bM.Click += (s, e) => TestMic();
            done.Click += (s, e) =>
            {
                Sound = new TestResult
                {
                    Ok = _left.Checked && _right.Checked,
                    Value = _left.Checked && _right.Checked ? "Haut-parleurs gauche et droit OK"
                          : _left.Checked ? "Haut-parleur DROIT muet" : _right.Checked ? "Haut-parleur GAUCHE muet" : "Pas de son"
                };
                Mic = new TestResult { Ok = _mic.Checked, Value = _mic.Checked ? "Micro OK" : "Micro muet ou non testé" };
                Close();
            };
        }

        private void Play(bool left)
        {
            if (waveOutGetNumDevs() == 0)
            {
                _status.Text = "Aucune sortie audio : pilote du son absent ou haut-parleurs désactivés (Gestionnaire de périphériques).";
                _status.ForeColor = Theme.Danger; return;
            }
            _status.Text = left ? "Lecture du son à GAUCHE…" : "Lecture du son à DROITE…"; _status.ForeColor = Theme.Primary; Refresh();
            try
            {
                PlayTone(left);
                _status.Text = "Son joué. Rien entendu ? Vérifiez le volume (et qu'il n'est pas coupé), puis recommencez.";
                _status.ForeColor = Theme.Muted;
            }
            catch (Exception ex)
            {
                _status.Text = "Lecture impossible : " + ex.Message; _status.ForeColor = Theme.Danger;
                try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
            }
        }

        private string MciError(int code)
        {
            var sb = new StringBuilder(256);
            return mciGetErrorString(code, sb, sb.Capacity) ? sb.ToString() : "erreur " + code;
        }

        /// <summary>Son de 1,2 s sur une seule voie (WAV stéréo généré en mémoire).</summary>
        private static void PlayTone(bool left)
        {
            const int rate = 44100; int n = rate * 6 / 5;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                int data = n * 4;
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + data); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(data);
                for (int i = 0; i < n; i++)
                {
                    double env = Math.Min(1, Math.Min(i, n - i) / 2000.0);
                    short v = (short)(Math.Sin(2 * Math.PI * (i % (rate / 2) < rate / 4 ? 660 : 880) * i / rate) * 12000 * env);
                    w.Write(left ? v : (short)0); w.Write(left ? (short)0 : v);
                }
                ms.Position = 0;
                using (var p = new SoundPlayer(ms)) p.PlaySync();
            }
        }

        private void TestMic()
        {
            string file = Path.Combine(Path.GetTempPath(), "mareya-micro.wav");
            try
            {
                if (waveInGetNumDevs() == 0) { _status.Text = "Aucun micro détecté : pilote absent ou micro désactivé."; _status.ForeColor = Theme.Danger; return; }
                mciSendString("close mareyarec", null, 0, IntPtr.Zero);
                int err = mciSendString("open new type waveaudio alias mareyarec", null, 0, IntPtr.Zero);
                if (err != 0) { _status.Text = "Micro inaccessible : " + MciError(err) + " (Paramètres Windows → Confidentialité → Microphone)."; _status.ForeColor = Theme.Danger; return; }
                mciSendString("set mareyarec bitspersample 16 channels 1 samplespersec 22050", null, 0, IntPtr.Zero);
                _status.Text = "Parlez maintenant… (3 secondes)"; _status.ForeColor = Theme.Primary; Refresh();
                err = mciSendString("record mareyarec", null, 0, IntPtr.Zero);
                if (err != 0) { mciSendString("close mareyarec", null, 0, IntPtr.Zero); _status.Text = "Enregistrement impossible : " + MciError(err); _status.ForeColor = Theme.Danger; return; }
                System.Threading.Thread.Sleep(3000);
                mciSendString("stop mareyarec", null, 0, IntPtr.Zero);
                mciSendString($"save mareyarec \"{file}\"", null, 0, IntPtr.Zero);
                mciSendString("close mareyarec", null, 0, IntPtr.Zero);
                _status.Text = "Réécoute de l'enregistrement…"; Refresh();
                if (!File.Exists(file)) { _status.Text = "Rien n'a été enregistré : le micro ne répond pas."; _status.ForeColor = Theme.Danger; return; }
                using (var p = new SoundPlayer(file)) p.PlaySync();
                _status.Text = "Avez-vous entendu votre voix ? Cochez la case si oui."; _status.ForeColor = Theme.Muted;
            }
            catch (Exception ex) { _status.Text = "Test du micro impossible : " + ex.Message; }
            finally { try { File.Delete(file); } catch { } }
        }
    }

    // =====================================================================================
    // Webcam : ouvre l'application Caméra de Windows, puis demande le résultat
    // =====================================================================================
    public static class WebcamTest
    {
        public static TestResult Run(IWin32Window owner)
        {
            try { Process.Start(new ProcessStartInfo("microsoft.windows.camera:") { UseShellExecute = true }); }
            catch
            {
                MessageBox.Show(owner, "L'application Caméra de Windows ne s'ouvre pas sur cet ordinateur.", "Test de la webcam", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new TestResult { Ok = false, Value = "Non testée (application Caméra absente)" };
            }
            var a = MessageBox.Show(owner, "L'application Caméra s'est ouverte.\n\nVoyez-vous une image nette ?", "Test de la webcam", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            try { foreach (var p in Process.GetProcessesByName("WindowsCamera")) p.CloseMainWindow(); } catch { }
            return a == DialogResult.Yes ? new TestResult { Ok = true, Value = "Image OK" }
                 : a == DialogResult.No ? new TestResult { Ok = false, Value = "Pas d'image ou image floue" } : null;
        }
    }

    // =====================================================================================
    // Test d'endurance : processeur à 100 %, mémoire testée, fréquence et température suivies
    // =====================================================================================
    public sealed class StressTestForm : Form
    {
        private readonly RadioButton _r2 = new RadioButton { Text = "2 min (contrôle rapide)", AutoSize = true };
        private readonly RadioButton _r5 = new RadioButton { Text = "5 min (conseillé)", AutoSize = true, Checked = true };
        private readonly RadioButton _r15 = new RadioButton { Text = "15 min (PC qui chauffe ou plante)", AutoSize = true };
        private readonly ModernButton _start = new ModernButton("Lancer le test", ButtonKind.Primary, Theme.Icons.Speed);
        private readonly ModernButton _stop = new ModernButton("Arrêter", ButtonKind.Secondary, Theme.Icons.Stop) { Visible = false };
        private readonly SlimProgress _bar = new SlimProgress { Width = 560, Visible = false };
        private readonly Label _live = new Label { AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, MaximumSize = new Size(560, 0) };
        private readonly Label _result = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(560, 0) };
        private System.Threading.CancellationTokenSource _cts;
        public TestResult Cpu { get; private set; }
        public TestResult Ram { get; private set; }

        public StressTestForm()
        {
            Text = "Test d'endurance";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(610, 420);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Color.White; Font = Theme.Body; Icon = Theme.AppIcon;

            Controls.Add(new Label
            {
                Text = "Le processeur tourne à 100 % sur tous ses cœurs et une grande partie de la mémoire est testée. " +
                       "Le logiciel vérifie que les calculs restent justes et que le processeur ne ralentit pas en chauffant.\n" +
                       "Branchez le chargeur et fermez les autres programmes. L'ordinateur va chauffer et ventiler : c'est normal.",
                Location = new Point(24, 16), MaximumSize = new Size(560, 0), AutoSize = true, ForeColor = Theme.Muted
            });
            _r2.Location = new Point(24, 98); _r5.Location = new Point(24, 124); _r15.Location = new Point(24, 150);
            _start.Location = new Point(24, 190); _stop.Location = new Point(24, 190);
            _bar.Location = new Point(24, 246);
            _live.Location = new Point(24, 262);
            _result.Location = new Point(24, 300);
            Controls.AddRange(new Control[] { _r2, _r5, _r15, _start, _stop, _bar, _live, _result });

            _start.Click += async (s, e) => await RunAsync();
            _stop.Click += (s, e) => _cts?.Cancel();
            FormClosing += (s, e) => _cts?.Cancel();
        }

        private async System.Threading.Tasks.Task RunAsync()
        {
            var duration = TimeSpan.FromMinutes(_r2.Checked ? 2 : _r15.Checked ? 15 : 5);
            _cts = new System.Threading.CancellationTokenSource();
            _start.Visible = false; _stop.Visible = true; _r2.Enabled = _r5.Enabled = _r15.Enabled = false;
            _bar.Visible = true; _bar.Value = 0; _result.Text = "";
            // Le temps restant s'affiche toutes les demi-secondes, même si les mesures tardent
            var chrono = System.Diagnostics.Stopwatch.StartNew();
            string mesures = "Démarrage du test…";
            var tick = new Timer { Interval = 500 };
            tick.Tick += (s, e) =>
            {
                var rest = duration - chrono.Elapsed; if (rest < TimeSpan.Zero) rest = TimeSpan.Zero;
                _bar.Value = (int)Math.Min(1000, chrono.Elapsed.TotalSeconds * 1000 / duration.TotalSeconds);
                _live.Text = $"Reste {(int)rest.TotalMinutes}:{rest.Seconds:00}   ·   " + mesures;
            };
            tick.Start();
            var prog = new Progress<Core.StressProgress>(p =>
            {
                mesures = (p.PerfPercent > 0 ? $"Vitesse du processeur : {p.PerfPercent:0} %" : "Processeur à 100 %")
                    + (p.TemperatureC.HasValue ? $"   ·   {p.TemperatureC} °C" : "")
                    + (p.RamTestedMB > 0 ? $"   ·   {p.RamTestedMB} Mo de RAM testés" : "")
                    + (p.CpuErrors + p.RamErrors > 0 ? $"\nERREURS : {p.CpuErrors} de calcul, {p.RamErrors} de mémoire" : "");
                _live.ForeColor = p.CpuErrors + p.RamErrors > 0 ? Theme.Danger : Theme.Text;
            });
            Core.StressResult r = null;
            try { r = await System.Threading.Tasks.Task.Run(() => Core.StressTest.Run(duration, prog, _cts.Token)); }
            catch (Exception ex) { _result.Text = "Test impossible : " + ex.Message; }
            tick.Stop(); tick.Dispose();
            if (IsDisposed) return;
            _stop.Visible = false; _start.Visible = true; _start.Text = "Relancer"; _r2.Enabled = _r5.Enabled = _r15.Enabled = true;
            if (r == null) return;
            if (r.Cancelled && r.Duration.TotalSeconds < 60) { _result.Text = "Test arrêté trop tôt : pas de résultat."; return; }
            _bar.Value = 1000;
            _result.ForeColor = r.Unstable ? Theme.Danger : r.Throttles ? Theme.Warning : Theme.Success;
            _result.Font = Theme.Bold;
            _result.Text = r.Verdict + $" ({(int)r.Duration.TotalMinutes} min)\n" + r.Detail;
            Cpu = new TestResult
            {
                Ok = !r.Unstable && !r.Throttles,
                Value = r.Verdict + $" ({(int)Math.Round(r.Duration.TotalMinutes)} min)" + (r.PerfStart > 1 ? $", vitesse {r.PerfStart:0} % → {r.PerfEnd:0} %" : "") + (r.MaxTemperatureC.HasValue ? $", max {r.MaxTemperatureC} °C" : "")
            };
            if (r.RamTestedMB > 0)
                Ram = new TestResult { Ok = r.RamErrors == 0, Value = r.RamErrors == 0 ? $"{r.RamTestedMB} Mo testés sans erreur" : $"{r.RamErrors} erreur(s) sur {r.RamTestedMB} Mo : barrette à vérifier" };
            Core.WorkshopLog.Add("Endurance", Environment.MachineName, Cpu.Value + (Ram != null ? " · RAM : " + Ram.Value : ""));
        }
    }
}
