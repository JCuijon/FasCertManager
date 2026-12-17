using System.Diagnostics;
using System.Text;
using FasCertManager.Protocol;

namespace FasCertManager.Core;

/// <summary>Raised when the FAS helper (or a cmdlet) reports an error.</summary>
public sealed class FasException : Exception
{
    public string Code { get; }
    public FasException(string message, string code = ErrorCode.Other) : base(message) { Code = code; }
}

/// <summary>Everything the app needs from FAS. The real implementation talks to the helper process.</summary>
public interface IFasBackend : IAsyncDisposable
{
    Task<InitResult> InitAsync(string? dllPath, CancellationToken ct = default);
    Task<List<string>> GetServersAsync(Conn conn, CancellationToken ct = default);
    Task<List<CertDto>> ListAsync(Conn conn, int max, CancellationToken ct = default);
    Task<(List<string> Servers, string? Error)> GetFailoverAsync(string upn, CancellationToken ct = default);
    Task DeleteAsync(Conn conn, string upn, string rule, string definition, string securityContext, CancellationToken ct = default);
}

/// <summary>
/// Starts FasCertManager.Helper.exe (a hidden .NET Framework 4.7.2 process that calls the Citrix FAS API) and talks JSON-lines over stdin/stdout.
/// Requests are serialized: one at a time.
/// </summary>
public sealed class HelperBackend : IFasBackend
{
    private readonly string _exe;
    private readonly string _args;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _proc;
    private int _nextId;
    private bool _initDone;
    private InitResult? _init;
    private string? _initDll;

    public HelperBackend(string exePath, string arguments = "")
    {
        _exe = exePath;
        _args = arguments;
    }

    public static string DefaultHelperPath() => Path.Combine(AppContext.BaseDirectory, "Helper", "FasCertManager.Helper.exe");

    private void EnsureStarted()
    {
        if (_proc is { HasExited: false }) return;
        _initDone = false;
        var psi = new ProcessStartInfo(_exe, _args)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(_exe) ?? AppContext.BaseDirectory,
        };
        try { _proc = Process.Start(psi); }
        catch (Exception ex) { throw new FasException($"Could not start the FAS helper ({_exe}): {ex.Message}", ErrorCode.ModuleMissing); }
        if (_proc == null) throw new FasException("Could not start the FAS helper.", ErrorCode.ModuleMissing);
        _proc.ErrorDataReceived += (_, _) => { };   // drain stderr so the helper never blocks
        _proc.BeginErrorReadLine();
    }

    private async Task<Response> SendAsync(string cmd, Dictionary<string, object> args, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureStarted();
            // a restarted helper must be initialised again before any FAS command
            if (!_initDone && cmd != Cmd.Init && cmd != Cmd.Quit && _initDll != null) await RawAsync(Cmd.Init, new() { ["dllPath"] = _initDll }, ct).ConfigureAwait(false);
            return await RawAsync(cmd, args, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<Response> RawAsync(string cmd, Dictionary<string, object> args, CancellationToken ct)
    {
        var proc = _proc!;
        var req = new Request { Id = Interlocked.Increment(ref _nextId), Cmd = cmd, Args = args };
        try
        {
            await proc.StandardInput.WriteLineAsync(req.ToLine().AsMemory(), ct).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            string? line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (line == null) throw new FasException("The FAS helper stopped unexpectedly.", ErrorCode.Other);
            var resp = Response.FromLine(line);
            if (cmd == Cmd.Init && resp.Ok) _initDone = true;
            if (!resp.Ok) throw new FasException(resp.Error, string.IsNullOrEmpty(resp.Code) ? ErrorCode.Other : resp.Code);
            return resp;
        }
        catch (OperationCanceledException)
        {
            // the helper may be mid-request: restart it so the next request starts clean
            Kill();
            throw;
        }
        catch (IOException ex) { Kill(); throw new FasException("Lost the connection to the FAS helper: " + ex.Message); }
    }

    private void Kill()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        _proc = null;
        _initDone = false;
    }

    public async Task<InitResult> InitAsync(string? dllPath, CancellationToken ct = default)
    {
        _initDll = dllPath ?? "";
        var r = await SendAsync(Cmd.Init, new() { ["dllPath"] = dllPath ?? "" }, ct).ConfigureAwait(false);
        _init = InitResult.FromJson(r.Data);
        return _init;
    }

    public async Task<List<string>> GetServersAsync(Conn conn, CancellationToken ct = default)
    {
        var r = await SendAsync(Cmd.Servers, new() { ["conn"] = conn.ToJson() }, ct).ConfigureAwait(false);
        return MiniJson.List(r.Data, "servers").OfType<string>().ToList();
    }

    public async Task<List<CertDto>> ListAsync(Conn conn, int max, CancellationToken ct = default)
    {
        var r = await SendAsync(Cmd.List, new() { ["conn"] = conn.ToJson(), ["max"] = max }, ct).ConfigureAwait(false);
        return MiniJson.List(r.Data, "certs").OfType<Dictionary<string, object>>().Select(CertDto.FromJson).ToList();
    }

    public async Task<(List<string> Servers, string? Error)> GetFailoverAsync(string upn, CancellationToken ct = default)
    {
        var r = await SendAsync(Cmd.Failover, new() { ["upn"] = upn }, ct).ConfigureAwait(false);
        string err = MiniJson.Str(r.Data, "error");
        return (MiniJson.List(r.Data, "servers").OfType<string>().ToList(), err.Length > 0 ? err : null);
    }

    public async Task DeleteAsync(Conn conn, string upn, string rule, string definition, string securityContext, CancellationToken ct = default)
    {
        await SendAsync(Cmd.Delete, new()
        {
            ["conn"] = conn.ToJson(), ["upn"] = upn, ["rule"] = rule, ["definition"] = definition, ["securityContext"] = securityContext,
        }, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_proc is { HasExited: false })
            {
                try { await _proc.StandardInput.WriteLineAsync(new Request { Id = 0, Cmd = Cmd.Quit }.ToLine()).ConfigureAwait(false); await _proc.StandardInput.FlushAsync().ConfigureAwait(false); } catch { }
                if (!_proc.WaitForExit(1500)) _proc.Kill(entireProcessTree: true);
            }
        }
        catch { }
        _proc = null;
    }
}
