using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MareyaUSBFix.Core;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « Effacement » : effacement définitif d'une clé ou d'un disque, avec certificat pour le client.</summary>
    public sealed class WipePage : UserControl
    {
        internal const string WipeIcon = "\uE74D";

        private readonly ModernButton _wipe = new ModernButton("Effacer définitivement", ButtonKind.Danger, WipeIcon);
        private readonly ModernButton _stop = new ModernButton("Arrêter", ButtonKind.Secondary, Theme.Icons.Stop) { Visible = false };
        private readonly ModernButton _cert = new ModernButton("Certificat d'effacement", ButtonKind.Secondary, BatteryPage.ReportIcon) { Visible = false };
        private readonly CheckBox _verify = new CheckBox { Text = "Relire et vérifier (2× plus long)", Checked = true, AutoSize = true, BackColor = Color.White, Margin = new Padding(12, 12, 0, 0) };
        private readonly Banner _banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly SlimProgress _progress = new SlimProgress { Dock = DockStyle.Top, Visible = false };
        private readonly Label _status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 26, Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Theme.Background, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label _info = new Label { Dock = DockStyle.Fill, Font = Theme.Body, ForeColor = Theme.Text, BackColor = Color.White };
        private CancellationTokenSource _cts;
        private DriveEntry _drive;
        private WipeResult _last;
        private bool _showResult;

        public bool Busy { get; private set; }
        public event Action BusyChanged;

        public WipePage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;

            var actions = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 14) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.White };
            flow.Controls.AddRange(new Control[] { _wipe, _stop, _cert, _verify });
            actions.Controls.Add(flow);

            var statusHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(0, 0, 0, 10) };
            statusHost.Controls.Add(_status);
            statusHost.Controls.Add(_progress);

            var details = new Card { Dock = DockStyle.Fill, Title = "Comment ça marche", Padding = new Padding(18, 46, 18, 14), Margin = new Padding(0) };
            _info.Text =
                "1. Le support est formaté (son contenu disparaît de la liste).\n" +
                "2. Tout son espace est ensuite rempli de données aléatoires : les anciens fichiers sont écrasés, " +
                "ils ne peuvent plus être récupérés par un logiciel de récupération.\n" +
                "3. Les données de remplissage sont supprimées : le support est rendu vide et prêt à l'emploi.\n\n" +
                "Durée : environ 1 heure pour 100 Go en USB 3, plusieurs heures en USB 2. La vérification double ce temps ; elle est recommandée pour un certificat.\n" +
                "Le disque de Windows et la clé d'où tourne le logiciel ne peuvent pas être effacés.\n" +
                "Pour un SSD, l'écrasement efface tout ce qui est accessible ; certaines cellules de réserve internes " +
                "ne peuvent être vidées que par l'outil du fabricant.";
            details.Controls.Add(_info);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Background };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(_banner, 0, 1);
            layout.Controls.Add(statusHost, 0, 2);
            layout.Controls.Add(details, 0, 3);
            Controls.Add(layout);

            _wipe.Click += async (s, e) => await WipeAsync();
            _stop.Click += (s, e) => { _cts?.Cancel(); _stop.Enabled = false; _status.Text = "Arrêt en cours…"; };
            _cert.Click += (s, e) => { if (_last != null) ClientReport.Create(FindForm(), BuildCertificate(_last)); };
            UpdateView();
        }

        public void SetDrive(DriveEntry drive)
        {
            if (Busy) return;
            if (_last != null && !string.Equals(drive?.Root, _drive?.Root, StringComparison.OrdinalIgnoreCase))
            {
                // un autre disque est choisi : le résultat précédent s'efface de l'écran, mais son certificat reste disponible
                _showResult = false;
                _progress.Visible = false;
                _status.Text = _cert.Visible ? $"Certificat disponible : {_last.Kind} {_last.Root.TrimEnd('\\')}, effacement du {_last.End:dd/MM à HH:mm}." : "";
            }
            _drive = drive;
            UpdateView();
        }

        private void UpdateView()
        {
            string refusal = _drive == null ? null : _drive.Unreadable ? "Windows ne peut pas le lire. Récupérez les fichiers si besoin, formatez-le dans l'Explorateur, puis revenez l'effacer." : SecureWipe.Refusal(_drive.Root);
            _wipe.Enabled = !Busy && _drive != null && refusal == null;
            _verify.Enabled = !Busy;
            if (Busy) return;
            if (_showResult) return;
            if (_drive == null) _banner.Set(BannerKind.Info, "Choisissez la clé ou le disque à effacer", "Tout son contenu sera détruit définitivement.");
            else if (refusal != null) _banner.Set(BannerKind.Neutral, $"{_drive.Letter} ne peut pas être effacé", refusal);
            else _banner.Set(BannerKind.Warning, $"Effacer {_drive.Kind} {_drive.Letter} « {_drive.Name} » ({_drive.Total / 1e9:0} Go)",
                "Tout son contenu sera détruit sans retour possible. Sauvegardez d'abord ce qui doit l'être.");
        }

        internal void CancelWork() => _cts?.Cancel();

        private void SetBusy(bool b)
        {
            Busy = b;
            _wipe.Visible = !b; _stop.Visible = b; _stop.Enabled = b;
            if (b) _cert.Visible = false;
            UpdateView();
            BusyChanged?.Invoke();
        }

        private async Task WipeAsync()
        {
            var d = _drive;
            if (d == null || Busy) return;
            int others = await Task.Run(() => SecureWipe.OtherPartitions(d.Root));
            if (Busy || _drive != d) return; // le choix a changé pendant la lecture
            string scope = others > 0 ? $"\n\nAttention : ce disque a {others} autre(s) partition(s), qui ne seront PAS effacées." : "";
            // Confirmation forte : taper la lettre du lecteur
            using (var dlg = new Form
            {
                Text = "Effacement définitif", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(470, 250), Font = Theme.Body, BackColor = Color.White
            })
            {
                var l = new Label { Text = $"Tout le contenu de {d.Letter} « {d.Name} » ({d.Total / 1e9:0} Go) va être DÉTRUIT, sans retour possible.{scope}\n\nPour confirmer, tapez la lettre du lecteur : {d.Letter.TrimEnd(':')}",
                                    Location = new Point(20, 16), Size = new Size(430, 126) };
                var t = new TextBox { Location = new Point(20, 148), Width = 80, MaxLength = 2, CharacterCasing = CharacterCasing.Upper, Font = Theme.Heading };
                var ok = new Button { Text = "Effacer", DialogResult = DialogResult.OK, Location = new Point(320, 196), Size = new Size(130, 38), FlatStyle = FlatStyle.Flat, Enabled = false, BackColor = Theme.Danger, ForeColor = Color.White };
                var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, Location = new Point(200, 196), Size = new Size(110, 38), FlatStyle = FlatStyle.Flat };
                t.TextChanged += (s, e) => ok.Enabled = t.Text.Trim().TrimEnd(':') == d.Letter.TrimEnd(':').ToUpperInvariant();
                dlg.Controls.AddRange(new Control[] { l, t, ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            }

            _cts = new CancellationTokenSource();
            _last = null; _showResult = true; _status.Text = "";
            SetBusy(true);
            _progress.Visible = true; _progress.Value = -1;
            _banner.Set(BannerKind.Info, $"Effacement de {d.Letter} en cours…", "Ne débranchez pas le support. Vous pouvez arrêter à tout moment, mais il ne sera alors pas entièrement effacé.");
            var started = DateTime.Now;
            var progress = new Progress<CapacityProgress>(p =>
            {
                if (p.Total <= 1) { _progress.Value = -1; _status.Text = p.Phase + "…"; return; }
                _progress.Value = (int)Math.Min(1000, p.Done * 1000 / p.Total);
                string phase = p.Phase == "Écriture" ? "Écrasement" : p.Phase;
                string eta = "";
                if (p.MBps > 0.1)
                {
                    double rest = (p.Total - p.Done) / 1e6 / p.MBps;
                    if (p.Phase == "Écriture" && _verify.Checked) rest += p.Total / 1e6 / Math.Max(p.MBps * 1.2, 0.1);
                    var ts = TimeSpan.FromSeconds(rest);
                    eta = ts.TotalHours >= 1 ? $" · reste environ {(int)ts.TotalHours} h {ts.Minutes:00}" : $" · reste environ {Math.Max(1, (int)ts.TotalMinutes)} min";
                }
                _status.Text = $"{phase} : {p.Done / 1e9:0.0} / {p.Total / 1e9:0.0} Go · {p.MBps:0.0} Mo/s{eta}";
            });
            try
            {
                bool verify = _verify.Checked;
                string label = string.IsNullOrWhiteSpace(d.Name) || d.Name == "Sans nom" ? "" : d.Name;
                var r = await Task.Run(() => SecureWipe.Run(d.Root, label, verify, progress, _cts.Token));
                _last = r;
                _progress.Value = 1000;
                if (r.Success)
                {
                    _banner.Set(BannerKind.Success, $"{d.Letter} effacé définitivement",
                        $"{r.BytesOverwritten / 1e9:0.0} Go écrasés{(r.Verified ? " et vérifiés" : "")} en {Duree(r.End - r.Start)}. {(r.OtherPartitions > 0 ? $"Les {r.OtherPartitions} autre(s) partition(s) du disque n'ont pas été effacées." : "Le support est vide et prêt à l'emploi.")}");
                    _status.Text = "Terminé. Vous pouvez créer le certificat d'effacement pour le client.";
                    _cert.Visible = true;
                    WorkshopLog.Add("Effacement", Describe(d, r), $"Effacé ({r.BytesOverwritten / 1e9:0.0} Go écrasés{(r.Verified ? ", vérifié" : "")})");
                }
                else if (r.Cancelled)
                {
                    _banner.Set(BannerKind.Warning, "Effacement arrêté", "Le support a été formaté mais PAS entièrement écrasé : relancez l'effacement pour un résultat sûr.");
                    _status.Text = "";
                    WorkshopLog.Add("Effacement", Describe(d, r), "Arrêté avant la fin");
                }
                else if (!r.Complete)
                {
                    _banner.Set(BannerKind.Warning, "Effacement incomplet", $"{r.FreeLeft / 1e6:0} Mo n'ont pas pu être écrasés : fermez ce qui utilise le support et relancez l'effacement.");
                    _status.Text = "";
                    WorkshopLog.Add("Effacement", Describe(d, r), $"Incomplet : {r.FreeLeft / 1e6:0} Mo non écrasés");
                }
                else
                {
                    _banner.Set(BannerKind.Danger, "Effacement terminé avec des erreurs", $"{r.BytesBad / 1e6:0} Mo n'ont pas pu être relus correctement : mémoire défaillante ou fausse capacité.");
                    _cert.Visible = true;
                    WorkshopLog.Add("Effacement", Describe(d, r), $"Erreurs : {r.BytesBad / 1e6:0} Mo illisibles");
                }
            }
            catch (OperationCanceledException)
            {
                _banner.Set(BannerKind.Warning, "Effacement arrêté", "Le support a peut-être été formaté, mais il n'est pas écrasé.");
                _status.Text = "";
            }
            catch (Exception ex)
            {
                _banner.Set(BannerKind.Danger, "Effacement impossible.", ex.Message);
                _status.Text = "";
            }
            finally
            {
                _progress.Visible = _last != null;
                SetBusy(false);
                _cts = null;
            }
        }

        private static string Duree(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min";

        private static string Describe(DriveEntry d, WipeResult r) =>
            $"{d.Kind} {d.Letter} « {d.Name} » {d.Total / 1e9:0} Go" + (string.IsNullOrWhiteSpace(r.Model) ? "" : $" ({r.Model.Trim()})") + (r.Serial != null ? $" n° {r.Serial}" : "");

        internal static ClientReport BuildCertificate(WipeResult r)
        {
            var rep = new ClientReport
            {
                Kind = "Certificat d'effacement",
                Device = $"{r.Kind} {r.Root.TrimEnd('\\')} — {r.Capacity / 1e9:0.#} Go".Trim(),
                Tone = r.Success ? ReportTone.Good : ReportTone.Bad,
                Verdict = !r.Success ? "Effacement incomplet" : r.OtherPartitions > 0 ? $"Partition {r.Root.TrimEnd('\\')} effacée définitivement" : "Données effacées définitivement",
                VerdictDetail = r.Success
                    ? (r.OtherPartitions > 0 ? "Tout l'espace accessible de cette partition" : "Tout l'espace accessible du support") + " a été écrasé : les anciennes données ne sont plus récupérables par un logiciel de récupération."
                    : r.Cancelled ? "L'effacement a été arrêté avant la fin." : !r.Complete ? $"{r.FreeLeft / 1e6:0} Mo n'ont pas pu être écrasés." : "Des zones n'ont pas pu être relues : la mémoire est défaillante.",
                Time = r.End == default(DateTime) ? DateTime.Now : r.End
            };
            rep.Row("Modèle", r.Model?.Trim())
               .Row("Numéro de série", r.Serial)
               .Row("Capacité", $"{r.Capacity / 1e9:0.#} Go")
               .Row("Méthode", r.Method)
               .Row("Données écrasées", $"{r.BytesOverwritten / 1e9:0.0} Go")
               .Row("Autres partitions", r.OtherPartitions > 0 ? $"{r.OtherPartitions} (non effacées)" : null)
               .Row("Début", r.Start.ToString("dd/MM/yyyy HH:mm"))
               .Row("Fin", r.End == default(DateTime) ? null : r.End.ToString("dd/MM/yyyy HH:mm"))
               .Row("Système de fichiers", r.FileSystem);
            rep.Notes.Add("Effacement réalisé par " + ClientReport.ShopName + " avec Mareya USB Fix.");
            if (r.OtherPartitions > 0) rep.Notes.Add("Attention : seule cette partition a été effacée. Les autres partitions du disque peuvent encore contenir des données.");
            else if (r.Success) rep.Notes.Add("Le support est vide et peut être revendu ou réutilisé sans risque pour vos anciennes données.");
            return rep;
        }

        internal static WipeResult DemoResult() => new WipeResult
        {
            Root = @"E:\", Model = "Kingston DataTraveler 3.0", Serial = "E0D55EA5741BF3B0A93E0B3C", Kind = "USB SSD",
            Capacity = 64L * 1000 * 1000 * 1000, FileSystem = "exFAT", Verified = true, BytesOverwritten = 61_700_000_000,
            Start = new DateTime(2026, 12, 7, 9, 12, 0), End = new DateTime(2026, 12, 7, 10, 3, 0)
        };

        internal void LoadDemo()
        {
            _last = DemoResult(); _showResult = true;
            _cert.Visible = true;
            _progress.Visible = true; _progress.Value = 1000;
            _banner.Set(BannerKind.Success, "E: effacé définitivement", "61,7 Go écrasés et vérifiés en 51 min. Le support est vide et prêt à l'emploi.");
            _status.Text = "Terminé. Vous pouvez créer le certificat d'effacement pour le client.";
        }
    }
}
