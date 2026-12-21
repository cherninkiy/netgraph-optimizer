using System.Globalization;
using System.Text;

namespace NetGraph.Compare;

/// <summary>Базовый вывод матрицы сравнения в Markdown и CSV (этап 6.1).</summary>
internal static class ComparisonReportWriter
{
    public static string RenderMarkdown(IReadOnlyList<ComparisonRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Optimality gap comparison results (6.1)");
        sb.AppendLine();
        sb.AppendLine($"Rows: {rows.Count} (включая skipped/errors). Время — миллисекунды.");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Solver | Variant | Mode | Budget | Threads | Status | Feasible | ProvenOptimal | Mlu | LowerBound | ElapsedMs | ExploredNodes | BudgetExhausted | Validation | Notes |");
        sb.AppendLine("|---|---|---|---|---:|---:|---|---|---:|---:|---:|---:|---:|---|---|---|");

        foreach (var r in rows)
        {
            string notes = BuildNotes(r);
            sb.AppendLine(string.Join(" | ", new[]
            {
                "| " + Md(r.ScenarioId),
                Md(r.Solver),
                Md(r.Variant),
                Md(r.Mode),
                Md(Format(r.Budget)),
                r.Threads?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Md(r.Status),
                r.Feasible ? "true" : "false",
                r.ProvenOptimal ? "true" : "false",
                Md(Format(r.Mlu)),
                Md(Format(r.LowerBound)),
                Md(Format(r.ElapsedMs)),
                r.ExploredNodes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.BudgetExhausted is bool b ? (b ? "true" : "false") : string.Empty,
                Md(r.Validation),
                Md(notes)
            }) + " |");
        }

        return sb.ToString();
    }

    public static string RenderCsv(IReadOnlyList<ComparisonRow> rows)
    {
        string[] header =
        [
            "scenario", "repeat", "solver", "variant", "mode", "budget", "threads",
            "status", "feasible", "proven_optimal", "mlu", "lower_bound",
            "elapsed_ms", "explored_nodes", "budget_exhausted", "validation",
            "notes", "skipped", "skip_reason", "error"
        ];
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", header.Select(EscapeCsv)));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",", new[]
            {
                CsvText(r.ScenarioId),
                CsvInt(r.RepeatIndex),
                CsvText(r.Solver),
                CsvText(r.Variant),
                CsvText(r.Mode),
                CsvLong(r.Budget),
                CsvInt(r.Threads),
                CsvText(r.Status),
                CsvBool(r.Feasible),
                CsvBool(r.ProvenOptimal),
                CsvDouble(r.Mlu),
                CsvDouble(r.LowerBound),
                CsvDouble(r.ElapsedMs),
                CsvLong(r.ExploredNodes),
                CsvBool(r.BudgetExhausted),
                CsvText(r.Validation),
                CsvText(BuildNotes(r)),
                CsvBool(r.Skipped),
                CsvText(r.SkipReason),
                CsvText(r.Error)
            }.Select(EscapeCsv)));
        }
        return sb.ToString();
    }

    private static string BuildNotes(ComparisonRow r)
    {
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.Notes)) notes.Add(r.Notes!);
        if (r.Skipped) notes.Add($"skipped: {r.SkipReason ?? "no reason"}");
        if (!string.IsNullOrWhiteSpace(r.Error)) notes.Add($"error: {r.Error}");
        return string.Join("; ", notes);
    }

    private static string Md(string? value)
        => (value ?? string.Empty)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string Format(double? value)
        => value is double v && double.IsFinite(v)
            ? v.ToString("0.####", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Format(long? value)
        => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string CsvText(string? value) => value ?? string.Empty;
    private static string CsvBool(bool value) => value ? "true" : "false";
    private static string CsvBool(bool? value) => value?.ToString() ?? string.Empty;
    private static string CsvInt(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string CsvLong(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvDouble(double? value)
        => value is double v && double.IsFinite(v) ? v.ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
}
