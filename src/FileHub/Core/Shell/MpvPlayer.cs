using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FileHub.Core.Settings;
using FileHub.Platform;

namespace FileHub.Core.Shell;

/// <summary>
/// One mpv.exe drawing into a FileHub child window (<c>--wid</c>), driven over its JSON IPC pipe (media viewer plan,
/// sections 5 and 9). The UI thread only posts: commands run in order on a control thread, mouse input goes over a second
/// pipe connection with its own writer, child-window resizes go through one shared worker thread that has no windows (from
/// the UI thread a frozen mpv blocked it 3 s), and a watchdog pings every second and kills an mpv that hasn't answered in
/// 2 s. mpv runs in a kill-on-close job, so its children (thumbfast's mpv) die with it and with FileHub.
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    private static readonly string[] Observed = { "time-pos", "duration", "pause", "mute", "volume", "track-list", "video-params", "video-target-params", "hwdec-current", "estimated-frame-number", "user-data/filehub/badged", "mouse-pos", "osd-dimensions", "display-hidpi-scale", "speed", "eof-reached", "loop-file", "user-data/uosc/menu/type", "user-data/filehub/over-volume", "frame-drop-count", "decoder-frame-drop-count" };
    private static readonly List<MpvPlayer> Players = new();
    private static int _pipeN;
    private static readonly TimeSpan IdleQuit = TimeSpan.FromMinutes(5);

    /// <summary>The host window mpv draws into (set on the UI thread when it's made).</summary>
    public IntPtr Host { get; set; }
    /// <summary>A video is shown (or loading) through this player: the 5-minute idle quit waits while it is.</summary>
    public bool Showing { get => _showing; set { _showing = value; _idleSince = DateTime.UtcNow; } }
    public bool Alive => _proc is { } p && !p.HasExited;
    public int Pid => _proc?.Id ?? 0;
    /// <summary>When the current load's file was open (ms after Load), for the first-frame log.</summary>
    public long LoadedMs => _loadedMs;

    /// <summary>The first frame after a <see cref="Load"/> (path, ms since Load was called, warm = mpv was already warmed up then).</summary>
    public event Action<string, long, bool>? FirstFrame;
    /// <summary>A load ended without a frame (path, mpv's reason).</summary>
    public event Action<string, string>? LoadFailed;
    /// <summary>mpv crashed, quit by itself or was killed by the watchdog (the reason).</summary>
    public event Action<string>? Stopped;
    /// <summary><c>script-message</c> from mpv's side (uosc's FileHub buttons send <c>script-message filehub &lt;cmd&gt;</c>).</summary>
    public event Action<string[]>? ClientMessage;
    /// <summary>The user turned looping on or off (uosc's button, a key): not FileHub's own Load.</summary>
    public event Action<bool>? LoopChanged;
    private volatile bool _loopOn;
    /// <summary>mpv's mute changed, whoever did it (uosc, a key, FileHub's own Load).</summary>
    public event Action<bool>? MuteChanged;
    /// <summary>mpv's volume, whenever it's reported (uosc's slider, keys, FileHub's own Load).</summary>
    public event Action<double>? VolumeChanged;
    private bool? _muteWas;   // the first report after a start is no change

    private Process? _proc;
    // a player that's done for (its window or tile closed, FileHub exits) never starts an mpv again: loads still queued would leave one behind
    private readonly object _life = new();
    private volatile bool _dead;
    private NamedPipeClientStream? _pipe, _inputPipe;
    private readonly object _writeLock = new();
    private readonly BlockingCollection<Action> _control = new();
    private BlockingCollection<string>? _input;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _requests = new();
    private readonly ConcurrentDictionary<string, JsonElement> _props = new();
    private long _nextId;
    private volatile bool _showing, _expectedExit, _warming;
    private string? _killReason;
    private DateTime _idleSince = DateTime.UtcNow;
    private long _readyAt = long.MaxValue;   // Stopwatch timestamp when the warm-up finished
    private readonly ManualResetEventSlim _warmed = new();
    // the current load: its loadfile request, playlist entry, and whether mpv started it and showed a frame yet
    private long _loadReq = -1, _entry = -1, _lastStarted = -1, _loadT0, _loadedMs = -1;
    private int _stopGen;
    private bool _started, _gotFrame, _loadWarm, _shownOne;
    private string _loadPath = "";

    private readonly bool _audioOnly;

    /// <param name="audioOnly">The audio player's mpv: no window, no video, no uosc, no warm-up (nothing to draw into).</param>
    public MpvPlayer(bool audioOnly = false)
    {
        _audioOnly = audioOnly;
        var t = new Thread(() =>
        {
            foreach (var a in _control.GetConsumingEnumerable())
                try { a(); } catch (Exception e) { Log.Warn("mpv: " + e.Message); }
        }) { IsBackground = true, Name = "mpv control" };
        t.Start();
        lock (Players) Players.Add(this);
    }

    // the queues can be completed between any check and the add (Dispose, OnExited on another thread): a late line is dropped
    private void Post(Action a) { try { _control.Add(a); } catch (InvalidOperationException) { } }
    private static string Hwdec => AppSettings.Current.Viewer.HardwareDecoding ? "auto-safe" : "no";

    // ------------------------------------------------------------------ what the viewer calls (any thread, never blocks)

    /// <summary>Starts mpv (and its warm-up) if it isn't running, so the first video doesn't wait for it.</summary>
    public void Start() => Post(EnsureStarted);

    /// <summary>Loads a file: <paramref name="start"/> seconds in (0 = the start), paused or playing, muted or not, looped
    /// (animated pictures) or not. The first frame raises <see cref="FirstFrame"/>, a failure <see cref="LoadFailed"/>.</summary>
    public void Load(string path, double start, bool pause, bool mute, bool loop, double? volume = null)
    {
        long t0 = Stopwatch.GetTimestamp();
        Post(() =>
        {
            // warm = this mpv has shown a real video before: the test-pattern warm-up doesn't set up the hardware decoder or the audio device (~0.5 s)
            bool warm = Alive && _readyAt <= t0 && _shownOne;
            EnsureStarted();
            _loadPath = path; _loadT0 = t0; _loadWarm = warm;
            _entry = -1; _started = _gotFrame = false; _loadedMs = -1;
            Interlocked.Increment(ref _stopGen);   // a stop still waiting is off: loadfile replaces the file and keeps the audio device open
            _props.TryRemove("eof-reached", out _);   // the last file's end: its replay-at-end mustn't seek this one to 0
            Send("set_property", "hwdec", Hwdec);   // the Hub's setting applies from the next video
            _loopOn = loop; Send("set_property", "loop-file", loop ? "inf" : "no");
            Send("set_property", "mute", mute);
            if (volume is { } v) Send("set_property", "volume", v);   // the last volume (here, as a command before mpv starts is dropped)
            Send("set_property", "pause", pause);
            Send("set_property", "start", start > 0 ? start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "none");
            Send(out _loadReq, "loadfile", path);
        });
    }

    /// <summary>Pauses at once (no ghost audio) and closes the file a second later unless another load comes first: stopping
    /// closes mpv's audio device, and opening WASAPI again is most of a warm load (2026-12-19: ~160 ms with audio, ~50 ms with ao=null).</summary>
    public void Stop()
    {
        int gen = Interlocked.Increment(ref _stopGen);
        Post(() => { _entry = -1; if (Alive) Send("set_property", "pause", true); });
        // once stopped, the decoder and audio device are closed, so the next load is cold again
        Task.Delay(1000).ContinueWith(_ => Post(() => { if (gen == _stopGen && Alive) { Send("stop"); _shownOne = false; } }));
    }

    /// <summary>Any mpv command, in order with the others (dropped while mpv isn't running).</summary>
    public void Command(params object[] args) => Post(() => { if (Alive) Send(args); });

    public void SetProperty(string name, object value) => Command("set_property", name, value);

    /// <summary>A raw input line over the input connection, unanswered (mouse moves and buttons).</summary>
    public void Input(string line) { try { _input?.TryAdd(line); } catch (InvalidOperationException) { } }

    /// <summary>The latest value of an observed property, or null.</summary>
    public JsonElement? Prop(string name) => _props.TryGetValue(name, out var v) ? v : null;
    public double? Number(string name) => Prop(name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
    public bool? Flag(string name) => Prop(name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } v ? v.GetBoolean() : null;

    /// <summary>Asks the worker thread to size mpv's child window to the host's client size (physical pixels).</summary>
    public void Resize(int w, int h)
    {
        if (Host == IntPtr.Zero) return;
        Sizes[Host] = (w, h);
        ResizeQueue.Add(Host);
    }

    /// <summary>Quit over IPC, wait up to 500 ms, then kill. Blocks: call it off the UI thread, and only then let the host be destroyed.</summary>
    public void Shutdown()
    {
        var p = _proc;
        if (p == null || p.HasExited) return;
        _expectedExit = true;
        _ = Task.Run(() => { try { Send("quit"); } catch { } });   // a frozen mpv can block the write
        if (!p.WaitForExit(500)) Kill(p);
    }

    /// <summary>This player is done for: its mpv quits (also one that's still starting), off the calling thread. Only when the
    /// task has ended may the host window be destroyed.</summary>
    public Task Quit()
    {
        _dead = true;
        if (Monitor.TryEnter(_life))   // not starting one right now
            try { if (!Alive) return Task.CompletedTask; }
            finally { Monitor.Exit(_life); }
        return Task.Run(() => { lock (_life) { } Shutdown(); });
    }

    /// <summary>FileHub exits: every mpv goes at once (by handle, no window messages).</summary>
    public static void KillAll()
    {
        List<MpvPlayer> all; lock (Players) all = Players.ToList();
        Parallel.ForEach(all, m =>
        {
            m._dead = true;
            lock (m._life) { }   // one still starting has its process now
            if (m._proc is { HasExited: false } p) { m._expectedExit = true; Kill(p, 500); }
        });
    }

    /// <summary>Test hook: suspends (true) or resumes mpv, for the watchdog test.</summary>
    public void Freeze(bool on)
    {
        if (_proc is not { HasExited: false } p) return;
        int r = on ? NtSuspendProcess(p.Handle) : NtResumeProcess(p.Handle);
        Log.Info($"Test: mpv {p.Id} {(on ? "suspended" : "resumed")} ({r})");
    }

    public void Dispose()
    {
        _ = Quit();
        _control.CompleteAdding();
        lock (Players) Players.Remove(this);
        if (Host != IntPtr.Zero) Sizes.TryRemove(Host, out _);
    }

    // ------------------------------------------------------------------ the process

    private void EnsureStarted()
    {
        if (Alive || _dead) return;
        CloseConnections();
        string exe = Library.Mpv.MainPath ?? throw new FileNotFoundException("mpv isn't installed");
        if (!_audioOnly)
        {
            for (int i = 0; i < 100 && Host == IntPtr.Zero; i++) Thread.Sleep(10);   // WPF makes the host's window at its next layout
            if (Host == IntPtr.Zero) throw new InvalidOperationException("no video window yet");
            Mpv.WriteConfig(Mpv.UoscConf);
        }
        var sw = Stopwatch.StartNew();
        string pipe = $"filehub-mpv-{Environment.ProcessId}-{Interlocked.Increment(ref _pipeN)}";
        // command-line options override the user's mpv.conf, so nothing there can break the embedding
        string args = _audioOnly
            ? $@"--input-ipc-server=\\.\pipe\{pipe} --idle=yes --force-window=no --vo=null --vid=no --audio-display=no --keep-open=yes " +
              $"--input-default-bindings=no --media-controls=no --osc=no --load-scripts=no --terminal=no --config-dir=\"{Mpv.ConfigDir}\""
            : $@"--wid={Host.ToInt64()} --input-ipc-server=\\.\pipe\{pipe} --idle=yes --force-window=yes --keep-open=yes --focus-on=never " +
                      "--input-vo-keyboard=no --input-default-bindings=no --media-controls=no --osc=no --osd-bar=no --terminal=no --window-dragging=no " +
                      $"--config-dir=\"{Mpv.ConfigDir}\" --hwdec={Hwdec} --screenshot-dir=\"{Mpv.ScreenshotDir}\" \"--screenshot-template=%F %wH.%wM.%wS\"";
        if (App.TestMode) args += " --ao=null";   // a test copy is never heard; volume and mute still read back
        Process p;
        lock (_life)
        {
            if (_dead) return;
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
            psi.Environment["MPV_UOSC_ZIGGY"] = Path.Combine(Library.Ziggy.Folder, Library.Ziggy.Main);   // uosc's "Search online" helper
            p = Process.Start(psi)!;
            _proc = p; _expectedExit = false;
        }
        AssignProcessToJobObject(Job.Value, p.Handle);
        Native.AllowEfficiencyMode(p.Handle, false);
        _killReason = null; _readyAt = long.MaxValue; _shownOne = false; _props.Clear(); _muteWas = null;
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => OnExited(p);

        _pipe = Connect(pipe, p);
        _inputPipe = Connect(pipe, p);
        // mpv sends its events to every connection: unread, this one's 4 KB fill and mpv stops hearing the mouse
        _ = _inputPipe.CopyToAsync(Stream.Null).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        long ipcMs = sw.ElapsedMilliseconds;
        var main = _pipe;
        new Thread(() => Read(main, p)) { IsBackground = true, Name = "mpv reader" }.Start();
        var input = _input = new BlockingCollection<string>();
        var inPipe = _inputPipe;
        new Thread(() =>
        {
            try { foreach (var line in input.GetConsumingEnumerable()) { var b = Encoding.UTF8.GetBytes(line + "\n"); inPipe.Write(b); inPipe.Flush(); } }
            catch { }   // mpv gone
        }) { IsBackground = true, Name = "mpv input" }.Start();
        for (int i = 0; i < Observed.Length; i++) Send("observe_property", i + 1, Observed[i]);
        new Thread(() => Watch(p)) { IsBackground = true, Name = "mpv watchdog" }.Start();
        if (_audioOnly) { _readyAt = Stopwatch.GetTimestamp(); Log.Info($"mpv {p.Id} started for audio: IPC {ipcMs} ms"); return; }

        // the first load after a start costs 0.5-1.1 s (GPU and decoder setup), later ones ~65 ms: a test pattern takes that hit now
        _warmed.Reset(); _warming = true;
        Send("set_property", "pause", true);
        Send("set_property", "mute", true);
        Send("loadfile", "av://lavfi:testsrc");
        bool ok = _warmed.Wait(3000);
        _warming = false;
        Send("stop");
        _readyAt = Stopwatch.GetTimestamp();
        Log.Info($"mpv {p.Id} started: IPC {ipcMs} ms, warm-up {(ok ? "" : "timed out at ")}{sw.ElapsedMilliseconds - ipcMs} ms");
    }

    private static NamedPipeClientStream Connect(string name, Process p)
    {
        var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            if (p.HasExited) throw new IOException($"mpv quit at start (exit code {p.ExitCode})");
            try { c.Connect(100); return c; }
            catch (TimeoutException) when (DateTime.UtcNow < until) { }
        }
    }

    private void CloseConnections()
    {
        _input?.CompleteAdding(); _input = null;
        try { _pipe?.Dispose(); } catch { }
        try { _inputPipe?.Dispose(); } catch { }
        _pipe = _inputPipe = null;
    }

    private void OnExited(Process p)
    {
        if (p != _proc) return;
        foreach (var r in _requests.Values) r.TrySetCanceled();
        _requests.Clear();
        _input?.CompleteAdding();
        bool expected = _expectedExit;
        string reason = _killReason ?? $"mpv quit unexpectedly (exit code {p.ExitCode})";
        Log.Info($"mpv {p.Id} ended" + (expected ? "" : ": " + reason));
        if (!expected) Stopped?.Invoke(reason);
    }

    private static void Kill(Process p, int waitMs = 2000)
    {
        try { p.Kill(entireProcessTree: true); p.WaitForExit(waitMs); } catch { }
    }

    /// <summary>Pings mpv every half second; no answer in 2 s means it's frozen (and could freeze the window): kill it.
    /// Also quits an mpv that hasn't shown a video for 5 minutes.</summary>
    private void Watch(Process p)
    {
        while (!p.HasExited)
        {
            Thread.Sleep(500);
            if (p.HasExited || p != _proc) return;
            var ping = Task.Run(() => Send("get_property", "pid"));
            bool answered;
            try { answered = ping.Wait(2000); } catch { answered = true; }   // an error reply is still an answer
            if (!answered && !p.HasExited)
            {
                _killReason = "mpv stopped answering";
                Log.Warn($"mpv {p.Id} didn't answer for 2 s: killing it");
                Kill(p);
                return;
            }
            if (!_showing && DateTime.UtcNow - _idleSince > IdleQuit)
            {
                Log.Info($"mpv {p.Id}: no video for 5 minutes, quitting");
                _idleSince = DateTime.UtcNow;   // asked once per idle stretch; a video shown meanwhile keeps it
                Post(() => { if (!_showing && p == _proc) Shutdown(); });
            }
        }
    }

    // ------------------------------------------------------------------ JSON IPC

    private Task<JsonElement> Send(params object[] cmd) => Send(out _, cmd);

    private Task<JsonElement> Send(out long id, params object[] cmd)
    {
        id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipe = _pipe;
        if (pipe == null) { tcs.SetCanceled(); return tcs.Task; }
        _requests[id] = tcs;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["command"] = cmd, ["request_id"] = id });
        try { lock (_writeLock) { pipe.Write(bytes); pipe.WriteByte((byte)'\n'); pipe.Flush(); } }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { _requests.TryRemove(id, out _); tcs.TrySetCanceled(); }
        return tcs.Task;
    }

    private void Read(NamedPipeClientStream pipe, Process p)
    {
        try
        {
            using var r = new StreamReader(pipe, new UTF8Encoding(false), false, 65536, leaveOpen: true);
            string? line;
            while ((line = r.ReadLine()) != null)
                try { Handle(line); } catch (Exception e) { Log.Warn("mpv IPC: " + e.Message); }
        }
        catch { }   // the pipe closed: mpv quit or was killed
    }

    private void Handle(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.TryGetProperty("event", out var ev)) { OnEvent(ev.GetString() ?? "", root); return; }
        if (!root.TryGetProperty("request_id", out var rid) || !rid.TryGetInt64(out long id) || !_requests.TryRemove(id, out var tcs)) return;
        string err = root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
        var data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
        if (id == _loadReq)
        {
            if (err == "success" && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("playlist_entry_id", out var pe))
            {
                _entry = pe.GetInt64();
                if (_lastStarted == _entry) _started = true;
            }
            else if (err != "success") LoadFailed?.Invoke(_loadPath, err);
        }
        if (err == "success") tcs.TrySetResult(data); else tcs.TrySetException(new IOException(err));
    }

    private void OnEvent(string ev, JsonElement root)
    {
        long Entry() => root.TryGetProperty("playlist_entry_id", out var v) && v.TryGetInt64(out long n) ? n : -2;
        switch (ev)
        {
            case "property-change":
                if (root.TryGetProperty("name", out var n) && n.GetString() is { } name)
                {
                    if (root.TryGetProperty("data", out var v)) _props[name] = v.Clone(); else _props.TryRemove(name, out _);
                    if (name == "mute" && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        bool muted = v.ValueKind == JsonValueKind.True;
                        if (_muteWas is { } was && was != muted) MuteChanged?.Invoke(muted);
                        _muteWas = muted;
                    }
                    if (name == "volume" && v.ValueKind == JsonValueKind.Number) VolumeChanged?.Invoke(v.GetDouble());
                    // the end, loop off (keep-open pauses on the last frame, where Play did nothing): back to the start, paused, so any
                    // Play (uosc, keys, menu) plays it again. A Play at the end can't be caught: mpv folds its pause→false→true into no event.
                    if (name == "loop-file" && v.ValueKind != JsonValueKind.Undefined)
                    {
                        bool on = v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() is "inf" or "yes") || (v.ValueKind == JsonValueKind.Number && v.GetDouble() > 0);
                        if (on != _loopOn) { _loopOn = on; LoopChanged?.Invoke(on); }
                    }
                    if (name == "eof-reached" && Flag("eof-reached") == true)
                        Post(() => { if (Alive) { Send("set_property", "pause", true); Send("seek", 0, "absolute+exact"); } });   // the pause first, or it plays on (a loop)
                }
                break;
            case "file-loaded":
                if (_started && _loadedMs < 0) _loadedMs = (long)Stopwatch.GetElapsedTime(_loadT0).TotalMilliseconds;
                break;
            case "start-file":
                _lastStarted = Entry();
                if (_lastStarted == _entry) _started = true;
                break;
            case "playback-restart":
                if (_warming) { _warmed.Set(); break; }
                if (_started && !_gotFrame)
                {
                    _gotFrame = true; _shownOne = true;
                    FirstFrame?.Invoke(_loadPath, (long)Stopwatch.GetElapsedTime(_loadT0).TotalMilliseconds, _loadWarm);
                }
                break;
            case "end-file":
                if (Entry() == _entry && root.TryGetProperty("reason", out var reason) && reason.GetString() == "error")
                {
                    _entry = -1;
                    LoadFailed?.Invoke(_loadPath, root.TryGetProperty("file_error", out var fe) ? fe.GetString() ?? "unknown error" : "unknown error");
                }
                break;
            case "client-message":
                if (root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array)
                {
                    var args = a.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                    if (args is ["filehub", "subtitle", var id, var key, var agent, var video]) _ = Task.Run(() => AddSubtitle(id, key, agent, video));
                    else ClientMessage?.Invoke(args);
                }
                break;
        }
    }

    /// <summary>A result picked in uosc's "Search online" (our patch in menus.lua): downloaded, saved beside the video, turned
    /// on, and the menu told how it went.</summary>
    private async Task AddSubtitle(string id, string apiKey, string agent, string video)
    {
        object answer;
        try
        {
            if (!File.Exists(video)) throw new FileNotFoundException("the video isn't there any more");   // before a download is used up
            var got = await Mpv.DownloadSubtitleAsync(int.Parse(id), apiKey, agent);
            string at = Mpv.KeepSubtitle(got.File, video);
            if (string.Equals(Path.GetFullPath(video), Path.GetFullPath(_loadPath), StringComparison.OrdinalIgnoreCase))   // not another video by now
            {
                Command("sub-add", at, "select");
                Command("show-text", (at == got.File ? "Couldn't save it beside the video: " : "Saved beside the video: ") + Path.GetFileName(at), 4000);
            }
            answer = new { remaining = got.Remaining, total = got.Total, reset_time = got.ResetTime };
        }
        catch (Exception e) { Log.Warn("Subtitle download: " + e.Message); answer = new { error = e.Message }; }
        Command("script-message-to", "uosc", "filehub-subtitle", JsonSerializer.Serialize(answer));
    }

    // ------------------------------------------------------------------ resizing mpv's child window, off the UI thread

    private static readonly ConcurrentDictionary<IntPtr, (int w, int h)> Sizes = new();
    private static readonly BlockingCollection<IntPtr> ResizeQueue = StartResizer();

    /// <summary>A thread with no windows, so it isn't input-attached to mpv and Windows really posts SWP_ASYNCWINDOWPOS;
    /// only the latest size per host is applied.</summary>
    private static BlockingCollection<IntPtr> StartResizer()
    {
        var q = new BlockingCollection<IntPtr>();
        new Thread(() =>
        {
            foreach (var host in q.GetConsumingEnumerable())
            {
                if (!Sizes.TryRemove(host, out var s)) continue;
                var child = GetWindow(host, 5 /* GW_CHILD */);
                if (child != IntPtr.Zero) SetWindowPos(child, IntPtr.Zero, 0, 0, s.w, s.h, 0x4000 /* ASYNCWINDOWPOS */ | 0x0010 /* NOACTIVATE */ | 0x0004 /* NOZORDER */ | 0x0200 /* NOOWNERZORDER */);
            }
        }) { IsBackground = true, Name = "mpv resize" }.Start();
        return q;
    }

    // ------------------------------------------------------------------ native

    /// <summary>Puts another of FileHub's helper processes (the PDF viewer's) in the same kill-on-close job.</summary>
    internal static void KeepInJob(IntPtr process) => AssignProcessToJobObject(Job.Value, process);

    private static readonly Lazy<IntPtr> Job = new(() =>
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new() { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        SetInformationJobObject(job, 9 /* ExtendedLimitInformation */, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
        return job;   // held for FileHub's lifetime: closing it (FileHub ends, even by a crash) kills every mpv
    });

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
