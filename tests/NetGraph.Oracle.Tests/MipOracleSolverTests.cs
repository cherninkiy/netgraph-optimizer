using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Tests;

[Trait("Category", "Oracle")]
public class MipOracleSolverTests
{
    [Fact]
    public void Solve_EmptyPool_ReturnsInfeasibleWithoutBackendCall()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var pools = instance.Candidates.Select(pool => pool.ToArray()).ToArray();
        pools[0] = Array.Empty<PathCandidate>();
        var withEmpty = new McfInstance(instance.Graph, instance.Demands, pools);
        var stub = new StubBackend(new MipSolution(MipStatus.Optimal, new double[1], 0d, 0d));

        var result = new MipOracleSolver(stub).Solve(withEmpty, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.Equal(0, stub.Calls);
        Assert.Equal(SolverStatus.Infeasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.False(result.Feasible);
        Assert.Null(result.PathIndices);
        Assert.Null(result.Utilization);
        Assert.True(float.IsPositiveInfinity(result.Mlu));
        Assert.True(SolutionValidator.Validate(withEmpty, result).IsValid);
        Assert.NotNull(result.RunInfo);
        Assert.Equal("stub", result.RunInfo.Backend);
        Assert.Equal("stub-1", result.RunInfo.Version);
        Assert.Equal(0, result.RunInfo.ModelVariables);
        Assert.Equal(0, result.RunInfo.ModelRows);
        Assert.Equal("empty_pool", result.RunInfo.TerminationReason);
        Assert.False(result.RunInfo.WarmStartHintProvided);
    }

    [Fact]
    public void Solve_NoDemands_ReturnsOptimalWithoutBackendCall()
    {
        var graph = InstanceCatalog.Get("tiny-1").Instance.Graph;
        var empty = new McfInstance(graph, Array.Empty<TrafficDemand>(), Array.Empty<PathCandidate[]>());
        var stub = new StubBackend(new MipSolution(MipStatus.Unknown, null, null, null));

        var result = new MipOracleSolver(stub).Solve(empty, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.Equal(0, stub.Calls);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.Equal(0d, result.LowerBound);
        Assert.Equal(0f, result.Mlu);
        Assert.NotNull(result.PathIndices);
        Assert.Empty(result.PathIndices);
        Assert.NotNull(result.Utilization);
        Assert.All(result.Utilization, u => Assert.Equal(0f, u));
        Assert.True(SolutionValidator.Validate(empty, result).IsValid);
        Assert.NotNull(result.RunInfo);
        Assert.Equal("no_demands", result.RunInfo.TerminationReason);
        Assert.Equal(0, result.RunInfo.ModelVariables);
        Assert.Equal(0, result.RunInfo.ModelRows);
    }

    [Fact]
    public void Solve_BackendInfeasibleWithNonEmptyPools_BaseModel_ReportsUnknownNotInfeasible()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var stub = new StubBackend(new MipSolution(
            MipStatus.Infeasible,
            Values: null,
            ObjectiveValue: null,
            BestBound: null,
            Message: "backend-infeasible"));

        var result = new MipOracleSolver(stub).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.Equal(1, stub.Calls);
        Assert.Equal(SolverStatus.Unknown, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.False(result.Feasible);
        Assert.True(float.IsPositiveInfinity(result.Mlu));
        Assert.Null(result.PathIndices);
        Assert.Contains("Infeasible", result.Message);
        Assert.Contains("backend-infeasible", result.Message);
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
    }

    [Fact]
    public void Solve_BackendInfeasible_ConstrainedMode_MapsToInfeasible()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var stub = new StubBackend(new MipSolution(
            MipStatus.Infeasible,
            Values: null,
            ObjectiveValue: null,
            BestBound: 1d,
            Message: "constrained-infeasible"));

        var result = new MipOracleSolver(stub).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Constrained
        });

        Assert.Equal(1, stub.Calls);
        Assert.Equal(SolverStatus.Infeasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.False(result.Feasible);
        Assert.Null(result.PathIndices);
        Assert.True(float.IsPositiveInfinity(result.Mlu));
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
    }

