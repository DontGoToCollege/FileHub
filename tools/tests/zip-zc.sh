EOF
python - <<'EOF'
p='Core/Shell/ZipCommand.cs'; s=open(p,encoding='utf-8').read()
s=s.replace("""/// --zip make &lt;target.zip or .7z&gt; &lt;source&gt;...
/// Before it: --stop-at""","""/// --zip make &lt;target.zip or .7z&gt; &lt;source&gt;...
/// --zip add|move &lt;zip&gt; &lt;folder in it, or -&gt; replace|skip|both &lt;source&gt;... ; delete &lt;zip&gt; &lt;entry&gt;... ; rename &lt;zip&gt; &lt;entry&gt; &lt;new name&gt; ; newfolder &lt;zip&gt; &lt;folder in it, or -&gt;
/// Before it: --undo takes the edit back at once, --replace-for-good says yes where the bin can't take the old zip, --stop-at""")
s=s.replace("""/// --keep says yes to an archive without the files that couldn't be read.
/// Stages of make: planned, recorded, added, written, checked, placed.
""","""/// --keep says yes to an archive without the files that couldn't be read.
/// Stages of make: planned, recorded, added, written, checked, placed. Of an edit: planned, zip recorded, carried, added, written, checked, recorded,
/// before old binned, old binned, replaced, before originals, originals gone.
""")
s=s.replace("Making zips without any window","Making and editing zips without any window")
a=s.index("        switch (a)"); b=s.index("            default:")
s=s[:a]+"""        void Times() => lines.Add("ms: " + string.Join(", ", last.OrderBy(l => l.Value).Select(l => $"{l.Key} {l.Value}")));
        ZipChange change;
        switch (a)
        {
            case ["make", _, .. { Length: > 0 }]:
            {
                string target = Path.GetFullPath(a[1]); var items = a[2..].Select(Path.GetFullPath).ToArray();
                var r = FileJob.Run("--zip", items.Append(target), job => ZipMake.Run(job, items, target, _ => options.Contains("--keep"), Stages(job)));
                lines.Add($"{(r.Left.Count == 0 ? "OK" : r.Path == null ? "NOT KEPT" : "NOT ALL")} {r.Path} in {watch.ElapsedMilliseconds} ms, {r.Files} files");
                lines.AddRange(r.Left); lines.AddRange(r.Links.Select(l => "link left out: " + l));
                Times();
                return r.Left.Count == 0 ? 0 : 1;
            }
            case ["add" or "move", _, var into, "replace" or "skip" or "both", .. { Length: > 0 } sources]: change = new() { Add = (into == "-" ? "" : into, sources.Select(Path.GetFullPath).ToList(), a[0] == "move") }; break;
            case ["delete", _, .. { Length: > 0 } entries]: change = new() { Delete = entries }; break;
            case ["rename", _, var entry, var name]: change = new() { Rename = (entry, name) }; break;
            case ["newfolder", _, var parent]: change = new() { NewFolderIn = parent == "-" ? "" : parent }; break;
            default: lines.Add("--zip make|add|move|delete|rename|newfolder: see ZipCommand.cs"); return 2;
        }
        string zip = Path.GetFullPath(a[1]);
        FastCopyOptions Options(FileJob job) => new()
        {
            Clashes = c => { foreach (var x in c) x.Answer = a[3] == "both" ? ClashAnswer.KeepBoth : a[3] == "replace" && x.CanReplace ? ClashAnswer.Replace : ClashAnswer.Skip; return true; },
            ReplaceForGood = _ => options.Contains("--replace-for-good"),
            Stage = (stage, _) => Stages(job)(stage),
        };
        var was = FastCopy.Stat(zip) ?? default;
        var e = FileJob.Run("--zip", new[] { zip }, job => ZipEdit.Run(job, zip, null, change, _ => options.Contains("--keep"), Options(job)));
        lines.Add($"{(!e.Changed ? "NOTHING TO DO" : e.Left.Count + e.Stayed.Count == 0 ? "OK" : "NOT ALL")} in {watch.ElapsedMilliseconds} ms, old zip {e.Bin ?? "not in the bin"}, originals gone {e.Moved.Count}");
        lines.AddRange(e.Left); lines.AddRange(e.Stayed); lines.AddRange(e.Notes);
        Times();
        if (options.Contains("--undo")) lines.Add("undo: " + (FileJob.Run("--zip", new[] { zip }, job => ZipEdit.Undo(job, zip, was, e, Options(job))) ?? "done"));
        return e.Left.Count + e.Stayed.Count == 0 ? 0 : 1;
    }

    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
}
"""
s=s.replace("last[stage] = watch","lock (last) last[stage] = watch")
open(p,'w',encoding='utf-8',newline='\n').write(s)
