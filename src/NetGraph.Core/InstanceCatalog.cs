namespace NetGraph.Core;

/// <summary>
/// Фиксированный сценарий сравнения: метаданные, K и лениво построенный McfInstance.
/// Параметры генерации и seed'ы не меняются после просмотра результатов.
/// </summary>
public sealed class InstanceScenario
{
    private readonly Lazy<McfInstance> _instance;

    public string Id { get; }

    public string Description { get; }

    public int K { get; }

    public int? Nodes { get; }

    public int? ExtraEdges { get; }

    public int? Flows { get; }

    public int? GraphSeed { get; }

    public int? TrafficSeed { get; }

    public McfInstance Instance => _instance.Value;

    public InstanceScenario(
        string id,
        string description,
        int k,
        Func<McfInstance> factory,
        int? nodes = null,
        int? extraEdges = null,
        int? flows = null,
        int? graphSeed = null,
        int? trafficSeed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(factory);
        if (k <= 0) throw new ArgumentOutOfRangeException(nameof(k));

        Id = id;
        Description = description;
        K = k;
        _instance = new Lazy<McfInstance>(factory, LazyThreadSafetyMode.ExecutionAndPublication);
        Nodes = nodes;
        ExtraEdges = extraEdges;
        Flows = flows;
        GraphSeed = graphSeed;
        TrafficSeed = trafficSeed;
    }
}

/// <summary>
/// Каталог фиксированных сценариев для тестов, harness и отчётов сравнения.
/// Все параметры и seed'ы зафиксированы в коде; построение McfInstance ленивое.
/// </summary>
public static class InstanceCatalog
{
    private static readonly Lazy<IReadOnlyList<InstanceScenario>> LazyAll =
        new(BuildAll, LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyList<InstanceScenario> All => LazyAll.Value;

    public static InstanceScenario Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var scenario = All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (scenario is null)
            throw new KeyNotFoundException($"Сценарий '{id}' не найден в InstanceCatalog.");
        return scenario;
    }