    [Fact]
    public void Solve_ForwardsWarmStartHintAndSolveOptionsToBackend()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        int[] initial = instance.Candidates.Select(pool => pool.Length - 1).ToArray();
        var stub = new StubBackend(new MipSolution(MipStatus.Unknown, null, null, null, Message: "stub"));
        var options = new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 3,
            TimeLimit = TimeSpan.FromMilliseconds(1234),
            NodeBudget = 77,
            InitialAssignment = initial
        };

        var result = new MipOracleSolver(stub).Solve(instance, options);

        Assert.Equal(1, stub.Calls);
        Assert.Equal(SolverStatus.Unknown, result.Status);
        Assert.NotNull(stub.LastModel);
        Assert.NotNull(stub.LastOptions);

        var model = stub.LastModel;
        var hint = Assert.IsType<double[]>(model.SolutionHint);
        Assert.Equal(model.Variables.Count, hint.Length);
        for (int d = 0; d < model.DemandCount; d++)
            Assert.Equal(1d, hint[model.DemandOffsets[d] + initial[d]]);

        var mipOptions = stub.LastOptions;
        Assert.Equal(0d, mipOptions.RelativeGap);
        Assert.Equal(3, mipOptions.Threads);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), mipOptions.TimeLimit);
        Assert.Equal(77L, mipOptions.NodeLimit);

        Assert.NotNull(result.RunInfo);
        Assert.Equal("stub", result.RunInfo.Backend);
        Assert.Equal("stub-1", result.RunInfo.Version);
        Assert.Equal(3, result.RunInfo.Threads);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), result.RunInfo.TimeLimit);
        Assert.Equal(0d, result.RunInfo.RelativeGap);
        Assert.Equal(ModelTolerances.EpsAbs, result.RunInfo.EpsAbs);
        Assert.Equal(ModelTolerances.EpsRel, result.RunInfo.EpsRel);
        Assert.Equal(model.Variables.Count, result.RunInfo.ModelVariables);
        Assert.Equal(model.Rows.Count, result.RunInfo.ModelRows);
        Assert.Equal("Unknown", result.RunInfo.TerminationReason);
        Assert.True(result.RunInfo.WarmStartHintProvided);
    }

    [Fact]
    public void Solve_OptimalRun_RecordsNumericalMetadataAndModelDimensions()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        var timeLimit = TimeSpan.FromSeconds(5);
        var backend = new DelegateBackend(model =>
        {
            var (values, mlu) = FirstPathsSolution(instance, model);
            return new MipSolution(
                MipStatus.Optimal,
                values,
                ObjectiveValue: mlu,
                BestBound: mlu,
                Message: "optimal",
                TerminationReason: "OPTIMAL");
        });

        var result = new MipOracleSolver(backend).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 2,
            TimeLimit = timeLimit,
            NodeBudget = 123
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.NotNull(result.RunInfo);

        var run = result.RunInfo;
        Assert.Equal("delegate", run.Backend);
        Assert.Equal("1.2.3", run.Version);
        Assert.Equal(2, run.Threads);
        Assert.Equal(timeLimit, run.TimeLimit);
        Assert.Equal(0d, run.RelativeGap);
        Assert.Equal(ModelTolerances.EpsAbs, run.EpsAbs);
        Assert.Equal(ModelTolerances.EpsRel, run.EpsRel);
        Assert.Equal(backend.LastModel!.Variables.Count, run.ModelVariables);
        Assert.Equal(backend.LastModel.Rows.Count, run.ModelRows);
        Assert.Equal("OPTIMAL", run.TerminationReason);
        Assert.False(run.WarmStartHintProvided);
        Assert.NotNull(run.SolveWallTimeMs);
        Assert.True(run.SolveWallTimeMs >= 0d);
    }

    [Fact]
    public void Solve_OptimalStatusWithGapExceedingEps_ReportsFeasibleNotProven()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var backend = new DelegateBackend(model =>
        {
            var (values, mlu) = FirstPathsSolution(instance, model);
            return new MipSolution(
                MipStatus.Optimal,
                values,
                ObjectiveValue: mlu + 1d,
                BestBound: mlu,
                Message: "claims optimal",
                TerminationReason: "kOptimal");
        });

        var result = new MipOracleSolver(backend).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.Equal(SolverStatus.Feasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.NotNull(result.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, result.Mlu));
        Assert.Contains("not accepted as proven", result.Message);
        Assert.NotNull(result.RunInfo);
        Assert.Equal("kOptimal:not_proven", result.RunInfo.TerminationReason);
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
    }

    [Fact]
    public void Solve_PositiveRelativeGap_DoesNotClaimProvenOptimal()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var backend = new DelegateBackend(model =>
        {
            var (values, mlu) = FirstPathsSolution(instance, model);
            return new MipSolution(
                MipStatus.Optimal,
                values,
                ObjectiveValue: mlu,
                BestBound: mlu,
                Message: "optimal within gap",
                TerminationReason: "OPTIMAL");
        });

        var result = new MipOracleSolver(backend, relativeGap: 0.01).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.Equal(SolverStatus.Feasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.NotNull(result.RunInfo);
        Assert.Equal(0.01d, result.RunInfo.RelativeGap);
        Assert.Equal("OPTIMAL:not_proven", result.RunInfo.TerminationReason);
        Assert.NotNull(result.LowerBound);
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
    }

    [Fact]
    public void Solve_InvalidNumericalOptions_ThrowsBeforeBackendCall()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var stub = new StubBackend(new MipSolution(MipStatus.Unknown, null, null, null));
        var solver = new MipOracleSolver(stub);

        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 0
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            TimeLimit = TimeSpan.Zero
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            NodeBudget = 0
        }));
        Assert.Equal(0, stub.Calls);
    }

    private static (double[] Values, float Mlu) FirstPathsSolution(McfInstance instance, MipModel model)
    {
        int demandCount = instance.Demands.Count;
        var values = new double[model.Variables.Count];
        var assignment = new int[demandCount];
        for (int d = 0; d < demandCount; d++)
        {
            assignment[d] = 0;
            values[model.DemandOffsets[d]] = 1d;
        }

        var utilization = new float[instance.Graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(instance.Graph, instance.Candidates, assignment, utilization);
        values[model.ZVariableIndex] = mlu;
        return (values, mlu);
    }

    private sealed class DelegateBackend : IMipBackend
    {
        private readonly Func<MipModel, MipSolution> _factory;

        public DelegateBackend(Func<MipModel, MipSolution> factory) => _factory = factory;

        public string Name => "delegate";

        public string Version => "1.2.3";

        public MipModel? LastModel { get; private set; }

        public MipSolution Solve(MipModel model, MipSolveOptions options)
        {
            MipNumericalPolicy.Validate(options);
            LastModel = model;
            return _factory(model);
        }
    }

    [Fact]
    public void Solve_FeasibleWithBestBound_MapsTimeLimitIncumbentAndLowerBound()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        var timeLimit = TimeSpan.FromMilliseconds(50);
        var backend = new DelegateBackend(model =>
        {
            var (values, mlu) = FirstPathsSolution(instance, model);
            return new MipSolution(
                MipStatus.Feasible,
                values,
                ObjectiveValue: mlu,
                BestBound: mlu * 0.5d,
                NodeCount: 7,
                TimeToFirstIncumbentMs: 12.5d,
                Message: "time limit",
                TerminationReason: "kTimeLimit");
        });

        var result = new MipOracleSolver(backend).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            TimeLimit = timeLimit,
            MaxDegreeOfParallelism = 1
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Feasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.NotNull(result.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, result.Mlu * 0.5d));
        Assert.NotNull(result.MluModel);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.MluModel.Value, result.Mlu));
        Assert.NotNull(result.Stats);
        Assert.Equal(7, result.Stats.ExploredNodes);
        Assert.True(result.Stats.BudgetExhausted);
        Assert.Equal(12.5d, result.Stats.TimeToFirstIncumbentMs);
        Assert.NotNull(result.RunInfo);
        Assert.Equal(timeLimit, result.RunInfo.TimeLimit);
        Assert.Equal(1, result.RunInfo.Threads);
        Assert.Equal(0d, result.RunInfo.RelativeGap);
        Assert.Equal("kTimeLimit", result.RunInfo.TerminationReason);
        Assert.False(result.RunInfo.WarmStartHintProvided);
        Assert.Contains("time limit", result.Message);
    }

    private sealed class StubBackend : IMipBackend
    {
        private readonly MipSolution _solution;

        public StubBackend(MipSolution solution) => _solution = solution;

        public string Name => "stub";

        public string Version => "stub-1";

        public int Calls { get; private set; }

        public MipModel? LastModel { get; private set; }

        public MipSolveOptions? LastOptions { get; private set; }

        public MipSolution Solve(MipModel model, MipSolveOptions options)
        {
            Calls++;
            LastModel = model;
            LastOptions = options;
            return _solution;
        }
    }
}
