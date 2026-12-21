using System.Diagnostics;
using NetGraph.Core;
using NetGraph.Oracle;

namespace NetGraph.Compare.Common;

/// <summary>
/// Общий исполнитель одного замера в worker-процессе. Создание backend
/// передаётся из конкретного worker-проекта (OrTools или Highs), чтобы в
/// процессе был только один native-пакет (конфликт native highs.dll).
/// </summary>
public static class MipBenchWorker
{
    public static MipBenchResponse Execute(
        MipBenchRequest request,
        Func<MipBenchRequest, IMipBackend> createBackend)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(createBackend);

        try
        {
            var instance = InstanceCatalog.Get(request.ScenarioId).Instance;
            var backend = createBackend(request);

            if (request.Warmup)
            {
                try
                {
                    var warmupInstance = InstanceCatalog.Get("tiny-1").Instance;
                    var warmupSolver = new MipOracleSolver(backend, relativeGap: request.RelativeGap);
                    _ = warmupSolver.Solve(warmupInstance, new McfSolverOptions
                    {
                        BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
                        MaxDegreeOfParallelism = Math.Max(1, request.Threads),
                        TimeLimit = TimeSpan.FromMilliseconds(1000)
                    });
                }
                catch
                {
                    // Прогрев не является частью измерения; ошибка прогрева не должна
                    // подменять результат основного прогона.
                }
            }

            int[]? initialAssignment = null;
            float? warmStartBeamMlu = null;
            double? warmStartComputeMs = null;
            if (request.WarmStart)
            {
                var beamWatch = Stopwatch.StartNew();
                var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions
                {
                    BeamWidth = Math.Max(1, request.WarmStartBeamWidth),
                    BranchAndBoundMode = BranchAndBoundMode.Unconstrained
                });
                beamWatch.Stop();

                if (beam.PathIndices is null)
                {
                    return new MipBenchResponse
                    {
                        Measurement = new MipBenchMeasurement
                        {
                            Backend = backend.Name,
                            Version = backend.Version,
                            ScenarioId = request.ScenarioId,
                            RepeatIndex = request.RepeatIndex,
                            TimeLimitSeconds = request.TimeLimitSeconds,
                            Threads = request.Threads,
                            RelativeGap = request.RelativeGap,
                            NodeLimit = request.NodeLimit,
                            WarmStartRequested = true,
                            WarmStartBeamWidth = request.WarmStartBeamWidth,
                            WarmStartComputeMs = beamWatch.Elapsed.TotalMilliseconds,
                            Skipped = true,
                            SkipReason = "Beam warm start не вернул назначение."
                        }
                    };
                }

                initialAssignment = beam.PathIndices;
                warmStartBeamMlu = float.IsFinite(beam.Mlu) ? beam.Mlu : null;
                warmStartComputeMs = beamWatch.Elapsed.TotalMilliseconds;
            }

            var modelWatch = Stopwatch.StartNew();
            var model = MipModelBuilder.Build(instance, new MpsModelOptions
            {
                WarmStartAssignment = initialAssignment
            });
            modelWatch.Stop();

            var solver = new MipOracleSolver(backend, relativeGap: request.RelativeGap);
            var solverOptions = new McfSolverOptions
            {
                BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
                MaxDegreeOfParallelism = Math.Max(1, request.Threads),
                TimeLimit = request.TimeLimitSeconds is double seconds
                    ? TimeSpan.FromSeconds(seconds)
                    : null,
                NodeBudget = request.NodeLimit,
                InitialAssignment = initialAssignment
            };

            var result = solver.Solve(instance, solverOptions);
            var validation = SolutionValidator.Validate(instance, result);
            var run = result.RunInfo;

            var process = Process.GetCurrentProcess();
            var measurement = new MipBenchMeasurement
            {
                Backend = run?.Backend ?? backend.Name,
                Version = run?.Version ?? backend.Version,
                ScenarioId = request.ScenarioId,
                RepeatIndex = request.RepeatIndex,
                TimeLimitSeconds = request.TimeLimitSeconds,
                Threads = run?.Threads ?? Math.Max(1, request.Threads),
                RelativeGap = run?.RelativeGap ?? request.RelativeGap,
                NodeLimit = request.NodeLimit,
                WarmStartRequested = request.WarmStart,
                WarmStartHintProvided = run?.WarmStartHintProvided ?? false,
                WarmStartBeamWidth = request.WarmStart ? request.WarmStartBeamWidth : null,
                WarmStartBeamMlu = warmStartBeamMlu,
                WarmStartComputeMs = warmStartComputeMs,
                ModelBuildMs = modelWatch.Elapsed.TotalMilliseconds,
                SolveMs = Finite(run?.SolveWallTimeMs),
                EndToEndMs = Finite(result.Stats?.Elapsed.TotalMilliseconds),
                TimeToFirstIncumbentMs = Finite(result.Stats?.TimeToFirstIncumbentMs),
                TimeToProofMs = Finite(result.Stats?.TimeToProofMs),
                MpsWriteMs = null,
                MpsReadMs = null,
                ModelLoadMs = null,
                PeakWorkingSetBytes = process.PeakWorkingSet64,
                ManagedMemoryBytes = GC.GetTotalMemory(forceFullCollection: false),
                ModelVariables = run?.ModelVariables ?? model.Variables.Count,
                ModelRows = run?.ModelRows ?? model.Rows.Count,
                Status = result.Status.ToString(),
                ProvenOptimal = result.ProvenOptimal,
                Feasible = result.Feasible,
                MluEvaluated = float.IsFinite(result.Mlu) ? result.Mlu : null,
                MluModel = Finite(result.MluModel),
                LowerBound = Finite(result.LowerBound),
                TerminationReason = run?.TerminationReason,
                Message = result.Message,
                ValidationOk = validation.IsValid,
                ValidationReport = validation.IsValid ? null : validation.ToString()
            };

            return new MipBenchResponse { Measurement = measurement };
        }
        catch (Exception ex)
        {
            return new MipBenchResponse { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    private static double? Finite(double? value)
        => value is double d && double.IsFinite(d) ? d : null;
}
