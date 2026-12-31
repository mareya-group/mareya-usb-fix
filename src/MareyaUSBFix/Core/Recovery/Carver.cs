using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace MareyaUSBFix.Core.Recovery
{
    /// <summary>
    /// Recherche approfondie : lit tout l'espace libre et reconnaît les fichiers à leur contenu. Marche même après
    /// un formatage ou sur un disque illisible, mais les noms sont perdus et un fichier morcelé reste incomplet.
    /// Un fichier n'est retenu que si sa structure se lit jusqu'à sa fin.
    /// </summary>
    internal sealed class Carver
    {
        private readonly IVolumeReader _v;
        private readonly byte[] _window = new byte[1 << 20];
        private long _windowAt = -1;
        private int _windowLength;

        public Carver(IVolumeReader v) { _v = v; }

        public void Scan(RecoveryScan scan, IProgress<RecoveryProgress> progress, CancellationToken token)
        {
            var layout = scan.Layout;
            // volume illisible : même les blocs marqués « occupés » sont à fouiller
            bool Skip(long offset) => layout != null && !scan.Everything && layout.IsAllocated((offset - layout.DataOffset) / layout.ClusterSize);
            int step = layout?.ClusterSize ?? 512;
            long at = layout?.DataOffset ?? 0, end = layout == null ? _v.Length : Math.Min(_v.Length, layout.DataOffset + layout.ClusterCount * step);
            // déjà retrouvés avec leur vrai nom : inutile de les proposer deux fois
            var known = new HashSet<long>(scan.Files.Where(f => f.Extents.Count > 0).Select(f => f.Extents[0].Offset));
            var counters = new Dictionary<string, int>();
            var block = new byte[Math.Max(4 << 20, step)];
            long lastReport = -1;
            while (at < end)
            {
                if (token.IsCancellationRequested) { scan.Cancelled = true; return; }
                if (Skip(at)) { at += step; continue; }
                int n = _v.Read(at, block, 0, (int)Math.Min(block.Length, end - at));
                if (n <= 0) break;
                long next = at + n;
                for (int i = 0; i + 16 <= n; i += step)
                {
                    long pos = at + i;
                    if (Skip(pos)) continue;
                    long size = Identify(block, i, pos, Math.Min(end, _v.Length), out string ext);
                    if (size <= 0) continue;
                    if (!known.Contains(pos))
                    {
                        string group = Group(ext);
                        counters.TryGetValue(group, out int c); counters[group] = ++c;
                        var f = new RecoverableFile { Carved = true, Folder = "Retrouvés par contenu\\" + group, Name = $"{group.TrimEnd('s')} {c:0000}{ext}", Size = size };
                        f.Extents.Add(new Extent(pos, (size + step - 1) / step * step));
                        f.State = layout == null || scan.Everything ? RecoveryState.Good : layout.Evaluate(f.Extents);
                        scan.Files.Add(f);
                    }
                    long after = pos + (size + step - 1) / step * step; // reprendre après ce fichier
                    if (after >= at + n) { next = after; break; }
                    i = (int)(after - at) - step;
                }
                at = next;
                if (at >> 26 != lastReport)
                {
                    lastReport = at >> 26;
                    progress?.Report(new RecoveryProgress { Phase = "Lecture de l'espace libre", Done = Math.Min(at, end), Total = end, Found = scan.Files.Count });
                }
            }
        }

        private static string Group(string ext)
        {
            switch (FileKinds.Of(ext))
            {
                case FileKind.Photo: return "Photos";
                case FileKind.Video: return "Vidéos";
                case FileKind.Audio: return "Musiques";
                case FileKind.Document: return "Documents";
                default: return "Archives";
            }
        }

        // ---------- Accès octet par octet, avec fenêtre glissante ----------

        private int At(long pos)
        {
            if (_windowAt < 0 || pos < _windowAt || pos >= _windowAt + _windowLength)
            {
                if (pos < 0 || pos >= _v.Length) return -1;
                _windowAt = pos & ~4095L;
                _windowLength = _v.Read(_windowAt, _window, 0, (int)Math.Min(_window.Length, _v.Length - _windowAt));
                if (pos >= _windowAt + _windowLength) { _windowAt = -1; return -1; }
            }
            return _window[(int)(pos - _windowAt)];
        }

        private byte[] Get(long pos, int count)
        {
            var b = new byte[count];
            for (int i = 0; i < count; i++) { int x = At(pos + i); if (x < 0) return null; b[i] = (byte)x; }
            return b;
        }

        // ---------- Reconnaissance ----------

        private long Identify(byte[] b, int i, long pos, long end, out string ext)
        {
            ext = null;
            if (b[i] == 0xFF && b[i + 1] == 0xD8 && b[i + 2] == 0xFF && b[i + 3] >= 0xC0) { ext = ".jpg"; return Jpeg(pos, end); }
            if (b[i] == 0x89 && Bin.Ascii(b, i + 1, "PNG\r\n")) { ext = ".png"; return Png(pos, end); }
            if (Bin.Ascii(b, i, "%PDF-")) { ext = ".pdf"; return Pdf(pos, end); }
            if (Bin.Ascii(b, i, "PK\x03\x04")) return Zip(pos, end, out ext);
            if (Bin.Ascii(b, i + 4, "ftyp")) { ext = Brand(b, i); return Mp4(pos, end); }
            if (Bin.Ascii(b, i, "RIFF"))
            {
                ext = Bin.Ascii(b, i + 8, "AVI ") ? ".avi" : Bin.Ascii(b, i + 8, "WAVE") ? ".wav" : Bin.Ascii(b, i + 8, "WEBP") ? ".webp" : null;
                long size = Bin.U32(b, i + 4) + 8L;
                return ext != null && size > 64 && pos + size <= end ? size : 0;
            }
            if (b[i] == 0xD0 && b[i + 1] == 0xCF && b[i + 2] == 0x11 && b[i + 3] == 0xE0) return Ole(pos, end, out ext);
            if (Bin.Ascii(b, i, "ID3")) { ext = ".mp3"; return Mp3(pos, end); }
            return 0;
        }

        private static string Brand(byte[] b, int i)
        {
            string brand = Encoding.ASCII.GetString(b, i + 8, 4);
            return brand.StartsWith("qt") ? ".mov" : brand.StartsWith("3g") ? ".3gp" : brand.StartsWith("M4A") ? ".m4a"
                 : brand.StartsWith("hei") || brand == "mif1" ? ".heic" : ".mp4";
        }

        private long Jpeg(long pos, long end)
        {
            long p = pos + 2, max = Math.Min(end, pos + (64L << 20));
            bool frame = false;
            while (p + 4 < max)
            {
                if (At(p) != 0xFF) return 0;
                int m = At(p + 1);
                if (m == 0xFF) { p++; continue; }
                if (m == 0xD9) return frame && p + 2 - pos >= 2048 ? p + 2 - pos : 0;
                if (m >= 0xD0 && m <= 0xD7 || m == 1) { p += 2; continue; }
                if (m < 0xC0) return 0;
                int len = At(p + 2) << 8 | At(p + 3);
                if (len < 2) return 0;
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) frame = true;
                p += 2 + len;
                if (m != 0xDA) continue;
                // données d'image : jusqu'au prochain vrai marqueur
                while (p + 1 < max)
                {
                    if (At(p) != 0xFF) { p++; continue; }
                    int x = At(p + 1);
                    if (x == 0 || x >= 0xD0 && x <= 0xD7) { p += 2; continue; }
                    if (x == 0xFF) { p++; continue; }
                    break;
                }
            }
            return 0;
        }

        private long Png(long pos, long end)
        {
            long p = pos + 8, max = Math.Min(end, pos + (256L << 20));
            for (bool first = true; p + 12 <= max; first = false)
            {
                var h = Get(p, 8);
                if (h == null) return 0;
                long len = Bin.U32BE(h, 0);
                if (first && !Bin.Ascii(h, 4, "IHDR") || len > int.MaxValue || h.Skip(4).Any(c => !(c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z'))) return 0;
                p += 12 + len;
                if (Bin.Ascii(h, 4, "IEND")) return p <= max ? p - pos : 0;
            }
            return 0;
        }

        /// <summary>Un PDF modifié contient plusieurs « %%EOF » : on garde le dernier avant 4 Mo sans autre.</summary>
        private long Pdf(long pos, long end)
        {
            long last = 0, max = Math.Min(end, pos + (512L << 20));
            for (long p = pos + 5; p < max; p++)
            {
                if (last > 0 && p - pos - last > 4 << 20) break;
                if (At(p) != '%') continue;
                if ((p & 511) == 0 && At(p + 1) == 'P' && At(p + 2) == 'D' && At(p + 3) == 'F') break; // début d'un autre PDF
                if (At(p + 1) == '%' && At(p + 2) == 'E' && At(p + 3) == 'O' && At(p + 4) == 'F')
                {
                    last = p + 5 - pos;
                    if (At(p + 5) == '\r') last++;
                    if (At(pos + last) == '\n') last++;
                    p += 4;
                }
                if (last == 0 && p - pos > 256L << 20) break;
            }
            return last;
        }

        private long Zip(long pos, long end, out string ext)
        {
            ext = ".zip";
            long max = Math.Min(end, pos + (1L << 30));
            for (long p = pos + 30; p + 22 <= max; p++)
            {
                if (At(p) != 'P' || At(p + 1) != 'K' || At(p + 2) != 5 || At(p + 3) != 6) continue;
                var e = Get(p, 22);
                long cdSize = Bin.U32(e, 12), cd = Bin.U32(e, 16);
                if (pos + cd + cdSize != p) { if (cd == 0) continue; return 0; } // la fin d'une autre archive
                ext = ZipKind(pos + cd, p);
                return p + 22 + Bin.U16(e, 20) - pos;
            }
            return 0;
        }

        private string ZipKind(long cd, long end)
        {
            for (int i = 0; i < 200 && cd + 46 < end; i++)
            {
                var h = Get(cd, 46);
                if (h == null || !Bin.Ascii(h, 0, "PK\x01\x02")) break;
                int n = Bin.U16(h, 28);
                string name = Encoding.UTF8.GetString(Get(cd + 46, n) ?? new byte[0]);
                if (name.StartsWith("word/")) return ".docx";
                if (name.StartsWith("xl/")) return ".xlsx";
                if (name.StartsWith("ppt/")) return ".pptx";
                if (name == "AndroidManifest.xml") return ".apk";
                cd += 46 + n + Bin.U16(h, 30) + Bin.U16(h, 32);
            }
            return ".zip";
        }

        private long Mp4(long pos, long end)
        {
            long p = pos; bool media = false, index = false;
            while (p + 8 <= end)
            {
                var h = Get(p, 16) ?? Get(p, 8);
                if (h == null || h.Skip(4).Take(4).Any(c => c < 0x20 || c > 0x7E)) break;
                string type = Encoding.ASCII.GetString(h, 4, 4);
                if (Array.IndexOf(new[] { "ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "meta", "moof", "mfra", "sidx", "udta", "pnot", "styp", "beam" }, type) < 0) break;
                long size = Bin.U32BE(h, 0);
                if (size == 1 && h.Length == 16) size = (long)Bin.U32BE(h, 8) << 32 | Bin.U32BE(h, 12);
                if (size < 8 || p + size > end) return 0;
                media |= type == "mdat"; index |= type == "moov" || type == "meta";
                p += size;
            }
            return media && index ? p - pos : 0;
        }

        private long Ole(long pos, long end, out string ext)
        {
            ext = ".doc";
            var h = Get(pos, 512);
            if (h == null || h[28] != 0xFE || h[29] != 0xFF) return 0;
            int shift = Bin.U16(h, 30);
            if (shift != 9 && shift != 12) return 0;
            long sector = 1L << shift, fats = Bin.U32(h, 44);
            if (fats == 0 || fats > 20000) return 0;
            // taille réelle : dernier secteur utilisé dans la dernière table d'allocation (les 109 premières sont dans l'en-tête)
            long perFat = sector / 4, lastFat = fats - 1, used = 0;
            if (lastFat < 109)
            {
                var t = Get(pos + ((long)Bin.U32(h, 76 + (int)lastFat * 4) + 1) * sector, (int)sector);
                if (t == null) return 0;
                for (int i = (int)perFat - 1; i >= 0; i--) if (Bin.U32(t, i * 4) != 0xFFFFFFFF) { used = lastFat * perFat + i + 1; break; }
            }
            else used = fats * perFat;
            long size = (used + 1) * sector;
            if (used == 0 || pos + size > end + sector) return 0;
            size = Math.Min(size, end - pos);
            var dir = Get(pos + ((long)Bin.U32(h, 48) + 1) * sector, (int)Math.Min(sector * 4, 8192));
            if (dir == null) return 0;
            string names = Encoding.Unicode.GetString(dir);
            if (!names.StartsWith("Root Entry")) return 0;
            ext = names.Contains("Workbook") || names.Contains("Book\0") ? ".xls" : names.Contains("PowerPoint Document") ? ".ppt" : names.Contains("WordDocument") ? ".doc" : null;
            return ext == null ? 0 : size;
        }

        private static readonly int[] Rates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        private static readonly int[] Rates2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

        private long Mp3(long pos, long end)
        {
            var h = Get(pos, 10);
            if (h == null || h.Skip(6).Any(x => x > 127)) return 0;
            long p = pos + 10 + (h[6] << 21 | h[7] << 14 | h[8] << 7 | h[9]);
            for (int pad = 0; pad < 4096 && At(p) == 0; pad++) p++;
            int frames = 0;
            while (p + 4 <= end)
            {
                int b1 = At(p + 1), b2 = At(p + 2);
                if (At(p) != 0xFF || (b1 & 0xE6) != 0xE2) break; // couche III seulement
                int version = b1 >> 3 & 3, rate = b2 >> 4, freq = b2 >> 2 & 3;
                if (version == 1 || rate == 0 || rate == 15 || freq == 3) break;
                int hz = new[] { 44100, 48000, 32000 }[freq] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
                p += (version == 3 ? 144000 * Rates[rate] : 72000 * Rates2[rate]) / hz + (b2 >> 1 & 1);
                frames++;
            }
            if (At(p) == 'T' && At(p + 1) == 'A' && At(p + 2) == 'G') p += 128;
            return frames >= 50 ? Math.Min(p, end) - pos : 0;
        }
    }
}