    public static InstanceScenario? Find(string id)
        => All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    private static IReadOnlyList<InstanceScenario> BuildAll()
    {
        var list = new List<InstanceScenario>
        {
            // tiny-*: 4–8 узлов, 2–5 спросов, k 2–4, произведение размеров пулов <= 100_000.
            new("tiny-1", "Малый случай: 4 узла, 2 потока, k=2", 2,
                () => BuildRandom(4, 2, 2, 2, 1, 1), 4, 2, 2, 1, 1),
            new("tiny-2", "Малый случай: 6 узлов, 3 потока, k=3", 3,
                () => BuildRandom(6, 4, 3, 3, 2, 2), 6, 4, 3, 2, 2),
            new("tiny-3", "Малый случай: 8 узлов, 4 потока, k=3", 3,
                () => BuildRandom(8, 6, 4, 3, 3, 3), 8, 6, 4, 3, 3),
            new("tiny-4", "Малый случай: 8 узлов, 5 потоков, k=4", 4,
                () => BuildRandom(8, 8, 5, 4, 4, 4), 8, 8, 5, 4, 4),

            // small-*: для сравнения времени/качества MIP на доказуемых инстансах.
            new("small-1", "Средний малый случай: 15 узлов, 8 потоков, k=4", 4,
                () => BuildRandom(15, 25, 8, 4, 11, 11), 15, 25, 8, 11, 11),
            new("small-2", "Средний малый случай: 25 узлов, 15 потоков, k=4", 4,
                () => BuildRandom(25, 50, 15, 4, 12, 12), 25, 50, 15, 12, 12),
            new("small-3", "Средний малый случай: 40 узлов, 30 потоков, k=5", 5,
                () => BuildRandom(40, 90, 30, 5, 13, 13), 40, 90, 30, 13, 13),

            // control: контрольный сценарий проекта (как SolverBenchmarks.Setup).
            new("control", "Контрольный сценарий: 50 узлов, 120 доп. рёбер, 60 потоков, k=5, seed 42/42", 5,
                () => BuildRandom(50, 120, 60, 5, 42, 42), 50, 120, 60, 42, 42),

            // k8: тот же граф/трафик, k=8.
            new("k8", "Контрольный граф/трафик с k=8", 8,
                () => BuildRandom(50, 120, 60, 8, 42, 42), 50, 120, 60, 42, 42),

            // competition: явный граф с узким местом и фиксированными потоками.
            new("competition", "Конкуренция за средние рёбра 1-2/2-3: 6 узлов, 4 потока, k=3", 3,
                BuildCompetition, 6, null, 4, null, null),

            // overload: точная копия control с RequiredBandwidth *= 3.
            new("overload", "Перегрузка: control с RequiredBandwidth * 3 (ожидается MLU > 1)", 5,
                () => BuildRandom(50, 120, 60, 5, 42, 42, bandwidthScale: 3f), 50, 120, 60, 42, 42),

            // scaling-*: ряд заранее заданных размеров до целевых и выше.
            new("scaling-10", "Масштабирование: 10 узлов, 10 потоков, k=3", 3,
                () => BuildRandom(10, 20, 10, 3, 101, 101), 10, 20, 10, 101, 101),
            new("scaling-25", "Масштабирование: 25 узлов, 30 потоков, k=4", 4,
                () => BuildRandom(25, 50, 30, 4, 102, 102), 25, 50, 30, 102, 102),
            new("scaling-50", "Масштабирование: 50 узлов, 60 потоков, k=5", 5,
                () => BuildRandom(50, 120, 60, 5, 103, 103), 50, 120, 60, 103, 103),
            new("scaling-75", "Масштабирование: 75 узлов, 90 потоков, k=5", 5,
                () => BuildRandom(75, 200, 90, 5, 104, 104), 75, 200, 90, 104, 104),
            new("scaling-100", "Масштабирование: 100 узлов, 120 потоков, k=5", 5,
                () => BuildRandom(100, 300, 120, 5, 105, 105), 100, 300, 120, 105, 105)
        };

        return list.AsReadOnly();
    }

    private static McfInstance BuildRandom(
        int nodes, int extraEdges, int flows, int k,
        int graphSeed, int trafficSeed, float bandwidthScale = 1f)
    {
        var graph = GraphGenerator.CreateRandom(nodes, extraEdges, new Random(graphSeed));
        var demands = new TrafficGenerator().Generate(graph, flows, new Random(trafficSeed));
        if (bandwidthScale != 1f)
            demands = demands.Select(d => d with { RequiredBandwidth = d.RequiredBandwidth * bandwidthScale }).ToArray();
        var candidates = CandidateBuilder.Build(graph, demands, k);
        return new McfInstance(graph, demands, candidates);
    }

    private static McfInstance BuildCompetition()
    {
        var links = new List<Link>();

        void AddBoth(int from, int to, float bandwidth)
        {
            links.Add(new Link(from, to, bandwidth, 1f, 1f));
            links.Add(new Link(to, from, bandwidth, 1f, 1f));
        }

        // Цепочка 0-1-2-3-4: средние рёбра 1-2 и 2-3 — 150, остальные — 300.
        AddBoth(0, 1, 300f);
        AddBoth(1, 2, 150f);
        AddBoth(2, 3, 150f);
        AddBoth(3, 4, 300f);

        // Обход 0-5-4 — 300.
        AddBoth(0, 5, 300f);
        AddBoth(5, 4, 300f);

        var graph = new NetworkGraph(links);
        var demands = new[]
        {
            new TrafficDemand(0, 4, 60f, 1000f),
            new TrafficDemand(1, 4, 60f, 1000f),
            new TrafficDemand(0, 3, 60f, 1000f),
            new TrafficDemand(2, 4, 60f, 1000f)
        };
        var candidates = CandidateBuilder.Build(graph, demands, k: 3);
        return new McfInstance(graph, demands, candidates);
    }
}


