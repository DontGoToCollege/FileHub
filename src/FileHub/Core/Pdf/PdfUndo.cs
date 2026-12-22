using System.IO;
using System.Security.Cryptography;

namespace FileHub.Core.Pdf;

/// <summary>A filled PDF's history (undo, redo, what's on disk). One version of a file being filled in. Data: what follows the original's bytes (Whole: the whole file; null:
/// the original itself). Expected: the fingerprint a written copy must have (<see cref="PdfForms.Digest"/>).</summary>
public sealed record PdfState(byte[]? Data, bool Whole, string Expected);

/// <summary>
/// The editing history of one file: the original as it was first read, the versions made from it (undo and redo move
/// between them), which one is on disk, and what the disk file is expected to look like. It lives as long as there are
/// unsaved changes, whether or not a viewer shows the file.
/// </summary>
public sealed class PdfDoc
{
    public const int MaxSteps = 50;
    public const long MaxBytes = 200L << 20;

    private readonly List<PdfState> _states = new();
    private int _at;
    private PdfState _saved;

    public string Path { get; }
    public byte[] Original { get; }
    /// <summary>SHA-256 of the file as FileHub last read or wrote it: anything else on disk means someone changed it.</summary>
    public byte[] DiskHash { get; private set; }
    public string Password { get; set; } = "";   // memory only
    public int Signatures { get; set; }
    /// <summary>The viewer that's editing it; another one showing the same file only reads.</summary>
    public object? Owner { get; set; }

    public PdfDoc(string path, byte[] original, byte[] diskHash, string expected)
    {
        (Path, Original, DiskHash) = (path, original, diskHash);
        _saved = new(null, false, expected);
        _states.Add(_saved);
    }

    public PdfState Current => _states[_at];
    public bool Dirty => !ReferenceEquals(Current, _saved);
    public bool CanUndo => _at > 0;
    public bool CanRedo => _at + 1 < _states.Count;
    public int Steps => _states.Count - 1;

    public byte[] Bytes(PdfState s)
    {
        if (s.Data == null) return Original;
        if (s.Whole) return s.Data;
        var all = new byte[Original.Length + s.Data.Length];
        Original.CopyTo(all, 0);
        s.Data.CopyTo(all, Original.Length);
        return all;
    }

    public byte[] Bytes() => Bytes(Current);

    /// <summary>A version's bytes as they're kept: only what follows the original, when they start with it.</summary>
    public PdfState State(byte[] bytes, string expected) => bytes.AsSpan().StartsWith(Original)
        ? new(bytes[Original.Length..], false, expected) : new(bytes, true, expected);

    /// <summary>A new version after a change. Redo is gone; the oldest steps go when there are too many (never the original
    /// or what's on disk).</summary>
    public void Push(PdfState state)
    {
        _states.RemoveRange(_at + 1, _states.Count - _at - 1);
        _states.Add(state);
        _at = _states.Count - 1;
        while (Steps > MaxSteps || _states.Sum(s => (long)(s.Data?.Length ?? 0)) > MaxBytes)
        {
            int drop = _states.FindIndex(1, s => !ReferenceEquals(s, _saved) && !ReferenceEquals(s, state));
            if (drop < 0) break;
            _states.RemoveAt(drop);
            _at--;
        }
    }

    public bool Undo() { if (!CanUndo) return false; _at--; return true; }
    public bool Redo() { if (!CanRedo) return false; _at++; return true; }

    /// <summary>Back to what's on disk, dropping every unsaved change.</summary>
    public void Discard()
    {
        int at = _states.FindIndex(s => ReferenceEquals(s, _saved));
        if (at < 0) return;
        _at = at;
        _states.RemoveRange(_at + 1, _states.Count - _at - 1);
    }

    /// <summary>This version is now the file on disk.</summary>
    public void MarkSaved(PdfState state, byte[] diskHash)
    {
        _saved = state;
        DiskHash = diskHash;
    }

    /// <summary>A draft from an earlier run: what's on disk (when that isn't the original any more), then the unsaved version.</summary>
    public static PdfDoc Restore(string path, byte[] original, byte[] disk, string diskExpected, PdfState unsaved)
    {
        var hash = SHA256.HashData(disk);
        var doc = new PdfDoc(path, original, hash, diskExpected);
        if (!disk.AsSpan().SequenceEqual(original))
        {
            var onDisk = new PdfState(disk, true, diskExpected);
            doc.Push(onDisk);
            doc.MarkSaved(onDisk, hash);
        }
        doc.Push(unsaved);
        return doc;
    }
}
