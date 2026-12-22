using System.IO;
using System.Security.Cryptography;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.Core.Pdf;

/// <summary>The client's form changes, saving and undo. The form as the viewer should show it now. Note: something to tell; Refused: why a change didn't happen.
/// Redraw: the pages' pictures are out of date.</summary>
public sealed record PdfFormState(PdfFormInfo Info, int FormType, int Signatures, PdfDoc? Doc, string Note = "", string Refused = "",
    bool Redraw = false, bool Restored = false, bool Conflict = false, bool Elsewhere = false);

/// <summary>
/// The client's changes to a form: loading an unsaved version when the file is opened, one edit, undo, redo and discard,
/// saving and the flattened copy. They go before any drawing, in the order asked, and are finished even when the viewer
/// has already moved on, so a change is never lost on the way.
/// </summary>
public sealed unsafe partial class PdfClient
{
    private readonly Queue<Action<PdfHelper>> _work = new();
    private Thread? _thread;
    private int _formType, _signatures;
    private byte[]? _hash;                  // SHA-256 of what the helper read (forms only)
    private PdfFormInfo _form = new(Array.Empty<PdfWidget>(), false);
    private PdfDoc? _doc;
    private bool _conflict;
    private bool _formWanted, _readingForm;

    /// <summary>The form's fields and state: after opening a file that has one, and after every change.</summary>
    public Action<PdfFormState>? FormChanged;

    private int _queued;

    /// <summary>A change, a save or the like is on its way.</summary>
    public bool Busy { get { lock (_gate) return _queued > 0; } }

    private void Do(Action<PdfHelper> work) => Post(() =>
    {
        _queued++;
        _work.Enqueue(h =>
        {
            try { work(h); }
            finally { lock (_gate) _queued--; }
        });
        if (_thread != null) PdfDocs.Busy(_thread);
    });

    public void Edit(PdfEdit edit) => Do(h => Apply(h, edit));
    public void Undo() => Do(h => Move(h, d => d.Undo()));
    public void Redo() => Do(h => Move(h, d => d.Redo()));
    public void Discard() => Do(h =>
    {
        if (_doc == null) return;
        if (_conflict)
        {
            // the unsaved version of the file as it was: thrown away, the file on disk is what's shown already
            _conflict = false; _doc.Owner = null;
            PdfDocs.Discard(_path);
            _doc = null;
            Tell(redraw: true);
            return;
        }
        Move(h, d => { if (!d.Dirty) return false; d.Discard(); return true; });
    });

    /// <summary>Saves to <paramref name="target"/> after every change asked for before this.</summary>
    public void Save(string target, bool overwrite, Action<PdfSaveResult, string> done) => Do(h =>
    {
        if (_doc == null)
        {
            // nothing changed: "Save as" is a copy of the file as it was read
            if (string.Equals(target, _path, StringComparison.OrdinalIgnoreCase)) { done(PdfSaveResult.Saved, ""); return; }
            var bytes = OriginalBytes(h);
            var (result, message) = PdfSave.Write(target, bytes, null, temp => null, now => PdfDrafts.Backup(target, now, true));
            done(result, message);
            return;
        }
        var saved = PdfDocs.Save(_doc, target, overwrite);
        if (saved.Result == PdfSaveResult.Saved && _conflict)
        {
            // the earlier version now lives in the copy: it has nothing to do with the file that's shown
            _conflict = false; _doc.Owner = null;
            PdfDocs.Discard(_path);
            _doc = null;
        }
        Tell();
        done(saved.Result, saved.Message);
    });

    /// <summary>A copy of the current version with the fields part of the pages.</summary>
    public void Flatten(string target, Action<PdfSaveResult, string> done) => Do(h =>
    {
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        { done(PdfSaveResult.Failed, "A flattened copy needs its own name: the fields would be gone from the original"); return; }
        h.Out.Write(PdfHost.FlatCommand); h.Out.Flush();
        if (h.In.ReadByte() != PdfHost.Ok) { done(PdfSaveResult.Failed, "PDFium couldn't flatten this file"); return; }
        var flat = h.In.ReadBytes(h.In.ReadInt32());
        var (result, message) = PdfSave.Write(target, flat, null,
            temp => { try { Check(temp, _doc?.Password ?? _keep); return null; } catch (Exception e) { return "The copy couldn't be opened: " + e.Message; } },
            now => PdfDrafts.Backup(target, now, true));
        done(result, message);
    });

