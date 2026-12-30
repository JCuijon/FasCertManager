using System.ComponentModel;
using FasCertManager.Protocol;

namespace FasCertManager.Core;

public enum ConsoleState { Idle, Loading, Loaded, Error }

/// <summary>One certificate row: the FAS data plus the console (server) it came from.</summary>
public sealed class CertRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool _checked;
    /// <summary>The row's check box (bulk actions). Separate from the list's highlight selection used by the context menu.</summary>
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); }
    }

    public string Server { get; }
    public CertDto Cert { get; }
    public CertRow(string server, CertDto cert) { Server = server; Cert = cert; }

    public string Upn => Cert.Upn;
    public string Rule => Cert.Rule;
    public string Definition => Cert.Definition;
    public string SecurityContext => Cert.SecurityContext;
    public string Expiry => Cert.Expiry;
    public string Serial => Cert.Serial;

    public bool Matches(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        foreach (var term in filter.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bool hit = Contains(Upn, term) || Contains(Rule, term) || Contains(Definition, term) || Contains(SecurityContext, term)
                       || Contains(Expiry, term) || Contains(Serial, term) || Contains(Server, term);
            if (!hit) return false;
        }
        return true;
    }

    private static bool Contains(string? s, string t) => s != null && s.Contains(t, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Check-box helpers for the certificate table.</summary>
public static class CertChecks
{
    public static int Count(IEnumerable<CertRow> rows) => rows.Count(r => r.Checked);
    public static void SetAll(IEnumerable<CertRow> rows, bool value) { foreach (var r in rows) r.Checked = value; }
    /// <summary>True when there is at least one row and every row is checked (state of the header check box).</summary>
    public static bool AllChecked(IReadOnlyCollection<CertRow> rows) => rows.Count > 0 && rows.All(r => r.Checked);
}

/// <summary>The FAS server the app is connected to.</summary>
public sealed class FasConsole
{
    public Conn Conn { get; set; }
    public string Address => Conn.Address;
    public ConsoleState State { get; set; } = ConsoleState.Idle;
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public int MaxRecords { get; set; } = 5000;
    public List<CertRow> Rows { get; } = new();

    public FasConsole(Conn conn) { Conn = conn; }
}
