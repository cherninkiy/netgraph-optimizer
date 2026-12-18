using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class SolverTests
{
    private static NetworkGraph SampleGraph()
    {
        var links = new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(0, 2, 100f, 2f, 2f),
            new(1, 3, 100f, 1f, 1f),
            new(2, 3, 100f, 1f, 1f),
            new(1, 0, 100f, 1f, 1f),
            new(2, 0, 100f, 2f, 2f),
            new(3, 1, 100f, 1f, 1f),
            new(3, 2, 100f, 1f, 1f),
        };
        return new NetworkGraph(links);
    }

    private static (NetworkGraph Graph, PathCandidate[][] Candidates) SmallInstance()
    {
        var graph = SampleGraph();
        var demands = new[]
        {
            new TrafficDemand(0, 3, 40f, 100f),
            new TrafficDemand(0, 3, 30f, 100f),
            new TrafficDemand(1, 2, 20f, 100f),
        };
        var candidates = CandidateBuilder.Build(graph, demands, k: 3);
        return (graph, candidates);
    }

    [Fact]
    public void Beam_FindsFeasibleSolution()
    {
        var (graph, candidates) = SmallInstance();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        Assert.True(result.Feasible);
        Assert.True(result.Mlu <= 1f);
        Assert.Equal(candidates.Length, result.PathIndices!.Length);
    }

    [Fact]
    public void MluEvaluator_MatchesSolverResult()
    {
        var (graph, candidates) = SmallInstance();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var util = new float[graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(graph, candidates, result.PathIndices!, util);

        Assert.Equal(result.Mlu, mlu, 3);
        Assert.Equal(result.Utilization!, util);
    }

    private static void BruteForce(PathCandidate[][] candidates, int idx, int[] assign, List<int[]> all)
    {
        if (idx == candidates.Length) { all.Add((int[])assign.Clone()); return; }
        for (int ci = 0; ci < candidates[idx].Length; ci++)
        {
            assign[idx] = ci;
            BruteForce(candidates, idx + 1, assign, all);
        }
    }

    [Fact]
    public void BranchAndBound_MatchesExhaustiveSearch()
    {
        var (graph, candidates) = SmallInstance();

        // полный перебор — эталон
        var all = new List<int[]>();
        BruteForce(candidates, 0, new int[candidates.Length], all);
        var util = new float[graph.LinksCount];
        float expected = all.Min(a => MluEvaluator.Evaluate(graph, candidates, a, util));

        var bnb = new ParallelBranchAndBoundSolver().Solve(graph, candidates, maxDegreeOfParallelism: 2);

        Assert.True(bnb.Feasible);
        Assert.Equal(expected, bnb.Mlu, 3);
    }

    [Fact]
    public void InfeasibleDemand_ReturnsNotFeasible()
    {
        var graph = SampleGraph();
        var candidates = new PathCandidate[][] { Array.Empty<PathCandidate>() };

        var beam = new SequentialBeamSolver().Solve(graph, candidates, 4);
        var bnb = new ParallelBranchAndBoundSolver().Solve(graph, candidates);

        Assert.False(beam.Feasible);
        Assert.False(bnb.Feasible);
    }

    [Fact]
    public void GeneratedInstance_IsSolvableAndFeasible()
    {
        var graph = GraphGenerator.CreateRandom(60, 150, new Random(42));
        var demands = new TrafficGenerator().Generate(graph, 15, new Random(42))
            .Select(d => d with { RequiredBandwidth = Math.Min(d.RequiredBandwidth, 10f) })
            .ToArray();
        var candidates = CandidateBuilder.Build(graph, demands, k: 5);

        var bnb = new ParallelBranchAndBoundSolver().Solve(graph, candidates);

        Assert.True(bnb.Feasible, "лёгкий трафик обязан размещаться без перегрузок");
        Assert.True(bnb.Mlu > 0f);
    }

    [Fact]
    public void BranchAndBound_ReturnsAssignmentInOriginalDemandOrder()
    {
        var graph = SampleGraph();
        var demands = new[]
        {
            new TrafficDemand(1, 2, 20f, 100f),
            new TrafficDemand(0, 3, 40f, 100f)
        };
        var candidates = CandidateBuilder.Build(graph, demands, k: 3);

        var result = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates, maxDegreeOfParallelism: 1, mode: BranchAndBoundMode.Unconstrained);

        Assert.NotNull(result.PathIndices);
        var report = SolutionValidator.Validate(graph, demands, candidates, result);
        Assert.True(report.IsValid, report.ToString());

        var util = new float[graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(graph, candidates, result.PathIndices!, util);
        Assert.Equal(mlu, result.Mlu, 3);
    }

    [Fact]
    public void BranchAndBound_WithInitialUpperBound_ReturnsAssignmentAndProof()
    {
        var (graph, candidates) = SmallInstance();
        var beam = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var bnb = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates,
            maxDegreeOfParallelism: 1,
            initialUpperBound: beam.Mlu,
            nodeBudget: 10_000_000,
            initialAssignment: beam.PathIndices,
            mode: BranchAndBoundMode.Constrained);

        Assert.NotNull(bnb.PathIndices);
        Assert.NotNull(bnb.Utilization);
        Assert.Equal(beam.PathIndices!.Length, bnb.PathIndices!.Length);
        Assert.True(bnb.ProvenOptimal);
        Assert.Equal(SolverStatus.Optimal, bnb.Status);
        Assert.NotNull(bnb.LowerBound);
        Assert.Equal(bnb.Mlu, bnb.LowerBound!.Value, 3);
    }

    [Fact]
    public void BranchAndBound_ReportsBudgetExhaustion()
    {
        var (graph, candidates) = SmallInstance();

        var exhausted = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates,
            maxDegreeOfParallelism: 1,
            nodeBudget: 1,
            mode: BranchAndBoundMode.Constrained);

        Assert.NotNull(exhausted.Stats);
        Assert.True(exhausted.Stats!.BudgetExhausted);
        Assert.False(exhausted.ProvenOptimal);
        Assert.False(exhausted.Feasible && exhausted.PathIndices is null);

        var complete = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates,
            maxDegreeOfParallelism: 1,
            nodeBudget: 10_000_000,
            mode: BranchAndBoundMode.Constrained);

        Assert.NotNull(complete.Stats);
        Assert.False(complete.Stats!.BudgetExhausted);
        Assert.True(complete.ProvenOptimal);
        Assert.Equal(SolverStatus.Optimal, complete.Status);
        Assert.NotNull(complete.LowerBound);
        Assert.Equal(complete.Mlu, complete.LowerBound!.Value, 3);
    }

    [Fact]
    public void Beam_IsDeterministic_OnTies()
    {
        var graph = new NetworkGraph(new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(1, 3, 100f, 1f, 1f),
            new(0, 2, 100f, 1f, 1f),
            new(2, 3, 100f, 1f, 1f)
        });
        var demands = new[] { new TrafficDemand(0, 3, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 2);

        var first = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 1);
        var second = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 1);

        Assert.Equal(first.PathIndices!, second.PathIndices!);
        Assert.Equal(first.Mlu, second.Mlu, 3);
        Assert.Equal(new[] { 0 }, first.PathIndices); // tie-break: лексикографически меньший Assignment
    }

    [Fact]
    public void EmptyDemands_AllSolversReturnConsistentResult()
    {
        var graph = SampleGraph();
        var demands = Array.Empty<TrafficDemand>();
        var candidates = Array.Empty<PathCandidate[]>();

        var beam = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);
        var bnb = new ParallelBranchAndBoundSolver().Solve(graph, candidates);

        foreach (var result in new[] { beam, bnb })
        {
            Assert.True(result.Feasible);
            Assert.Equal(0f, result.Mlu, 3);
            Assert.NotNull(result.PathIndices);
            Assert.Empty(result.PathIndices!);
            Assert.Equal(SolverStatus.Optimal, result.Status);
            Assert.True(result.ProvenOptimal);
            Assert.Equal(0d, result.LowerBound);

            var report = SolutionValidator.Validate(graph, demands, candidates, result);
            Assert.True(report.IsValid, report.ToString());
        }
    }

    [Fact]
    public void BranchAndBound_UnconstrainedAllowsOverload_ConstrainedReportsInfeasible()
    {
        var graph = new NetworkGraph(new List<Link> { new(0, 1, 100f, 1f, 1f) });
        var demands = new[] { new TrafficDemand(0, 1, 200f, 10f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 1);

        var unconstrained = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates, maxDegreeOfParallelism: 1, mode: BranchAndBoundMode.Unconstrained);

        Assert.NotNull(unconstrained.PathIndices);
        Assert.False(unconstrained.Feasible);
        Assert.Equal(2f, unconstrained.Mlu, 3);
        Assert.Equal(SolverStatus.Optimal, unconstrained.Status);
        Assert.True(unconstrained.ProvenOptimal);
        Assert.Equal(2d, unconstrained.LowerBound!.Value, 3);
        Assert.True(SolutionValidator.Validate(graph, demands, candidates, unconstrained).IsValid);

        var constrained = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates, maxDegreeOfParallelism: 1, mode: BranchAndBoundMode.Constrained);

        Assert.Null(constrained.PathIndices);
        Assert.Null(constrained.Utilization);
        Assert.False(constrained.Feasible);
        Assert.True(float.IsPositiveInfinity(constrained.Mlu));
        Assert.Equal(SolverStatus.Infeasible, constrained.Status);
        Assert.False(constrained.ProvenOptimal);
        Assert.True(SolutionValidator.Validate(graph, demands, candidates, constrained).IsValid);

        // Incumbent с MLU > 1 недопустим в Constrained-режиме и должен игнорироваться.
        var constrainedWithBadIncumbent = new ParallelBranchAndBoundSolver().Solve(
            graph, candidates,
            maxDegreeOfParallelism: 1,
            initialUpperBound: unconstrained.Mlu,
            initialAssignment: unconstrained.PathIndices,
            mode: BranchAndBoundMode.Constrained);

        Assert.Equal(SolverStatus.Infeasible, constrainedWithBadIncumbent.Status);
        Assert.Null(constrainedWithBadIncumbent.PathIndices);
        Assert.True(SolutionValidator.Validate(
            graph, demands, candidates, constrainedWithBadIncumbent).IsValid);
    }
}