    /// <summary>The current version's bytes, for printing what's on screen; null when it's the file on disk.</summary>
    public void Current(Action<byte[]?> done) => Do(_ =>
    {
        byte[]? bytes = null;
        if (_doc != null && !_conflict) lock (_doc) { if (_doc.Dirty) bytes = _doc.Bytes(); }
        done(bytes);
    });

    // ------------------------------------------------------------------ on the client's thread

    private void Tell(string note = "", string refused = "", bool redraw = false, bool restored = false, bool elsewhere = false)
    {
        if (IsDisposed) return;
        FormChanged?.Invoke(new(_form, _formType, _signatures, _doc, note, refused, redraw, restored, _conflict, elsewhere));
    }

    private void ReadFields(PdfHelper h)
    {
        h.Out.Write(PdfHost.FieldsCommand); h.Out.Flush();
        if (h.In.ReadByte() == PdfHost.Ok) _form = PdfForms.Read(h.In);
    }

    private byte[] OriginalBytes(PdfHelper h)
    {
        h.Out.Write(PdfHost.OriginalCommand); h.Out.Flush();
        if (h.In.ReadByte() != PdfHost.Ok) throw new InvalidDataException("the file is too big to change");
        return h.In.ReadBytes(h.In.ReadInt32());
    }

    private static string Checked(PdfHelper h)
    {
        h.Out.Write(PdfHost.CheckCommand); h.Out.Flush();
        if (h.In.ReadByte() != PdfHost.Ok) throw new InvalidDataException("the file couldn't be read back");
        return h.In.ReadString();
    }

    private static bool Load(PdfHelper h, byte[] bytes)
    {
        h.Out.Write(PdfHost.ReloadCommand); h.Out.Write(bytes.Length); h.Out.Write(bytes); h.Out.Flush();
        return h.In.ReadByte() == PdfHost.Ok;
    }

    /// <summary>After opening a form: brings back its unsaved version (from this run, or the draft of an earlier one).</summary>
    private void OpenForm(PdfHelper h, string refused = "")
    {
        bool restored, elsewhere;
        lock (Opening) Adopt(h, out restored, out elsewhere);
        ReadFields(h);
        Tell(refused: refused, redraw: restored, restored: restored, elsewhere: elsewhere);
        if (_doc != null) PdfDocs.NotifyChanged();
    }

    private static readonly object Opening = new();   // two views of one file don't each start a history for it

    private void Adopt(PdfHelper h, out bool restored, out bool elsewhere)
    {
        restored = false;
        var doc = PdfDocs.Find(_path);
        PdfDraft? draft = doc == null ? PdfDrafts.Load(_path) : null;
        if (draft != null)
        {
            byte[] disk = OriginalBytes(h);
            if (draft.Bytes.AsSpan().SequenceEqual(disk)) PdfDrafts.Delete(_path);   // saved after all (ended right after)
            else if (_hash!.AsSpan().SequenceEqual(draft.DiskHash))
                doc = PdfDoc.Restore(_path, draft.Original, disk, Checked(h), draft.State);
            else
            {
                // the file changed since: keep the unsaved version apart, and let the user decide
                doc = new PdfDoc(_path, draft.Original, draft.DiskHash, "");
                doc.Push(draft.State);
            }
            if (doc != null) { doc.Password = _keep; doc.Signatures = _signatures; PdfDocs.Add(doc); }
        }
        elsewhere = doc?.Owner != null && !ReferenceEquals(doc.Owner, this);
        if (doc != null && !elsewhere)
        {
            bool stale = false;
            lock (doc)
            {
                if (doc.DiskHash.AsSpan().SequenceEqual(_hash))
                {
                    if (doc.Dirty || !ReferenceEquals(doc.Current.Data, null))
                    {
                        if (Load(h, doc.Bytes())) restored = doc.Dirty;
                    }
                }
                else if (doc.Dirty && SHA256.HashData(doc.Bytes()).AsSpan().SequenceEqual(_hash)) { doc.MarkSaved(doc.Current, _hash!); PdfDrafts.Delete(_path); }
                else if (doc.Dirty) _conflict = true;
                else stale = true;   // saved, then changed by someone else: nothing of ours to keep
            }
            if (!stale) { doc.Owner = this; _doc = doc; }
        }
    }


