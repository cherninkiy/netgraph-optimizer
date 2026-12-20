using System.Diagnostics;
using System.Globalization;
using Highs;

namespace NetGraph.Oracle;

/// <summary>
/// MIP-адаптер HiGHS через Highs.Native (основной путь по итогам спайка 3.5:
/// пакет Highs.Native 1.16.1, нативные runtime win-x64/linux-x64, MIT).
/// Модель передаётся in-process через passLp, без временных MPS-файлов.
/// </summary>
public sealed class HighsMipBackend : IMipBackend
{
    public string Name => "highs-native";

    public string Version
    {
        get
        {
            var version = typeof(HighsLpSolver).Assembly.GetName().Version;
            if (version is null) return "unknown";
            return version.Revision > 0 ? version.ToString() : version.ToString(3);
        }
    }

    public MipSolution Solve(MipModel model, MipSolveOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        MipNumericalPolicy.Validate(options);

        int numCols = model.Variables.Count;
        int numRows = model.Rows.Count;

        var colCost = new double[numCols];
        var colLower = new double[numCols];
        var colUpper = new double[numCols];
        var integrality = new int[numCols];
        for (int i = 0; i < numCols; i++)
        {
            var v = model.Variables[i];
            colCost[i] = model.ObjectiveCoefficients[i];
            colLower[i] = v.LowerBound;
            colUpper[i] = v.UpperBound;
            integrality[i] = v.IsInteger ? (int)HighsIntegrality.kInteger : (int)HighsIntegrality.kContinuous;
        }

        var rowLower = new double[numRows];
        var rowUpper = new double[numRows];
        var columns = new List<(int Row, double Coefficient)>[numCols];
        for (int i = 0; i < numCols; i++)
            columns[i] = new List<(int Row, double Coefficient)>();

        for (int r = 0; r < numRows; r++)
        {
            var row = model.Rows[r];
            (rowLower[r], rowUpper[r]) = row.Sense switch
            {
                MipRowSense.LessOrEqual => (double.NegativeInfinity, row.Rhs),
                MipRowSense.GreaterOrEqual => (row.Rhs, double.PositiveInfinity),
                MipRowSense.Equal => (row.Rhs, row.Rhs),
                _ => throw new ArgumentOutOfRangeException(nameof(model), $"Неизвестный MipRowSense: {row.Sense}.")
            };

            foreach (var term in row.Terms)
                columns[term.VariableIndex].Add((r, term.Coefficient));
        }

        var aStart = new int[numCols + 1];
        var aIndexList = new List<int>();
        var aValueList = new List<double>();
        for (int c = 0; c < numCols; c++)
        {
            aStart[c] = aIndexList.Count;
            foreach (var (row, coefficient) in columns[c])
            {
                if (coefficient == 0d) continue;
                aIndexList.Add(row);
                aValueList.Add(coefficient);
            }
        }
        aStart[numCols] = aIndexList.Count;

        var highsModel = new HighsModel(
            colCost,
            colLower,
            colUpper,
            rowLower,
            rowUpper,
            aStart,
            aIndexList.ToArray(),
            aValueList.ToArray(),
            integrality,
            offset: 0d,
            a_format: HighsMatrixFormat.kColwise,
            sense: model.IsMinimization ? HighsObjectiveSense.kMinimize : HighsObjectiveSense.kMaximize);

        var solver = new HighsLpSolver();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            solver.setStringOptionValue("output_flag", "false");
            if (options.Threads > 0)
                solver.setStringOptionValue("threads", options.Threads.ToString(CultureInfo.InvariantCulture));
            if (options.TimeLimit is TimeSpan timeLimit)
                solver.setStringOptionValue(
                    "time_limit",
                    Math.Max(0d, timeLimit.TotalSeconds).ToString("G17", CultureInfo.InvariantCulture));
            solver.setStringOptionValue("mip_rel_gap", options.RelativeGap.ToString("G17", CultureInfo.InvariantCulture));
            if (options.NodeLimit is long nodeLimit && nodeLimit >= 0)
                solver.setStringOptionValue("mip_max_nodes", nodeLimit.ToString(CultureInfo.InvariantCulture));

            var passStatus = solver.passMip(highsModel);
            if (passStatus == HighsStatus.kError)
            {
                return new MipSolution(
                    MipStatus.Unknown,
                    Values: null,
                    ObjectiveValue: null,
                    BestBound: null,
                    WallTimeMs: stopwatch.Elapsed.TotalMilliseconds,
                    Message: $"HiGHS passMip failed: {passStatus}.",
                    TerminationReason: "passMipError");
            }

            if (model.SolutionHint is double[] hint && hint.Length == numCols)
            {
                var hintSolution = new HighsSolution(numCols, numRows);
                for (int i = 0; i < numCols; i++)
                    hintSolution.colvalue[i] = hint[i];
                for (int r = 0; r < numRows; r++)
                {
                    double rowValue = 0d;
                    foreach (var term in model.Rows[r].Terms)
                        rowValue += term.Coefficient * hint[term.VariableIndex];
                    hintSolution.rowvalue[r] = rowValue;
                }

                var hintStatus = solver.setSolution(hintSolution);
                if (hintStatus == HighsStatus.kError)
                {
                    return new MipSolution(
                        MipStatus.Unknown,
                        Values: null,
                        ObjectiveValue: null,
                        BestBound: null,
                        WallTimeMs: stopwatch.Elapsed.TotalMilliseconds,
                        Message: $"HiGHS setSolution failed: {hintStatus}.",
                        TerminationReason: "setSolutionError");
                }
            }

            var runStatus = solver.run();
            double wallTimeMs = stopwatch.Elapsed.TotalMilliseconds;
            var modelStatus = solver.GetModelStatus();
            var info = solver.getInfo();
            var solutions = solver.getSolution();

            bool hasPrimal = info.PrimalSolutionStatus == HighsSolutionStatus.kFeasible
                && solutions?.colvalue is { Length: > 0 };

            MipStatus status;
            if (modelStatus == HighsModelStatus.kOptimal)
            {
                status = MipStatus.Optimal;
            }
            else if (modelStatus == HighsModelStatus.kInfeasible)
            {
                status = MipStatus.Infeasible;
            }
            else if (modelStatus == HighsModelStatus.kUnbounded)
            {
                status = MipStatus.Unbounded;
            }
            else if (modelStatus is HighsModelStatus.kTimeLimit
                     or HighsModelStatus.kIterationLimit
                     or HighsModelStatus.kSolutionLimit
                     or HighsModelStatus.kObjectiveBound
                     or HighsModelStatus.kObjectiveTarget
                     or HighsModelStatus.kInterrupt)
            {
                status = hasPrimal ? MipStatus.Feasible : MipStatus.Unknown;
            }
            else
            {
                status = MipStatus.Unknown;
            }

            double? objectiveValue = double.IsFinite(info.ObjectiveValue) ? info.ObjectiveValue : null;
            double? bestBound = double.IsFinite(info.DualBound) ? info.DualBound : null;
            long? nodeCount = info.NodeCount >= 0 ? info.NodeCount : null;
            string message = $"status={modelStatus}, run={runStatus}, primal={info.PrimalSolutionStatus}, gap={info.MipGap:G17}";

            if (status is MipStatus.Infeasible or MipStatus.Unbounded or MipStatus.Unknown)
            {
                return new MipSolution(
                    status,
                    Values: null,
                    ObjectiveValue: objectiveValue,
                    BestBound: bestBound,
                    NodeCount: nodeCount,
                    WallTimeMs: wallTimeMs,
                    Message: message,
                    TerminationReason: modelStatus.ToString());
            }

            if (!hasPrimal)
            {
                return new MipSolution(
                    MipStatus.Unknown,
                    Values: null,
                    ObjectiveValue: objectiveValue,
                    BestBound: bestBound,
                    NodeCount: nodeCount,
                    WallTimeMs: wallTimeMs,
                    Message: $"HiGHS status={modelStatus} without primal solution; {message}",
                    TerminationReason: modelStatus.ToString());
            }

            var values = new double[numCols];
            Array.Copy(solutions!.colvalue, values, numCols);
            return new MipSolution(
                status,
                values,
                objectiveValue,
                bestBound,
                NodeCount: nodeCount,
                WallTimeMs: wallTimeMs,
                Message: message,
                TerminationReason: modelStatus.ToString());
        }
        finally
        {
            solver.Dispose();
        }
    }
}
