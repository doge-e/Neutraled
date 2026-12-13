// Neutraled.Builder.NtlmodContainer - read-only NTLMOD v2 container reader (Task139, P3-R2).
//
// Scope (all Proposed - Not Approved - Not Frozen):
//   * open a .ntlmod (ZIP) read-only and parse the central directory without extracting entries;
//   * validate entry paths, duplicates, case collisions, directory entries, compression method,
//     encryption, ZIP64, symlink attributes, declared sizes, entry count, total size and ratio;
//   * validate every local file header against the central directory (ZIP confusion);
//   * bounded read of the root manifest and delegate manifest validation to NtlmodManifestReader;
//   * recognise the legacy root mod.json without ever projecting it as a v2 manifest.
//
// Deliberately NOT done here: extraction, overwrite, repair, recursive manifest search, signature or
// content hashing (Task140), and the transaction model (Task142). The raw container is never written.
//
// BCL-only so tools/ntlmod-reader-test.ps1 can compile this file standalone.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Neutraled.Builder;

/// <summary>Stable diagnostic codes of the container layer (Proposed).</summary>
public static class NtlmodContainerCodes
{
    // L0 - container unusable.
    public const string NotFile = "CONT-NOT-FILE";
    public const string Unreadable = "CONT-UNREADABLE";
    public const string NotZip = "CONT-NOT-ZIP";
    public const string Zip64Unsupported = "CONT-ZIP64-UNSUPPORTED";
    public const string Truncated = "CONT-TRUNCATED";
    public const string Zip64Structure = "CONT-ZIP64-STRUCTURE";

    // L1 - entry set rejected before any extraction.
    public const string CentralMismatch = "CONT-CENTRAL-MISMATCH";
    public const string CentralGap = "CONT-CENTRAL-GAP";
    public const string EntryRange = "CONT-ENTRY-RANGE";
    public const string EntryOverlap = "CONT-ENTRY-OVERLAP";
    public const string EntryCount = "CONT-ENTRY-COUNT";
    public const string ExtraField = "CONT-EXTRA-FIELD";
    public const string EntryDisk = "CONT-ENTRY-DISK";
    public const string Zip64ExtraMismatch = "CONT-ZIP64-EXTRA-MISMATCH";
    public const string NameEmpty = "CONT-NAME-EMPTY";
    public const string NameTooLong = "CONT-NAME-TOO-LONG";
    public const string NameSegments = "CONT-NAME-SEGMENTS";
    public const string NameBackslash = "CONT-NAME-BACKSLASH";
    public const string NameTraversal = "CONT-NAME-TRAVERSAL";
    public const string NameAbsolute = "CONT-NAME-ABSOLUTE";
    public const string NameDrive = "CONT-NAME-DRIVE";
    public const string NameUnc = "CONT-NAME-UNC";
    public const string NameControl = "CONT-NAME-CONTROL";
    public const string NameReservedChar = "CONT-NAME-RESERVED-CHAR";
    public const string NameDevice = "CONT-NAME-DEVICE";
    public const string NameTrailingSpace = "CONT-NAME-TRAILING-SPACE";
    public const string NameTrailingDot = "CONT-NAME-TRAILING-DOT";
    public const string NameEmptySegment = "CONT-NAME-EMPTY-SEGMENT";
    public const string NameDotSegment = "CONT-NAME-DOT-SEGMENT";
    public const string NameEncoding = "CONT-NAME-ENCODING";
    public const string DupPath = "CONT-DUP-PATH";
    public const string CaseCollision = "CONT-CASE-COLLISION";
    public const string DirNonEmpty = "CONT-DIR-NONEMPTY";
    public const string DirMarkerMismatch = "CONT-DIR-MARKER";
    public const string EntryMethod = "CONT-ENTRY-METHOD";
    public const string EntryEncrypted = "CONT-ENTRY-ENCRYPTED";
    public const string EntryStrongEncryption = "CONT-ENTRY-STRONG-ENCRYPT";
    public const string EntryMaskedHeader = "CONT-ENTRY-MASKED-HEADER";
    public const string EntryDataDescriptor = "CONT-ENTRY-DATA-DESCRIPTOR";
    public const string EntryFlags = "CONT-ENTRY-FLAGS";
    public const string EntrySymlink = "CONT-ENTRY-SYMLINK";
    public const string EntrySize = "CONT-ENTRY-SIZE";
    public const string TotalSize = "CONT-TOTAL-SIZE";
    public const string Ratio = "CONT-RATIO";

    // L2 - manifest layer.
    public const string ManifestMissing = "CONT-MANIFEST-MISSING";
    public const string ManifestDuplicate = "CONT-MANIFEST-DUPLICATE";
    public const string ManifestCase = "CONT-MANIFEST-CASE";
    public const string ManifestNotRoot = "CONT-MANIFEST-NOT-ROOT";
    public const string ManifestPriority = "CONT-MANIFEST-PRIORITY";
    public const string ManifestSize = "CONT-MANIFEST-SIZE";
    public const string ManifestVersion = "CONT-MANIFEST-VERSION";
    public const string ManifestJson = "CONT-MANIFEST-JSON";
    public const string ManifestRead = "CONT-MANIFEST-READ";
    public const string LegacyModJson = "CONT-LEGACY-MODJSON";

    // L4 - payload read.
    public const string EntryRead = "CONT-ENTRY-READ";
    public const string SizeMismatch = "CONT-SIZE-MISMATCH";
    public const string CrcMismatch = "CONT-CRC-MISMATCH";
    public const string LimitExceeded = "CONT-LIMIT-EXCEEDED";
}

public enum NtlmodContainerSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>One container diagnostic. <see cref="Fatal"/> marks an L0-L2/L4 violation that makes the container unusable.</summary>
public sealed class NtlmodContainerDiagnostic
{
    public required string Code { get; init; }
    public required NtlmodContainerSeverity Severity { get; init; }
    public string? Entry { get; init; }
    public required string Message { get; init; }
    public bool Fatal { get; init; }

    public override string ToString()
        => Code + " [" + Severity + (Fatal ? "/fatal" : "") + "]" + (Entry is null ? "" : " (" + Entry + ")") + ": " + Message;
}

public enum NtlmodContainerEntryKind
{
    File = 0,
    Directory = 1,
}

/// <summary>A central-directory entry as declared by the archive. No content is read unless explicitly requested.</summary>
public sealed class NtlmodContainerEntry
{
    public required string RawName { get; init; }
    public required string NormalizedName { get; init; }
    public required NtlmodContainerEntryKind Kind { get; init; }
    public int CompressionMethod { get; init; }
    public ushort GeneralPurposeFlags { get; init; }
    public bool Encrypted { get; init; }
    public bool IsSymlink { get; init; }
    public bool UsesZip64 { get; init; }
    public long CompressedLength { get; init; }
    public long UncompressedLength { get; init; }
    public uint Crc32 { get; init; }
    public long LocalHeaderOffset { get; init; }
    public bool IsManifest { get; set; }
    public bool IsDeclaredByManifest { get; set; }
    public string? DeclaredKind { get; set; }
    public List<NtlmodContainerDiagnostic> Diagnostics { get; } = new();

