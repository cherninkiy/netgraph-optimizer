using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class InstanceCatalogTests
{
    [Fact]
    public void All_HasUniqueIds_AndRequiredScenarios()
    {
        var all = InstanceCatalog.All;
        Assert.NotEmpty(all);
        Assert.Equal(all.Count, all.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (var id in new[]
        {
            "tiny-1", "tiny-4", "small-1", "control", "k8",
            "competition", "overload", "scaling-10", "scaling-50", "scaling-100"
        })
        {
            Assert.NotNull(InstanceCatalog.Find(id));
            Assert.Equal(id, InstanceCatalog.Get(id).Id);
        }

        Assert.Throws<KeyNotFoundException>(() => InstanceCatalog.Get("no-such-scenario"));
    }

    [Fact]
    public void TinyScenarios_HaveNonEmptyPoolsWithinExhaustiveLimit()
    {
        var tiny = InstanceCatalog.All.Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(tiny);

        foreach (var scenario in tiny)
        {
            var instance = scenario.Instance;
            Assert.Equal(scenario.Flows, instance.Demands.Count);
            Assert.Equal(instance.Demands.Count, instance.Candidates.Length);
            Assert.InRange(instance.Demands.Count, 2, 5);
            Assert.InRange(instance.Graph.NodeCount, 4, 8);
            Assert.InRange(scenario.K, 2, 4);

            long product = 1;
            foreach (var pool in instance.Candidates)
            {
                Assert.NotEmpty(pool);
                Assert.True(pool.Length <= scenario.K);
                product *= pool.Length;
            }

            Assert.True(product <= 100_000, $"{scenario.Id}: произведение пулов {product}");
        }
    }

    [Fact]
    public void Control_MatchesBenchmarkSetup_AndCachesInstance()
    {
        var scenario = InstanceCatalog.Get("control");
        Assert.Equal(5, scenario.K);
        Assert.Equal(50, scenario.Nodes);
        Assert.Equal(120, scenario.ExtraEdges);
        Assert.Equal(60, scenario.Flows);
        Assert.Equal(42, scenario.GraphSeed);
        Assert.Equal(42, scenario.TrafficSeed);

        var instance = scenario.Instance;
        Assert.Same(instance, scenario.Instance);

        var expectedGraph = GraphGenerator.CreateRandom(50, 120, new Random(42));
        var expectedDemands = new TrafficGenerator().Generate(expectedGraph, 60, new Random(42));
        var expectedCandidates = CandidateBuilder.Build(expectedGraph, expectedDemands, k: 5);

        Assert.Equal(expectedGraph.NodeCount, instance.Graph.NodeCount);
        Assert.Equal(expectedGraph.LinksCount, instance.Graph.LinksCount);
        Assert.Equal(expectedDemands, instance.Demands);
        Assert.Equal(expectedCandidates.Length, instance.Candidates.Length);
        for (int i = 0; i < expectedCandidates.Length; i++)
            Assert.Equal(expectedCandidates[i].Length, instance.Candidates[i].Length);
    }

    [Fact]
    public void K8_SharesControlGraphAndTraffic()
    {
        var control = InstanceCatalog.Get("control").Instance;
        var k8 = InstanceCatalog.Get("k8").Instance;

        Assert.Equal(8, InstanceCatalog.Get("k8").K);
        Assert.Equal(control.Graph.NodeCount, k8.Graph.NodeCount);
        Assert.Equal(control.Graph.LinksCount, k8.Graph.LinksCount);
        Assert.Equal(control.Demands, k8.Demands);
        Assert.Equal(control.Candidates.Length, k8.Candidates.Length);
        for (int i = 0; i < control.Candidates.Length; i++)
            Assert.True(k8.Candidates[i].Length >= control.Candidates[i].Length);
    }

    [Fact]
    public void Overload_TriplesBandwidthAndKeepsMaxLatency()
    {
        var control = InstanceCatalog.Get("control").Instance;
        var overload = InstanceCatalog.Get("overload").Instance;

        Assert.Equal(control.Demands.Count, overload.Demands.Count);
        for (int i = 0; i < control.Demands.Count; i++)
        {
            var c = control.Demands[i];
            var o = overload.Demands[i];
            Assert.Equal(c.From, o.From);
            Assert.Equal(c.To, o.To);
            Assert.Equal(c.MaxLatency, o.MaxLatency, 3);
            Assert.True(ModelTolerances.ApproximatelyEqual(o.RequiredBandwidth, c.RequiredBandwidth * 3f));
        }
    }

    [Fact]
    public void Competition_HasFixedTopologyAndDemands()
    {
        var scenario = InstanceCatalog.Get("competition");
        var instance = scenario.Instance;

        Assert.Equal(3, scenario.K);
        Assert.Equal(6, instance.Graph.NodeCount);
        Assert.Equal(12, instance.Graph.LinksCount);
        Assert.Equal(4, instance.Demands.Count);
        Assert.Equal(new[]
        {
            new TrafficDemand(0, 4, 60f, 1000f),
            new TrafficDemand(1, 4, 60f, 1000f),
            new TrafficDemand(0, 3, 60f, 1000f),
            new TrafficDemand(2, 4, 60f, 1000f)
        }, instance.Demands);
        Assert.All(instance.Candidates, pool => Assert.NotEmpty(pool));
    }

    [Fact]
    public void ScalingScenarios_AreOrderedByNodeCount()
    {
        var scaling = InstanceCatalog.All
            .Where(s => s.Id.StartsWith("scaling-", StringComparison.Ordinal))
            .ToArray();

        Assert.True(scaling.Length >= 4);
        for (int i = 1; i < scaling.Length; i++)
            Assert.True(scaling[i].Nodes > scaling[i - 1].Nodes,
                $"{scaling[i].Id} должен быть больше {scaling[i - 1].Id}");
    }
}
