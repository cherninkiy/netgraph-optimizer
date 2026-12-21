using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class SolutionValidatorTests
{
    private static NetworkGraph SampleGraph()
    {
        var links = new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(1, 3, 100f, 1f, 1f),
            new(0, 2, 100f, 2f, 2f),
            new(2, 3, 100f, 1f, 1f),
            new(0, 3, 100f, 10f, 10f)
        };
        return new NetworkGraph(links);
    }

    private static (NetworkGraph Graph, TrafficDemand[] Demands, PathCandidate[][] Candidates) Sample()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 3, 40f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 3);
        return (graph, demands, candidates);
    }

    [Fact]
    public void BeamResult_IsValid()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var report = SolutionValidator.Validate(graph, demands, candidates, result);

        Assert.True(report.IsValid, report.ToString());
    }

    [Fact]
    public void EmptyPool_InfeasibleResult_IsValid()
    {
        var graph = SampleGraph();
        var demands = new[] { new TrafficDemand(0, 3, 40f, 100f) };
        var candidates = new[] { Array.Empty<PathCandidate>() };
        var result = new SolverResult(float.PositiveInfinity, null, null, Feasible: false)
        {
            Status = SolverStatus.Infeasible
        };

        var report = SolutionValidator.Validate(graph, demands, candidates, result);

        Assert.True(report.IsValid, report.ToString());
    }

    [Fact]
    public void Overload_FeasibleFalseWithAssignment_IsValid()
    {
        var graph = new NetworkGraph(new List<Link> { new(0, 1, 100f, 1f, 1f) });
        var demands = new[] { new TrafficDemand(0, 1, 200f, 10f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 1);
        var util = new float[graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(graph, candidates, new[] { 0 }, util);

        Assert.Equal(2f, mlu, 3);
        var result = new SolverResult(mlu, new[] { 0 }, util, Feasible: false);

        var report = SolutionValidator.Validate(graph, demands, candidates, result);

        Assert.True(report.IsValid, report.ToString());
    }

    [Fact]
    public void EmptyDemands_IsValid()
    {
        var graph = SampleGraph();
        var result = new SolverResult(0f, Array.Empty<int>(), null, Feasible: true);

        var report = SolutionValidator.Validate(
            graph, Array.Empty<TrafficDemand>(), Array.Empty<PathCandidate[]>(), result);

        Assert.True(report.IsValid, report.ToString());
    }

    [Fact]
    public void FeasibleTrueWithoutAssignment_IsInvalid()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SolverResult(0.5f, null, null, Feasible: true);

        var report = SolutionValidator.Validate(graph, demands, candidates, result);

        Assert.False(report.IsValid);
        Assert.True(report.Issues.Any(i => i.Code == "FeasibleWithoutAssignment"), report.ToString());
    }

    [Fact]
    public void MissingAssignment_WithFiniteMlu_IsInvalid()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SolverResult(0.5f, null, null, Feasible: false);

        var report = SolutionValidator.Validate(graph, demands, candidates, result);

        Assert.False(report.IsValid);
        Assert.True(report.Issues.Any(i => i.Code == "MissingAssignment"), report.ToString());
    }

    [Fact]
    public void PathIndexOutOfRange_IsInvalid()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);
        var tampered = result with { PathIndices = new[] { 99 } };

        var report = SolutionValidator.Validate(graph, demands, candidates, tampered);

        Assert.False(report.IsValid);
        Assert.True(report.Issues.Any(i => i.Code == "PathIndexOutOfRange"), report.ToString());
    }

    [Fact]
    public void MluMismatchAndFeasibleMismatch_AreDetected()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var mluReport = SolutionValidator.Validate(
            graph, demands, candidates, result with { Mlu = result.Mlu + 0.1f });
        Assert.False(mluReport.IsValid);
        Assert.True(mluReport.Issues.Any(i => i.Code == "MluMismatch"), mluReport.ToString());

        var feasibleReport = SolutionValidator.Validate(
            graph, demands, candidates, result with { Feasible = !result.Feasible });
        Assert.False(feasibleReport.IsValid);
        Assert.True(feasibleReport.Issues.Any(i => i.Code == "FeasibleMismatch"), feasibleReport.ToString());
    }

    [Fact]
    public void UtilizationMismatch_IsDetected()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);
        var badUtil = (float[])result.Utilization!.Clone();
        badUtil[0] += 1f;

        var report = SolutionValidator.Validate(
            graph, demands, candidates, result with { Utilization = badUtil });

        Assert.False(report.IsValid);
        Assert.True(report.Issues.Any(i => i.Code == "UtilizationMismatch"), report.ToString());
    }

    [Fact]
    public void DuplicateCandidateAndTamperedCandidate_AreDetected()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);

        var duplicatePool = new[] { new[] { candidates[0][0], candidates[0][0] } };
        var duplicateReport = SolutionValidator.Validate(graph, demands, duplicatePool, result);
        Assert.False(duplicateReport.IsValid);
        Assert.True(duplicateReport.Issues.Any(i => i.Code == "DuplicatePath"), duplicateReport.ToString());

        var tamperedCandidate = candidates[0][0] with { Latency = candidates[0][0].Latency + 5f };
        var tamperedPool = new[] { new[] { tamperedCandidate } };
        var tamperedResult = new SolverResult(result.Mlu, result.PathIndices, result.Utilization, result.Feasible);
        var tamperedReport = SolutionValidator.Validate(graph, demands, tamperedPool, tamperedResult);
        Assert.False(tamperedReport.IsValid);
        Assert.True(tamperedReport.Issues.Any(i => i.Code == "CandidateLatencyMismatch"), tamperedReport.ToString());
    }

    [Fact]
    public void MluEvaluator_IgnoresLoadsCache_AndRecomputesFromGraph()
    {
        var (graph, demands, candidates) = Sample();
        var result = new SequentialBeamSolver().Solve(graph, candidates, beamWidth: 4);
        var original = candidates[0][0];
        var tamperedCandidate = original with { Loads = original.Loads.Select(_ => 999f).ToArray() };
        var tamperedPool = new[] { new[] { tamperedCandidate } };

        var util = new float[graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(graph, tamperedPool, new[] { 0 }, util);

        Assert.Equal(0.4f, mlu, 3); // 40 / 100, а не 999
        Assert.All(util, u => Assert.True(u <= 0.4f + 1e-5f));

        var report = SolutionValidator.Validate(
            graph, demands, tamperedPool,
            new SolverResult(result.Mlu, result.PathIndices, result.Utilization, result.Feasible));
        Assert.False(report.IsValid);
        Assert.True(report.Issues.Any(i => i.Code == "LoadsMismatch"), report.ToString());
    }
}

