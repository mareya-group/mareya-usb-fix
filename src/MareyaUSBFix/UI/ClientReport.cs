using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MareyaUSBFix.UI
{
    public enum ReportTone { Good, Warning, Bad, Neutral, Info }

    /// <summary>Contenu d'un rapport client (diagnostic, désinfection, batterie).</summary>
    public sealed class ClientReport
    {
        // Coordonnées de la boutique imprimées sur chaque rapport
        public const string ShopName = "Mareya Group";
        public const string ShopLine = "Sonfonia T7, Conakry  ·  WhatsApp 624 43 30 89";

        public string Kind { get; set; }              // « Diagnostic de disque », « Désinfection »…
        public string Device { get; set; }            // « Disque externe USB (SSD) E: — 1024 Go »
        public string Verdict { get; set; }
        public string VerdictDetail { get; set; }
        public ReportTone Tone { get; set; }
        public List<KeyValuePair<string, string>> Rows { get; } = new List<KeyValuePair<string, string>>();
        public List<string> Notes { get; } = new List<string>();
        public string Client { get; set; }
        public string ClientDevice { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;

        public ClientReport Row(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) Rows.Add(new KeyValuePair<string, string>(label, value));
            return this;
        }

        // ---------- Image ----------

        private static readonly Color Navy = Color.FromArgb(0x12, 0x29, 0x4D);
        private static readonly Color Sky = Color.FromArgb(0x3D, 0x9B, 0xE9);
        private static readonly Color Ink = Color.FromArgb(0x12, 0x29, 0x4D);
        private static readonly Color Grey = Color.FromArgb(0x64, 0x74, 0x8B);
        private static readonly Color Line = Color.FromArgb(0xE2, 0xE8, 0xF0);
        private static readonly Color Page = Color.FromArgb(0xF1, 0xF5, 0xF9);

        private static Color ToneColor(ReportTone t) =>
            t == ReportTone.Good ? Color.FromArgb(0x15, 0x80, 0x3D) : t == ReportTone.Warning ? Color.FromArgb(0xB4, 0x53, 0x09)
            : t == ReportTone.Bad ? Color.FromArgb(0xB9, 0x1C, 0x1C) : t == ReportTone.Info ? Color.FromArgb(0x1D, 0x4E, 0x89) : Color.FromArgb(0x47, 0x55, 0x69);

        /// <summary>Dessine le rapport (1080 px de large, format téléphone) en PNG.</summary>
        public Bitmap Render()
        {
            const int W = 1080, P = 64;
            string family = FontFamily.Families.Any(f => f.Name == "Segoe UI") ? "Segoe UI" : FontFamily.GenericSansSerif.Name;
            using (var fTitle = new Font(family, 40, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fShop = new Font(family, 26, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fSmall = new Font(family, 22, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fBody = new Font(family, 28, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fBodyB = new Font(family, 28, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fVerdict = new Font(family, 44, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fLabel = new Font(family, 22, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var measure = Graphics.FromImage(new Bitmap(1, 1)))
            {
                int textW = W - 2 * P - 56;
                float H(string s, Font f, int w) => string.IsNullOrEmpty(s) ? 0 : measure.MeasureString(s, f, w).Height;

                // Hauteur totale
                float verdictH = 60 + H(Verdict, fVerdict, textW) + H(VerdictDetail, fBody, textW) + 40;
                float rowsH = Rows.Sum(r => Math.Max(H(r.Value, fBodyB, (textW) / 2), 34) + 30) + 30;
                float notesH = Notes.Count == 0 ? 0 : 70 + Notes.Sum(n => H("•  " + n, fBody, textW) + 10);
                float clientH = string.IsNullOrWhiteSpace(Client) && string.IsNullOrWhiteSpace(ClientDevice) ? 0 : 130;
                int height = (int)(250 + clientH + 40 + verdictH + 30 + rowsH + 30 + notesH + 150);

                var bmp = new Bitmap(W, height);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Page);

                    // En-tête
                    using (var b = new SolidBrush(Navy)) g.FillRectangle(b, -1, -1, W + 2, 211);
                    using (var b = new SolidBrush(Sky)) g.FillRectangle(b, -1, 210, W + 2, 8);
                    try { using (var ico = new Icon(Theme.AppIcon, 128, 128)) g.DrawIcon(ico, new Rectangle(P, 44, 76, 76)); } catch { }
                    g.DrawString(ShopName, fShop, Brushes.White, P + 96, 48);
                    using (var b = new SolidBrush(Color.FromArgb(0xAF, 0xC0, 0xD8))) g.DrawString(ShopLine, fSmall, b, P + 96, 86);
                    g.DrawString("Rapport · " + (Kind ?? ""), fTitle, Brushes.White, P, 134);
                    using (var b = new SolidBrush(Color.FromArgb(0xAF, 0xC0, 0xD8)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Far })
                        g.DrawString(Time.ToString("dd/MM/yyyy  HH:mm"), fSmall, b, new RectangleF(W - P - 300, 52, 300, 30), sf);

                    float y = 250;
                    // Client
                    if (clientH > 0)
                    {
                        Card(g, P, y, W - 2 * P, clientH - 20, Color.White);
                        g.DrawString("CLIENT", fLabel, new SolidBrush(Grey), P + 28, y + 18);
                        g.DrawString(string.IsNullOrWhiteSpace(Client) ? "—" : Client, fBodyB, new SolidBrush(Ink), P + 28, y + 48);
                        if (!string.IsNullOrWhiteSpace(ClientDevice))
                        {
                            using (var sf = new StringFormat { Alignment = StringAlignment.Far })
                            {
                                g.DrawString("APPAREIL", fLabel, new SolidBrush(Grey), new RectangleF(W / 2, y + 18, W / 2 - P - 28, 30), sf);
                                g.DrawString(ClientDevice, fBodyB, new SolidBrush(Ink), new RectangleF(W / 2 - 60, y + 48, W / 2 - P + 32, 40), sf);
                            }
                        }
                        y += clientH;
                    }

                    // Verdict
                    var tone = ToneColor(Tone);
                    using (var path = Theme.Rounded(new RectangleF(P, y, W - 2 * P, verdictH), 26))
                    using (var b = new SolidBrush(tone)) g.FillPath(b, path);
                    float vy = y + 30;
                    if (!string.IsNullOrEmpty(Device))
                    {
                        using (var b = new SolidBrush(Color.FromArgb(220, Color.White))) g.DrawString(Device, fSmall, b, new RectangleF(P + 28, vy, textW, 30));
                        vy += 34;
                    }
                    g.DrawString(Verdict ?? "", fVerdict, Brushes.White, new RectangleF(P + 28, vy, textW, 200));
                    vy += H(Verdict, fVerdict, textW) + 4;
                    if (!string.IsNullOrEmpty(VerdictDetail))
                        using (var b = new SolidBrush(Color.FromArgb(235, Color.White))) g.DrawString(VerdictDetail, fBody, b, new RectangleF(P + 28, vy, textW, 400));
                    y += verdictH + 30;

                    // Détails
                    Card(g, P, y, W - 2 * P, rowsH, Color.White);
                    float ry = y + 22;
                    for (int i = 0; i < Rows.Count; i++)
                    {
                        var r = Rows[i];
                        float rh = Math.Max(H(r.Value, fBodyB, textW / 2), 34);
                        g.DrawString(r.Key, fBody, new SolidBrush(Grey), new RectangleF(P + 28, ry + 4, textW / 2, rh));
                        using (var sf = new StringFormat { Alignment = StringAlignment.Far })
                            g.DrawString(r.Value, fBodyB, new SolidBrush(Ink), new RectangleF(P + 28 + textW / 2, ry + 4, textW / 2, rh + 6), sf);
                        ry += rh + 30;
                        if (i < Rows.Count - 1) using (var pen = new Pen(Line, 2)) g.DrawLine(pen, P + 28, ry - 14, W - P - 28, ry - 14);
                    }
                    y += rowsH + 30;

                    // Conseils
                    if (Notes.Count > 0)
                    {
                        g.DrawString("Nos conseils", fBodyB, new SolidBrush(Ink), P + 4, y);
                        float ny = y + 50;
                        foreach (var n in Notes)
                        {
                            g.DrawString("•  " + n, fBody, new SolidBrush(Color.FromArgb(0x33, 0x41, 0x55)), new RectangleF(P + 4, ny, textW + 50, 400));
                            ny += H("•  " + n, fBody, textW + 50) + 10;
                        }
                        y += notesH;
                    }

                    // Pied
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                    {
                        g.DrawString("Merci de votre confiance — " + ShopName, fBodyB, new SolidBrush(Ink), new RectangleF(0, height - 120, W, 40), sf);
                        g.DrawString("Analyse réalisée avec Mareya USB Fix " + Theme.Version, fSmall, new SolidBrush(Grey), new RectangleF(0, height - 72, W, 30), sf);
                    }
                }
                return bmp;
            }
        }

        private static void Card(Graphics g, float x, float y, float w, float h, Color fill)
        {
            using (var path = Theme.Rounded(new RectangleF(x, y, w, h), 22))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(Line, 2)) g.DrawPath(pen, path);
            }
        }

        // ---------- Enregistrer et partager ----------

        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Rapports Mareya");

        /// <summary>Enregistre le PNG dans « Bureau\Rapports Mareya », le copie (à coller dans WhatsApp) et l'ouvre.</summary>
        public string SaveAndShare(IWin32Window owner)
        {
            Directory.CreateDirectory(Folder);
            string who = string.Concat((Client ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
            string name = $"{Time:yyyy-MM-dd HH-mm} - {Kind}" + (who.Length > 0 ? " - " + who : "") + ".png";
            string path = Path.Combine(Folder, name);
            using (var bmp = Render())
            {
                bmp.Save(path, ImageFormat.Png);
                try { Clipboard.SetImage(bmp); } catch { }
            }
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch { }
            MessageBox.Show(owner,
                "Rapport enregistré sur le Bureau, dossier « Rapports Mareya ».\n\n" +
                "Il est aussi copié : ouvrez la discussion WhatsApp du client et faites Ctrl+V pour l'envoyer.",
                "Rapport client", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return path;
        }

        /// <summary>Demande le nom du client et son appareil (facultatifs) puis crée le rapport.</summary>
        public static void Create(IWin32Window owner, ClientReport report, string deviceHint = "", bool forSale = false)
        {
            using (var dlg = new Form
            {
                Text = "Rapport client", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(460, 250),
                Font = Theme.Body, BackColor = Color.White
            })
            {
                var l1 = new Label { Text = forSale ? "Prix de vente (facultatif, ex. 3 500 000 FG)" : "Nom du client (facultatif)", AutoSize = true, Location = new Point(20, 18), Font = Theme.Bold };
                var t1 = new TextBox { Location = new Point(20, 42), Width = 420 };
                var l2 = new Label { Text = forSale ? "Garantie (facultatif, ex. 3 mois)" : "Appareil (facultatif, ex. « HP EliteBook 840 »)", AutoSize = true, Location = new Point(20, 84), Font = Theme.Bold };
                var t2 = new TextBox { Location = new Point(20, 108), Width = 420, Text = forSale ? "" : deviceHint ?? "" };
                var hint = new Label { Text = "Le rapport sera enregistré sur le Bureau et copié pour WhatsApp.", AutoSize = true, Location = new Point(20, 148), ForeColor = Theme.Muted, Font = Theme.Small };
                var ok = new Button { Text = "Créer le rapport", DialogResult = DialogResult.OK, Location = new Point(250, 190), Size = new Size(190, 38), FlatStyle = FlatStyle.Flat };
                var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, Location = new Point(130, 190), Size = new Size(110, 38), FlatStyle = FlatStyle.Flat };
                Theme.GreyWhenDisabled(ok, primary: true);
                Theme.GreyWhenDisabled(cancel, primary: false);
                dlg.Controls.AddRange(new Control[] { l1, t1, l2, t2, hint, ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                if (forSale)
                {
                    var top = new List<KeyValuePair<string, string>>();
                    if (t1.Text.Trim().Length > 0) top.Add(new KeyValuePair<string, string>("Prix", t1.Text.Trim()));
                    if (t2.Text.Trim().Length > 0) top.Add(new KeyValuePair<string, string>("Garantie", t2.Text.Trim()));
                    report.Rows.InsertRange(0, top);
                }
                else
                {
                    report.Client = t1.Text.Trim();
                    report.ClientDevice = t2.Text.Trim();
                    Core.WorkshopLog.SetClientOnLast(report.Client);
                }
                report.Time = DateTime.Now;
            }
            try { report.SaveAndShare(owner); }
            catch (Exception ex) { MessageBox.Show(owner, "Rapport non créé : " + ex.Message, "Rapport client", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
}