    public bool HasError => Diagnostics.Any(d => d.Severity == NtlmodContainerSeverity.Error);
    public bool HasWarning => Diagnostics.Any(d => d.Severity == NtlmodContainerSeverity.Warning);
    public bool UsesDataDescriptor => (GeneralPurposeFlags & 0x0008) != 0;
}

/// <summary>Limits applied before and during reading (contract §7.2, D-05 Proposed).</summary>
public sealed class NtlmodContainerLimits
{
    public int MaxEntries { get; init; } = 4096;
    public long MaxEntryUncompressedBytes { get; init; } = 64L * 1024 * 1024;
    public long MaxTotalUncompressedBytes { get; init; } = 512L * 1024 * 1024;
    public double MaxCompressionRatio { get; init; } = 100.0;
    public long RatioMinBytes { get; init; } = 64L * 1024;
    public long MaxManifestBytes { get; init; } = 1024 * 1024;
    public int MaxEntryPathLength { get; init; } = 240;
    public int MaxPathSegments { get; init; } = 32;
    public long MaxCentralDirectoryBytes { get; init; } = 64L * 1024 * 1024;

    public static NtlmodContainerLimits Default { get; } = new();
}

/// <summary>Read-only result of opening a container.</summary>
public sealed class NtlmodContainerResult
{
    public string? SourcePath { get; init; }
    public long FileLength { get; init; }
    public bool Opened { get; init; }
    public bool IsZip64 { get; init; }
    public IReadOnlyList<NtlmodContainerEntry> Entries { get; init; } = Array.Empty<NtlmodContainerEntry>();
    public NtlmodManifestReadResult? Manifest { get; init; }
    public string? ManifestEntryName { get; init; }
    public bool ManifestIsLegacy { get; init; }
    public IReadOnlyList<NtlmodContainerDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodContainerDiagnostic>();

    public int ExitCode { get; init; }
    public bool Ok => ExitCode == 0;
    public bool HasFatal => Diagnostics.Any(d => d.Fatal);
    public int ErrorCount => Diagnostics.Count(d => d.Severity == NtlmodContainerSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == NtlmodContainerSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == NtlmodContainerSeverity.Info);

    public bool HasCode(string code) => Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));
}

/// <summary>Read-only NTLMOD container reader. Never extracts, never writes, never repairs.</summary>
public static class NtlmodContainerReader
{
    private const uint LocalHeaderSignature = 0x04034b50;
    private const uint CentralHeaderSignature = 0x02014b50;
    private const uint EndOfCentralDirectorySignature = 0x06054b50;
    private const uint Zip64EndOfCentralDirectorySignature = 0x06064b50;
    private const uint Zip64EndOfCentralDirectoryLocatorSignature = 0x07064b50;
    private const ushort Zip64ExtraFieldId = 0x0001;
    private const ushort Utf8NameFlag = 0x0800;
    private const ushort EncryptedFlag = 0x0001;
    private const ushort CompressionOptionFlags = 0x0006;
    private const ushort DataDescriptorFlag = 0x0008;
    private const ushort PatchedDataFlag = 0x0020;
    private const ushort StrongEncryptionFlag = 0x0040;
    private const ushort MaskedLocalHeaderFlag = 0x2000;
    private const int DataDescriptorReserveBytes = 16;
    private static readonly char[] ReservedNameChars = { '<', '>', ':', '"', '|', '?', '*' };
    private const int EndOfCentralDirectorySize = 22;
    private const int MaxCommentSize = 65535;

    /// <summary>Open a container file read-only.</summary>
    public static NtlmodContainerResult Open(string? path, NtlmodContainerLimits? limits = null)
    {
        limits ??= NtlmodContainerLimits.Default;
        if (string.IsNullOrWhiteSpace(path))
            return Unopened(null, NtlmodContainerCodes.NotFile, "container path is empty");
        if (!File.Exists(path))
            return Unopened(path, NtlmodContainerCodes.NotFile, "container file does not exist");

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex)
        {
            return Unopened(path, NtlmodContainerCodes.Unreadable, "container could not be opened: " + ex.Message);
        }

