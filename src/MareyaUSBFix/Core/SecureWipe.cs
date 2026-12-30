using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Windows.Forms;

namespace MareyaUSBFix.Core
{
    public sealed class WipeResult
    {
        public string Root { get; set; }
        public string Model { get; set; }
        public string Serial { get; set; }
        public string Kind { get; set; }
        public long Capacity { get; set; }
        public string FileSystem { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public long BytesOverwritten { get; set; }
        public bool Verified { get; set; }
        public long BytesBad { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>Espace libre que l'écrasement n'a pas pu atteindre.</summary>
        public long FreeLeft { get; set; }
        /// <summary>Autres partitions du même disque physique : elles ne sont PAS effacées.</summary>
        public int OtherPartitions { get; set; }
        public const long MaxFreeLeft = 1L << 20;
        public bool Complete => FreeLeft <= MaxFreeLeft;
        public bool Success => !Cancelled && BytesOverwritten > 0 && BytesBad == 0 && Complete;
        public string Method => "Formatage puis écrasement de tout l'espace accessible par des données aléatoires (1 passe)" + (Verified ? ", relu et vérifié" : "");
    }

    /// <summary>
    /// Effacement définitif d'une clé ou d'un disque (pas celui de Windows) : formatage rapide, puis écriture
    /// de données aléatoires sur tout l'espace (réutilise le test complet), puis suppression des fichiers de remplissage.
    /// Sans logiciel spécialisé, rien de l'ancien contenu n'est récupérable.
    /// </summary>
    public static class SecureWipe
    {
        /// <summary>Refuse le disque de Windows et le support d'où tourne le logiciel (la clé technicien).</summary>
        public static string Refusal(string root)
        {
            if (DriveScanner.IsSystemDrive(root)) return "C'est le disque de Windows : il ne peut pas être effacé d'ici.";
            string exeRoot = Path.GetPathRoot(Application.ExecutablePath) ?? "";
            if (string.Equals(exeRoot.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return "Le logiciel est lancé depuis ce support : copiez-le ailleurs avant de l'effacer.";
            string winDir = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
            if (string.Equals(winDir.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return "Ce disque contient Windows.";
            return null;
        }

        public static WipeResult Run(string root, string label, bool verify, IProgress<CapacityProgress> progress, CancellationToken token, Action<string> log = null)
        {
            log = log ?? (_ => { });
            string refusal = Refusal(root);
            if (refusal != null) throw new InvalidOperationException(refusal);

            var drive = new DriveInfo(root);
            var r = new WipeResult { Root = root, Start = DateTime.Now, Capacity = drive.TotalSize, Verified = verify };
            try
            {
                var h = DiskHealth.Check(root);
                r.Model = h.Model; r.Kind = string.Join(" ", new[] { h.Bus, h.MediaType }.Where(x => !string.IsNullOrWhiteSpace(x)));
                r.Serial = DiskHealth.SerialLooksValid(h.Serial) ? h.Serial.Trim() : null;
            }
            catch { }
            r.OtherPartitions = OtherPartitions(root);

            // 1. Formatage rapide (même système de fichiers ; FAT32 au-delà de 32 Go → exFAT, comme Windows)
            string fs = drive.DriveFormat;
            if (fs != "NTFS" && fs != "exFAT" && fs != "FAT32") fs = "exFAT";
            if (fs == "FAT32" && drive.TotalSize > 32L * 1024 * 1024 * 1024) fs = "exFAT";
            r.FileSystem = fs;
            progress?.Report(new CapacityProgress { Phase = "Formatage", Done = 0, Total = 1 });
            log($"Formatage rapide de {root} en {fs}…");
            Format(root, fs, label);
            log("Formatage terminé.");
            token.ThrowIfCancellationRequested();

            // 2. Écrasement de tout l'espace (+ vérification) — fichiers supprimés à la fin
            var cap = CapacityTest.Run(root, CapacityTestMode.Full, progress, token, log, verify: verify, fillToEnd: true);
            r.BytesOverwritten = cap.BytesWritten;
            r.BytesBad = cap.BytesBad;
            r.FreeLeft = cap.FreeLeft;
            r.Cancelled = cap.Cancelled;
            r.End = DateTime.Now;
            log(r.Success ? $"Effacement terminé : {r.BytesOverwritten / 1e9:0.00} Go écrasés." :
                r.Cancelled ? "Effacement arrêté avant la fin : le support n'est PAS entièrement effacé." :
                !r.Complete ? $"Effacement incomplet : {r.FreeLeft / 1e6:0} Mo n'ont pas été écrasés." :
                "Effacement terminé avec des erreurs d'écriture : mémoire défaillante.");
            return r;
        }

        /// <summary>Nombre d'autres partitions sur le même disque physique (0 si inconnu).</summary>
        public static int OtherPartitions(string root)
        {
            try { return Math.Max(0, DiskHealth.PartitionCount(root) - 1); }
            catch { return 0; }
        }

        private static void Format(string root, string fs, string label)
        {
            string letter = root.Substring(0, 2);
            using (var s = new ManagementObjectSearcher($"SELECT * FROM Win32_Volume WHERE DriveLetter = '{letter}'"))
            {
                var vol = s.Get().Cast<ManagementObject>().FirstOrDefault()
                          ?? throw new IOException("Volume introuvable : rebranchez le support.");
                var args = vol.GetMethodParameters("Format");
                args["FileSystem"] = fs;
                args["QuickFormat"] = true;
                args["ClusterSize"] = 0u;
                args["Label"] = string.IsNullOrWhiteSpace(label) ? "" : label.Length > 11 && fs != "NTFS" ? label.Substring(0, 11) : label;
                args["EnableCompression"] = false;
                var outp = vol.InvokeMethod("Format", args, null);
                uint code = Convert.ToUInt32(outp?["ReturnValue"] ?? 1u);
                if (code != 0)
                    throw new IOException(code == 9 || code == 3
                        ? "Formatage refusé : un fichier du support est ouvert (fermez les fenêtres qui l'utilisent) ou il est protégé en écriture."
                        : $"Formatage impossible (code {code}).");
            }
        }
    }
}
