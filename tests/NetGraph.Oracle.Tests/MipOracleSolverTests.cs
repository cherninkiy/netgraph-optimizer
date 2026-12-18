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
    }

    private sealed class StubBackend : IMipBackend
    {
        private readonly MipSolution _solution;

        public StubBackend(MipSolution solution) => _solution = solution;

        public string Name => "stub";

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