        using (stream)
            return Open(stream, path, limits);
    }

    /// <summary>Open a container from a seekable stream. The stream is read but never written or disposed by the reader.</summary>
    public static NtlmodContainerResult Open(Stream? stream, string? sourceLabel = null, NtlmodContainerLimits? limits = null)
    {
        limits ??= NtlmodContainerLimits.Default;
        var diagnostics = new List<NtlmodContainerDiagnostic>();
        if (stream is null || !stream.CanRead || !stream.CanSeek)
            return Unopened(sourceLabel, NtlmodContainerCodes.Unreadable, "container stream is null or not seekable/readable");

        long fileLength;
        try
        {
            fileLength = stream.Length;
        }
        catch (Exception ex)
        {
            return Unopened(sourceLabel, NtlmodContainerCodes.Unreadable, "container length could not be read: " + ex.Message);
        }

        if (fileLength < EndOfCentralDirectorySize)
            return Unopened(sourceLabel, NtlmodContainerCodes.NotZip, "file is too short to be a ZIP container", fileLength);

        EndOfCentralDirectory eocd;
        try
        {
            if (!TryReadEndOfCentralDirectory(stream, fileLength, out eocd, out var eocdError))
            {
                return Unopened(sourceLabel, NtlmodContainerCodes.NotZip, eocdError ?? "end of central directory not found", fileLength);
            }
        }
        catch (Exception ex)
        {
            return Unopened(sourceLabel, NtlmodContainerCodes.Unreadable, "end of central directory could not be read: " + ex.Message, fileLength);
        }

        if (eocd.Zip64Malformed)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.Zip64Structure, null,
                "ZIP64 end-of-central-directory locator is present but malformed: " + eocd.Zip64Problem));
            return Result(sourceLabel, fileLength, false, true, diagnostics, Array.Empty<NtlmodContainerEntry>(), null, null, false);
        }

        if (eocd.IsZip64)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.Zip64Unsupported, null,
                "ZIP64 containers are not supported by this reader (explicit rejection, see contract D-05/D-07)"));
            return Result(sourceLabel, fileLength, false, true, diagnostics, Array.Empty<NtlmodContainerEntry>(), null, null, false);
        }

        var entries = new List<NtlmodContainerEntry>();
        try
        {
            var read = ReadCentralDirectory(stream, fileLength, eocd, limits, diagnostics, entries);
            if (!read)
                return Result(sourceLabel, fileLength, false, false, diagnostics, entries, null, null, false);
        }
        catch (Exception ex)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                "central directory could not be parsed: " + ex.GetType().Name + ": " + ex.Message));
            return Result(sourceLabel, fileLength, false, false, diagnostics, entries, null, null, false);
        }

        ValidateLayout(stream, eocd, entries, diagnostics);

        // A structural failure (L0/L1) means the entry set is not trustworthy. Keep the partial entry list
        // for diagnostics, but never resolve or read the manifest from it: Ok stays false, ExitCode stays 3
        // and Manifest stays null (contract §9.1; no silent downgrade).
        NtlmodManifestReadResult? manifest = null;
        string? manifestName = null;
        var legacy = false;
        if (!diagnostics.Any(d => d.Fatal))
        {
            var v2 = LocateManifest(entries, diagnostics);
            var hasLegacy = TryLocateLegacyManifest(entries, out var legacyEntry, diagnostics);
            if (v2 is not null)
            {
                if (hasLegacy)
                    diagnostics.Add(new NtlmodContainerDiagnostic
                    {
                        Code = NtlmodContainerCodes.ManifestPriority,
                        Severity = NtlmodContainerSeverity.Warning,
                        Entry = legacyEntry!.RawName,
                        Message = "root ntlmod.json and root mod.json both exist; the v2 manifest wins and mod.json is ignored",
                    });
                manifestName = v2.RawName;
                manifest = ReadManifest(stream, v2, limits, diagnostics);
            }
            else if (hasLegacy)
            {
                legacy = true;
                manifestName = legacyEntry!.RawName;
                diagnostics.Add(new NtlmodContainerDiagnostic
                {
                    Code = NtlmodContainerCodes.LegacyModJson,
                    Severity = NtlmodContainerSeverity.Warning,
                    Entry = legacyEntry.RawName,
                    Message = "legacy v1 mod.json; accepted in read-only compatibility mode",
                });
            }
            else
            {
                diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestMissing, null,
                    "container has no root ntlmod.json and no legacy root mod.json"));
            }
        }

        return Result(sourceLabel, fileLength, true, false, diagnostics, entries, manifest, manifestName, legacy);
    }

    /// <summary>
    /// Bounded, read-only read of one entry payload. Returns the bytes and validates CRC and declared sizes.
    /// Never writes; the stream position is left unspecified. Callers must treat a non-null <c>error</c> as fatal.
    /// </summary>
    public static byte[]? ReadEntryData(Stream stream, NtlmodContainerEntry entry, long maxBytes, out string? error)
    {
        error = null;
        if (stream is null || entry is null) { error = "stream or entry is null"; return null; }
        if (!stream.CanRead || !stream.CanSeek) { error = "stream is not readable/seekable"; return null; }
        if (entry.Kind == NtlmodContainerEntryKind.Directory) { error = "entry is a directory"; return null; }
        if (entry.Encrypted) { error = "entry is encrypted"; return null; }
        if (entry.UsesDataDescriptor) { error = "entry uses a data descriptor"; return null; }
        if (entry.CompressionMethod != 0 && entry.CompressionMethod != 8) { error = "unsupported compression method " + entry.CompressionMethod; return null; }
        if (entry.UncompressedLength > maxBytes) { error = "entry exceeds the read limit"; return null; }

        try
        {
            stream.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
            var header = new byte[30];
            if (!ReadExactly(stream, header, 0, 30)) { error = "local header is truncated"; return null; }
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature) { error = "local header signature mismatch"; return null; }
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
            var dataOffset = entry.LocalHeaderOffset + 30 + nameLength + extraLength;
            if (dataOffset + entry.CompressedLength > stream.Length) { error = "entry data is truncated"; return null; }

            using var payload = new SubStream(stream, dataOffset, entry.CompressedLength, leaveOpen: true);
            var output = new MemoryStream();
            if (entry.CompressionMethod == 0)
            {
                if (entry.CompressedLength > maxBytes) { error = "stored entry exceeds the read limit"; return null; }
                payload.CopyTo(output);
            }
            else
            {
                using var deflate = new DeflateStream(payload, CompressionMode.Decompress, leaveOpen: true);
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = deflate.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    total += read;
                    if (total > maxBytes) { error = "entry exceeds the read limit while inflating"; return null; }
                    output.Write(buffer, 0, read);
                }
            }

            var bytes = output.ToArray();
            if (bytes.LongLength != entry.UncompressedLength)
            {
                error = "declared uncompressed size " + entry.UncompressedLength + " does not match actual " + bytes.LongLength;
                return null;
            }
            if (entry.CompressionMethod == 0 && payload.Position != 0 && entry.CompressedLength != entry.UncompressedLength)
            {
                error = "stored entry has different compressed and uncompressed sizes";
                return null;
            }

            var actualCrc = Crc32.Compute(bytes);
            if (actualCrc != entry.Crc32)
            {
                error = "CRC mismatch: declared 0x" + entry.Crc32.ToString("X8") + ", actual 0x" + actualCrc.ToString("X8");
                return null;
            }

            return bytes;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private static NtlmodManifestReadResult? ReadManifest(
        Stream stream, NtlmodContainerEntry entry, NtlmodContainerLimits limits, List<NtlmodContainerDiagnostic> diagnostics)
    {
        if (entry.UncompressedLength > limits.MaxManifestBytes)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestSize, entry.RawName,
                "manifest declares " + entry.UncompressedLength + " bytes, over the " + limits.MaxManifestBytes + " byte limit"));
            return null;
        }

        var bytes = ReadEntryData(stream, entry, limits.MaxManifestBytes, out var readError);
        if (bytes is null)
        {
            var code = readError is not null && readError.Contains("CRC", StringComparison.Ordinal)
                ? NtlmodContainerCodes.CrcMismatch
                : readError is not null && readError.Contains("declared uncompressed size", StringComparison.Ordinal)
                    ? NtlmodContainerCodes.SizeMismatch
                    : NtlmodContainerCodes.ManifestRead;
            diagnostics.Add(Fatal(code, entry.RawName, "manifest could not be read: " + readError));
            return null;
        }

        var manifest = NtlmodManifestReader.FromBytes(bytes, entry.RawName);
        if (manifest.ExitCode != 0)
        {
            // Map manifest-layer failures onto container diagnostics without weakening them. The version
            // layer runs before the schema, so 'SchemaAvailable == false' on its own is not a schema failure.
            var versionFailure = manifest.Diagnostics.Any(d =>
                string.Equals(d.Code, NtlmodManifestCodes.VersionMissing, StringComparison.Ordinal) ||
                string.Equals(d.Code, NtlmodManifestCodes.VersionUnsupported, StringComparison.Ordinal) ||
                string.Equals(d.Code, NtlmodManifestCodes.FieldType, StringComparison.Ordinal) && d.Pointer == "/manifestVersion");
            var code = versionFailure ? NtlmodContainerCodes.ManifestVersion : NtlmodContainerCodes.ManifestJson;
            diagnostics.Add(Fatal(code, entry.RawName,
                "manifest validation failed: " + (manifest.Diagnostics.FirstOrDefault()?.Code ?? "unknown")));
        }

        return manifest;
    }

    // ------------------------------------------------------------------ EOCD / central directory

    private readonly struct EndOfCentralDirectory
    {
        public EndOfCentralDirectory(
            int entriesThisDisk, int totalEntries, int diskNumber, int cdStartDisk,
            long cdSize, long cdOffset, bool isZip64, bool zip64Malformed, string? zip64Problem,
            int commentLength, long eocdOffset)
        {
            EntriesThisDisk = entriesThisDisk;
            TotalEntries = totalEntries;
            DiskNumber = diskNumber;
            CdStartDisk = cdStartDisk;
            CdSize = cdSize;
            CdOffset = cdOffset;
            IsZip64 = isZip64;
            Zip64Malformed = zip64Malformed;
            Zip64Problem = zip64Problem;
            CommentLength = commentLength;
            EocdOffset = eocdOffset;
        }

        public int EntriesThisDisk { get; }
        public int TotalEntries { get; }
        public int DiskNumber { get; }
        public int CdStartDisk { get; }
        public long CdSize { get; }
        public long CdOffset { get; }
        public bool IsZip64 { get; }
        public bool Zip64Malformed { get; }
        public string? Zip64Problem { get; }
        public int CommentLength { get; }
        public long EocdOffset { get; }
    }

    private static bool TryReadEndOfCentralDirectory(Stream stream, long fileLength, out EndOfCentralDirectory eocd, out string? error)
    {
        eocd = default;
        error = null;
        var scanLength = (int)Math.Min(fileLength, EndOfCentralDirectorySize + MaxCommentSize + 20);
        var buffer = new byte[scanLength];
        stream.Seek(fileLength - scanLength, SeekOrigin.Begin);
        if (!ReadExactly(stream, buffer, 0, scanLength)) { error = "file tail is truncated"; return false; }

        for (var i = scanLength - EndOfCentralDirectorySize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i)) != EndOfCentralDirectorySignature) continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i + 20));
            if (i + EndOfCentralDirectorySize + commentLength != scanLength) continue;

            var entriesThisDisk = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i + 8));
            var totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i + 10));
            var cdSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i + 12));
            var cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i + 16));
            var diskNumber = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i + 4));
            var cdStartDisk = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(i + 6));
            var eocdOffset = fileLength - scanLength + i;

            // ZIP64 is detected structurally, never by scanning the file tail for a byte pattern: a byte
            // sequence that merely looks like the ZIP64 signature inside a comment or payload is not
            // evidence. The classic EOCD is authoritative for an entry set that does not use ZIP64.
            var hasZip64Sentinel = entriesThisDisk == 0xFFFF || totalEntries == 0xFFFF
                || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF
                || diskNumber == 0xFFFF || cdStartDisk == 0xFFFF;
            var hasLocator = ProbeZip64Locator(stream, fileLength, eocdOffset, out var locatorProblem);
            var isZip64 = hasZip64Sentinel || hasLocator;
            var zip64Malformed = hasLocator && locatorProblem is not null;
            eocd = new EndOfCentralDirectory(entriesThisDisk, totalEntries, diskNumber, cdStartDisk, cdSize, cdOffset,
                isZip64, zip64Malformed, locatorProblem, commentLength, eocdOffset);
            return true;
        }

        error = "end of central directory record not found";
        return false;
    }

    /// <summary>
    /// Check whether a ZIP64 end-of-central-directory locator sits immediately before the classic EOCD and
    /// whether it is structurally valid. Returns true only when the locator signature is present at that
    /// exact position; <paramref name="problem"/> is null only when the locator points at a plausible ZIP64
    /// end-of-central-directory record. A signature anywhere else in the file is not evidence of ZIP64.
    /// </summary>
    private static bool ProbeZip64Locator(Stream stream, long fileLength, long eocdOffset, out string? problem)
    {
        problem = null;
        const int locatorSize = 20;
        if (eocdOffset < locatorSize) return false;
        var offset = eocdOffset - locatorSize;
        var buffer = new byte[locatorSize];
        try
        {
            stream.Seek(offset, SeekOrigin.Begin);
            if (!ReadExactly(stream, buffer, 0, locatorSize))
            {
                problem = "ZIP64 locator could not be read";
                return true;
            }
        }
        catch (Exception ex)
        {
            problem = "ZIP64 locator could not be read: " + ex.GetType().Name + ": " + ex.Message;
            return true;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != Zip64EndOfCentralDirectoryLocatorSignature)
            return false;

        var diskWithEocd = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        var zip64Offset = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(8));
        var totalDisks = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(16));
        if (diskWithEocd != 0)
            problem = "ZIP64 locator declares end-of-central-directory disk " + diskWithEocd + " instead of disk 0";
        else if (totalDisks != 1)
            problem = "ZIP64 locator declares " + totalDisks + " disks instead of 1";
        else if (zip64Offset < 0 || zip64Offset + 56 > offset)
            problem = "ZIP64 locator points outside the record area before the classic EOCD";
        else
        {
            var header = new byte[12];
            try
            {
                stream.Seek(zip64Offset, SeekOrigin.Begin);
                if (!ReadExactly(stream, header, 0, 12))
                    problem = "ZIP64 end-of-central-directory record is truncated";
                else if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Zip64EndOfCentralDirectorySignature)
                    problem = "ZIP64 locator does not point at a ZIP64 end-of-central-directory record";
                else
                {
                    var sizeOfRecord = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(4));
                    if (sizeOfRecord < 44)
                        problem = "ZIP64 end-of-central-directory record declares a record size of " + sizeOfRecord;
                    else if (zip64Offset + 12 + sizeOfRecord > offset)
                        problem = "ZIP64 end-of-central-directory record extends past the classic EOCD";
                }
            }
            catch (Exception ex)
            {
                problem = "ZIP64 record could not be read: " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        return true;
    }

    private static bool ReadCentralDirectory(
        Stream stream, long fileLength, EndOfCentralDirectory eocd, NtlmodContainerLimits limits,
        List<NtlmodContainerDiagnostic> diagnostics, List<NtlmodContainerEntry> entries)
    {
        if (eocd.EntriesThisDisk != eocd.TotalEntries)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                "multi-disk archives are not supported (entries this disk " + eocd.EntriesThisDisk + " of " + eocd.TotalEntries + ")"));
            return false;
        }
        if (eocd.DiskNumber != 0 || eocd.CdStartDisk != 0)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                "end of central directory declares disk " + eocd.DiskNumber + " and central directory start disk "
                + eocd.CdStartDisk + "; single-volume containers require disk 0"));
            return false;
        }
        if (eocd.CdSize > limits.MaxCentralDirectoryBytes)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                "central directory declares " + eocd.CdSize + " bytes, over the " + limits.MaxCentralDirectoryBytes + " byte parse limit"));
            return false;
        }
        if (eocd.CdOffset < 0 || eocd.CdSize < 0 || eocd.CdOffset + eocd.CdSize > fileLength)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.Truncated, null,
                "central directory range " + eocd.CdOffset + "+" + eocd.CdSize + " lies outside the file (" + fileLength + " bytes)"));
            return false;
        }
        if (eocd.CdSize == 0 && eocd.TotalEntries == 0)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestMissing, null, "container has no entries and no root manifest"));
            return true;
        }

        var cd = new byte[eocd.CdSize];
        stream.Seek(eocd.CdOffset, SeekOrigin.Begin);
        if (!ReadExactly(stream, cd, 0, cd.Length))
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.Truncated, null, "central directory is truncated"));
            return false;
        }

        var offset = 0;
        while (offset + 46 <= cd.Length)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset)) != CentralHeaderSignature)
            {
                diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                    "central directory header signature mismatch at offset " + offset));
                return false;
            }

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 8));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 10));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 16));
            var compressed = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 20));
            var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 24));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 28));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 30));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 32));
            var diskNumberStart = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 34));
            var externalAttributes = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 38));
            var localOffset = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 42));
            var variableLength = nameLength + extraLength + commentLength;
            if (offset + 46 + variableLength > cd.Length)
            {
                diagnostics.Add(Fatal(NtlmodContainerCodes.Truncated, null, "central directory entry is truncated"));
                return false;
            }

            var nameBytes = cd.AsSpan(offset + 46, nameLength).ToArray();
            var extra = cd.AsSpan(offset + 46 + nameLength, extraLength).ToArray();
            string name;
            try
            {
                name = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(nameBytes);
            }
            catch (DecoderFallbackException)
            {
                diagnostics.Add(Fatal(NtlmodContainerCodes.NameEncoding, null, "entry name is not valid UTF-8"));
                return false;
            }

            // Extra fields are parsed structurally (HeaderID + DataSize + Data) on the exact byte block.
            // A truncated header, a field that runs past the block or a malformed ZIP64 field is fatal:
            // unknown-but-well-formed fields are ignored, but they never widen what the reader accepts.
            var extraParse = TryParseExtraFields(extra);
            var usesZip64 = extraParse.HasZip64;

            var isDirectory = name.EndsWith("/", StringComparison.Ordinal)
                || (externalAttributes & 0x10) != 0;
            var unixMode = (externalAttributes >> 16) & 0xFFFF;
            var isSymlink = (unixMode & 0xF000) == 0xA000;

            var entry = new NtlmodContainerEntry
            {
                RawName = name,
                NormalizedName = NormalizePath(name),
                Kind = isDirectory ? NtlmodContainerEntryKind.Directory : NtlmodContainerEntryKind.File,
                CompressionMethod = method,
                GeneralPurposeFlags = flags,
                Encrypted = (flags & EncryptedFlag) != 0,
                IsSymlink = isSymlink,
                UsesZip64 = usesZip64,
                CompressedLength = compressed,
                UncompressedLength = uncompressed,
                Crc32 = crc,
                LocalHeaderOffset = localOffset,
            };
            entries.Add(entry);

            if (extraParse.Problem is not null)
            {
                var problem = Fatal(NtlmodContainerCodes.ExtraField, name,
                    "central directory extra fields are malformed: " + extraParse.Problem);
                entry.Diagnostics.Add(problem);
                diagnostics.Add(problem);
                return false;
            }
            if (usesZip64)
            {
                var zip64 = Fatal(NtlmodContainerCodes.Zip64Unsupported, name, "entry stores sizes in a ZIP64 extra field");
                entry.Diagnostics.Add(zip64);
                diagnostics.Add(zip64);
            }
            if (diskNumberStart != 0)
            {
                var disk = Fatal(NtlmodContainerCodes.EntryDisk, name,
                    "entry declares disk number " + diskNumberStart + "; single-volume containers require disk 0");
                entry.Diagnostics.Add(disk);
                diagnostics.Add(disk);
            }

            offset += 46 + variableLength;
        }

        if (offset != cd.Length)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralMismatch, null,
                "central directory has " + (cd.Length - offset) + " trailing bytes after the last entry"));
        }
        if (entries.Count != eocd.TotalEntries)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.EntryCount, null,
                "end of central directory declares " + eocd.TotalEntries + " entries, parsed " + entries.Count));
            return false;
        }

        if (!ValidateEntries(entries, limits, diagnostics)) return false;

        // Duplicate / case-collision detection is independent of entry order. Names are compared on
        // the raw central-directory bytes for exact duplicates and on the normalized (lower-case) form
        // for case-insensitive collisions, so the two diagnostics stay distinguishable.
        var exact = new Dictionary<string, NtlmodContainerEntry>(StringComparer.Ordinal);
        var caseFold = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fileNames = entries.Where(e => e.Kind == NtlmodContainerEntryKind.File)
            .Select(e => e.NormalizedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var raw = entry.RawName;
            var folded = entry.NormalizedName;
            // A file cannot also be the implicit parent of another entry, in either ZIP order.
            if (folded.Length <= limits.MaxEntryPathLength)
            {
                for (int slash = folded.IndexOf('/'); slash >= 0; slash = folded.IndexOf('/', slash + 1))
                {
                    if (!fileNames.Contains(folded[..slash])) continue;
                    entry.Diagnostics.Add(Fatal("CONT-FILE-PARENT", raw, "entry has a regular file as parent"));
                    diagnostics.Add(entry.Diagnostics[^1]);
                    break;
                }
            }
            if (exact.ContainsKey(raw))
            {
                entry.Diagnostics.Add(Fatal(NtlmodContainerCodes.DupPath, raw, "duplicate entry path"));
                diagnostics.Add(entry.Diagnostics[^1]);
            }
            else
            {
                exact[raw] = entry;
            }

            if (caseFold.TryGetValue(folded, out var firstRaw) && !string.Equals(firstRaw, raw, StringComparison.Ordinal))
            {
                entry.Diagnostics.Add(Fatal(NtlmodContainerCodes.CaseCollision, raw,
                    "case-insensitive collision with '" + firstRaw + "'"));
                diagnostics.Add(entry.Diagnostics[^1]);
            }
            else if (!caseFold.ContainsKey(folded))
            {
                caseFold[folded] = raw;
            }
        }

        return true;
    }

    private static bool ValidateEntries(List<NtlmodContainerEntry> entries, NtlmodContainerLimits limits, List<NtlmodContainerDiagnostic> diagnostics)
    {
        if (entries.Count > limits.MaxEntries)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.EntryCount, null,
                "container declares " + entries.Count + " entries, over the " + limits.MaxEntries + " entry limit"));
            return false;
        }

        long total = 0;
        foreach (var entry in entries)
        {
            var problems = ValidateEntry(entry, limits);
            if (problems.Count > 0)
            {
                entry.Diagnostics.AddRange(problems);
                diagnostics.AddRange(problems);
            }
            total += entry.UncompressedLength;
        }

        if (total > limits.MaxTotalUncompressedBytes)
        {
            var diag = Fatal(NtlmodContainerCodes.TotalSize, null,
                "container declares " + total + " bytes uncompressed, over the " + limits.MaxTotalUncompressedBytes + " byte limit");
            diagnostics.Add(diag);
        }

        return true;
    }

    private static List<NtlmodContainerDiagnostic> ValidateEntry(NtlmodContainerEntry entry, NtlmodContainerLimits limits)
    {
        var problems = new List<NtlmodContainerDiagnostic>();
        var name = entry.RawName;

        if (name.Length == 0)
        {
            problems.Add(Fatal(NtlmodContainerCodes.NameEmpty, name, "entry name is empty"));
            return problems;
        }
        if (name.Length > limits.MaxEntryPathLength)
            problems.Add(Fatal(NtlmodContainerCodes.NameTooLong, name, "entry path is longer than " + limits.MaxEntryPathLength + " characters"));
        if (name.Contains('\\'))
            problems.Add(Fatal(NtlmodContainerCodes.NameBackslash, name, "entry path contains a backslash"));
        if (name.Contains("..", StringComparison.Ordinal))
            problems.Add(Fatal(NtlmodContainerCodes.NameTraversal, name, "entry path contains '..'"));
        if (name.StartsWith("//", StringComparison.Ordinal))
            problems.Add(Fatal(NtlmodContainerCodes.NameUnc, name, "entry path is a UNC path"));
        else if (name.StartsWith("/", StringComparison.Ordinal))
            problems.Add(Fatal(NtlmodContainerCodes.NameAbsolute, name, "entry path is absolute"));
        if (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':')
            problems.Add(Fatal(NtlmodContainerCodes.NameDrive, name, "entry path starts with a drive letter"));
        foreach (var c in name)
        {
            if (c < 0x20 || c == 0x7F)
            {
                problems.Add(Fatal(NtlmodContainerCodes.NameControl, name, "entry path contains a control character"));
                break;
            }
        }
        if (name.IndexOfAny(ReservedNameChars) >= 0)
            problems.Add(Fatal(NtlmodContainerCodes.NameReservedChar, name,
                "entry path contains a Windows reserved character (< > : \" | ? *)"));

        var withoutTrailingSlash = entry.Kind == NtlmodContainerEntryKind.Directory && name.EndsWith("/", StringComparison.Ordinal)
            ? name[..^1]
            : name;
        var segments = withoutTrailingSlash.Split('/');
        if (segments.Length > limits.MaxPathSegments)
            problems.Add(Fatal(NtlmodContainerCodes.NameSegments, name, "entry path has more than " + limits.MaxPathSegments + " segments"));
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
                problems.Add(Fatal(NtlmodContainerCodes.NameEmptySegment, name, "entry path contains an empty segment"));
            else if (segment == ".")
                problems.Add(Fatal(NtlmodContainerCodes.NameDotSegment, name, "entry path contains a '.' segment"));
            else if (segment.EndsWith(" ", StringComparison.Ordinal))
                problems.Add(Fatal(NtlmodContainerCodes.NameTrailingSpace, name, "entry path segment has a trailing space"));
            else if (segment.EndsWith(".", StringComparison.Ordinal))
                problems.Add(Fatal(NtlmodContainerCodes.NameTrailingDot, name, "entry path segment has a trailing dot"));
            if (IsReservedDeviceName(segment))
                problems.Add(Fatal(NtlmodContainerCodes.NameDevice, name, "entry path segment is a reserved Windows device name"));
        }

        if (entry.Kind == NtlmodContainerEntryKind.Directory && entry.UncompressedLength != 0)
            problems.Add(Fatal(NtlmodContainerCodes.DirNonEmpty, name, "directory entry carries " + entry.UncompressedLength + " bytes of data"));
        if (entry.CompressionMethod != 0 && entry.CompressionMethod != 8)
            problems.Add(Fatal(NtlmodContainerCodes.EntryMethod, name, "unsupported compression method " + entry.CompressionMethod));
        if (entry.Encrypted)
            problems.Add(Fatal(NtlmodContainerCodes.EntryEncrypted, name, "encrypted entries are not supported"));

        // General-purpose bit flags are rejected unless this reader knows how to honour them. Bit 3
        // (data descriptor) is rejected explicitly instead of guessed: a wrong descriptor parse would
        // hide a size or CRC mismatch rather than fail closed.
        var flags = entry.GeneralPurposeFlags;
        if ((flags & DataDescriptorFlag) != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryDataDescriptor, name,
                "entry uses a data descriptor (general-purpose bit 3); data-descriptor entries are not supported"));
        if ((flags & StrongEncryptionFlag) != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryStrongEncryption, name,
                "entry uses strong encryption (general-purpose bit 6)"));
        if ((flags & MaskedLocalHeaderFlag) != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryMaskedHeader, name,
                "entry uses masked local headers (general-purpose bit 13)"));
        if ((flags & PatchedDataFlag) != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryFlags, name,
                "entry declares patched data (general-purpose bit 5)"));
        var unknownFlags = flags & ~(EncryptedFlag | CompressionOptionFlags | DataDescriptorFlag | PatchedDataFlag
            | StrongEncryptionFlag | MaskedLocalHeaderFlag | Utf8NameFlag);
        if (unknownFlags != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryFlags, name,
                "entry uses unsupported general-purpose flag bits 0x" + unknownFlags.ToString("X4")));
        if (entry.CompressionMethod != 8 && (flags & CompressionOptionFlags) != 0)
            problems.Add(Fatal(NtlmodContainerCodes.EntryFlags, name,
                "general-purpose compression option bits are only defined for deflate entries"));
        if ((flags & Utf8NameFlag) == 0 && name.Any(c => c > 0x7F))
            problems.Add(Fatal(NtlmodContainerCodes.NameEncoding, name,
                "non-ASCII entry name is not marked with the UTF-8 name flag (general-purpose bit 11)"));

        if (entry.IsSymlink)
            problems.Add(Fatal(NtlmodContainerCodes.EntrySymlink, name, "symbolic-link entry is not allowed"));
        if (entry.UncompressedLength > limits.MaxEntryUncompressedBytes)
            problems.Add(Fatal(NtlmodContainerCodes.EntrySize, name,
                "entry declares " + entry.UncompressedLength + " bytes, over the " + limits.MaxEntryUncompressedBytes + " byte limit"));

        if (entry.UncompressedLength >= limits.RatioMinBytes)
        {
            if (entry.CompressedLength <= 0)
                problems.Add(Fatal(NtlmodContainerCodes.Ratio, name, "entry declares data with zero compressed bytes"));
            else
            {
                var ratio = (double)entry.UncompressedLength / entry.CompressedLength;
                if (ratio > limits.MaxCompressionRatio)
                    problems.Add(Fatal(NtlmodContainerCodes.Ratio, name,
                        "compression ratio " + ratio.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ":1 exceeds the limit"));
            }
        }

        return problems;
    }

    /// <summary>
    /// Validate the structural layout: the central directory must end exactly where the EOCD starts, every
    /// local header plus its data (and reserved data-descriptor space) must fit before the central
    /// directory, and no two entries may share bytes. All offsets are 32-bit values summed as long, so
    /// no sum can overflow. Every failure is fatal and attached to the affected entry as well as to the
    /// container, so the resource index can reject the matching record.
    /// </summary>
    private static void ValidateLayout(
        Stream stream, EndOfCentralDirectory eocd, List<NtlmodContainerEntry> entries,
        List<NtlmodContainerDiagnostic> diagnostics)
    {
        if (eocd.CdOffset + eocd.CdSize != eocd.EocdOffset)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.CentralGap, null,
                "central directory occupies " + eocd.CdOffset + "+" + eocd.CdSize + " bytes but the EOCD record starts at "
                + eocd.EocdOffset + "; archive extra data, non-standard gaps and overlaps are not supported"));
        }

        var extents = new List<(NtlmodContainerEntry Entry, long Start, long End)>(entries.Count);
        var header = new byte[30];
        foreach (var entry in entries)
        {
            var offset = entry.LocalHeaderOffset;
            if (offset < 0 || offset + 30 > eocd.CdOffset)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.EntryRange,
                    "local header at offset " + offset + " does not fit before the central directory at " + eocd.CdOffset);
                continue;
            }

            try
            {
                stream.Seek(offset, SeekOrigin.Begin);
                if (!ReadExactly(stream, header, 0, 30))
                {
                    Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch, "local header is truncated");
                    continue;
                }
            }
            catch (Exception ex)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header could not be read: " + ex.GetType().Name + ": " + ex.Message);
                continue;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header signature mismatch at offset " + offset);
                continue;
            }

            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
            var headerEnd = offset + 30 + nameLength + extraLength;
            if (headerEnd > eocd.CdOffset)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.EntryRange,
                    "local header name/extra fields at offset " + offset + " extend past the central directory at " + eocd.CdOffset);
                continue;
            }

            var localNameBytes = new byte[nameLength];
            try
            {
                if (!ReadExactly(stream, localNameBytes, 0, nameLength))
                {
                    Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch, "local header name is truncated");
                    continue;
                }
            }
            catch (Exception ex)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header name could not be read: " + ex.GetType().Name + ": " + ex.Message);
                continue;
            }

            string localName;
            try
            {
                localName = new UTF8Encoding(false, true).GetString(localNameBytes);
            }
            catch (DecoderFallbackException)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.NameEncoding, "local header name is not valid UTF-8");
                continue;
            }
            if (!string.Equals(localName, entry.RawName, StringComparison.Ordinal))
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header name '" + localName + "' differs from the central directory");

            // The central directory is not the only copy of the extra fields: the local header carries its
            // own block at the same position after the name. It is parsed on its actual bytes and must agree
            // with the central directory about ZIP64; either side declaring ZIP64 is rejected.
            var localUsesZip64 = false;
            if (extraLength > 0)
            {
                var localExtra = new byte[extraLength];
                try
                {
                    if (!ReadExactly(stream, localExtra, 0, extraLength))
                    {
                        Report(diagnostics, entry, NtlmodContainerCodes.ExtraField, "local header extra fields are truncated");
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Report(diagnostics, entry, NtlmodContainerCodes.ExtraField,
                        "local header extra fields could not be read: " + ex.GetType().Name + ": " + ex.Message);
                    continue;
                }

                var localExtraParse = TryParseExtraFields(localExtra);
                if (localExtraParse.Problem is not null)
                {
                    Report(diagnostics, entry, NtlmodContainerCodes.ExtraField,
                        "local header extra fields are malformed: " + localExtraParse.Problem);
                    continue;
                }
                localUsesZip64 = localExtraParse.HasZip64;
            }

            if (localUsesZip64)
                Report(diagnostics, entry, NtlmodContainerCodes.Zip64Unsupported,
                    "local header stores sizes in a ZIP64 extra field");
            if (localUsesZip64 != entry.UsesZip64)
                Report(diagnostics, entry, NtlmodContainerCodes.Zip64ExtraMismatch,
                    "local header ZIP64 extra presence (" + localUsesZip64 + ") differs from the central directory (" + entry.UsesZip64 + ")");

            var localFlags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
            if (localFlags != entry.GeneralPurposeFlags)
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header flags 0x" + localFlags.ToString("X4") + " differ from the central directory 0x"
                    + entry.GeneralPurposeFlags.ToString("X4"));

            var localMethod = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
            if (localMethod != entry.CompressionMethod)
                Report(diagnostics, entry, NtlmodContainerCodes.CentralMismatch,
                    "local header method " + localMethod + " differs from the central directory");

            if ((entry.GeneralPurposeFlags & DataDescriptorFlag) == 0)
            {
                var localCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(14));
                if (localCrc != entry.Crc32)
                    Report(diagnostics, entry, NtlmodContainerCodes.CrcMismatch,
                        "local header CRC 0x" + localCrc.ToString("X8") + " differs from the central directory 0x"
                        + entry.Crc32.ToString("X8"));
                var localCompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18));
                if (localCompressed != entry.CompressedLength)
                    Report(diagnostics, entry, NtlmodContainerCodes.SizeMismatch,
                        "local header compressed size " + localCompressed + " differs from the central directory " + entry.CompressedLength);
                var localUncompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22));
                if (localUncompressed != entry.UncompressedLength)
                    Report(diagnostics, entry, NtlmodContainerCodes.SizeMismatch,
                        "local header uncompressed size " + localUncompressed + " differs from the central directory " + entry.UncompressedLength);
            }

            var dataEnd = headerEnd + entry.CompressedLength;
            if (dataEnd > eocd.CdOffset)
            {
                Report(diagnostics, entry, NtlmodContainerCodes.EntryRange,
                    "entry data ends at " + dataEnd + ", past the central directory at " + eocd.CdOffset);
                continue;
            }

            var regionEnd = dataEnd;
            if ((entry.GeneralPurposeFlags & DataDescriptorFlag) != 0)
            {
                // Data-descriptor entries are rejected by ValidateEntry; still reserve the largest descriptor
                // form so a layout that overlaps its neighbour is never accepted on a technicality.
                regionEnd = dataEnd + DataDescriptorReserveBytes;
                if (regionEnd > eocd.CdOffset)
                {
                    Report(diagnostics, entry, NtlmodContainerCodes.EntryRange,
                        "data descriptor at offset " + dataEnd + " does not fit before the central directory at " + eocd.CdOffset);
                    continue;
                }
            }

            extents.Add((entry, offset, regionEnd));
        }

        extents.Sort((left, right) => left.Start.CompareTo(right.Start));
        for (var i = 1; i < extents.Count; i++)
        {
            var previous = extents[i - 1];
            var current = extents[i];
            if (previous.End <= current.Start) continue;
            var message = "entry regions overlap: '" + previous.Entry.RawName + "' ends at " + previous.End
                + " but '" + current.Entry.RawName + "' starts at " + current.Start;
            Report(diagnostics, previous.Entry, NtlmodContainerCodes.EntryOverlap, message);
            Report(diagnostics, current.Entry, NtlmodContainerCodes.EntryOverlap, message);
        }
    }

    private static void Report(List<NtlmodContainerDiagnostic> diagnostics, NtlmodContainerEntry entry, string code, string message)
    {
        var diagnostic = Fatal(code, entry.RawName, message);
        entry.Diagnostics.Add(diagnostic);
        diagnostics.Add(diagnostic);
    }

    private static NtlmodContainerEntry? LocateManifest(List<NtlmodContainerEntry> entries, List<NtlmodContainerDiagnostic> diagnostics)
    {
        var exact = entries.Where(e => e.Kind == NtlmodContainerEntryKind.File && string.Equals(e.RawName, "ntlmod.json", StringComparison.Ordinal)).ToList();
        var caseVariants = entries.Where(e => e.Kind == NtlmodContainerEntryKind.File
            && string.Equals(e.RawName, "ntlmod.json", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(e.RawName, "ntlmod.json", StringComparison.Ordinal)).ToList();
        var nested = entries.Where(e => e.Kind == NtlmodContainerEntryKind.File
            && e.RawName.Contains('/')
            && string.Equals(Path.GetFileName(e.RawName), "ntlmod.json", StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var variant in caseVariants)
            diagnostics.Add(new NtlmodContainerDiagnostic
            {
                Code = NtlmodContainerCodes.ManifestCase,
                Severity = NtlmodContainerSeverity.Warning,
                Entry = variant.RawName,
                Message = "root manifest name is not lower case",
            });

        var candidates = new List<NtlmodContainerEntry>(exact);
        candidates.AddRange(caseVariants);
        if (candidates.Count > 1)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestDuplicate, candidates[0].RawName,
                "container has " + candidates.Count + " root ntlmod.json candidates"));
            return null;
        }
        if (candidates.Count == 1)
        {
            var chosen = exact.Count == 1 ? exact[0] : caseVariants[0];
            chosen.IsManifest = true;
            return chosen;
        }

        if (nested.Count > 0)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestNotRoot, nested[0].RawName,
                "ntlmod.json exists only below the archive root"));
            return null;
        }

        return null;
    }

    private static bool TryLocateLegacyManifest(List<NtlmodContainerEntry> entries, out NtlmodContainerEntry? legacy, List<NtlmodContainerDiagnostic> diagnostics)
    {
        legacy = null;
        var matches = entries.Where(e => e.Kind == NtlmodContainerEntryKind.File
            && string.Equals(e.RawName, "mod.json", StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) return false;
        if (matches.Count > 1)
        {
            diagnostics.Add(Fatal(NtlmodContainerCodes.ManifestDuplicate, matches[0].RawName, "container has multiple root mod.json entries"));
            return false;
        }
        legacy = matches[0];
        return true;
    }

    // ------------------------------------------------------------------ helpers

    private static string NormalizePath(string name)
    {
        var normalized = name.EndsWith("/", StringComparison.Ordinal) ? name[..^1] : name;
        return normalized.ToLowerInvariant();
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var stem = (dot >= 0 ? segment[..dot] : segment).ToUpperInvariant();
        return stem switch
        {
            "CON" or "PRN" or "AUX" or "NUL" => true,
            _ when stem.Length == 4 => (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] >= '1' && stem[3] <= '9',
            _ => false,
        };
    }

    private static (bool HasZip64, string? Problem) TryParseExtraFields(byte[] extra)
    {
        var offset = 0;
        var hasZip64 = false;
        while (offset < extra.Length)
        {
            if (offset + 4 > extra.Length)
                return (hasZip64, "extra field header is truncated at byte " + offset);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset + 2));
            if (offset + 4 + size > extra.Length)
                return (hasZip64, "extra field 0x" + id.ToString("X4") + " declares " + size
                    + " bytes past the end of the " + extra.Length + " byte extra block");
            if (id == Zip64ExtraFieldId)
            {
                if (size < 8)
                    return (true, "ZIP64 extra field is only " + size + " bytes long");
                hasZip64 = true;
            }
            offset += 4 + size;
        }
        return (hasZip64, null);
    }

    private static bool ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0) return false;
            total += read;
        }
        return true;
    }

    private static NtlmodContainerDiagnostic Fatal(string code, string? entry, string message) => new()
    {
        Code = code,
        Severity = NtlmodContainerSeverity.Error,
        Entry = entry,
        Message = message,
        Fatal = true,
    };

    private static NtlmodContainerResult Unopened(string? sourcePath, string code, string message, long fileLength = 0)
    {
        var diagnostics = new List<NtlmodContainerDiagnostic> { Fatal(code, null, message) };
        return Result(sourcePath, fileLength, false, false, diagnostics, Array.Empty<NtlmodContainerEntry>(), null, null, false);
    }

    private static NtlmodContainerResult Result(
        string? sourcePath, long fileLength, bool opened, bool isZip64, List<NtlmodContainerDiagnostic> diagnostics,
        IReadOnlyList<NtlmodContainerEntry> entries, NtlmodManifestReadResult? manifest, string? manifestName, bool legacy)
    {
        var exit = diagnostics.Any(d => d.Fatal) ? 3 : diagnostics.Any(d => d.Severity == NtlmodContainerSeverity.Error) ? 2 : 0;
        return new NtlmodContainerResult
        {
            SourcePath = sourcePath,
            FileLength = fileLength,
            Opened = opened,
            IsZip64 = isZip64,
            Entries = entries,
            Manifest = manifest,
            ManifestEntryName = manifestName,
            ManifestIsLegacy = legacy,
            Diagnostics = diagnostics,
            ExitCode = exit,
        };
    }

    /// <summary>Classic CRC-32 (IEEE 802.3) used by ZIP entries. Not a cryptographic integrity proof (Task140).</summary>
    private static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var c = i;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        public static uint Compute(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }
    }

    /// <summary>Read-only window over a seekable stream, used to bound entry payload reads.</summary>
    private sealed class SubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _start;
        private readonly long _length;
        private readonly bool _leaveOpen;
        private long _position;

        public SubStream(Stream inner, long start, long length, bool leaveOpen)
        {
            _inner = inner;
            _start = start;
            _length = length;
            _leaveOpen = leaveOpen;
            _inner.Seek(_start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0) return 0;
            var toRead = (int)Math.Min(count, remaining);
            var read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
