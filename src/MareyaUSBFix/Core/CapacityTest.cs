using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MareyaUSBFix.Core
{
    public enum CapacityTestMode
    {
        /// <summary>Remplit tout l'espace libre puis relit tout : prouve la capacité réelle.</summary>
        Full,
        /// <summary>Écrit et relit 256 Mo : vitesse réelle et contrôle d'intégrité rapide.</summary>
        Speed,
        /// <summary>
        /// Test rapide d'authenticité : des blocs témoins répartis sur TOUT l'espace libre (sans le remplir),
        /// puis relus. Une fausse capacité les perd ou les écrase les uns sur les autres : verdict en quelques minutes.
        /// </summary>
        Quick
    }

    public sealed class CapacityProgress
    {
        public string Phase { get; set; }
        public long Done { get; set; }
        public long Total { get; set; }
        public double MBps { get; set; }
        public long BadBytes { get; set; }
    }

    public sealed class CapacityTestResult
    {
        public CapacityTestMode Mode { get; set; }
        public long BytesWritten { get; set; }
        public long BytesVerified { get; set; }
        public long BytesBad { get; set; }
        public long FirstBadOffset { get; set; } = -1;
        public long UsedBeforeTest { get; set; }
        public long DriveSize { get; set; }
        /// <summary>Espace resté libre une fois le support rempli jusqu'au bout (effacement).</summary>
        public long FreeLeft { get; set; }
        public int Samples { get; set; }
        public int BadSamples { get; set; }
        /// <summary>Écart entre deux blocs témoins (test rapide).</summary>
        public long QuickStep { get; set; }

        /// <summary>
        /// Test rapide raté : capacité réelle estimée. Que la fausse mémoire perde les écritures ou les « replie »,
        /// il reste exactement un témoin intact par tranche réelle de « pas » octets.
        /// </summary>
        public long EstimatedRealCapacity =>
            Mode == CapacityTestMode.Quick && BadSamples > 0 && QuickStep > 0
                ? UsedBeforeTest + (long)(Samples - BadSamples) * QuickStep : 0;
        public double WriteMBps { get; set; }
        public double ReadMBps { get; set; }
        public bool Cancelled { get; set; }
        public long SpanTested { get; set; }
        /// <summary>
        /// Le support était presque vide : le test a couvert toute la capacité annoncée. Sinon il prouve seulement
        /// l'espace libre, car une fausse mémoire peut se cacher sous les fichiers déjà présents.
        /// </summary>
        public bool WholeDrive => UsedBeforeTest <= Math.Max(DriveSize / 10, 96L << 20);
        /// <summary>Capacité dont le test a prouvé l'existence.</summary>
        public long ProvenBytes => Mode == CapacityTestMode.Quick ? SpanTested : BytesVerified;
        public bool Authentic => !Cancelled && BytesBad == 0 && BytesVerified > 0;

        public string Summary()
        {
            string speeds = $"Vitesse réelle : écriture {WriteMBps:0.0} Mo/s, lecture {ReadMBps:0.0} Mo/s.";
            if (Mode == CapacityTestMode.Quick && !Cancelled)
                return BadSamples > 0
                    ? $"FAUX OU DÉFECTUEUX : {BadSamples} zones témoins sur {Samples} ont perdu leurs données. La capacité annoncée ({Gb(DriveSize)}) n'est pas réelle " +
                      $"ou la mémoire est défaillante" + (EstimatedRealCapacity > 0 ? $" ; capacité réelle estimée : environ {Gb(EstimatedRealCapacity)}" : "") + $". N'y stockez rien d'important. {speeds}"
                    : (WholeDrive ? "AUTHENTIQUE" : $"AUCUNE ERREUR sur {Gb(SpanTested)} libres") + $" (test rapide) : les {Samples} zones témoins réparties sur {Gb(BytesWritten > 0 ? SpanTested : 0)} d'espace libre ont été relues sans erreur. " +
                      $"Pour une preuve octet par octet, lancez le test complet. {speeds}";
            if (Cancelled)
                return $"Test arrêté : {Gb(BytesVerified)} vérifiés, {Gb(BytesBad)} corrompus jusque-là. {speeds}";
            if (BytesBad > 0)
            {
                string estimate = FirstBadOffset >= 0
                    ? $" Capacité réellement utilisable estimée : environ {Gb(UsedBeforeTest + FirstBadOffset)} sur {Gb(DriveSize)} annoncés."
                    : "";
                return $"FAUX OU DÉFECTUEUX : {Gb(BytesBad)} de données ont été perdues ou corrompues sur {Gb(BytesVerified)} écrits.{estimate} " +
                       $"N'y stockez rien d'important. {speeds}";
            }
            return Mode == CapacityTestMode.Full
                ? (WholeDrive ? "AUTHENTIQUE" : "AUCUNE ERREUR") + $" : les {Gb(BytesVerified)} d'espace libre ont été écrits et relus sans aucune erreur. {speeds}"
                : $"Aucune erreur sur {Gb(BytesVerified)} testés. {speeds} (Pour prouver la capacité réelle, lancez le test complet.)";
        }

        private static string Gb(long b) => b >= 1_000_000_000 ? $"{b / 1e9:0.00} Go" : $"{b / 1e6:0} Mo";
    }

    /// <summary>
    /// Test d'authenticité (principe de H2testw) : remplit l'espace LIBRE de fichiers dont chaque octet
    /// est calculable, puis relit et compare. Une fausse clé (capacité trafiquée) perd ou réécrit les
    /// données au-delà de sa vraie capacité : le test le prouve. Les lectures/écritures contournent la
    /// mémoire cache de Windows (FILE_FLAG_NO_BUFFERING), sinon une fausse clé passerait le test.
    /// Les fichiers existants ne sont jamais touchés ; les fichiers de test sont toujours supprimés.
    /// </summary>
    public static class CapacityTest
    {
        public const string TestFolderName = "Mareya Test Capacite";
        private const int Block = 1 << 20;                    // 1 Mio (multiple de toute taille de secteur)
        private const long FileSize = 1L << 30;               // fichiers de 1 Gio (compatible FAT32)
        private const long Margin = 32L << 20;                // laisse 32 Mio libres
        private const long SpeedTestSize = 256L << 20;

        public static CapacityTestResult Run(string root, CapacityTestMode mode, IProgress<CapacityProgress> progress,
            CancellationToken token, Action<string> log = null, long limitBytes = 0, bool verify = true, bool fillToEnd = false)
        {
            log = log ?? (_ => { });
            if (DriveScanner.IsSystemDrive(root))
                throw new InvalidOperationException("Le test ne peut pas être lancé sur le disque de Windows (il le remplirait).");

            var drive = new DriveInfo(root);
            string folder = Path.Combine(root, TestFolderName);
            DeleteFolder(folder); // restes d'un test interrompu
            Directory.CreateDirectory(folder);
            if (mode == CapacityTestMode.Quick)
            {
                try { return RunQuick(drive, folder, progress, token, log); }
                finally { DeleteFolder(folder); log("Fichier de test supprimé."); }
            }

            long free = drive.AvailableFreeSpace - (fillToEnd ? 0 : Margin);
            long target = mode == CapacityTestMode.Speed ? Math.Min(SpeedTestSize, free) : free;
            if (limitBytes > 0) target = Math.Min(target, limitBytes);
            target = target / Block * Block;
            if (target < Block) throw new IOException("Pas assez d'espace libre pour tester ce lecteur.");

            var result = new CapacityTestResult
            {
                Mode = mode,
                DriveSize = drive.TotalSize,
                UsedBeforeTest = drive.TotalSize - drive.TotalFreeSpace
            };
            ulong seed = (ulong)DateTime.UtcNow.Ticks;
            IntPtr buffer = VirtualAlloc(IntPtr.Zero, (UIntPtr)Block, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (buffer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var words = new long[Block / 8];
            var expected = new long[Block / 8];

            try
            {
                log($"Test {(mode == CapacityTestMode.Full ? "complet" : "de vitesse")} : {target / 1e9:0.00} Go à écrire puis relire.");

                // ---- Écriture ----
                var sw = Stopwatch.StartNew();
                long written = 0;
                int fileIndex = 0;
                bool diskFull = false;
                while (written < target && !diskFull && !token.IsCancellationRequested)
                {
                    long thisFile = Math.Min(FileSize, target - written);
                    string path = Path.Combine(folder, $"test-{fileIndex:D4}.bin");
                    using (var h = Open(path, write: true))
                    {
                        for (long off = 0; off < thisFile && !token.IsCancellationRequested; off += Block)
                        {
                            Fill(words, seed, written);
                            Marshal.Copy(words, 0, buffer, words.Length);
                            if (!WriteFile(h, buffer, Block, out uint n, IntPtr.Zero) || n != Block)
                            {
                                int err = Marshal.GetLastWin32Error();
                                if (err == 112 || err == 39) { diskFull = true; break; } // disque plein
                                throw new Win32Exception(err);
                            }
                            written += Block;
                            if ((written & ((32L << 20) - 1)) == 0)
                                progress?.Report(new CapacityProgress { Phase = "Écriture", Done = written, Total = target, MBps = written / 1e6 / sw.Elapsed.TotalSeconds });
                        }
                    }
                    fileIndex++;
                }
                result.BytesWritten = written;
                if (fillToEnd && !token.IsCancellationRequested)
                {
                    result.BytesWritten += FillRemainder(Path.Combine(folder, "reste.bin"));
                    result.FreeLeft = drive.AvailableFreeSpace;
                    log($"Espace libre restant non écrasé : {result.FreeLeft / 1024} Kio.");
                }
                result.WriteMBps = written / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                log($"Écriture terminée : {written / 1e9:0.00} Go à {result.WriteMBps:0.0} Mo/s.");

                // ---- Relecture et comparaison ----
                sw.Restart();
                long verified = 0;
                for (int f = 0; verify && f < fileIndex && verified < written && !token.IsCancellationRequested; f++)
                {
                    string path = Path.Combine(folder, $"test-{f:D4}.bin");
                    long thisFile = Math.Min(FileSize, written - verified);
                    using (var h = Open(path, write: false))
                    {
                        for (long off = 0; off < thisFile && !token.IsCancellationRequested; off += Block)
                        {
                            bool ok = ReadFile(h, buffer, Block, out uint n, IntPtr.Zero) && n == Block;
                            if (ok)
                            {
                                Marshal.Copy(buffer, words, 0, words.Length);
                                Fill(expected, seed, verified);
                                ok = Same(words, expected);
                            }
                            if (!ok)
                            {
                                result.BytesBad += Block;
                                if (result.FirstBadOffset < 0) result.FirstBadOffset = verified;
                            }
                            verified += Block;
                            if ((verified & ((32L << 20) - 1)) == 0)
                                progress?.Report(new CapacityProgress { Phase = "Vérification", Done = verified, Total = written, MBps = verified / 1e6 / sw.Elapsed.TotalSeconds, BadBytes = result.BytesBad });
                        }
                    }
                }
                result.BytesVerified = verified;
                result.ReadMBps = verified / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                result.Cancelled = token.IsCancellationRequested;
                log(result.Summary());
                return result;
            }
            finally
            {
                VirtualFree(buffer, UIntPtr.Zero, MEM_RELEASE);
                DeleteFolder(folder);
                log("Fichiers de test supprimés.");
            }
        }

        /// <summary>
        /// Remplit le dernier mégaoctet, trop petit pour un bloc entier, par morceaux de plus en plus petits.
        /// </summary>
        private static long FillRemainder(string path)
        {
            long total = 0;
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough))
            {
                foreach (int size in new[] { 64 * 1024, 4096, 512 })
                {
                    var chunk = new byte[size];
                    while (true)
                    {
                        rng.GetBytes(chunk);
                        long before = f.Position;
                        try { f.Write(chunk, 0, size); total += size; }
                        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 112 || (ex.HResult & 0xFFFF) == 39)
                        {
                            f.Position = before;
                            break; // plus de place pour cette taille
                        }
                    }
                }
            }
            return total;
        }

        // ---------- Test rapide (blocs témoins) ----------

        private const int MaxQuickSamples = 1024;

        /// <summary>
        /// Réserve tout l'espace libre dans UN fichier sans l'écrire (SetFileValidData), puis écrit un bloc
        /// témoin de 1 Mio tous les « pas » (puissance de 2 : 1 Gio pour 1 To). Deux défauts de faux disques :
        /// • écritures perdues au-delà de la vraie capacité → les blocs hauts reviennent faux ;
        /// • adresses « repliées » (capacité réelle R, l'adresse X écrit en X mod R) → comme les blocs sont
        ///   espacés d'une puissance de 2, plusieurs tombent au même endroit et s'écrasent : les blocs bas reviennent faux.
        /// Tous les blocs sont écrits avant d'être relus, sans cache Windows.
        /// </summary>
        private static CapacityTestResult RunQuick(DriveInfo drive, string folder, IProgress<CapacityProgress> progress,
            CancellationToken token, Action<string> log)
        {
            long size = (drive.AvailableFreeSpace - Margin) / Block * Block;
            if (size < 64L * Block) throw new IOException("Pas assez d'espace libre pour le test rapide : utilisez le test complet.");

            long step = Block;
            while (size / step > MaxQuickSamples) step <<= 1;
            int count = (int)(size / step);
            var offsets = new long[count];
            for (int i = 0; i < count; i++) offsets[i] = i * step;
            offsets[count - 1] = Math.Max(offsets[count - 1], size - Block); // tout au bout de l'espace libre

            var result = new CapacityTestResult
            {
                Mode = CapacityTestMode.Quick,
                DriveSize = drive.TotalSize,
                UsedBeforeTest = drive.TotalSize - drive.TotalFreeSpace,
                Samples = count,
                SpanTested = size,
                QuickStep = step
            };
            string path = Path.Combine(folder, "temoins.bin");
            ulong seed = (ulong)DateTime.UtcNow.Ticks;
            IntPtr buffer = VirtualAlloc(IntPtr.Zero, (UIntPtr)Block, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (buffer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            var words = new long[Block / 8];
            var expected = new long[Block / 8];
            try
            {
                if (!EnablePrivilege("SeManageVolumePrivilege"))
                    log("Privilège de gestion du volume non obtenu : lancez le logiciel en administrateur.");
                log($"Test rapide : {count} blocs témoins de 1 Mo, un tous les {step / (double)(1L << 20):0} Mo, sur {size / 1e9:0.00} Go d'espace libre ({drive.DriveFormat}).");

                // ---- Réservation + écriture des témoins ----
                var sw = Stopwatch.StartNew();
                using (var h = Open(path, write: true))
                {
                    if (!SetFilePointerEx(h, size, out _, 0) || !SetEndOfFile(h))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == 112 || err == 39 || err == 223)
                            throw new IOException("Ce lecteur ne permet pas de réserver tout l'espace d'un coup (format " + drive.DriveFormat +
                                                  ", FAT32 limite les fichiers à 4 Go). Formatez-le en exFAT ou NTFS s'il est vide, ou lancez le test complet.");
                        throw new Win32Exception(err);
                    }
                    if (!SetFileValidData(h, size))
                        throw new IOException("Le test rapide n'est pas possible sur ce lecteur (format " + drive.DriveFormat + "). " +
                                              "S'il est vide, formatez-le en NTFS puis relancez ; sinon, lancez le test complet.");
                    for (int i = 0; i < count && !token.IsCancellationRequested; i++)
                    {
                        Fill(words, seed, offsets[i]);
                        Marshal.Copy(words, 0, buffer, words.Length);
                        if (!SetFilePointerEx(h, offsets[i], out _, 0) || !WriteFile(h, buffer, Block, out uint n, IntPtr.Zero) || n != Block)
                        {
                            // Une écriture refusée est déjà un signe de défaut : on la compte comme témoin perdu.
                            log($"Écriture refusée à {offsets[i] / 1e9:0.00} Go (erreur {Marshal.GetLastWin32Error()}).");
                        }
                        result.BytesWritten += Block;
                        if ((i & 15) == 15)
                            progress?.Report(new CapacityProgress { Phase = "Écriture des témoins", Done = (long)(i + 1) * Block, Total = (long)count * Block, MBps = result.BytesWritten / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001) });
                    }
                }
                result.WriteMBps = result.BytesWritten / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001);

                // ---- Relecture ----
                sw.Restart();
                using (var h = Open(path, write: false))
                {
                    for (int i = 0; i < count && !token.IsCancellationRequested; i++)
                    {
                        bool ok = SetFilePointerEx(h, offsets[i], out _, 0) && ReadFile(h, buffer, Block, out uint n, IntPtr.Zero) && n == Block;
                        if (ok)
                        {
                            Marshal.Copy(buffer, words, 0, words.Length);
                            Fill(expected, seed, offsets[i]);
                            ok = Same(words, expected);
                        }
                        if (!ok)
                        {
                            result.BadSamples++;
                            result.BytesBad += Block;
                            if (result.FirstBadOffset < 0) result.FirstBadOffset = offsets[i];
                            if (result.BadSamples <= 5) log($"Témoin perdu à {offsets[i] / 1e9:0.00} Go.");
                        }
                        result.BytesVerified += Block;
                        if ((i & 15) == 15)
                            progress?.Report(new CapacityProgress { Phase = "Relecture des témoins", Done = (long)(i + 1) * Block, Total = (long)count * Block, MBps = result.BytesVerified / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001), BadBytes = result.BytesBad });
                    }
                }
                result.ReadMBps = result.BytesVerified / 1e6 / Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                result.Cancelled = token.IsCancellationRequested;
                log(result.Summary());
                return result;
            }
            finally
            {
                VirtualFree(buffer, UIntPtr.Zero, MEM_RELEASE);
            }
        }

        private static bool EnablePrivilege(string name)
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token)) return false;
            try
            {
                if (!LookupPrivilegeValue(null, name, out long luid)) return false;
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() == 0; // ERROR_NOT_ALL_ASSIGNED = 1300
            }
            finally { CloseHandle(token); }
        }

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TOKEN_PRIVILEGES { public uint Count; public long Luid; public uint Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint len, IntPtr prev, IntPtr retLen);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetEndOfFile(SafeFileHandle h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileValidData(SafeFileHandle h, long length);

        /// <summary>Contenu calculable : chaque mot de 8 octets dépend de sa position absolue (splitmix64).</summary>
        private static void Fill(long[] words, ulong seed, long absoluteOffset)
        {
            ulong pos = (ulong)absoluteOffset / 8;
            for (int i = 0; i < words.Length; i++)
            {
                ulong z = seed + (pos + (ulong)i) * 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                words[i] = (long)(z ^ (z >> 31));
            }
        }

        private static bool Same(long[] a, long[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void DeleteFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch { /* réessayé au prochain test */ }
        }

        // ---------- E/S sans cache ----------

        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint CREATE_ALWAYS = 2, OPEN_EXISTING = 3;
        private const uint FILE_FLAG_NO_BUFFERING = 0x20000000, FILE_FLAG_WRITE_THROUGH = 0x80000000;
        private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

        private static SafeFileHandle Open(string path, bool write)
        {
            var h = CreateFile(path, write ? GENERIC_WRITE : GENERIC_READ, 0, IntPtr.Zero,
                write ? CREATE_ALWAYS : OPEN_EXISTING, FILE_FLAG_NO_BUFFERING | (write ? FILE_FLAG_WRITE_THROUGH : 0), IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            return h;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int count, out uint written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out uint read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
    }
}