    private void Apply(PdfHelper h, PdfEdit edit)
    {
        if (_formType == 0 || _hash == null) return;
        if (_conflict) { Tell(refused: "Save your earlier version somewhere else, or discard it, first"); return; }
        if (_doc == null)
        {
            var other = PdfDocs.Find(_path);
            if (other is { Owner: not null }) { Tell(refused: "This form is being filled in another FileHub view", elsewhere: true); return; }
            // another view left it unsaved since this one opened it: that's shown first, never started over
            if (other is { Dirty: true }) { OpenForm(h, "Your unsaved changes from before are shown now: make that change again"); return; }
            var doc = new PdfDoc(_path, OriginalBytes(h), _hash, Checked(h)) { Owner = this, Password = _keep, Signatures = _signatures };
            PdfDocs.Add(doc);
            _doc = doc;
        }
        var o = h.Out;
        o.Write(PdfHost.EditCommand); o.Write((byte)edit.Kind); o.Write(edit.Page); o.Write(edit.Index); o.Write(edit.Text);
        o.Write(edit.Choices?.Length ?? 0);
        foreach (int c in edit.Choices ?? Array.Empty<int>()) o.Write(c);
        o.Flush();
        if (h.In.ReadByte() != PdfHost.Ok) { Tell(refused: h.In.ReadString()); return; }
        string note = h.In.ReadString();
        bool changed = h.In.ReadBoolean();
        if (changed)
        {
            var bytes = h.In.ReadBytes(h.In.ReadInt32());
            string expected = h.In.ReadString();
            lock (_doc)
            {
                _doc.Push(_doc.State(bytes, expected));
                try { PdfDrafts.Save(_doc); }
                catch (Exception e) { Log.Warn("PDF draft: " + e.Message); note = "Couldn't write the safety copy of your changes: save now. " + e.Message; }
            }
        }
        _form = PdfForms.Read(h.In);
        Tell(note, redraw: true);
        if (changed) PdfDocs.NotifyChanged();
    }

    private void Move(PdfHelper h, Func<PdfDoc, bool> step)
    {
        if (_doc == null || _conflict) return;
        lock (_doc)
        {
            if (!step(_doc)) return;
            if (!Load(h, _doc.Bytes())) { Tell(refused: "That version couldn't be loaded"); return; }
            try { PdfDrafts.Save(_doc); }
            catch (Exception e) { Log.Warn("PDF draft: " + e.Message); }
        }
        ReadFields(h);
        Tell(redraw: true);
        PdfDocs.NotifyChanged();
    }

    internal static Action<System.Diagnostics.Process>? CheckStarted;   // --selftest ends the checking helper here

    /// <summary>Opens a written file in a helper of its own and says what's in it (<see cref="PdfForms.Digest"/>).</summary>
    public static string Check(string path, string password)
    {
        using var h = PdfHelper.Start(Library.Pdfium.MainPath ?? throw new InvalidOperationException("PDFium isn't installed"));
        using (h.Deadline(120_000))
        {
            CheckStarted?.Invoke(h.Process);
            if (h.In.ReadByte() != PdfHost.Ready) throw new InvalidDataException("the checker didn't start");
            h.Out.Write(PdfHost.OpenCommand); h.Out.Write(path); h.Out.Write(password); h.Out.Flush();
            if (h.In.ReadByte() != PdfHost.Ok) throw new InvalidDataException(h.In.ReadString());
            ReadOpened(h.In, out _, out _, out _);
            return Checked(h);
        }
    }

    internal static (float, float)[] ReadOpened(BinaryReader input, out int formType, out int signatures, out byte[]? hash)
    {
        var sizes = new (float, float)[input.ReadInt32()];
        for (int i = 0; i < sizes.Length; i++) sizes[i] = (input.ReadSingle(), input.ReadSingle());
        formType = input.ReadInt32();
        signatures = input.ReadInt32();
        hash = input.ReadBoolean() ? input.ReadBytes(32) : null;
        return sizes;
    }
}
