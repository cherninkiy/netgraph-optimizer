using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class SolverContractTests
{
    private static NetworkGraph SampleGraph()
        => new(new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(1, 2, 100f, 1f, 1f)
        });

    [Fact]
    public void McfInstance_ValidatesArgumentsAndCounts()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 2, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 1);

        Assert.Throws<ArgumentNullException>(() => new McfInstance(null!, demands, candidates));
        Assert.Throws<ArgumentNullException>(() => new McfInstance(graph, null!, candidates));
        Assert.Throws<ArgumentNullException>(() => new McfInstance(graph, demands, null!));
        Assert.Throws<ArgumentException>(() =>
            new McfInstance(graph, demands, Array.Empty<PathCandidate[]>()));

        var instance = new McfInstance(graph, demands, candidates);
        Assert.Same(graph, instance.Graph);
        Assert.Same(demands, instance.Demands);
        Assert.Same(candidates, instance.Candidates);

        var empty = new McfInstance(graph, Array.Empty<TrafficDemand>(), Array.Empty<PathCandidate[]>());
        Assert.Empty(empty.Demands);
        Assert.Empty(empty.Candidates);
    }

    [Fact]
    public void McfSolverOptions_StoresConfiguredValues()
    {
        var assignment = new[] { 0 };
        var options = new McfSolverOptions
        {
            BeamWidth = 8,
            NodeBudget = 1000,
            MaxDegreeOfParallelism = 1,
            InitialUpperBound = 0.5f,
            InitialAssignment = assignment,
            TimeLimit = TimeSpan.FromSeconds(5),
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        };

        Assert.Equal(8, options.BeamWidth);
        Assert.Equal(1000, options.NodeBudget);
        Assert.Equal(1, options.MaxDegreeOfParallelism);
        Assert.Equal(0.5f, options.InitialUpperBound);
        Assert.Same(assignment, options.InitialAssignment);
        Assert.Equal(TimeSpan.FromSeconds(5), options.TimeLimit);
        Assert.Equal(BranchAndBoundMode.Unconstrained, options.BranchAndBoundMode);
    }

    [Fact]
    public void SolutionValidator_McfInstanceOverload_DelegatesToCurrentValidator()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 2, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 1);
        var instance = new McfInstance(graph, demands, candidates);
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var valid = SolutionValidator.Validate(instance, result);
        Assert.True(valid.IsValid, valid.ToString());

        var invalid = SolutionValidator.Validate(instance, result with { Mlu = result.Mlu + 1f });
        Assert.False(invalid.IsValid);

        Assert.Throws<ArgumentNullException>(() => SolutionValidator.Validate((McfInstance)null!, result));
        Assert.Throws<ArgumentNullException>(() => SolutionValidator.Validate(instance, null!));
    }

    [Fact]
    public void Solvers_ImplementIMcfSolver_AndExposeNames()
    {
        IMcfSolver beam = new SequentialBeamSolver();
        IMcfSolver bnb = new ParallelBranchAndBoundSolver();

        Assert.Equal("beam", beam.Name);
        Assert.Equal("bnb", bnb.Name);
        Assert.Throws<ArgumentNullException>(() => beam.Solve(null!));
        Assert.Throws<ArgumentNullException>(() => bnb.Solve(null!));
    }

    [Fact]
    public void Beam_IMcfSolver_MatchesLegacyOverload()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 2, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 2);
        var instance = new McfInstance(graph, demands, candidates);
        IMcfSolver solver = new SequentialBeamSolver();

        var viaInterface = solver.Solve(instance, new McfSolverOptions { BeamWidth = 4 });
        var legacy = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        Assert.Equal(legacy.PathIndices!, viaInterface.PathIndices!);
        Assert.Equal(legacy.Mlu, viaInterface.Mlu, 3);
        Assert.Equal(legacy.Feasible, viaInterface.Feasible);
        Assert.Equal(legacy.Status, viaInterface.Status);
        var report = SolutionValidator.Validate(instance, viaInterface);
        Assert.True(report.IsValid, report.ToString());
    }

    [Fact]
    public void BranchAndBound_IMcfSolver_UsesOptionsAndProvesOptimum()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 2, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 2);
        var instance = new McfInstance(graph, demands, candidates);
        var beam = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);
        IMcfSolver solver = new ParallelBranchAndBoundSolver();

        var result = solver.Solve(instance, new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 10_000_000,
            InitialUpperBound = beam.Mlu,
            InitialAssignment = beam.PathIndices,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });

        Assert.NotNull(result.PathIndices);
        Assert.True(result.ProvenOptimal);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.NotNull(result.LowerBound);
        Assert.Equal(result.Mlu, result.LowerBound!.Value, 3);
        Assert.NotNull(result.Stats);
        Assert.Equal(BranchAndBoundMode.Unconstrained, result.Stats!.Mode);
        Assert.False(result.Stats!.BudgetExhausted);

        var report = SolutionValidator.Validate(instance, result);
        Assert.True(report.IsValid, report.ToString());
    }
}
