using System;
using System.Collections.Generic;
using System.Text;

namespace ArtaloPDF.Ole2
{
    /// <summary>
    /// Reader for the Microsoft Compound Document File Format (OLE2/CFBF),
    /// used by legacy Office formats such as .doc, .xls, and .ppt.
    /// </summary>
    public sealed class CompoundFile : IDisposable
    {
        // -------------------------------------------------------------------------
        // Special sector values
        // -------------------------------------------------------------------------
        private const uint FREESECT   = 0xFFFFFFFF;
        private const uint ENDOFCHAIN = 0xFFFFFFFE;
        private const uint FATSECT    = 0xFFFFFFFD;
        private const uint DIFSECT    = 0xFFFFFFFC;

        // -------------------------------------------------------------------------
        // Magic signature
        // -------------------------------------------------------------------------
        private static readonly byte[] Magic =
            { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

        // -------------------------------------------------------------------------
        // Directory entry object types
        // -------------------------------------------------------------------------
        private const byte OBJ_UNUSED  = 0;
        private const byte OBJ_STORAGE = 1;
        private const byte OBJ_STREAM  = 2;
        private const byte OBJ_ROOT    = 5;

        // -------------------------------------------------------------------------
        // Header fields
        // -------------------------------------------------------------------------
        private readonly byte[]   _data;
        private readonly int      _sectorSize;        // bytes per regular sector (512 or 4096)
        private readonly int      _miniSectorSize;    // bytes per mini-sector (64)
        private readonly uint     _miniCutoff;        // streams smaller than this go into mini stream
        private readonly uint     _firstDirSector;
        private readonly uint     _firstMiniFatSector;
        private readonly uint     _numMiniFatSectors;
        private readonly uint     _firstDifatSector;
        private readonly uint     _numDifatSectors;
        private readonly uint     _numFatSectors;

        // -------------------------------------------------------------------------
        // Parsed tables
        // -------------------------------------------------------------------------
        private readonly uint[]   _fat;               // full FAT (indexed by sector number)
        private readonly uint[]   _miniFat;           // mini FAT

        // -------------------------------------------------------------------------
        // Directory
        // -------------------------------------------------------------------------
        private sealed class DirEntry
        {
            public string Name        = string.Empty;
            public byte   ObjectType;
            public uint   LeftSib;
            public uint   RightSib;
            public uint   Child;
            public uint   StartSector;
            public ulong  Size;
        }

        private readonly List<DirEntry>                         _directory;
        private readonly Dictionary<string, DirEntry>           _streamMap;   // name → entry, case-insensitive
        private          byte[]?                                _miniStreamData; // lazily populated

        // =========================================================================
        // Construction / factory
        // =========================================================================

        private CompoundFile(byte[] data)
        {
            _data = data;

            // --- Validate magic ---
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i])
                    throw new InvalidDataException(
                        $"Not a valid OLE2 compound file: bad magic at byte {i}.");
            }

            // --- Byte order mark (offset 28): must be FE FF (little-endian) ---
            ushort bom = ReadUInt16LE(data, 28);
            if (bom != 0xFFFE)
                throw new InvalidDataException(
                    $"Unsupported byte order mark 0x{bom:X4}; only little-endian (0xFFFE) is supported.");

            // --- Major version → sector size ---
            ushort majorVersion = ReadUInt16LE(data, 26);
            ushort sectorSizePower = ReadUInt16LE(data, 30);

            _sectorSize = 1 << sectorSizePower;

            if (majorVersion == 3 && _sectorSize != 512)
                throw new InvalidDataException(
                    $"Version 3 compound files must have sector size 512, got {_sectorSize}.");
            if (majorVersion == 4 && _sectorSize != 4096)
                throw new InvalidDataException(
                    $"Version 4 compound files must have sector size 4096, got {_sectorSize}.");
            if (majorVersion != 3 && majorVersion != 4)
                throw new InvalidDataException(
                    $"Unsupported major version {majorVersion}; expected 3 or 4.");

