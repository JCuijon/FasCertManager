namespace FasCertManager.Core;

public enum SortColumn { None, User, Rule, Definition, SecurityContext, Expiry, Serial }

/// <summary>Sorting for the certificate table. Empty values always go last, ties keep a stable order (then by user).</summary>
public static class CertSort
{
    public static string Key(CertRow r, SortColumn c) => c switch
    {
        SortColumn.User => r.Upn, SortColumn.Rule => r.Rule, SortColumn.Definition => r.Definition,
        SortColumn.SecurityContext => r.SecurityContext, SortColumn.Expiry => r.Expiry, SortColumn.Serial => r.Serial, _ => "",
    };

    public static List<CertRow> Apply(IEnumerable<CertRow> rows, SortColumn column, bool ascending)
    {
        var list = rows.ToList();
        if (column == SortColumn.None) return list;
        var cmp = StringComparer.OrdinalIgnoreCase;   // Expiry is "yyyy-MM-dd HH:mm", so text order = date order
        int Compare(CertRow a, CertRow b)
        {
            string x = Key(a, column) ?? "", y = Key(b, column) ?? "";
            bool xe = x.Length == 0, ye = y.Length == 0;
            if (xe || ye) { if (xe && ye) return 0; return xe ? 1 : -1; }   // empty last, whatever the direction
            int r = cmp.Compare(x, y);
            return ascending ? r : -r;
        }
        return list
            .Select((r, i) => (r, i))
            .OrderBy(t => t.r, Comparer<CertRow>.Create(Compare))
            .ThenBy(t => t.r.Upn, cmp)
            .ThenBy(t => t.i)
            .Select(t => t.r).ToList();
    }
}
