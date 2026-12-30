using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace MareyaUSBFix.UI
{
    /// <summary>Page « À propos » : présentation, version, liens utiles.</summary>
    public sealed class AboutPage : UserControl
    {
        public const string ReleasesUrl = "https://github.com/mareya-group/mareya-usb-fix/releases/latest";
        public const string GuideUrl = "https://github.com/mareya-group/mareya-usb-fix/blob/main/docs/GUIDE.md";

        /// <summary>Une version plus récente existe : la fenêtre principale propose de l'installer.</summary>
        internal event Action<Core.ReleaseInfo> UpdateFound;

        public AboutPage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;

            var card = new Card { Dock = DockStyle.Top, Height = 470, Padding = new Padding(28, 26, 28, 24) };
            var logo = new PictureBox { Size = new Size(72, 72), Location = new Point(28, 26), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
            try { logo.Image = new Icon(Theme.AppIcon, 128, 128).ToBitmap(); } catch { }
            var name = new Label { Text = "Mareya USB Fix", Font = Theme.Title, ForeColor = Theme.Text, AutoSize = true, Location = new Point(116, 30), BackColor = Color.White };
            var version = new Label { Text = $"Version {Theme.Version}  ·  Mareya Group", Font = Theme.Body, ForeColor = Theme.Muted, AutoSize = true, Location = new Point(119, 70), BackColor = Color.White };

            var text = new Label
            {
                Location = new Point(28, 122),
                AutoSize = true,
                MaximumSize = new Size(760, 0),
                Font = Theme.Body,
                ForeColor = Theme.Text,
                BackColor = Color.White,
                Text =
                    "Logiciel gratuit contre le virus « raccourci », et boîte à outils pour dépanner un ordinateur.\n\n" +
                    "•  Réparation : supprime les raccourcis piégés et les scripts du virus, réaffiche vos fichiers " +
                    "et nettoie l'ordinateur qui réinfecte les clés.\n" +
                    "•  Quarantaine : ce que la réparation retire est mis de côté et se remet en place en un clic.\n" +
                    "•  Récupération et sauvegarde : retrouve les fichiers supprimés, copie et vérifie les dossiers avant une intervention.\n" +
                    "•  Diagnostic : santé des disques (température, secteurs défectueux, usure) et test d'authenticité " +
                    "qui démasque les fausses clés.\n" +
                    "•  Ordinateur : test réel de la batterie, fiche technique, nettoyage, effacement définitif avec certificat.\n" +
                    "•  Protection automatique : chaque clé branchée est nettoyée dès son arrivée.\n\n" +
                    "Mareya USB Fix ne remplace pas un antivirus : faites aussi des analyses avec Windows Defender."
            };

            var links = new FlowLayoutPanel { Location = new Point(26, 392), Size = new Size(760, 44), BackColor = Color.White };
            var guide = new ModernButton("Guide d'utilisation", ButtonKind.Primary, Theme.Icons.Info);
            var download = new ModernButton("Page de téléchargement", ButtonKind.Secondary, Theme.Icons.Link);
            var check = new ModernButton("Vérifier les mises à jour", ButtonKind.Secondary, Theme.Icons.Refresh);
            check.Click += async (s, e) =>
            {
                check.Enabled = false;
                var release = await Core.UpdateCheck.LatestAsync();
                if (IsDisposed) return;
                check.Enabled = true;
                if (release == null) MessageBox.Show(FindForm(), "Impossible de vérifier : pas de connexion Internet, ou le site ne répond pas.", "Mise à jour", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (Core.UpdateCheck.IsNewer(release.Version, Theme.Version)) UpdateFound?.Invoke(release);
                else MessageBox.Show(FindForm(), $"Vous avez la dernière version ({Theme.Version}).", "Mise à jour", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            guide.Click += (s, e) => Open(GuideUrl);
            download.Click += (s, e) => Open(ReleasesUrl);
            links.Controls.AddRange(new Control[] { guide, check, download });

            card.Controls.AddRange(new Control[] { logo, name, version, text, links });
            void Arrange()
            {
                text.MaximumSize = new Size(Math.Max(300, card.Width - 56), 0);
                links.Width = card.Width - 56;
                links.Top = text.Bottom + 22;
                card.Height = links.Bottom + 22;
            }
            card.Resize += (s, e) => Arrange();
            text.SizeChanged += (s, e) => Arrange();
            Controls.Add(card);
        }

        private static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }
}