            // --- Mini sector size ---
            ushort miniSectorSizePower = ReadUInt16LE(data, 32);
            _miniSectorSize = 1 << miniSectorSizePower;
            if (_miniSectorSize != 64)
                throw new InvalidDataException(
                    $"Unexpected mini sector size {_miniSectorSize}; expected 64.");

            // --- Other header fields ---
            _numFatSectors      = ReadUInt32LE(data, 44);
            _firstDirSector     = ReadUInt32LE(data, 48);
            _miniCutoff         = ReadUInt32LE(data, 56);
            _firstMiniFatSector = ReadUInt32LE(data, 60);
            _numMiniFatSectors  = ReadUInt32LE(data, 64);
            _firstDifatSector   = ReadUInt32LE(data, 68);
            _numDifatSectors    = ReadUInt32LE(data, 72);

            if (_miniCutoff == 0)
                _miniCutoff = 4096; // spec default

            // --- Build FAT ---
            _fat = BuildFat();

            // --- Build mini FAT ---
            _miniFat = BuildMiniFat();

            // --- Read directory ---
            _directory = ReadDirectory();

            // --- Build name→entry map ---
            _streamMap = new Dictionary<string, DirEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (DirEntry entry in _directory)
            {
                if (entry.ObjectType == OBJ_STREAM && !string.IsNullOrEmpty(entry.Name))
                {
                    // Last writer wins if there are duplicate names (shouldn't happen in valid files)
                    _streamMap[entry.Name] = entry;
                }
            }
        }

        /// <summary>Opens a compound file from a file path.</summary>
        public static CompoundFile Open(string path)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            byte[] data = System.IO.File.ReadAllBytes(path);
            return new CompoundFile(data);
        }

        /// <summary>Opens a compound file from a byte array (data is not copied).</summary>
        public static CompoundFile Open(byte[] data)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            return new CompoundFile(data);
        }

        // =========================================================================
        // Public API
        // =========================================================================

        /// <summary>
        /// Returns the raw bytes of the named stream (case-insensitive).
        /// Returns <c>null</c> if the stream does not exist.
        /// </summary>
        public byte[]? ReadStream(string streamName)
        {
            if (streamName is null) throw new ArgumentNullException(nameof(streamName));

            if (!_streamMap.TryGetValue(streamName, out DirEntry? entry))
                return null;

            if (entry.Size < _miniCutoff)
                return ReadMiniSectorChain(entry.StartSector, (uint)entry.Size);

            return ReadSectorChain(entry.StartSector, entry.Size);
        }

        /// <summary>Lists all stream (non-storage) names in the directory.</summary>
        public IEnumerable<string> ListStreams()
        {
            foreach (DirEntry entry in _directory)
            {
                if (entry.ObjectType == OBJ_STREAM && !string.IsNullOrEmpty(entry.Name))
                    yield return entry.Name;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            // Nothing to release; we hold a managed byte array.
            // Implemented to support using-statement idiom.
        }

        // =========================================================================
        // FAT construction
        // =========================================================================

        private uint[] BuildFat()
        {
            // Collect all FAT sector numbers from the DIFAT array in the header
            // (109 entries at offset 76) and from chained DIFAT sectors.
            int entriesPerDifatSector = (_sectorSize / 4) - 1; // last slot = next DIFAT sector
            int entriesPerFatSector   = _sectorSize / 4;

            List<uint> fatSectors = new List<uint>((int)_numFatSectors);

            // --- Header DIFAT array (109 entries at offset 76) ---
            for (int i = 0; i < 109; i++)
            {
                uint sectorNum = ReadUInt32LE(_data, 76 + i * 4);
                if (sectorNum == FREESECT || sectorNum == ENDOFCHAIN)
                    break;
                fatSectors.Add(sectorNum);
            }

            // --- Chained DIFAT sectors ---
            if (_numDifatSectors > 0)
            {
                uint difatSector = _firstDifatSector;
                for (uint d = 0; d < _numDifatSectors; d++)
                {
                    if (difatSector == ENDOFCHAIN || difatSector == FREESECT)
                        break;

                    int sectorOffset = SectorOffset(difatSector);
                    for (int i = 0; i < entriesPerDifatSector; i++)
                    {
                        uint sectorNum = ReadUInt32LE(_data, sectorOffset + i * 4);
                        if (sectorNum == FREESECT || sectorNum == ENDOFCHAIN)
                            break;
                        fatSectors.Add(sectorNum);
                    }

                    // Last entry in DIFAT sector is the next DIFAT sector
                    difatSector = ReadUInt32LE(_data, sectorOffset + entriesPerDifatSector * 4);
                }
            }

            if (fatSectors.Count != (int)_numFatSectors)
            {
                // Non-fatal: trust actual data rather than header count
                // (some writers get this wrong)
            }

            // --- Read all FAT sectors into one flat array ---
            int totalEntries = fatSectors.Count * entriesPerFatSector;
            uint[] fat = new uint[totalEntries];
            int pos = 0;

            foreach (uint fatSectorNum in fatSectors)
            {
                int sectorOffset = SectorOffset(fatSectorNum);
                for (int i = 0; i < entriesPerFatSector; i++)
                {
                    if (pos >= fat.Length) break;
                    fat[pos++] = ReadUInt32LE(_data, sectorOffset + i * 4);
                }
            }

            return fat;
        }

        // =========================================================================
        // Mini FAT construction
        // =========================================================================

        private uint[] BuildMiniFat()
        {
            if (_numMiniFatSectors == 0 || _firstMiniFatSector == ENDOFCHAIN || _firstMiniFatSector == FREESECT)
                return Array.Empty<uint>();

            byte[] miniFatData = ReadSectorChain(_firstMiniFatSector, (ulong)_numMiniFatSectors * (ulong)_sectorSize);
            int count = miniFatData.Length / 4;
            uint[] miniFat = new uint[count];
            for (int i = 0; i < count; i++)
                miniFat[i] = ReadUInt32LE(miniFatData, i * 4);

            return miniFat;
        }

        // =========================================================================
        // Directory reading
        // =========================================================================

        private List<DirEntry> ReadDirectory()
        {
            if (_firstDirSector == ENDOFCHAIN || _firstDirSector == FREESECT)
                throw new InvalidDataException("Invalid first directory sector.");

            byte[] dirData = ReadSectorChain(_firstDirSector);

            int entrySize = 128;
            int entryCount = dirData.Length / entrySize;
            List<DirEntry> entries = new List<DirEntry>(entryCount);

            for (int i = 0; i < entryCount; i++)
            {
                int base_ = i * entrySize;
                DirEntry entry = new DirEntry();

                ushort nameLen = ReadUInt16LE(dirData, base_ + 64); // includes null terminator
                if (nameLen > 64) nameLen = 64;
                if (nameLen >= 2)
                    entry.Name = ReadUtf16(dirData, base_, nameLen - 2); // exclude null terminator
                else
                    entry.Name = string.Empty;

                entry.ObjectType = dirData[base_ + 66];
                // color flag at base_+67 (not needed for reading)
                entry.LeftSib    = ReadUInt32LE(dirData, base_ + 68);
                entry.RightSib   = ReadUInt32LE(dirData, base_ + 72);
                entry.Child      = ReadUInt32LE(dirData, base_ + 76);
                // CLSID (16 bytes) at base_+80, state bits at base_+96 — ignored
                entry.StartSector = ReadUInt32LE(dirData, base_ + 116);

                // Stream size: v3 uses low 4 bytes only (high 4 are padding),
                // v4 uses all 8 bytes.
                uint sizeLow  = ReadUInt32LE(dirData, base_ + 120);
                uint sizeHigh = ReadUInt32LE(dirData, base_ + 124);
                entry.Size = (_sectorSize == 512)
                    ? sizeLow
                    : (ulong)sizeHigh << 32 | sizeLow;

                entries.Add(entry);
            }

            return entries;
        }

        // =========================================================================
        // Sector chain reading
        // =========================================================================

        /// <summary>
        /// Reads a regular-sector chain starting at <paramref name="startSector"/>,
        /// following the FAT until ENDOFCHAIN, and returns the concatenated bytes.
        /// </summary>
        private byte[] ReadSectorChain(uint startSector)
        {
            List<uint> chain = GetSectorChain(startSector);
            int totalBytes = chain.Count * _sectorSize;
            byte[] result = new byte[totalBytes];
            int dest = 0;

            foreach (uint sector in chain)
            {
                int srcOffset = SectorOffset(sector);
                int available = _data.Length - srcOffset;
                int toCopy    = Math.Min(_sectorSize, available);
                if (toCopy < 0) toCopy = 0;
                Array.Copy(_data, srcOffset, result, dest, toCopy);
                dest += _sectorSize; // always advance by sectorSize (zero-padded if short)
            }

            return result;
        }

        /// <summary>
        /// Reads exactly <paramref name="knownSize"/> bytes from a sector chain,
        /// without over-reading (useful when the caller knows the logical size).
        /// </summary>
        private byte[] ReadSectorChain(uint startSector, ulong knownSize)
        {
            if (startSector == ENDOFCHAIN || startSector == FREESECT || knownSize == 0)
                return Array.Empty<byte>();

            List<uint> chain = GetSectorChain(startSector);
            ulong totalBytes = (ulong)chain.Count * (ulong)_sectorSize;
            ulong readBytes  = Math.Min(knownSize, totalBytes);

            byte[] result = new byte[readBytes];
            ulong dest    = 0;

            foreach (uint sector in chain)
            {
                if (dest >= readBytes) break;

                int  srcOffset = SectorOffset(sector);
                ulong remaining = readBytes - dest;
                int  toCopy    = (int)Math.Min((ulong)_sectorSize, remaining);
                int  available = _data.Length - srcOffset;
                toCopy = Math.Min(toCopy, available);
                if (toCopy > 0)
                    Array.Copy(_data, srcOffset, result, (int)dest, toCopy);
                dest += (ulong)_sectorSize;
            }

            return result;
        }

        /// <summary>
        /// Reads a mini-sector chain, returning exactly <paramref name="size"/> bytes.
        /// </summary>
        private byte[] ReadMiniSectorChain(uint startSector, uint size)
        {
            if (startSector == ENDOFCHAIN || startSector == FREESECT || size == 0)
                return Array.Empty<byte>();

            // Ensure mini stream data is cached
            byte[] miniStream = GetMiniStreamData();

            List<uint> chain = GetMiniSectorChain(startSector);
            uint readBytes   = Math.Min(size, (uint)(chain.Count * _miniSectorSize));
            byte[] result    = new byte[readBytes];
            uint dest        = 0;

            foreach (uint miniSector in chain)
            {
                if (dest >= readBytes) break;

                int  srcOffset = (int)miniSector * _miniSectorSize;
                uint remaining = readBytes - dest;
                int  toCopy    = (int)Math.Min((uint)_miniSectorSize, remaining);
                int  available = miniStream.Length - srcOffset;
                toCopy = Math.Min(toCopy, available);
                if (toCopy > 0)
                    Array.Copy(miniStream, srcOffset, result, (int)dest, toCopy);
                dest += (uint)_miniSectorSize;
            }

            return result;
        }

        // =========================================================================
        // Chain helpers
        // =========================================================================

        private List<uint> GetSectorChain(uint startSector)
        {
            List<uint> chain = new List<uint>();
            uint current     = startSector;
            HashSet<uint> visited = new HashSet<uint>(); // cycle guard

            while (current != ENDOFCHAIN && current != FREESECT)
            {
                if (current == FATSECT || current == DIFSECT)
                    throw new InvalidDataException(
                        $"Unexpected special sector value 0x{current:X8} encountered in sector chain.");

                if (!visited.Add(current))
                    throw new InvalidDataException(
                        $"Cycle detected in FAT chain at sector {current}.");

                if (current >= _fat.Length)
                    throw new InvalidDataException(
                        $"FAT chain references out-of-bounds sector {current} (FAT has {_fat.Length} entries).");

                chain.Add(current);
                current = _fat[current];
            }

            return chain;
        }

        private List<uint> GetMiniSectorChain(uint startSector)
        {
            List<uint> chain = new List<uint>();
            uint current     = startSector;
            HashSet<uint> visited = new HashSet<uint>();

            while (current != ENDOFCHAIN && current != FREESECT)
            {
                if (!visited.Add(current))
                    throw new InvalidDataException(
                        $"Cycle detected in mini FAT chain at mini-sector {current}.");

                if (current >= _miniFat.Length)
                    throw new InvalidDataException(
                        $"Mini FAT chain references out-of-bounds mini-sector {current} " +
                        $"(mini FAT has {_miniFat.Length} entries).");

                chain.Add(current);
                current = _miniFat[current];
            }

            return chain;
        }

        // =========================================================================
        // Mini stream cache
        // =========================================================================

        private byte[] GetMiniStreamData()
        {
            if (_miniStreamData is not null)
                return _miniStreamData;

            // The mini stream is the data content of the root directory entry (index 0).
            if (_directory.Count == 0)
                throw new InvalidDataException("Directory is empty; cannot locate root entry.");

            DirEntry root = _directory[0];
            if (root.ObjectType != OBJ_ROOT)
                throw new InvalidDataException(
                    $"Directory entry 0 is not a root entry (type={root.ObjectType}).");

            if (root.StartSector == ENDOFCHAIN || root.StartSector == FREESECT || root.Size == 0)
            {
                _miniStreamData = Array.Empty<byte>();
                return _miniStreamData;
            }

            _miniStreamData = ReadSectorChain(root.StartSector, root.Size);
            return _miniStreamData;
        }

        // =========================================================================
        // Low-level helpers
        // =========================================================================

        /// <summary>Returns the byte offset of sector <paramref name="sector"/> in <c>_data</c>.</summary>
        private int SectorOffset(uint sector)
        {
            // The file header occupies sector -1 (the first 512 or 4096 bytes),
            // so sector 0 starts immediately after the header.
            long offset = ((long)sector + 1) * _sectorSize;
            if (offset < 0 || offset > _data.Length)
                throw new InvalidDataException(
                    $"Sector {sector} maps to file offset {offset}, which is out of range " +
                    $"(file size={_data.Length}).");
            return (int)offset;
        }

        private static uint ReadUInt32LE(byte[] data, int offset)
        {
            if (offset < 0 || offset + 4 > data.Length)
                throw new InvalidDataException(
                    $"Cannot read uint32 at offset {offset}: data length is {data.Length}.");
            return (uint)(data[offset]
                        | data[offset + 1] << 8
                        | data[offset + 2] << 16
                        | data[offset + 3] << 24);
        }

        private static ushort ReadUInt16LE(byte[] data, int offset)
        {
            if (offset < 0 || offset + 2 > data.Length)
                throw new InvalidDataException(
                    $"Cannot read uint16 at offset {offset}: data length is {data.Length}.");
            return (ushort)(data[offset] | data[offset + 1] << 8);
        }

        private static string ReadUtf16(byte[] data, int offset, int byteLen)
        {
            if (byteLen <= 0) return string.Empty;
            if (offset < 0 || offset + byteLen > data.Length)
                throw new InvalidDataException(
                    $"Cannot read {byteLen} UTF-16 bytes at offset {offset}: data length is {data.Length}.");
            return Encoding.Unicode.GetString(data, offset, byteLen);
        }
    }
}
