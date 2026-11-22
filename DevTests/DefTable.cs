using System.Collections.Generic;
using System.Linq;
using RimWorldDevTests;

namespace Spearfishing.DevTests;

// Ticket 39: one table-driven defs case per batch in place of a case per item's stats or research. Each row is one item's
// stat or property: expected, observed and whether it held. The case observes every row as "item.stat" and fails with the
// failing rows by item and stat. Info lines are observed but never fail the case.
internal sealed class DefTable
{
    private readonly List<(string key, string expected, string observed, bool ok)> rows = new();
    private readonly List<(string key, string value)> info = new();

    public DefTable Row(string item, string stat, object expected, object observed, bool ok)
    {
        rows.Add(($"{item}.{stat}", CaseScope.Format(expected), CaseScope.Format(observed), ok));
        return this;
    }

    // A float read against its expected value.
    public DefTable Near(string item, string stat, float expected, float observed, float tolerance = 0.001f) =>
        Row(item, stat, expected.ToString("0.###"), observed.ToString("0.###"), Kit.Near(observed, expected, tolerance));

    public DefTable Is(string item, string stat, bool expected, bool observed) => Row(item, stat, expected, observed, observed == expected);

    public DefTable Info(string item, string key, object value)
    {
        info.Add(($"{item}.{key}", CaseScope.Format(value)));
        return this;
    }

    public IEnumerable<string> Failing => rows.Where(r => !r.ok).Select(r => $"{r.key} expected {r.expected}, observed {r.observed}");

    public void Report(CaseScope scope, string what)
    {
        foreach (var r in rows) scope.Expect(r.key, r.expected).Observe(r.key, r.observed);
        foreach (var (key, value) in info) scope.Observe(key, value);
        var failing = Failing.ToList();
        scope.Observe("rows", rows.Count).Observe("failingRows", failing.Count);
        scope.Check(rows.Count > 0 && failing.Count == 0,
            rows.Count == 0 ? $"no {what} rows were read" : $"{failing.Count} {what} row(s) failed: {string.Join("; ", failing)}"); // not translated
    }
}
