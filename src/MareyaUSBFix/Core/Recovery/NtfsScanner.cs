using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace MareyaUSBFix.Core.Recovery
{
    /// <summary>
    /// Fichiers supprimés d'un volume NTFS : chaque fichier a une fiche dans la table MFT ; à la suppression,
    /// Windows la marque seulement « libre ». Le nom, le dossier et l'emplacement des données y restent.
    /// </summary>
    internal sealed class NtfsScanner
    {
        private const int Root = 5;
        private readonly IVolumeReader _v;
        private readonly int _sector, _cluster, _record;
        private readonly long _clusters, _mftStart, _mirrorStart;
        private List<Extent> _mft;

        private sealed class Folder { public string Name; public long Parent; public int ParentSeq; public int Seq; public bool Deleted; }

        private sealed class Record
        {
            public long Number, Base; public int Seq; public bool InUse, IsFolder;
            public string Name; public int NameRank = -1; public long Parent; public int ParentSeq;
            public DateTime? Modified; public long Size = -1; public int Flags;
            public byte[] Resident;
            public readonly List<KeyValuePair<long, List<Extent>>> Runs = new List<KeyValuePair<long, List<Extent>>>();
            public byte[] AttributeList; public List<Extent> AttributeListRuns; public long AttributeListSize;
        }

        public static bool Detect(byte[] boot) => Bin.Ascii(boot, 3, "NTFS    ");

        public NtfsScanner(IVolumeReader v, byte[] boot)
        {
            _v = v;
            _sector = Bin.U16(boot, 0x0B);
            int spc = boot[0x0D];
            _cluster = _sector * (spc > 0x80 ? 1 << (256 - spc) : spc);
            long sectors = Bin.I64(boot, 0x28);
            sbyte cpr = (sbyte)boot[0x40];
            _record = cpr < 0 ? 1 << -cpr : cpr * _cluster;
            if (_sector < 256 || _sector > 8192 || _cluster <= 0 || _record < 512 || _record > 65536)
                throw new InvalidOperationException("Système de fichiers NTFS endommagé.");
            _clusters = sectors * _sector / _cluster;
            _mftStart = Bin.I64(boot, 0x30) * _cluster;
            _mirrorStart = Bin.I64(boot, 0x38) * _cluster;
        }

        public void Scan(RecoveryScan scan, IProgress<RecoveryProgress> progress, CancellationToken token)
        {
            LoadMft();
            byte[] bitmap = LoadBitmap();
            var layout = new VolumeLayout
            {
                FileSystem = "NTFS", ClusterSize = _cluster, ClusterCount = _clusters,
                IsAllocated = c => c >> 3 >= bitmap.Length || (bitmap[c >> 3] & 1 << (int)(c & 7)) != 0
            };
            scan.Layout = layout;

            var folders = new Dictionary<long, Folder>();
            var deleted = new List<Record>();
            var extra = new Dictionary<long, List<Record>>(); // fiches complémentaires des fichiers très fragmentés
            long total = _mft.Sum(e => e.Length) / _record, done = 0;
            int perBlock = Math.Max(1, (1 << 20) / _record);
            var block = new byte[perBlock * _record];
            for (long first = 0; first < total; first += perBlock)
            {
                if (token.IsCancellationRequested) { scan.Cancelled = true; break; }
                int n = (int)Math.Min(perBlock, total - first);
                ReadFrom(_mft, first * _record, block, n * _record);
                for (int i = 0; i < n; i++)
                {
                    Record r;
                    try { r = Parse(block, i * _record, first + i); }
                    catch (Exception ex) when (ex is IndexOutOfRangeException || ex is ArgumentException) { continue; } // fiche abîmée
                    if (r == null) continue;
                    if (r.Base != 0)
                    {
                        if (r.InUse && !scan.Everything || r.Runs.Count == 0) continue;
                        if (!extra.TryGetValue(r.Base, out var l)) extra[r.Base] = l = new List<Record>();
                        l.Add(r);
                    }
                    else if (r.Name == null) continue;
                    else if (r.IsFolder) folders[r.Number] = new Folder { Name = r.Name, Parent = r.Parent, ParentSeq = r.ParentSeq, Seq = r.Seq, Deleted = !r.InUse };
                    else if (!r.InUse || scan.Everything && r.Number >= 24) deleted.Add(r); // 0 à 23 : fichiers internes de NTFS
                }
                done += n;
                progress?.Report(new RecoveryProgress { Phase = "Lecture de la table des fichiers", Done = done, Total = total, Found = deleted.Count });
            }

            foreach (var r in deleted)
                if (extra.TryGetValue(r.Number, out var more))
                    foreach (var m in more) { r.Runs.AddRange(m.Runs); if (r.Size < 0) { r.Size = m.Size; r.Flags = m.Flags; } }

            RestoreRenamed(deleted, folders);
            var bin = OriginalNames(deleted, folders);
            foreach (var r in deleted)
            {
                if (r.Size == 0) continue; // fichier vide : rien à récupérer
                var f = new RecoverableFile { Name = r.Name, Size = r.Size, Modified = r.Modified, Resident = r.Resident };
                string original = bin.TryGetValue(Key(r.Parent, r.Name), out string o) ? o : null;
                if (IsBinIndex(r, folders)) continue; // fiche technique de la Corbeille
                if (original != null)
                {
                    int cut = original.LastIndexOf('\\');
                    f.Name = original.Substring(cut + 1); f.Folder = cut > 0 ? original.Substring(0, cut) : "";
                }
                else f.Folder = PathOf(r.Parent, r.ParentSeq, folders, bin, 0);
                if (r.InUse && (f.Folder.StartsWith("$Extend") || f.Folder.StartsWith("System Volume Information"))) continue;

                if (r.Resident == null)
                {
                    long have = 0;
                    foreach (var run in r.Runs.OrderBy(x => x.Key).SelectMany(x => x.Value)) { f.Extents.Add(run); have += run.Length; }
                    bool unreadable = (r.Flags & 0x4001) != 0; // compressé ou chiffré par Windows
                    f.State = r.Size < 0 || have == 0 || unreadable ? RecoveryState.Lost : r.InUse ? RecoveryState.Good : layout.Evaluate(f.Extents);
                    if (f.State == RecoveryState.Good && have < r.Size) f.State = RecoveryState.Partial;
                }
                if (f.State == RecoveryState.Lost) scan.LostCount++; else scan.Files.Add(f);
            }
        }

        // ---------- Suppression « moderne » (Windows 10 et 11) ----------

        /// <summary>
        /// Windows renomme un élément encore ouvert avant de le supprimer : « $Extend\$Deleted\0001…C230 ».
        /// Son vrai nom et son dossier restent dans le journal du système de fichiers ($LogFile).
        /// </summary>
        private void RestoreRenamed(List<Record> deleted, Dictionary<long, Folder> folders)
        {
            const int extend = 11, page = 4096;
            var holders = new HashSet<long>(folders.Where(f => f.Value.Name == "$Deleted" && f.Value.Parent == extend).Select(f => f.Key));
            if (holders.Count == 0) return;
            // à la suppression, le numéro de version de la fiche a augmenté de 1 : le journal contient l'ancien
            long Reference(long number, int seq) => (long)(seq - 1 & 0xFFFF) << 48 | number;
            var lostFolders = folders.Where(f => holders.Contains(f.Value.Parent) && f.Value.Deleted).ToDictionary(f => Reference(f.Key, f.Value.Seq), f => f.Value);
            var lostFiles = deleted.Where(r => holders.Contains(r.Parent)).ToDictionary(r => Reference(r.Number, r.Seq));
            if (lostFolders.Count + lostFiles.Count == 0) return;

            var found = new Dictionary<long, Tuple<long, string, long>>(); // référence -> (date dans le journal, nom, dossier)
            var b = new byte[_record];
            ReadFrom(_mft, 2L * _record, b, _record);
            var journal = Parse(b, 0, 2);
            if (journal != null && journal.Resident == null)
            {
                var runs = journal.Runs.OrderBy(x => x.Key).SelectMany(x => x.Value).ToList();
                long size = Math.Min(journal.Size, 256L << 20);
                var block = new byte[256 * page];
                for (long at = 0; at < size; at += block.Length)
                {
                    int n = (int)Math.Min(block.Length, size - at) / page * page;
                    ReadFrom(runs, at, block, n);
                    for (int p = 0; p < n; p += page)
                    {
                        if (!Bin.Ascii(block, p, "RCRD")) continue;
                        int usa = p + Bin.U16(block, p + 4), count = Bin.U16(block, p + 6);
                        for (int i = 1; i < count && i <= page / 512 && usa + i * 2 + 2 <= p + page; i++)
                        {
                            block[p + i * 512 - 2] = block[usa + i * 2];
                            block[p + i * 512 - 1] = block[usa + i * 2 + 1];
                        }
                        long when = Bin.I64(block, p + 8);
                        for (int e = p + 64; e + 84 <= p + page; e += 8) // entrée de dossier : référence, longueurs, nom
                        {
                            long reference = Bin.I64(block, e);
                            if (!lostFolders.ContainsKey(reference) && !lostFiles.ContainsKey(reference)) continue;
                            int length = Bin.U16(block, e + 8), key = Bin.U16(block, e + 10), letters = block[e + 80], space = block[e + 81];
                            if (letters == 0 || space > 3 || space == 2 || key != 66 + letters * 2 || length < 16 + key || e + 16 + key > p + page) continue;
                            long parent = Bin.I64(block, e + 16);
                            if (holders.Contains(parent & 0xFFFFFFFFFFFF)) continue;
                            if (!found.TryGetValue(reference, out var old) || when >= old.Item1)
                                found[reference] = Tuple.Create(when, Encoding.Unicode.GetString(block, e + 82, letters * 2), parent);
                        }
                    }
                }
            }
            foreach (var f in lostFolders)
            {
                bool ok = found.TryGetValue(f.Key, out var x);
                f.Value.Name = ok ? x.Item2 : "Dossier sans nom " + (f.Key & 0xFFFFFFFFFFFF);
                f.Value.Parent = ok ? x.Item3 & 0xFFFFFFFFFFFF : Root;
                f.Value.ParentSeq = ok ? (int)(x.Item3 >> 48 & 0xFFFF) : Root;
            }
            foreach (var f in lostFiles)
            {
                bool ok = found.TryGetValue(f.Key, out var x);
                f.Value.Name = ok ? x.Item2 : "Fichier sans nom " + f.Value.Number;
                f.Value.Parent = ok ? x.Item3 & 0xFFFFFFFFFFFF : Root;
                f.Value.ParentSeq = ok ? (int)(x.Item3 >> 48 & 0xFFFF) : Root;
            }
        }

        // ---------- Corbeille vidée : « $RABC123.jpg » retrouve son vrai nom grâce à « $IABC123.jpg » ----------

        private static string Key(long parent, string name) => parent + "|" + name.ToUpperInvariant();

        private static bool IsBinIndex(Record r, Dictionary<long, Folder> folders) =>
            r.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && InBin(r.Parent, folders);

        private static bool InBin(long parent, Dictionary<long, Folder> folders)
        {
            for (int i = 0; i < 3 && folders.TryGetValue(parent, out var f); i++, parent = f.Parent)
                if (f.Name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private Dictionary<string, string> OriginalNames(List<Record> deleted, Dictionary<long, Folder> folders)
        {
            var names = new Dictionary<string, string>();
            foreach (var r in deleted)
            {
                if (!IsBinIndex(r, folders)) continue;
                byte[] d = r.Resident;
                if (d == null)
                {
                    if (r.Size < 28 || r.Size > 4096 || r.Runs.Count == 0) continue;
                    d = new byte[(int)r.Size];
                    ReadFrom(r.Runs.OrderBy(x => x.Key).SelectMany(x => x.Value).ToList(), 0, d, d.Length);
                }
                if (d.Length < 28) continue;
                long version = Bin.I64(d, 0);
                string path = version == 2 ? Encoding.Unicode.GetString(d, 28, (int)Math.Min(d.Length - 28, (long)Bin.U32(d, 24) * 2))
                            : version == 1 ? Encoding.Unicode.GetString(d, 24, d.Length - 24) : "";
                int end = path.IndexOf('\0');
                if (end >= 0) path = path.Substring(0, end);
                if (path.Length > 3 && path[1] == ':') path = path.Substring(3);
                if (path.Length > 0) names[Key(r.Parent, "$R" + r.Name.Substring(2))] = path;
            }
            return names;
        }

        private static string PathOf(long number, int seq, Dictionary<long, Folder> folders, Dictionary<string, string> bin, int depth)
        {
            if (number == Root) return "";
            // à la suppression d'un dossier, son numéro de version augmente de 1
            if (depth > 60 || !folders.TryGetValue(number, out var f) || f.Seq != seq && !(f.Deleted && f.Seq == seq + 1))
                return "Dossier inconnu";
            if (bin.TryGetValue(Key(f.Parent, f.Name), out string original)) return original;
            string parent = PathOf(f.Parent, f.ParentSeq, folders, bin, depth + 1);
            return parent.Length == 0 ? f.Name : parent + "\\" + f.Name;
        }

        // ---------- Lecture de la MFT ----------

        private void LoadMft()
        {
            var b = new byte[_record];
            _v.Read(_mftStart, b, 0, _record);
            var r = Parse(b, 0, 0);
            if (r == null) { _v.Read(_mirrorStart, b, 0, _record); r = Parse(b, 0, 0); } // copie de secours de NTFS
            if (r == null) throw new InvalidOperationException("Table des fichiers (MFT) illisible : utilisez la recherche approfondie.");
            _mft = r.Runs.OrderBy(x => x.Key).SelectMany(x => x.Value).ToList();
            byte[] list = r.AttributeList;
            if (list == null && r.AttributeListRuns != null)
            {
                list = new byte[(int)Math.Min(r.AttributeListSize, 1 << 20)];
                ReadFrom(r.AttributeListRuns, 0, list, list.Length);
            }
            if (list == null) return;
            var parts = new List<KeyValuePair<long, List<Extent>>>(r.Runs);
            var seen = new HashSet<long> { 0 };
            for (int i = 0; i + 26 <= list.Length;)
            {
                int len = Bin.U16(list, i + 4);
                if (len < 26) break;
                long number = Bin.I64(list, i + 16) & 0xFFFFFFFFFFFF;
                if (Bin.U32(list, i) == 0x80 && seen.Add(number))
                {
                    ReadFrom(parts.OrderBy(x => x.Key).SelectMany(x => x.Value).ToList(), number * _record, b, _record);
                    var m = Parse(b, 0, number);
                    if (m != null) parts.AddRange(m.Runs);
                }
                i += len;
            }
            _mft = parts.OrderBy(x => x.Key).SelectMany(x => x.Value).ToList();
        }

        private byte[] LoadBitmap()
        {
            var b = new byte[_record];
            ReadFrom(_mft, 6L * _record, b, _record);
            var r = Parse(b, 0, 6);
            if (r == null || r.Resident == null && r.Runs.Count == 0) throw new InvalidOperationException("Carte d'occupation NTFS illisible.");
            if (r.Resident != null) return r.Resident;
            var bitmap = new byte[(int)Math.Min(r.Size, (_clusters + 7) / 8)];
            ReadFrom(r.Runs.SelectMany(x => x.Value).ToList(), 0, bitmap, bitmap.Length);
            return bitmap;
        }

        private void ReadFrom(List<Extent> extents, long position, byte[] buffer, int count)
        {
            Array.Clear(buffer, 0, count);
            int done = 0;
            foreach (var e in extents)
            {
                if (position >= e.Length) { position -= e.Length; continue; }
                int n = (int)Math.Min(count - done, e.Length - position);
                if (e.Offset >= 0) _v.Read(e.Offset + position, buffer, done, n);
                done += n; position = 0;
                if (done == count) return;
            }
        }

        private Record Parse(byte[] src, int at, long number)
        {
            if (!Bin.Ascii(src, at, "FILE")) return null;
            var b = new byte[_record];
            Buffer.BlockCopy(src, at, b, 0, _record);
            // corrections de fin de secteur (protection NTFS contre les écritures interrompues)
            int usa = Bin.U16(b, 4), count = Bin.U16(b, 6);
            for (int i = 1; i < count; i++)
            {
                int end = i * 512 - 2;
                if (end + 2 > b.Length || usa + i * 2 + 2 > b.Length) return null;
                if (b[end] != b[usa] || b[end + 1] != b[usa + 1]) return null;
                b[end] = b[usa + i * 2]; b[end + 1] = b[usa + i * 2 + 1];
            }

            int flags = Bin.U16(b, 22);
            var r = new Record { Number = number, Seq = Bin.U16(b, 16), InUse = (flags & 1) != 0, IsFolder = (flags & 2) != 0, Base = Bin.I64(b, 32) & 0xFFFFFFFFFFFF };
            for (int a = Bin.U16(b, 20); a + 24 <= b.Length;)
            {
                uint type = Bin.U32(b, a);
                int len = (int)Bin.U32(b, a + 4);
                if (type == 0xFFFFFFFF || len < 24 || a + len > b.Length) break;
                bool nonResident = b[a + 8] != 0;
                int nameLength = b[a + 9];
                int content = nonResident ? 0 : a + Bin.U16(b, a + 20), size = nonResident ? 0 : (int)Bin.U32(b, a + 16);
                if (type == 0x10 && !nonResident && size >= 16) r.Modified = FileTime(Bin.I64(b, content + 8));
                else if (type == 0x20)
                {
                    if (nonResident) { r.AttributeListRuns = Runs(b, a, len); r.AttributeListSize = Bin.I64(b, a + 48); }
                    else { r.AttributeList = new byte[size]; Buffer.BlockCopy(b, content, r.AttributeList, 0, size); }
                }
                else if (type == 0x30 && !nonResident && size >= 66)
                {
                    int space = b[content + 65], rank = space == 2 ? 0 : 1; // 2 = nom court « PHOTO~1 »
                    if (rank > r.NameRank)
                    {
                        r.NameRank = rank;
                        r.Name = Encoding.Unicode.GetString(b, content + 66, b[content + 64] * 2);
                        long parent = Bin.I64(b, content);
                        r.Parent = parent & 0xFFFFFFFFFFFF; r.ParentSeq = (int)(parent >> 48 & 0xFFFF);
                    }
                }
                else if (type == 0x80 && nameLength == 0)
                {
                    r.Flags |= Bin.U16(b, a + 12);
                    if (nonResident)
                    {
                        long vcn = Bin.I64(b, a + 16);
                        if (vcn == 0) r.Size = Bin.I64(b, a + 48);
                        r.Runs.Add(new KeyValuePair<long, List<Extent>>(vcn, Runs(b, a, len)));
                    }
                    else { r.Size = size; r.Resident = new byte[size]; Buffer.BlockCopy(b, content, r.Resident, 0, size); }
                }
                a += len;
            }
            return r;
        }

        private List<Extent> Runs(byte[] b, int a, int len)
        {
            var list = new List<Extent>();
            long lcn = 0;
            for (int p = a + Bin.U16(b, a + 32); p < a + len && b[p] != 0;)
            {
                int ls = b[p] & 15, os = b[p] >> 4;
                p++;
                if (ls == 0 || ls > 8 || os > 8 || p + ls + os > a + len) break;
                long length = 0, offset = 0;
                for (int i = 0; i < ls; i++) length |= (long)b[p + i] << 8 * i;
                for (int i = 0; i < os; i++) offset |= (long)b[p + ls + i] << 8 * i;
                if (os > 0 && os < 8 && (b[p + ls + os - 1] & 0x80) != 0) offset -= 1L << 8 * os; // nombre négatif
                p += ls + os;
                if (length <= 0 || length > _clusters) break;
                lcn += offset;
                if (os > 0 && (lcn < 0 || lcn + length > _clusters)) break;
                list.Add(new Extent(os == 0 ? -1 : lcn * _cluster, length * _cluster));
            }
            return list;
        }

        private static DateTime? FileTime(long t)
        {
            try { return t > 0 ? DateTime.FromFileTimeUtc(t).ToLocalTime() : (DateTime?)null; }
            catch (ArgumentException) { return null; }
        }
    }
}
