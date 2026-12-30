using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MareyaUSBFix.Core.Recovery
{
    /// <summary>Lecteur Windows (« E:\ ») ouvert en lecture seule, secteur par secteur.</summary>
    public sealed class RawVolume : IVolumeReader
    {
        private const int Align = 4096; // multiple de toute taille de secteur courante
        private readonly SafeFileHandle _h;
        private readonly byte[] _buffer = new byte[1 << 20];

        public long Length { get; }
        /// <summary>Zones que le disque n'a pas pu lire (remplacées par des zéros).</summary>
        public int BadReads { get; private set; }
        private int _badInRow;

        public RawVolume(string root)
        {
            _h = CreateFile(@"\\.\" + root.Substring(0, 2), 0x80000000, 3, IntPtr.Zero, 3, 0x20000000, IntPtr.Zero);
            if (_h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException(err == 5 ? "Windows refuse la lecture directe de ce lecteur (droits administrateur nécessaires)."
                                               : "Lecteur inaccessible : " + new Win32Exception(err).Message);
            }
            DeviceIoControl(_h, 0x90083, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); // autorise la lecture jusqu'au dernier secteur
            if (!DeviceIoControlLength(_h, 0x7405C, IntPtr.Zero, 0, out long length, 8, out _, IntPtr.Zero))
                throw new IOException("Taille du lecteur inconnue : " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            Length = length;
        }

        public int Read(long offset, byte[] buffer, int index, int count)
        {
            count = (int)Math.Max(0, Math.Min(count, Length - offset));
            int done = 0;
            while (done < count)
            {
                long at = offset + done, start = at / Align * Align;
                int skip = (int)(at - start), want = Math.Min(_buffer.Length, (skip + count - done + Align - 1) / Align * Align);
                want = (int)Math.Min(want, (Length - start + 511) / 512 * 512);
                if (!ReadAligned(start, want))
                {
                    // zone abîmée : relire par petits morceaux et remplacer l'illisible par des zéros
                    want = Math.Min(want, Align);
                    if (ReadAligned(start, want)) _badInRow = 0;
                    else
                    {
                        BadReads++;
                        if (++_badInRow > 2000) throw new IOException("Le disque ne répond plus : rebranchez-le. S'il est en panne, n'insistez pas.");
                        Array.Clear(_buffer, 0, want);
                    }
                }
                int n = Math.Min(want - skip, count - done);
                Buffer.BlockCopy(_buffer, skip, buffer, index + done, n);
                done += n;
            }
            return count;
        }

        private bool ReadAligned(long offset, int count) =>
            SetFilePointerEx(_h, offset, IntPtr.Zero, 0) && ReadFile(_h, AlignedBuffer, count, out int read, IntPtr.Zero) && Copy(read, count);

        // La lecture sans cache exige une mémoire alignée : tampon natif, recopié ensuite
        private IntPtr _native;
        private IntPtr AlignedBuffer => _native != IntPtr.Zero ? _native : _native = VirtualAlloc(IntPtr.Zero, (UIntPtr)_buffer.Length, 0x3000, 4);
        private bool Copy(int read, int wanted)
        {
            if (read < wanted) Array.Clear(_buffer, 0, wanted);
            Marshal.Copy(_native, _buffer, 0, read);
            return true;
        }

        public void Dispose()
        {
            if (_native != IntPtr.Zero) { VirtualFree(_native, UIntPtr.Zero, 0x8000); _native = IntPtr.Zero; }
            _h.Dispose();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFilePointerEx(SafeFileHandle h, long distance, IntPtr newPosition, uint method);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out int read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
        private static extern bool DeviceIoControlLength(SafeFileHandle h, uint code, IntPtr input, int inputSize, out long length, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
    }
}
