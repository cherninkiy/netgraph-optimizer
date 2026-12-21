using System.Diagnostics;
using Google.OrTools.LinearSolver;

namespace NetGraph.Oracle;

/// <summary>
/// MIP-адаптер OR-Tools (in-process): SCIP или CBC через MPSolver.
/// Пакет Google.OrTools подтверждён спайком 3.5 (win-x64/linux-x64, Apache-2.0/BSD-3).
/// </summary>
public sealed class OrToolsMipBackend : IMipBackend
{
    private readonly string _solverType;

    public string Name => $"ortools-{_solverType.ToLowerInvariant()}";

    public string Version
    {
        get
        {
            var version = typeof(Solver).Assembly.GetName().Version;
            if (version is null) return "unknown";
            return version.Revision > 0 ? version.ToString() : version.ToString(3);
        }
    }

    public OrToolsMipBackend(string solverType = "SCIP")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(solverType);
        _solverType = solverType;
    }

    public MipSolution Solve(MipModel model, MipSolveOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        MipNumericalPolicy.Validate(options);

        var solver = Solver.CreateSolver(_solverType)
            ?? throw new InvalidOperationException($"OR-Tools solver '{_solverType}' недоступен в пакете Google.OrTools.");

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var variables = new Variable[model.Variables.Count];
            for (int i = 0; i < variables.Length; i++)
            {
                var v = model.Variables[i];
                if (v.IsInteger)
                {
                    variables[i] = v.LowerBound == 0d && v.UpperBound == 1d
                        ? solver.MakeBoolVar(v.Name)
                        : solver.MakeIntVar(v.LowerBound, v.UpperBound, v.Name);
                }
                else
                {
                    variables[i] = solver.MakeNumVar(v.LowerBound, v.UpperBound, v.Name);
                }
            }

            var objective = solver.Objective();
            for (int i = 0; i < model.ObjectiveCoefficients.Count; i++)
            {
                double coefficient = model.ObjectiveCoefficients[i];
                if (coefficient != 0d)
                    objective.SetCoefficient(variables[i], coefficient);
            }
            if (model.IsMinimization) objective.SetMinimization();
            else objective.SetMaximization();

            foreach (var row in model.Rows)
            {
                (double lower, double upper) = row.Sense switch
                {
                    MipRowSense.LessOrEqual => (double.NegativeInfinity, row.Rhs),
                    MipRowSense.GreaterOrEqual => (row.Rhs, double.PositiveInfinity),
                    MipRowSense.Equal => (row.Rhs, row.Rhs),
                    _ => throw new ArgumentOutOfRangeException(nameof(row), $"Неизвестный MipRowSense: {row.Sense}.")
                };

                var constraint = solver.MakeConstraint(lower, upper, row.Name);
                foreach (var term in row.Terms)
                    constraint.SetCoefficient(variables[term.VariableIndex], term.Coefficient);
            }

            if (options.TimeLimit is TimeSpan timeLimit)
                solver.SetTimeLimit((long)Math.Ceiling(Math.Max(0d, timeLimit.TotalMilliseconds)));

            if (options.Threads > 0)
                solver.SetNumThreads(options.Threads);

            if (model.SolutionHint is double[] hint && hint.Length == variables.Length)
                solver.SetHint(variables, hint);

            var parameters = new MPSolverParameters();
            parameters.SetDoubleParam(MPSolverParameters.DoubleParam.RELATIVE_MIP_GAP, options.RelativeGap);

            var resultStatus = solver.Solve(parameters);
            double wallTimeMs = stopwatch.Elapsed.TotalMilliseconds;

            MipStatus status = resultStatus switch
            {
                Solver.ResultStatus.OPTIMAL => MipStatus.Optimal,
                Solver.ResultStatus.FEASIBLE => MipStatus.Feasible,
                Solver.ResultStatus.INFEASIBLE => MipStatus.Infeasible,
                Solver.ResultStatus.UNBOUNDED => MipStatus.Unbounded,
                _ => MipStatus.Unknown
            };

            if (status is MipStatus.Infeasible or MipStatus.Unbounded or MipStatus.Unknown)
            {
                return new MipSolution(
                    status,
                    Values: null,
                    ObjectiveValue: null,
                    BestBound: null,
                    WallTimeMs: wallTimeMs,
                    Message: resultStatus.ToString(),
                    TerminationReason: resultStatus.ToString());
            }

            var values = new double[variables.Length];
            for (int i = 0; i < variables.Length; i++)
                values[i] = variables[i].SolutionValue();

            double objectiveValue = objective.Value();
            double bestBound = objective.BestBound();

            return new MipSolution(
                status,
                values,
                double.IsFinite(objectiveValue) ? objectiveValue : null,
                double.IsFinite(bestBound) ? bestBound : null,
                WallTimeMs: wallTimeMs,
                Message: resultStatus.ToString(),
                TerminationReason: resultStatus.ToString());
        }
        finally
        {
            solver.Dispose();
        }
    }
}
