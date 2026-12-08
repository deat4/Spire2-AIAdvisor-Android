using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Godot;

namespace AlphaDefectAdvisor;

internal sealed class ClockedWorker(string root)
{
    Process? process;
    TcpClient? tcp;
    StreamWriter? tcpWriter;
    StreamReader? tcpReader;
    readonly StringBuilder stderr = new();
    TaskCompletionSource? stderrEnded;
    readonly object gate = new();
    readonly SemaphoreSlim commands = new(1);
    volatile WorkerModel? loaded;
    double firstLoadMs;
    volatile bool closed;
    internal bool ReadyFor(WorkerModel key) => loaded == key;

    bool UseRemoteTcp => OperatingSystem.IsAndroid() || File.Exists(Path.Combine(root, "remote_worker.txt"));

    string[] RemoteEndpoints()
    {
        var path = Path.Combine(root, "remote_worker.txt");
        if (File.Exists(path)) {
            var list = File.ReadAllLines(path)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("#"))
                .ToArray();
            if (list.Length > 0) return list;
        }
        return ["127.0.0.1:18765"];
    }

    public int Threads { get; private set; }
    internal sealed record Cost(double Inference, double Load);
    internal volatile Cost? LastCost;
    internal (int Pid, double CpuMs, long Resident, int Threads)? Sample()
    {
        if (UseRemoteTcp) return null;
        if (!Monitor.TryEnter(gate)) return null;
        try {
            if (process == null || process.HasExited) return null;
            process.Refresh();
            int threadCount;
            try { threadCount = process.Threads.Count; } catch (NotSupportedException) { threadCount = 0; }
            return (process.Id, process.TotalProcessorTime.TotalMilliseconds, process.WorkingSet64, threadCount);
        } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
        finally { Monitor.Exit(gate); }
    }

    void EnsureTcpConnected()
    {
        if (closed) throw new OperationCanceledException();
        lock (gate) {
            if (closed) throw new OperationCanceledException();
            if (tcp is { Connected: true } && tcpWriter != null && tcpReader != null) return;
            CloseTcpLocked();
            loaded = null;
            var endpoints = RemoteEndpoints();
            Exception? lastEx = null;
            foreach (var ep in endpoints) {
                var idx = ep.LastIndexOf(':');
                string host = idx > 0 ? ep[..idx] : ep;
                int port = idx > 0 && int.TryParse(ep[(idx + 1)..], out int p) ? p : 18765;
                var client = new TcpClient { NoDelay = true };
                try {
                    var connectTask = client.ConnectAsync(host, port);
                    if (!connectTask.Wait(TimeSpan.FromSeconds(3))) {
                        client.Dispose();
                        lastEx = new TimeoutException($"Timeout connecting to AI server {host}:{port}");
                        continue;
                    }
                    var stream = client.GetStream();
                    tcp = client;
                    tcpWriter = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
                    tcpReader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    GD.Print($"[AlphaDefectAdvisor] Connected to remote AI server {host}:{port}");
                    return;
                } catch (Exception ex) {
                    client.Dispose();
                    lastEx = ex;
                }
            }
            throw new IOException($"Cannot connect to remote AI server ({string.Join(", ", endpoints)}). Please start PC AI server.", lastEx);
        }
    }

    void CloseTcpLocked()
    {
        try { tcpWriter?.Dispose(); } catch { }
        try { tcpReader?.Dispose(); } catch { }
        try { tcp?.Dispose(); } catch { }
        tcpWriter = null;
        tcpReader = null;
        tcp = null;
    }

    public Process Start()
    {
        if (closed) throw new OperationCanceledException();
        string runtime;
        try { runtime = RuntimeFiles.Ready.GetAwaiter().GetResult(); }
        catch (Exception ex) { throw new ModelFailure("runtime", ex, ""); }
        lock (gate) {
            if (closed) throw new OperationCanceledException();
            if (process == null || process.HasExited) {
                loaded = null;
                process?.Dispose();
                var start = new ProcessStartInfo(RuntimeFiles.PythonExecutable(runtime)) {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
                };
                start.ArgumentList.Add(OperatingSystem.IsMacOS() ? "-IB" : "-B");
                start.ArgumentList.Add("-u");
                start.Environment["PYTHONIOENCODING"] = "utf-8";
                start.Environment["ADVISOR_SPIRENET_MANIFEST"] = WeightRecovery.Manifest;
                start.StandardErrorEncoding = Encoding.UTF8;
                start.ArgumentList.Add(Path.Combine(root,"worker.py"));
                process = Process.Start(start) ?? throw new IOException("Could not start Python");
                var child = process;
                child.Exited += (_,_) => ThreadPool.QueueUserWorkItem(_ => {
                    lock (gate) if (ReferenceEquals(process, child)) loaded = null;
                });
                child.EnableRaisingEvents = true;
                var ended = stderrEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                process.ErrorDataReceived += (_,e) => {
                    if (e.Data == null) { ended.TrySetResult(); return; }
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (stderr) {
                        if (!ReferenceEquals(stderrEnded, ended)) return;
                        stderr.AppendLine(e.Data);
                        if (stderr.Length > 8192) stderr.Remove(0, stderr.Length - 8192);
                    }
                    GD.Print("[AlphaDefect policy] " + e.Data);
                };
                process.BeginErrorReadLine();
            }
            return process;
        }
    }

    async Task<JsonDocument> ExchangeTcp(object request)
    {
        var w = tcpWriter ?? throw new IOException("TCP writer closed");
        var r = tcpReader ?? throw new IOException("TCP reader closed");
        await w.WriteLineAsync(JsonSerializer.Serialize(request));
        await w.FlushAsync();
        var answer = await r.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(90));
        return JsonDocument.Parse(answer ?? throw new EndOfStreamException("Remote AI server closed connection"));
    }

    async Task<JsonDocument> Exchange(Process child, object request)
    {
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
        await child.StandardInput.FlushAsync();
        var answer = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(90));
        return JsonDocument.Parse(answer ?? throw new EndOfStreamException("Worker exited"));
    }

    async Task EnsureLoadedTcp(WorkerModel key, int threads)
    {
        if (ReadyFor(key)) return;
        loaded = null;
        using var doc = await ExchangeTcp(new { op="prepare", character=key.Character, family=key.Family, model=key.Path, checkpoint=(string?)null, threads });
        var reply = doc.RootElement;
        if (reply.TryGetProperty("error", out var error)) throw new InvalidDataException(error.GetString());
        if (!reply.GetProperty("ready").GetBoolean() || reply.GetProperty("character").GetString() != key.Character ||
            reply.GetProperty("family").GetString() != key.Family || reply.GetProperty("model").GetString() != key.Path)
            throw new InvalidDataException("Worker acknowledged a different model");
        firstLoadMs = reply.GetProperty("loadMs").GetDouble();
        lock (gate) {
            if (closed || tcp is not { Connected: true }) throw new EndOfStreamException("Remote AI server disconnected during prepare");
            loaded = key;
        }
    }

    async Task EnsureLoaded(Process child, WorkerModel key, int threads)
    {
        if (ReadyFor(key)) return;
        loaded = null;
        string? checkpoint = key.Family == "spirenet" ? await WeightRecovery.Resolve(root,key.Character) : null;
        using var doc = await Exchange(child, new { op="prepare", character=key.Character, family=key.Family, model=key.Path, checkpoint, threads });
        var reply = doc.RootElement;
        if (reply.TryGetProperty("error", out var error)) throw new InvalidDataException(error.GetString());
        if (!reply.GetProperty("ready").GetBoolean() || reply.GetProperty("character").GetString() != key.Character ||
            reply.GetProperty("family").GetString() != key.Family || reply.GetProperty("model").GetString() != key.Path)
            throw new InvalidDataException("Worker acknowledged a different model");
        firstLoadMs = reply.GetProperty("loadMs").GetDouble();
        lock (gate) {
            if (closed || process != child || child.HasExited) throw new EndOfStreamException("Worker exited during model preparation");
            loaded = key;
        }
    }

    internal Task Prepare(WorkerModel key, int threads) => Request(key, threads, null, false);

    public Task<Prediction> Infer(string character, byte[] bytes, InferenceOptions options, bool measure = false) =>
        Request(new(character, options.Family, options.Model), options.Threads, bytes, measure);

    async Task<Prediction> Request(WorkerModel key, int threads, byte[]? bytes, bool measure)
    {
        await commands.WaitAsync();
        Process? child = null;
        string stage = "start";
        lock (stderr) stderr.Clear();
        try {
            if (UseRemoteTcp) {
                EnsureTcpConnected();
                stage = "prepare";
                await EnsureLoadedTcp(key, threads);
                if (bytes == null) return new([], null);
                stage = "infer";
                using var doc = await ExchangeTcp(new { op="infer", character=key.Character, frame=bytes, family=key.Family, model=key.Path, threads, measure });
                if (doc.RootElement.TryGetProperty("error", out var err)) throw new InvalidDataException(err.GetString());
                Threads = doc.RootElement.GetProperty("threads").GetInt32();
                LastCost = measure ? new(doc.RootElement.GetProperty("inferMs").GetDouble(), firstLoadMs) : null;
                firstLoadMs = 0;
                double? win = doc.RootElement.TryGetProperty("win", out var value) &&
                    value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double w) && w is >= 0 and <= 1 ? w : null;
                return new(doc.RootElement.GetProperty("p").Deserialize<double[]>()!, win);
            }
            child = Start();
            stage = "prepare";
            await EnsureLoaded(child, key, threads);
            if (bytes == null) return new([], null);
            stage = "infer";
            using var doc2 = await Exchange(child, new { op="infer", character=key.Character, frame=bytes, family=key.Family, model=key.Path, threads, measure });
            if (doc2.RootElement.TryGetProperty("error",out var err2)) throw new InvalidDataException(err2.GetString());
            Threads=doc2.RootElement.GetProperty("threads").GetInt32();
            LastCost = measure ? new(doc2.RootElement.GetProperty("inferMs").GetDouble(), firstLoadMs) : null;
            firstLoadMs = 0;
            double? win2 = doc2.RootElement.TryGetProperty("win", out var value2) &&
                value2.ValueKind == JsonValueKind.Number && value2.TryGetDouble(out double w2) && w2 is >= 0 and <= 1 ? w2 : null;
            return new(doc2.RootElement.GetProperty("p").Deserialize<double[]>()!, win2);
        } catch (Exception ex) {
            if (UseRemoteTcp) {
                lock (gate) { loaded = null; CloseTcpLocked(); }
                if (closed) throw;
                var f = ex as ModelFailure;
                throw new ModelFailure(f?.Stage ?? stage, f?.InnerException ?? ex, ex.Message);
            }
            if (child != null && stderrEnded is { } ended)
                await Task.WhenAny(ended.Task, Task.Delay(300)).ConfigureAwait(false);
            string detail;
            lock (gate) {
                lock (stderr) { detail = stderr.ToString(); stderrEnded = null; }
                if (child != null && process == child) {
                    if (child.HasExited) detail += $"\nExit code 0x{child.ExitCode:X8}";
                    Stop();
                }
            }
            if (closed) throw;
            var failure=ex as ModelFailure;
            detail += await LocalChecks.For(key).ConfigureAwait(false);
            throw new ModelFailure(failure?.Stage ?? stage, failure?.InnerException ?? ex, detail);
        } finally { commands.Release(); }
    }

    void Stop()
    {
        loaded = null;
        CloseTcpLocked();
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        process.Dispose();
        process = null;
    }

    public void Retire()
    {
        closed = true;
        _ = Task.Run(() => {
            try { Close(); }
            catch (Exception ex) { GD.PushWarning("[AlphaDefectAdvisor] Worker cleanup: " + ex.Message); }
        });
    }

    public void Close()
    {
        closed = true;
        lock (gate) Stop();
    }
}
