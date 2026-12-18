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
}
