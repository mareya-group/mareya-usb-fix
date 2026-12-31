using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace MareyaUSBFix.Core.Recovery
{
    /// <summary>
    /// Fichiers supprimés d'un volume FAT16, FAT32 ou exFAT (clés USB, cartes mémoire) : on parcourt tous les
    /// dossiers et on relève les entrées marquées « supprimées ».
    /// </summary>
    internal sealed class FatScanner
    {
        private readonly IVolumeReader _v;
        private readonly bool _ex, _fat16;
        private readonly int _sector, _cluster;
        private readonly long _fatOffset, _dataOffset, _clusters, _rootOffset, _rootSize;
        private readonly uint _rootCluster;
        private readonly Dictionary<long, byte[]> _fatPages = new Dictionary<long, byte[]>();
        private readonly HashSet<uint> _visited = new HashSet<uint>();
        private byte[] _bitmap;
        private VolumeLayout _layout;

        public static bool Detect(byte[] b) =>
            Bin.Ascii(b, 3, "EXFAT   ") || b[510] == 0x55 && b[511] == 0xAA && (Bin.Ascii(b, 82, "FAT32") || Bin.Ascii(b, 54, "FAT16"));

        public FatScanner(IVolumeReader v, byte[] b)
        {
            _v = v;
            _ex = Bin.Ascii(b, 3, "EXFAT   ");
            if (_ex)
            {
                _sector = 1 << b[108]; _cluster = _sector << b[109];
                _fatOffset = (long)Bin.U32(b, 80) * _sector;
                _dataOffset = (long)Bin.U32(b, 88) * _sector;
                _clusters = Bin.U32(b, 92); _rootCluster = Bin.U32(b, 96);
            }
            else
            {
                _fat16 = !Bin.Ascii(b, 82, "FAT32");
                _sector = Bin.U16(b, 11); _cluster = _sector * b[13];
                long reserved = Bin.U16(b, 14), rootEntries = Bin.U16(b, 17);
                long perFat = _fat16 ? Bin.U16(b, 22) : Bin.U32(b, 36), total = Bin.U16(b, 19);
                if (total == 0) total = Bin.U32(b, 32);
                _fatOffset = reserved * _sector;
                _rootOffset = _fatOffset + b[16] * perFat * _sector; _rootSize = rootEntries * 32;
                _dataOffset = _rootOffset + (_rootSize + _sector - 1) / _sector * _sector;
                _clusters = (total * _sector - _dataOffset) / _cluster;
                _rootCluster = _fat16 ? 0 : Bin.U32(b, 44);
            }
            if (_sector < 512 || _sector > 4096 || _cluster <= 0 || _clusters <= 0) throw new InvalidOperationException("Système de fichiers FAT endommagé.");
        }

        private sealed class Item
        {
            public string Name; public bool Deleted, Folder, Contiguous; public uint Cluster; public long Size; public DateTime? Modified;
        }

        public void Scan(RecoveryScan scan, IProgress<RecoveryProgress> progress, CancellationToken token)
        {
            _layout = new VolumeLayout
            {
                FileSystem = _ex ? "exFAT" : _fat16 ? "FAT16" : "FAT32", DataOffset = _dataOffset, ClusterSize = _cluster, ClusterCount = _clusters,
                IsAllocated = c => !IsFree((uint)(c + 2))
            };
            scan.Layout = _layout;
            byte[] root = _fat16 ? ReadAt(_rootOffset, (int)_rootSize) : ReadFolder(_rootCluster, false, false, 0);
            if (_ex) LoadBitmap(root);

            // parcours en largeur : dossiers existants d'abord, dossiers supprimés ensuite
            var live = new Queue<Tuple<string, byte[], uint>>(); var dead = new Queue<Tuple<string, byte[], uint>>();
            live.Enqueue(Tuple.Create("", root, _rootCluster));
            int folders = 0;
            while (live.Count + dead.Count > 0)
            {
                if (token.IsCancellationRequested) { scan.Cancelled = true; return; }
                bool inDeleted = live.Count == 0;
                var current = inDeleted ? dead.Dequeue() : live.Dequeue();
                foreach (var it in _ex ? ExItems(current.Item2) : FatItems(current.Item2))
                {
                    bool deleted = it.Deleted || inDeleted;
                    string path = current.Item1.Length == 0 ? it.Name : current.Item1 + "\\" + it.Name;
                    if (it.Folder)
                    {
                        uint c = it.Cluster;
                        if (deleted && !_ex) c = FindFolder(c, current.Item3);
                        if (c < 2 || c - 2 >= _clusters || deleted && !IsFree(c) || !_visited.Add(c)) continue;
                        byte[] content = ReadFolder(c, deleted, it.Contiguous, it.Size);
                        if (content.Length > 0) (deleted ? dead : live).Enqueue(Tuple.Create(path, content, c));
                    }
                    else if ((deleted || scan.Everything) && it.Size > 0) Add(scan, it, current.Item1, current.Item3, !deleted);
                }
                if (++folders % 16 == 0) progress?.Report(new RecoveryProgress { Phase = "Lecture des dossiers", Found = scan.Files.Count });
            }
        }

        private void Add(RecoveryScan scan, Item it, string folder, uint folderCluster, bool live)
        {
            var f = new RecoverableFile { Name = it.Name, Folder = folder, Size = it.Size, Modified = it.Modified };
            long needed = (it.Size + _cluster - 1) / _cluster;
            uint start = it.Cluster;
            if (!_ex && !_fat16 && !live) start = FindStart(it, folderCluster, needed, out bool guessed, f) ;
            if (start < 2 || start - 2 + needed > _clusters) { scan.LostCount++; return; }

            // exFAT garde souvent le chaînage après suppression ; sinon le fichier est supposé d'un seul tenant
            var chain = (_ex || live) && !it.Contiguous ? Chain(start, needed) : null;
            if (chain != null && chain.Count == needed)
            {
                foreach (uint c in chain)
                {
                    long o = Offset(c);
                    int last = f.Extents.Count - 1;
                    if (last >= 0 && f.Extents[last].Offset + f.Extents[last].Length == o) f.Extents[last] = new Extent(f.Extents[last].Offset, f.Extents[last].Length + _cluster);
                    else f.Extents.Add(new Extent(o, _cluster));
                }
            }
            else f.Extents.Add(new Extent(Offset(start), needed * _cluster));
            f.State = live ? RecoveryState.Good : IsFree(start) ? _layout.Evaluate(f.Extents) : RecoveryState.Lost;
            if (f.State == RecoveryState.Lost) scan.LostCount++; else scan.Files.Add(f);
        }

        // ---------- FAT32 : Windows efface la moitié haute de l'adresse des fichiers supprimés ----------

        /// <summary>
        /// Retrouve le vrai début : parmi les adresses possibles encore libres, celle dont le contenu a la
        /// signature attendue pour cette extension, la plus proche du dossier d'abord.
        /// </summary>
        private uint FindStart(Item it, uint folderCluster, long needed, out bool guessed, RecoverableFile f)
        {
            guessed = false;
            uint low = it.Cluster & 0xFFFF, high = it.Cluster >> 16;
            if (high != 0 || _clusters <= 0x10000) return it.Cluster;
            var candidates = Candidates(low, folderCluster).Where(c => c - 2 + needed <= _clusters && IsFree(c)).ToList();
            string ext = FileKinds.ExtensionOf(it.Name);
            var head = new byte[512];
            uint fallback = 0;
            foreach (uint c in candidates)
            {
                _v.Read(Offset(c), head, 0, head.Length);
                bool? match = FileKinds.HeaderMatches(ext, head, head.Length);
                if (match == true) { f.Guessed = candidates.Count > 1; guessed = f.Guessed; return c; }
                if (match == null && fallback == 0 && head.Any(x => x != 0)) fallback = c; // type sans signature : le plus proche non vide
            }
            f.Guessed = guessed = fallback != 0;
            return fallback;
        }

        private uint FindFolder(uint cluster, uint folderCluster)
        {
            if (_fat16 || cluster >> 16 != 0 || _clusters <= 0x10000) return cluster;
            var head = new byte[64];
            foreach (uint c in Candidates(cluster, folderCluster))
            {
                if (!IsFree(c)) continue;
                _v.Read(Offset(c), head, 0, 64);
                if (head[0] == '.' && head[1] == ' ' && head[32] == '.' && head[33] == '.' && (Bin.U16(head, 26) & 0xFFFF) == (cluster & 0xFFFF)) return c;
            }
            return 0;
        }

        private IEnumerable<uint> Candidates(uint low, uint near) =>
            Enumerable.Range(0, (int)(_clusters + 1 >> 16) + 1).Select(h => (uint)h << 16 | low & 0xFFFF)
                .Where(c => c >= 2 && c - 2 < _clusters).OrderBy(c => Math.Abs((long)c - near));

        // ---------- Entrées de dossier ----------

        private static IEnumerable<Item> FatItems(byte[] d)
        {
            var parts = new List<KeyValuePair<byte, string>>(); // morceaux de nom long, dans l'ordre du disque (le dernier d'abord)
            bool partsDeleted = false;
            for (int i = 0; i + 32 <= d.Length; i += 32)
            {
                if (d[i] == 0) yield break;
                bool deleted = d[i] == 0xE5;
                int attr = d[i + 11];
                if (attr == 0x0F)
                {
                    if (deleted != partsDeleted) parts.Clear();
                    partsDeleted = deleted;
                    parts.Add(new KeyValuePair<byte, string>(d[i + 13], Encoding.Unicode.GetString(d, i + 1, 10) + Encoding.Unicode.GetString(d, i + 14, 12) + Encoding.Unicode.GetString(d, i + 28, 4)));
                    continue;
                }
                string longName = null;
                if (parts.Count > 0 && partsDeleted == deleted)
                {
                    byte sum = parts[parts.Count - 1].Key; // ne garder que les morceaux de CE fichier (même somme de contrôle)
                    var mine = parts.AsEnumerable().Reverse().TakeWhile(p => p.Key == sum).Select(p => p.Value);
                    longName = string.Concat(mine).Split('\0')[0];
                }
                parts.Clear();
                if ((attr & 8) != 0 || d[i] == '.') continue; // nom de volume, « . » et « .. »
                if ((attr & 0xC0) != 0) continue;
                string name = Encoding.ASCII.GetString(d, i, 8).TrimEnd(), ext = Encoding.ASCII.GetString(d, i + 8, 3).TrimEnd();
                if ((d[i + 12] & 8) != 0) name = name.ToLowerInvariant(); // Windows note ainsi les noms courts en minuscules
                if ((d[i + 12] & 16) != 0) ext = ext.ToLowerInvariant();
                if (deleted && name.Length > 0) name = "_" + name.Substring(1); // première lettre perdue
                yield return new Item
                {
                    Name = Safe(string.IsNullOrEmpty(longName) ? name + (ext.Length > 0 ? "." + ext : "") : longName),
                    Deleted = deleted, Folder = (attr & 0x10) != 0, Size = Bin.U32(d, i + 28),
                    Cluster = (uint)Bin.U16(d, i + 20) << 16 | Bin.U16(d, i + 26),
                    Modified = Bin.DosTime(Bin.U16(d, i + 24), Bin.U16(d, i + 22))
                };
            }
        }

        private static IEnumerable<Item> ExItems(byte[] d)
        {
            for (int i = 0; i + 32 <= d.Length; i += 32)
            {
                if (d[i] == 0) yield break;
                if ((d[i] & 0x7F) != 0x05) continue;
                bool deleted = (d[i] & 0x80) == 0;
                int more = d[i + 1], s = i + 32;
                if (more < 2 || more > 18 || i + 32 * (more + 1) > d.Length || (d[s] & 0x7F) != 0x40) continue;
                var name = new StringBuilder();
                for (int k = 2; k <= more; k++)
                    if ((d[i + 32 * k] & 0x7F) == 0x41) name.Append(Encoding.Unicode.GetString(d, i + 32 * k + 2, 30));
                if (d[s + 3] > name.Length || d[s + 3] == 0) continue;
                uint t = Bin.U32(d, i + 12);
                yield return new Item
                {
                    Name = Safe(name.ToString(0, d[s + 3])), Deleted = deleted, Folder = (Bin.U16(d, i + 4) & 0x10) != 0,
                    Contiguous = (d[s + 1] & 2) != 0, Cluster = Bin.U32(d, s + 20), Size = Bin.I64(d, s + 24),
                    Modified = Bin.DosTime((int)(t >> 16), (int)(t & 0xFFFF))
                };
            }
        }

        private static string Safe(string n) => n.Replace('\\', '_').Replace('/', '_').Trim('\uFFFF');

        // ---------- Blocs ----------

        private long Offset(uint cluster) => _dataOffset + (long)(cluster - 2) * _cluster;

        private byte[] ReadAt(long offset, int count) { var b = new byte[count]; _v.Read(offset, b, 0, count); return b; }

        private byte[] ReadFolder(uint cluster, bool deleted, bool contiguous, long size)
        {
            const int max = 64 << 20;
            var data = new List<byte[]>();
            var seen = new HashSet<uint>();
            long total = 0;
            for (uint c = cluster; c >= 2 && c - 2 < _clusters && seen.Add(c) && total < max;)
            {
                if (deleted && !IsFree(c)) break;
                var b = ReadAt(Offset(c), _cluster);
                if (deleted && data.Count > 0 && !LooksLikeFolder(b)) break; // suite supposée contiguë : s'arrêter au premier bloc étranger
                data.Add(b); total += _cluster;
                if (_ex && size > 0 && total >= size) break;
                if (Enumerable.Range(0, _cluster / 32).Any(i => b[i * 32] == 0)) break; // fin du dossier
                c = deleted || contiguous ? c + 1 : Next(c);
            }
            return data.SelectMany(x => x).ToArray();
        }

        private bool LooksLikeFolder(byte[] b)
        {
            for (int i = 0; i < Math.Min(b.Length, 256); i += 32)
            {
                if (b[i] == 0) return i > 0;
                if (_ex) { int t = b[i] & 0x7F; if (t != 0x05 && t != 0x40 && t != 0x41) return false; }
                else if ((b[i + 11] & 0xC0) != 0 || b[i + 11] != 0x0F && Enumerable.Range(1, 10).Any(k => b[i + k] < 0x20)) return false;
            }
            return true;
        }

        private List<uint> Chain(uint start, long count)
        {
            var l = new List<uint>(); var seen = new HashSet<uint>();
            for (uint c = start; l.Count < count && c >= 2 && c - 2 < _clusters && seen.Add(c); c = Next(c)) l.Add(c);
            return l;
        }

        private uint Next(uint cluster)
        {
            int size = _fat16 ? 2 : 4;
            long at = (long)cluster * size, page = at >> 16;
            if (!_fatPages.TryGetValue(page, out var p)) _fatPages[page] = p = ReadAt(_fatOffset + (page << 16), 1 << 16);
            int i = (int)(at & 0xFFFF);
            if (_fat16) { uint x = Bin.U16(p, i); return x >= 0xFFF7 ? 0xFFFFFFFF : x; }
            uint v = Bin.U32(p, i);
            if (_ex) return v;
            v &= 0x0FFFFFFF;
            return v >= 0x0FFFFFF7 ? 0xFFFFFFFF : v;
        }

        private bool IsFree(uint cluster)
        {
            if (cluster < 2 || cluster - 2 >= _clusters) return false;
            if (!_ex) return Next(cluster) == 0;
            long i = cluster - 2;
            return _bitmap == null || i >> 3 < _bitmap.Length && (_bitmap[i >> 3] & 1 << (int)(i & 7)) == 0;
        }

        private void LoadBitmap(byte[] root)
        {
            for (int i = 0; i + 32 <= root.Length && root[i] != 0; i += 32)
                if (root[i] == 0x81)
                {
                    _bitmap = ReadAt(Offset(Bin.U32(root, i + 20)), (int)Math.Min(Bin.I64(root, i + 24), (_clusters + 7) / 8));
                    return;
                }
            throw new InvalidOperationException("Carte d'occupation exFAT introuvable.");
        }
    }
}
