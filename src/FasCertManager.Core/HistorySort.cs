namespace FasCertManager.Core;

public enum HistoryColumn { None, Operation, User, Details, Server, Status, Date }

/// <summary>Sorting and the "failed only" filter for the History table. No sort = newest first.</summary>
public static class HistorySort
{
    public static List<HistoryEntry> Apply(IEnumerable<HistoryEntry> items, HistoryColumn column, bool ascending, bool failedOnly)
    {
        var list = items.Where(e => !failedOnly || !e.Success).ToList();
        var text = StringComparer.OrdinalIgnoreCase;
        IOrderedEnumerable<HistoryEntry> ordered;
        if (column == HistoryColumn.None) return list.OrderByDescending(e => e.Time).ToList();

        Func<HistoryEntry, string> key = column switch
        {
            HistoryColumn.Operation => e => e.Operation, HistoryColumn.User => e => e.User, HistoryColumn.Details => e => e.Detail,
            HistoryColumn.Server => e => e.Server, HistoryColumn.Status => e => e.ResultText, _ => e => "",
        };
        if (column == HistoryColumn.Date)
            ordered = ascending ? list.OrderBy(e => e.Time) : list.OrderByDescending(e => e.Time);
        else
        {
            // empty values last in both directions
            var nonEmptyFirst = list.OrderBy(e => key(e).Length == 0 ? 1 : 0);
            ordered = ascending ? nonEmptyFirst.ThenBy(key, text) : nonEmptyFirst.ThenByDescending(key, text);
        }
        return ordered.ThenByDescending(e => e.Time).ToList();   // equal values: newest first
    }
}
