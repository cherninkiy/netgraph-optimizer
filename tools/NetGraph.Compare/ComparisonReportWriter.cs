using System.Globalization;
using System.Text;

namespace NetGraph.Compare;

/// <summary>Базовый вывод матрицы сравнения в Markdown и CSV (этап 6.1).</summary>
internal static class ComparisonReportWriter
{
    public static string RenderMarkdown(IReadOnlyList<ComparisonRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Optimality gap comparison results (6.3)");
        sb.AppendLine();
        sb.AppendLine($"Rows: {rows.Count} (включая skipped/errors). Время — миллисекунды, аллокации — n/a (harness).");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Repeat | Solver | Variant | Role | Backend | Version | Mode | Budget | Threads | TimeLimitS | RelGap | Status | Feasible | ProvenOptimal | Mlu | MluModel | Incumbent | LowerBound | OptPool | OptPoolSource | GapToOpt_pool | GapToLB | Vars | Rows | ElapsedMs | TimeToFirstMs | TimeToProofMs | ExploredNodes | BudgetExhausted | GapEligible | Allocations | Validation | Notes |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---:|---:|---:|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|---|---|---|");

        foreach (var r in rows)
        {
            string notes = BuildNotes(r);
            sb.AppendLine(string.Join(" | ", new[]
            {
                "| " + Md(r.ScenarioId),
                r.RepeatIndex.ToString(CultureInfo.InvariantCulture),
                Md(r.Solver),
                Md(r.Variant),
                Md(r.Role),
                Md(r.Backend),
                Md(r.Version),
                Md(r.Mode),
                Md(Format(r.Budget)),
                r.Threads?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Md(Format(r.TimeLimitSeconds)),
                Md(Format(r.RelativeGap)),
                Md(r.Status),
                r.Feasible ? "true" : "false",
                r.ProvenOptimal ? "true" : "false",
                Md(Format(r.Mlu)),
                Md(Format(r.MluModel)),
                Md(Format(r.IncumbentMlu)),
                Md(Format(r.LowerBound)),
                Md(Format(r.OptPool)),
                Md(r.OptPoolSource),
                Md(Format(r.GapToOptPool)),
                Md(Format(r.GapToLowerBound)),
                r.ModelVariables?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.ModelRows?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Md(Format(r.ElapsedMs)),
                Md(Format(r.TimeToFirstIncumbentMs)),
                Md(Format(r.TimeToProofMs)),
                r.ExploredNodes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.BudgetExhausted is bool b ? (b ? "true" : "false") : string.Empty,
                r.GapEligible ? "true" : "false",
                Md(r.Allocations),
                Md(r.Validation),
                Md(notes)
            }) + " |");
        }

        sb.AppendLine();
        sb.AppendLine("## Лучший валидный результат по сценариям");
        sb.AppendLine();
        sb.AppendLine("Учитываются только строки `validation=ok`, без skipped/error и с `GapEligible=true`.");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Best solver | Best variant | Mlu | OptPool | GapToOpt_pool |");
        sb.AppendLine("|---|---|---|---:|---:|---:|");
        foreach (var group in rows.GroupBy(r => r.ScenarioId, StringComparer.Ordinal))
        {
            var best = group
                .Where(r => r.GapEligible
                    && r.Error is null
                    && !r.Skipped
                    && string.Equals(r.Validation, "ok", StringComparison.Ordinal)
                    && r.Mlu is double m && double.IsFinite(m))
                .OrderBy(r => r.Mlu)
                .ThenBy(r => r.Solver, StringComparer.Ordinal)
                .ThenBy(r => r.Variant, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best is null)
            {
                sb.AppendLine($"| {Md(group.Key)} | — | — |  |  |  |");
                continue;
            }
            sb.AppendLine(string.Join(" | ", new[]
            {
                "| " + Md(group.Key),
                Md(best.Solver),
                Md(best.Variant),
                Md(Format(best.Mlu)),
                Md(Format(best.OptPool)),
                Md(Format(best.GapToOptPool))
            }) + " |");
        }

        return sb.ToString();
    }

    public static string RenderCsv(IReadOnlyList<ComparisonRow> rows)
    {
        string[] header =
        [
            "scenario", "repeat", "solver", "variant", "role", "backend", "version", "mode",
            "budget", "threads", "time_limit_s", "relative_gap",
            "status", "feasible", "proven_optimal", "mlu", "mlu_model", "incumbent_mlu",
            "lower_bound", "opt_pool", "opt_pool_source", "gap_to_opt_pool", "gap_to_lb",
            "model_variables", "model_rows",
            "elapsed_ms", "time_to_first_incumbent_ms", "time_to_proof_ms",
            "explored_nodes", "budget_exhausted", "gap_eligible", "allocations",
            "validation", "notes", "skipped", "skip_reason", "error"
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
                CsvText(r.Role),
                CsvText(r.Backend),
                CsvText(r.Version),
                CsvText(r.Mode),
                CsvLong(r.Budget),
                CsvInt(r.Threads),
                CsvDouble(r.TimeLimitSeconds),
                CsvDouble(r.RelativeGap),
                CsvText(r.Status),
                CsvBool(r.Feasible),
                CsvBool(r.ProvenOptimal),
                CsvDouble(r.Mlu),
                CsvDouble(r.MluModel),
                CsvDouble(r.IncumbentMlu),
                CsvDouble(r.LowerBound),
                CsvDouble(r.OptPool),
                CsvText(r.OptPoolSource),
                CsvDouble(r.GapToOptPool),
                CsvDouble(r.GapToLowerBound),
                CsvInt(r.ModelVariables),
                CsvInt(r.ModelRows),
                CsvDouble(r.ElapsedMs),
                CsvDouble(r.TimeToFirstIncumbentMs),
                CsvDouble(r.TimeToProofMs),
                CsvLong(r.ExploredNodes),
                CsvBool(r.BudgetExhausted),
                CsvBool(r.GapEligible),
                CsvText(r.Allocations),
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
    private static string CsvBool(bool? value) => value is bool b ? (b ? "true" : "false") : string.Empty;
    private static string CsvInt(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string CsvLong(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvDouble(double? value)
        => value is double v && double.IsFinite(v) ? v.ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
}
