using System.IO;
using System.Security.Cryptography;

namespace FileHub.Core.Pdf;

/// <summary>How the safe write of a PDF (temporary file, checked, swapped in) ended.</summary>
public enum PdfSaveResult { Saved, ReadOnly, Denied, Locked, Changed, Failed }

/// <summary>
/// Writing a PDF without ever risking the one on disk: a temporary file beside it, flushed, read back and checked by a
/// fresh helper, then swapped in with File.Replace (which keeps the creation date, permissions and "downloaded" mark). Any
/// step that fails, or the process ending there, leaves the file as it was.
/// </summary>
public static class PdfSave
{
    /// <param name="expected">What the file on disk must still be (SHA-256); null when replacing it was the user's choice.</param>
    /// <param name="verify">Null when the written file is right, else why not.</param>
    /// <param name="backup">Given the file about to be replaced; throwing stops the save.</param>
    /// <param name="step">--selftest's look in between the steps.</param>
    public static (PdfSaveResult Result, string Message) Write(string target, byte[] bytes, byte[]? expected,
        Func<string, string?> verify, Action<byte[]>? backup, Action<string>? step = null)
    {
        string name = Path.GetFileName(target), stem = target + ".fhsave-" + Path.GetRandomFileName().Replace(".", "")[..6];
        string temp = stem + ".tmp", old = stem + ".bak";
        try
        {
            step?.Invoke("start");
            bool exists = File.Exists(target);
            if (!exists && expected != null) return (PdfSaveResult.Changed, $"{name} isn't there any more");
            if (exists && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)) return (PdfSaveResult.ReadOnly, $"{name} is read-only");
            using (var s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                s.Write(bytes);
                s.Flush(true);
            }
            step?.Invoke("written");
            if (!File.ReadAllBytes(temp).AsSpan().SequenceEqual(bytes)) return (PdfSaveResult.Failed, "The disk didn't keep what was written");
            if (verify(temp) is { } wrong) return (PdfSaveResult.Failed, wrong);
            step?.Invoke("verified");
            if (!File.Exists(target))
            {
                if (expected != null) return (PdfSaveResult.Changed, $"{name} isn't there any more");
                File.Move(temp, target);
                return (PdfSaveResult.Saved, "");
            }
            // held from the check to the swap: nobody can write it in between (and it fails if somebody is)
            FileStream hold;
            try { hold = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (IOException) { return (PdfSaveResult.Locked, $"{name} is open in another program"); }
            using (hold)
            {
                var now = new byte[hold.Length];
                hold.ReadExactly(now);
                if (expected != null && !SHA256.HashData(now).AsSpan().SequenceEqual(expected)) return (PdfSaveResult.Changed, $"{name} changed on disk since it was opened");
                step?.Invoke("checked");
                try { backup?.Invoke(now); }
                catch (Exception e) { return (PdfSaveResult.Failed, "Couldn't keep a copy of the original first: " + e.Message); }
                step?.Invoke("backed up");
                try { File.Replace(temp, target, old, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Windows can stop half way with the original under the other name: it goes straight back
                    if (!File.Exists(target) && File.Exists(old)) File.Move(old, target);
                    return (e is UnauthorizedAccessException ? PdfSaveResult.Denied : PdfSaveResult.Locked, $"Couldn't replace {name}: {e.Message}");
                }
                step?.Invoke("replaced");
            }
            return (PdfSaveResult.Saved, "");
        }
        catch (UnauthorizedAccessException) { return (PdfSaveResult.Denied, $"No permission to write {name} there"); }
        catch (Exception e) { return (PdfSaveResult.Failed, e.Message); }
        finally
        {
            try { File.Delete(temp); } catch { }
            try { if (File.Exists(target)) File.Delete(old); } catch { }
        }
    }
}
