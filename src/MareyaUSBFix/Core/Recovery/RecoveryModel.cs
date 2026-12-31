using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MareyaUSBFix.Core.Recovery
{
    /// <summary>Lecture brute d'un volume, à n'importe quelle position. Aucune écriture possible.</summary>
    public interface IVolumeReader : IDisposable
    {
        long Length { get; }
        /// <summary>Lit « count » octets ; les zones illisibles sont remplies de zéros. Retourne le nombre d'octets lus.</summary>
        int Read(long offset, byte[] buffer, int index, int count);
    }

    /// <summary>État probable du contenu d'un fichier supprimé.</summary>
    public enum RecoveryState { Good, Partial, Lost }

    /// <summary>Morceau de fichier sur le volume (Offset = -1 : zone vide, remplie de zéros).</summary>
    public struct Extent
    {
        public long Offset;
        public long Length;
        public Extent(long offset, long length) { Offset = offset; Length = length; }
    }

    public sealed class RecoverableFile
    {
        public string Name { get; set; }
        public string Folder { get; set; } = "";
        public long Size { get; set; }
        public DateTime? Modified { get; set; }
        public RecoveryState State { get; set; }
        /// <summary>Emplacement déduit et non lu (FAT32 : Windows efface une partie de l'adresse).</summary>
        public bool Guessed { get; set; }
        /// <summary>Retrouvé par son contenu (nom et dossier d'origine perdus).</summary>
        public bool Carved { get; set; }
        public List<Extent> Extents { get; } = new List<Extent>();
        public byte[] Resident { get; set; }
        public string Extension => FileKinds.ExtensionOf(Name);
        public string FullPath => string.IsNullOrEmpty(Folder) ? Name : Folder + "\\" + Name;
    }

    /// <summary>Répartition des données d'un volume : où sont les blocs, lesquels sont occupés.</summary>
    public sealed class VolumeLayout
    {
        public string FileSystem { get; set; }
        public long DataOffset { get; set; }
        public int ClusterSize { get; set; }
        public long ClusterCount { get; set; }
        /// <summary>Vrai si le bloc (0 = premier bloc de données) appartient à un fichier existant.</summary>
        public Func<long, bool> IsAllocated { get; set; } = _ => false;

        public RecoveryState Evaluate(IEnumerable<Extent> extents)
        {
            long total = 0, taken = 0;
            foreach (var e in extents)
            {
                if (e.Offset < 0) continue;
                long first = (e.Offset - DataOffset) / ClusterSize, last = (e.Offset + e.Length - 1 - DataOffset) / ClusterSize;
                for (long c = first; c <= last; c++) { total++; if (c < 0 || c >= ClusterCount || IsAllocated(c)) taken++; }
            }
            return taken == 0 ? RecoveryState.Good : taken >= total ? RecoveryState.Lost : RecoveryState.Partial;
        }
    }

    public sealed class RecoveryProgress
    {
        public string Phase { get; set; }
        public long Done { get; set; }
        public long Total { get; set; }
        public int Found { get; set; }
    }

    public sealed class RecoveryScan
    {
        /// <summary>null si le système de fichiers est illisible (disque « RAW ») : seule la recherche approfondie est possible.</summary>
        public VolumeLayout Layout { get; set; }
        public List<RecoverableFile> Files { get; } = new List<RecoverableFile>();
        /// <summary>Fichiers dont il ne reste que le nom : contenu déjà réutilisé.</summary>
        public int LostCount { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>Volume que Windows ne sait plus lire : on relève TOUS les fichiers, pas seulement les supprimés.</summary>
        public bool Everything { get; set; }
        public string FileSystem => Layout?.FileSystem;
    }

    /// <summary>Petits utilitaires de lecture binaire (petit-boutiste).</summary>
    internal static class Bin
    {
        public static ushort U16(byte[] b, int i) => (ushort)(b[i] | b[i + 1] << 8);
        public static uint U32(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);
        public static long I64(byte[] b, int i) => (long)U32(b, i) | (long)U32(b, i + 4) << 32;
        public static uint U32BE(byte[] b, int i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
        public static bool Ascii(byte[] b, int i, string s)
        {
            if (i < 0 || i + s.Length > b.Length) return false;
            for (int k = 0; k < s.Length; k++) if (b[i + k] != s[k]) return false;
            return true;
        }

        /// <summary>Date FAT/exFAT (heure locale), ou null si elle est absurde.</summary>
        public static DateTime? DosTime(int date, int time)
        {
            try { return new DateTime(1980 + (date >> 9), date >> 5 & 15, date & 31, time >> 11, time >> 5 & 63, Math.Min(59, (time & 31) * 2), DateTimeKind.Local); }
            catch (ArgumentException) { return null; }
        }
    }

    public enum FileKind { Photo, Document, Video, Audio, Archive, Program, Other }

    /// <summary>Familles de fichiers et signatures : le début d'un fichier doit correspondre à son extension.</summary>
    public static class FileKinds
    {
        private static readonly Dictionary<string, FileKind> Kinds = Build();

        private static Dictionary<string, FileKind> Build()
        {
            var d = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
            void Add(FileKind k, string exts) { foreach (string e in exts.Split(' ')) d[e] = k; }
            Add(FileKind.Photo, ".jpg .jpeg .png .gif .bmp .heic .webp .tif .tiff .psd .cr2 .nef .arw .dng");
            Add(FileKind.Document, ".doc .docx .xls .xlsx .ppt .pptx .pdf .txt .rtf .odt .ods .odp .csv .pub .accdb .mdb .dwg .html .htm .eml .pst");
            Add(FileKind.Video, ".mp4 .mov .3gp .avi .mkv .wmv .flv .m4v .mpg .mpeg .webm .vob .ts");
            Add(FileKind.Audio, ".mp3 .wav .m4a .aac .ogg .wma .flac .amr .opus");
            Add(FileKind.Archive, ".zip .rar .7z .iso .tar .gz .cab");
            Add(FileKind.Program, ".exe .msi .dll .apk .sys .bat .cmd .jar");
            return d;
        }

        public static string ExtensionOf(string name)
        {
            int dot = (name ?? "").LastIndexOf('.');
            return dot <= 0 ? "" : name.Substring(dot).ToLowerInvariant();
        }

        public static FileKind Of(string extension) => Kinds.TryGetValue(extension ?? "", out var k) ? k : FileKind.Other;

        /// <summary>true = signature conforme, false = le contenu n'est pas celui annoncé, null = type sans signature connue.</summary>
        public static bool? HeaderMatches(string extension, byte[] head, int length)
        {
            bool Is(string s, int at = 0) => at + s.Length <= length && Bin.Ascii(head, at, s);
            bool Hex(params byte[] v) => v.Length <= length && !v.Where((x, i) => head[i] != x).Any();
            switch (extension)
            {
                case ".jpg": case ".jpeg": return Hex(0xFF, 0xD8, 0xFF);
                case ".png": return Hex(0x89, 0x50, 0x4E, 0x47);
                case ".gif": return Is("GIF8");
                case ".bmp": return Is("BM");
                case ".pdf": return Is("%PDF");
                case ".docx": case ".xlsx": case ".pptx": case ".odt": case ".ods": case ".odp": case ".zip": case ".apk": case ".jar":
                    return Hex(0x50, 0x4B, 3, 4) || Hex(0x50, 0x4B, 5, 6);
                case ".doc": case ".xls": case ".ppt": case ".msi": return Hex(0xD0, 0xCF, 0x11, 0xE0);
                case ".mp4": case ".m4v": case ".m4a": case ".3gp": case ".heic": return Is("ftyp", 4);
                case ".mov": return Is("ftyp", 4) || Is("moov", 4) || Is("mdat", 4) || Is("wide", 4) || Is("free", 4);
                case ".avi": case ".wav": case ".webp": return Is("RIFF");
                case ".mkv": case ".webm": return Hex(0x1A, 0x45, 0xDF, 0xA3);
                case ".mp3": return Is("ID3") || length > 1 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0;
                case ".rar": return Is("Rar!");
                case ".7z": return Hex(0x37, 0x7A, 0xBC, 0xAF);
                case ".exe": case ".dll": case ".sys": return Is("MZ");
                default: return null;
            }
        }
    }
}
