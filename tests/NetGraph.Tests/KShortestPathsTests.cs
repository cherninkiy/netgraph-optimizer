using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class KShortestPathsTests
{
    private static NetworkGraph SampleGraph()
    {
        var links = new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),  // 0-1-3 : 2
            new(1, 3, 100f, 1f, 1f),
            new(0, 2, 100f, 2f, 2f),  // 0-2-3 : 3
            new(2, 3, 100f, 1f, 1f),
            new(0, 3, 100f, 10f, 10f) // прямой : 10
        };
        return new NetworkGraph(links);
    }

    private static NetworkGraph CostLatencyGraph()
    {
        var links = new List<Link>
        {
            new(0, 1, 100f, 1f, 10f),   // 0-1-3: latency 2, cost 20
            new(1, 3, 100f, 1f, 10f),
            new(0, 2, 100f, 5f, 1f),    // 0-2-3: latency 10, cost 2
            new(2, 3, 100f, 5f, 1f),
            new(0, 3, 100f, 20f, 30f)   // прямой: latency 20, cost 30
        };
        return new NetworkGraph(links);
    }

    [Fact]
    public void FindsPathsSortedByCost()
    {
        var finder = new KShortestPathsFinder();
        var paths = finder.FindKPaths(SampleGraph(), 0, 3, k: 3, maxLatency: float.MaxValue);

        Assert.Equal(3, paths.Count);
        Assert.Equal(2f, paths[0].Cost, 3);
        Assert.Equal(3f, paths[1].Cost, 3);
        Assert.Equal(10f, paths[2].Cost, 3);
        Assert.Equal(2f, paths[0].Latency, 3);
        Assert.Equal(3f, paths[1].Latency, 3);
        Assert.Equal(10f, paths[2].Latency, 3);
        Assert.Equal(new[] { 0, 1, 3 }, paths[0].Nodes);
    }

    [Fact]
    public void CostOrderAndLatencyFilter_AreSeparateMetrics()
    {
        var finder = new KShortestPathsFinder();
        var paths = finder.FindKPaths(CostLatencyGraph(), 0, 3, k: 3, maxLatency: 15f);

        // Порядок по Cost: 0-2-3 (cost 2, latency 10), затем 0-1-3 (cost 20, latency 2);
        // прямой путь 0-3 (cost 30, latency 20) отсечён по maxLatency.
        Assert.Equal(2, paths.Count);
        Assert.Equal(new[] { 0, 2, 3 }, paths[0].Nodes);
        Assert.Equal(2f, paths[0].Cost, 3);
        Assert.Equal(10f, paths[0].Latency, 3);
        Assert.Equal(new[] { 0, 1, 3 }, paths[1].Nodes);
        Assert.Equal(20f, paths[1].Cost, 3);
        Assert.Equal(2f, paths[1].Latency, 3);
    }

    [Fact]
    public void CandidateBuilder_RecomputesLatencyFromLinks_NotCost()
    {
        var graph = CostLatencyGraph();
        var demands = new[] { new TrafficDemand(0, 3, 50f, 15f) };

        var candidates = CandidateBuilder.Build(graph, demands, k: 3);

        Assert.Single(candidates);
        Assert.Equal(2, candidates[0].Length);

        var first = candidates[0][0];
        Assert.Equal(new[] { 0, 2, 3 }, first.Nodes);
        Assert.Equal(50f / 100f, first.Loads[0], 3);
        Assert.Equal(10f, first.Latency, 3); // сумма Link.Latency, а не Cost

        var second = candidates[0][1];
        Assert.Equal(new[] { 0, 1, 3 }, second.Nodes);
        Assert.Equal(2f, second.Latency, 3); // сумма Link.Latency, а не Cost

        Assert.All(candidates[0], c => Assert.True(c.Latency <= demands[0].MaxLatency + 1e-5f));
        Assert.All(candidates[0], c => Assert.Equal(demands[0].RequiredBandwidth, c.RequiredBandwidth));
    }

    [Fact]
    public void LatencyCutoff_DiscardsSlowPaths()
    {
        var finder = new KShortestPathsFinder();
        var paths = finder.FindKPaths(SampleGraph(), 0, 3, k: 5, maxLatency: 5f);

        Assert.Equal(2, paths.Count);
        Assert.All(paths, p => Assert.True(p.Latency <= 5f));
    }

    [Fact]
    public void PathsAreSimple_NoRepeatedNodes()
    {
        var graph = GraphGenerator.CreateRandom(100, 200, new Random(7));
        var finder = new KShortestPathsFinder();

        foreach (var p in finder.FindKPaths(graph, 0, 99, k: 5, maxLatency: float.MaxValue))
            Assert.Equal(p.Nodes.Length, p.Nodes.Distinct().Count());
    }

    [Fact]
    public void EqualCostPaths_RepeatedRuns_AreDeterministic()
    {
        // Два симметричных пути одинаковой стоимости: tie-breaking не должен
        // зависеть от случайности в пределах одного runtime (см. docs/model.md).
        var links = new List<Link>
        {
            new(0, 1, 100f, 1f, 5f),
            new(1, 3, 100f, 1f, 5f),
            new(0, 2, 100f, 1f, 5f),
            new(2, 3, 100f, 1f, 5f)
        };
        var graph = new NetworkGraph(links);
        var finder = new KShortestPathsFinder();

        var first = finder.FindKPaths(graph, 0, 3, k: 2, maxLatency: float.MaxValue);
        var second = finder.FindKPaths(graph, 0, 3, k: 2, maxLatency: float.MaxValue);

        Assert.Equal(2, first.Count);
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Nodes, second[i].Nodes);
            Assert.Equal(first[i].Edges, second[i].Edges);
            Assert.Equal(first[i].Cost, second[i].Cost, 3);
            Assert.Equal(first[i].Latency, second[i].Latency, 3);
        }
    }
}
