using FasCertManager.Protocol;

namespace FasCertManager.Core;

/// <summary>One delete call: the row, the server it ran on, and the error (null = success).</summary>
public sealed record DeleteResult(CertRow Row, string Server, bool IsFailover, string? Error);

public sealed record DeleteOutcome(int Deleted, int DeletedOnFailover, List<string> Failures, List<DeleteResult>? Results = null);

public sealed record FailoverLookup(List<string> Servers, string? Error);

/// <summary>Coordinates the backend (FAS helper) with the console list: connect, refresh, failover lookup, delete.</summary>
public sealed class FasController
{
    private readonly IFasBackend _backend;
    public FasConsole? Current { get; private set; }
    public event Action? Changed;
    public InitResult? Init { get; private set; }
    public string? InitError { get; private set; }
    public string? InitErrorCode { get; private set; }
    public List<string> KnownServers { get; private set; } = new();
    /// <summary>Why the last server lookup found nothing (null when it worked).</summary>
    public string? DiscoverError { get; private set; }

    public FasController(IFasBackend backend) { _backend = backend; }

    public string HostName => Init?.HostFqdn is { Length: > 0 } h ? h : Environment.MachineName;
    public bool IsAdmin => Init?.IsAdmin ?? false;

    /// <summary>Never use "localhost": replace loopback names with the real machine name.</summary>
    public string ResolveServer(string? name) => ServerName.IsLoopback(name) ? HostName : name!.Trim();

    public async Task<bool> InitializeAsync(string? dllPath, CancellationToken ct = default)
    {
        try
        {
            Init = await _backend.InitAsync(dllPath, ct).ConfigureAwait(false);
            InitError = null; InitErrorCode = null;
            return true;
        }
        catch (FasException ex) { InitError = ex.Message; InitErrorCode = ex.Code; return false; }
        catch (Exception ex) when (ex is not OperationCanceledException) { InitError = ex.Message; InitErrorCode = ErrorCode.Other; return false; }
    }

    /// <summary>Servers FAS knows about (Get-FasServer); used as the first console and for the Connect drop-down.</summary>
    public async Task<List<string>> DiscoverServersAsync(CancellationToken ct = default)
    {
        try
        {
            var list = await _backend.GetServersAsync(new Conn { Address = "" }, ct).ConfigureAwait(false);
            KnownServers = list.Select(ResolveServer).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            DiscoverError = KnownServers.Count == 0 ? "no FAS servers are registered in Active Directory for this computer." : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { DiscoverError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message; }
        return KnownServers;
    }

    /// <summary>Connect to a server (replaces the current connection).</summary>
    public FasConsole Connect(string address, string? userName = null, string? password = null, int max = 5000)
    {
        var conn = new Conn { Address = ResolveServer(address), UserName = userName ?? "", Password = password ?? "" };
        Current = new FasConsole(conn) { MaxRecords = max };
        Changed?.Invoke();
        return Current;
    }

    public async Task RefreshAsync(FasConsole console, CancellationToken ct = default)
    {
        console.State = ConsoleState.Loading;
        console.Error = null; console.ErrorCode = null;
        console.Rows.Clear();
        Changed?.Invoke();
        try
        {
            var certs = await _backend.ListAsync(console.Conn, console.MaxRecords, ct).ConfigureAwait(false);
            foreach (var c in certs) console.Rows.Add(new CertRow(console.Address, c));
            console.State = ConsoleState.Loaded;
        }
        catch (OperationCanceledException) { console.State = ConsoleState.Idle; throw; }
        catch (FasException ex) { console.State = ConsoleState.Error; console.Error = ex.Message; console.ErrorCode = ex.Code; }
        catch (Exception ex) { console.State = ConsoleState.Error; console.Error = ex.Message; console.ErrorCode = ErrorCode.Other; }
        finally { Changed?.Invoke(); }
    }

    // ------------------------------------------------------------------ failover + delete
    /// <summary>
    /// Servers (other than the one the certificate came from) that also hold this user's certificate:
    /// failover properties on the certificate itself, otherwise Get-FasServerForUser -UserPrincipalNames.
    /// </summary>
    public async Task<FailoverLookup> GetFailoverServersAsync(CertRow row, CancellationToken ct = default)
    {
        var found = new List<string>();
        foreach (var p in row.Cert.Props)
            if (p.Name.Contains("Failover", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Value))
                found.AddRange(p.Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        string? error = null;
        if (found.Count == 0 && !string.IsNullOrWhiteSpace(row.Upn))
        {
            try
            {
                var (servers, err) = await _backend.GetFailoverAsync(row.Upn, ct).ConfigureAwait(false);
                found.AddRange(servers);
                if (found.Count == 0) error = err;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { error = ex.Message; }
        }

        var seen = new HashSet<string> { ServerName.Short(row.Server) };
        var result = new List<string>();
        foreach (var s in found.Select(ResolveServer))
            if (seen.Add(ServerName.Short(s))) result.Add(s);
        return new FailoverLookup(result, result.Count == 0 ? error : null);
    }

    /// <summary>
    /// Deletes each row on the server it came from, then on its failover server(s).
    /// Every call carries the user/rule/definition/context filters - an unfiltered delete would remove ALL certificates.
    /// </summary>
    public async Task<DeleteOutcome> DeleteAsync(IReadOnlyList<CertRow> rows, IReadOnlyDictionary<CertRow, List<string>> failover, CancellationToken ct = default)
    {
        int ok = 0, okFail = 0;
        var failures = new List<string>();
        var results = new List<DeleteResult>();
        foreach (var row in rows)
        {
            var home = Current;
            var targets = new List<(string Server, bool IsFailover)> { (row.Server, false) };
            if (failover.TryGetValue(row, out var fo)) targets.AddRange(fo.Select(s => (s, true)));

            foreach (var (server, isFailover) in targets)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(row.Upn) && string.IsNullOrWhiteSpace(row.Rule) && string.IsNullOrWhiteSpace(row.Definition) && string.IsNullOrWhiteSpace(row.SecurityContext))
                        throw new InvalidOperationException("Refusing to delete: no filter values available (this would delete ALL certificates).");
                    // same credentials as the console the row belongs to
                    var conn = new Conn { Address = server, UserName = home?.Conn.UserName ?? "", Password = home?.Conn.Password ?? "" };
                    await _backend.DeleteAsync(conn, row.Upn, row.Rule, row.Definition, row.SecurityContext, ct).ConfigureAwait(false);
                    if (isFailover) okFail++; else ok++;
                    results.Add(new DeleteResult(row, server, isFailover, null));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failures.Add($"{row.Upn} on {server}: {ex.Message}"); results.Add(new DeleteResult(row, server, isFailover, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message)); }
            }
        }
        return new DeleteOutcome(ok, okFail, failures, results);
    }

    public static string FriendlyError(string? code, string? message, bool isAdmin, bool alternateCredentials)
    {
        switch (code)
        {
            case ErrorCode.AccessDenied:
                return isAdmin || alternateCredentials
                    ? "Access denied - your account is not authorized on this FAS server (try Connect with alternate credentials)"
                    : "Access denied - start the app as administrator or use alternate credentials";
            case ErrorCode.Unreachable: return "Cannot reach the FAS server - check the server name";
            case ErrorCode.ModuleMissing: return "Citrix FAS module not available";
            default: return "Could not read certificates from the FAS server";
        }
    }
}
