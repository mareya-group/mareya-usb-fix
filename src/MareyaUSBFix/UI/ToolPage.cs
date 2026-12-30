using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MareyaUSBFix.UI
{
    /// <summary>
    /// Base commune des pages d'outil : rangée de boutons, bandeau, progression, puis une carte avec la liste.
    /// </summary>
    public abstract class ToolPage : UserControl
    {
        protected readonly FlowLayoutPanel Actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.White };
        protected readonly Banner Banner = new Banner { Dock = DockStyle.Fill, Margin = new Padding(0) };
        protected readonly SlimProgress Progress = new SlimProgress { Dock = DockStyle.Top, Visible = false };
        protected readonly Label Status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Theme.Background, TextAlign = ContentAlignment.MiddleLeft };
        protected readonly Card Content = new Card { Dock = DockStyle.Fill, Padding = new Padding(18, 46, 18, 14), Margin = new Padding(0) };
        protected readonly CheckList List = new CheckList { Dock = DockStyle.Fill };
        protected readonly ModernButton Stop = new ModernButton("Arrêter", ButtonKind.Secondary, Theme.Icons.Stop) { Visible = false };
        protected CancellationTokenSource Cancel;

        public bool Busy { get; private set; }
        public event Action BusyChanged;

        protected ToolPage()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            var actions = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 14), Margin = new Padding(0, 0, 0, 14) };
            actions.Controls.Add(Actions);
            var status = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(0, 6, 0, 4) };
            status.Controls.Add(Status);
            status.Controls.Add(Progress);
            Content.Controls.Add(List);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Background };
            foreach (int h in new[] { 80, 70, 40 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(actions, 0, 0);
            layout.Controls.Add(Banner, 0, 1);
            layout.Controls.Add(status, 0, 2);
            layout.Controls.Add(Content, 0, 3);
            Controls.Add(layout);
            Stop.Click += (s, e) => { Cancel?.Cancel(); Stop.Enabled = false; Status.Text = "Arrêt en cours…"; };
            List.RowChecked += _ => UpdateButtons();
        }

        /// <summary>État des boutons selon la sélection et le travail en cours.</summary>
        protected abstract void UpdateButtons();

        internal void CancelWork() => Cancel?.Cancel();

        protected void SetBusy(bool busy)
        {
            Busy = busy;
            if (busy) { Cancel = new CancellationTokenSource(); Progress.Value = -1; }
            else { Cancel?.Dispose(); Cancel = null; }
            Progress.Visible = busy;
            Stop.Visible = busy; Stop.Enabled = busy;
            List.Enabled = !busy;
            UpdateButtons();
            BusyChanged?.Invoke();
        }

        protected static string Size(long bytes) =>
            bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} Go" : bytes >= 1_000_000 ? $"{bytes / 1e6:0.0} Mo" : bytes >= 1000 ? $"{bytes / 1e3:0} Ko" : $"{bytes} octets";

        /// <summary>Accorde tous les mots : Plural(2, "fichier copié et vérifié") → « 2 fichiers copiés et vérifiés ».</summary>
        protected static string Plural(long n, string words) =>
            $"{n:N0} " + (n > 1 ? string.Join(" ", words.Split(' ').Select(w => w == "et" ? w : w + "s")) : words);

        internal string VisibleButtons => string.Join(" + ", Actions.Controls.OfType<ModernButton>().Where(b => b.Visible).Select(b => b.Text));
    }
}
