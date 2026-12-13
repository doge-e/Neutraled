using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Neutraled.Builder;

public static partial class NtlmodWorkspaceInstaller
{
    // Ownership records outlive the directory they protect. Only the two end states permit
    // recovery without a published journal. R8 transactions with valid journals remain readable.
    private sealed record Owner(string Id, string DirectoryId, string InitialHash);
    private sealed record StagingEntry(string Path, string Identity);
    private static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));

    private static void CreateDocument(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static Owner? GetOwner(string root, string directory, out string? phase)
    {
        phase = null;
        Owner? result = null;
        foreach (var state in new[] { "initializing", "active", "cleaned" })
        {
            var path = directory + "." + state;
            if (!Inspect(root, path, false)) continue;
            if (phase != null) throw new InvalidDataException("multiple transaction ownership records");
            phase = state;
            result = ReadDocument<Owner>(path);
            if (result.Id != Path.GetFileName(directory) || result.DirectoryId is not { Length: 40 }
                || !result.DirectoryId.All(char.IsAsciiHexDigitLower) || result.InitialHash is not { Length: 64 }
                || !result.InitialHash.All(char.IsAsciiHexDigitUpper)
                || !BytesMatch(path, Encode(result))
                || (Inspect(root, directory, true) && InstallerPaths.Identity(directory, true) != result.DirectoryId))
                throw new InvalidDataException("transaction ownership mismatch");
        }
        return result;
    }

    private static bool BytesMatch(string path, byte[] bytes)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return input.Length == bytes.Length && SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(bytes));
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > limit) throw new InvalidDataException("installer document too large");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    private static void RequireOwnedDirectory(string root, string directory, TransactionJournal journal)
    {
        var proof = GetOwner(root, directory, out var phase);
        if (proof == null) return; // Legacy journal. Its own evidence is still required.
        var state = journal.State;
        try
        {
            journal.State = "preparing";
            if (Hash(Encode(journal)) != proof.InitialHash || (phase == "initializing" && state != "preparing"))
                throw new InvalidDataException("transaction data does not match its initialization");
        }
        finally { journal.State = state; }
    }

    private static void InspectTransactionRoot(string root, string transactions, out string? directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Directory.EnumerateFileSystemEntries(transactions))
        {
            var parts = Path.GetFileName(item).Split('.');
            if (!Guid.TryParseExact(parts[0], "N", out _) || parts.Length > 2
                || (parts.Length == 2 && parts[1] is not ("initializing" or "active" or "cleaned"))
                || !Inspect(root, item, parts.Length == 1))
                throw new InvalidDataException("unrecognized transaction entry");
            names.Add(parts[0]);
            if (names.Count > 1) throw new InvalidDataException("multiple competing installer transactions");
        }
        directory = names.Count == 1 ? Path.Combine(transactions, names.Single()) : null;
        var receipts = Path.Combine(Path.GetDirectoryName(transactions)!, ReceiptsDirectory);
        foreach (var file in Directory.EnumerateFileSystemEntries(receipts))
        {
            var name = Path.GetFileName(file);
            if (!Inspect(root, file, false)) throw new InvalidDataException("receipt path changed");
            if (name.EndsWith(".json", StringComparison.Ordinal) && SafeModId(name[..^5])) continue;
            if (directory == null || !name.EndsWith(".json.tmp-" + names.Single(), StringComparison.Ordinal))
                throw new InvalidDataException("unrecognized receipt or orphaned receipt temporary");
        }
    }

    private static string[] ReceiptCandidates(string receiptDirectory) =>
        Directory.EnumerateFileSystemEntries(receiptDirectory)
            .Where(file => !file.EndsWith(".json", StringComparison.Ordinal)).Take(2).ToArray();

    private static void FinishOwnedDirectory(string root, string directory, byte[]? published)
    {
        var owner = GetOwner(root, directory, out var phase);
        var id = owner?.DirectoryId ?? InstallerPaths.Identity(directory, true);
        if (owner == null)
        {
            if (published == null) throw new InvalidDataException("unproven empty transaction");
            // R8 left no owner record. Normalize the terminal journal to its preparing
            // state, just like a new transaction, so a second crash before journal removal
            // can validate this newly created completion proof.
            var initial = JsonSerializer.Deserialize<TransactionJournal>(published, JsonOptions)
                ?? throw new InvalidDataException("missing legacy journal");
            initial.State = "preparing";
            owner = new Owner(Path.GetFileName(directory), id, Hash(Encode(initial)));
            CreateDocument(directory + ".cleaned", Encode(owner));
        }
        else if (phase != "cleaned")
        {
            InstallerPaths.Rename(directory + "." + phase, directory + ".cleaned", false, expected: Encode(owner));
        }
        if (published != null)
        {
            Fault("cleanup-record-published");
            InstallerPaths.Remove(Path.Combine(directory, "journal.json"), false, published);
            Fault("journal-removed");
        }
        InstallerPaths.Remove(directory, true, sourceId: id);
        Fault("directory-removed");
        InstallerPaths.Remove(directory + ".cleaned", false, Encode(owner));
    }

    // No candidate document is treated as committed. A complete, exact preparing candidate
    // may only authorize removal of that candidate and an otherwise empty, proven directory.
    private static void RecoverWithoutJournal(string root, string directory)
    {
        var owner = GetOwner(root, directory, out var phase);
        if (owner == null || phase is not ("initializing" or "cleaned"))
            throw new InvalidDataException("missing journal and no initialization or completion proof");
        if (ReceiptCandidates(Path.GetFullPath(Path.Combine(directory, "..", "..", ReceiptsDirectory))).Length != 0)
            throw new InvalidDataException("unverified receipt temporary without journal");
        if (!Inspect(root, directory, true))
        {
            if (phase != "cleaned") throw new InvalidDataException("initializing transaction is missing");
            InstallerPaths.Remove(directory + ".cleaned", false, Encode(owner));
            return;
        }
        var entries = Directory.EnumerateFileSystemEntries(directory).Take(2).ToArray();
        if (entries.Length != 0)
        {
            if (phase != "initializing" || entries.Length != 1
                || entries[0] != Path.Combine(directory, "journal.json.tmp-" + owner.Id)
                || !Inspect(root, entries[0], false))
                throw new InvalidDataException("unrecognized data without a published journal");
            var candidate = ReadDocument<TransactionJournal>(entries[0]);
            var bytes = Encode(candidate);
            if (candidate.State != "preparing" || Hash(bytes) != owner.InitialHash
                || !ValidateJournal(root, directory, candidate, out _))
                throw new InvalidDataException("unverified initialization candidate");
            InstallerPaths.Remove(entries[0], false, bytes);
        }
        FinishOwnedDirectory(root, directory, null);
    }

    private static string NextState(TransactionJournal journal) => journal.State switch
    {
        "preparing" => "prepared",
        "prepared" => journal.Operation == "install" ? "publishing" : "old-moved",
        "old-moved" => journal.Operation == "uninstall" ? "receipt-published" : "publishing",
        "publishing" => "new-moved",
        "new-moved" => "receipt-published",
        "receipt-published" => "committed",
        _ => throw new InvalidDataException("no legal next journal state")
    };

    private static byte[] JournalCandidate(string root, string path, string journalPath, TransactionJournal journal)
    {
        var prefix = journalPath + ".tmp-";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(path[prefix.Length..], "N", out _)
            || !Inspect(root, path, false) || (GetOwner(root, Path.GetDirectoryName(path)!, out _) != null
                && path != prefix + journal.Id))
            throw new InvalidDataException("unknown transaction entry");
        var state = journal.State;
        try
        {
            journal.State = NextState(journal);
            var bytes = Encode(journal);
            if (!BytesMatch(path, bytes)) throw new InvalidDataException("unverified journal temporary");
            return bytes;
        }
        finally { journal.State = state; }
    }

    private static byte[] ReceiptCandidate(string root, string path, string receiptPath, TransactionJournal journal)
    {
        if (path != receiptPath + ".tmp-" + journal.Id || !Inspect(root, path, false)
            || journal.State is not ("new-moved" or "receipt-published" or "old-moved"))
            throw new InvalidDataException("unrecognized receipt temporary");
        if (journal.NewReceipt != null && journal.State == "new-moved" && BytesMatch(path, Encode(journal.NewReceipt)))
            return Encode(journal.NewReceipt);
        if (journal.OldReceipt != null && BytesMatch(path, Encode(journal.OldReceipt)))
            return Encode(journal.OldReceipt);
        throw new InvalidDataException("unverified receipt temporary");
    }

    private static byte[] StageId(string directory, string stage) =>
        Encoding.ASCII.GetBytes(Path.GetFileName(directory) + ":" + InstallerPaths.Identity(stage, true));

    private static void MoveTree(string root, string source, string target, InstallerReceipt receipt, string boundary)
    {
        using var parents = new InstallerPaths();
        parents.Pin(Path.GetDirectoryName(source)!);
        parents.Pin(Path.GetDirectoryName(target)!);
        var sourceId = InstallerPaths.Identity(source, true);
        Fault("before-" + boundary);
        if (!Inspect(root, source, true) || Inspect(root, target, true))
            throw new InvalidDataException("rename endpoints unavailable");
        RequireTree(source, receipt);
        InstallerPaths.Rename(source, target, true, sourceId: sourceId);
        Fault("after-" + boundary);
    }

    // A recursive delete can consume a file inserted between verification and removal.
    // Walk only an inventory snapshot. The final empty-directory removal rejects extra entries.
    private static void RemoveScratch(string root, string path, InstallerReceipt receipt, bool committed)
    {
        CheckScratch(path, receipt);
        var dirs = receipt.Directories.ToHashSet(StringComparer.Ordinal);
        var files = receipt.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        void Visit(string directory, string relative)
        {
            var id = InstallerPaths.Identity(directory, true);
            using (var parent = new InstallerPaths())
            {
                parent.Pin(directory);
                foreach (var item in Directory.GetFileSystemEntries(directory))
                {
                    var child = relative + Path.GetFileName(item);
                    if (dirs.Contains(child))
                    {
                        if (!Inspect(root, item, true)) throw new IOException("scratch directory missing");
                        Visit(item, child + "/");
                    }
                    else if (files.TryGetValue(child, out var file) && Inspect(root, item, false))
                    {
                        var fileId = InstallerPaths.Identity(item, false);
                        Fault("before-scratch-delete");
                        InstallerPaths.Remove(item, false, sourceId: fileId, contentHash: file.Sha256);
                        Fault(committed ? "backup-partially-removed" : "stage-partially-removed");
                    }
                    else throw new InvalidDataException("unknown item in scratch tree");
                }
            }
            InstallerPaths.Remove(directory, true, sourceId: id);
        }
        Visit(path, "");
    }
}
