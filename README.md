# NetGraph Optimizer: High-Performance MCF Solver for SDN/Telecom Networks

[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Tests](https://github.com/cherninkiy/netgraph-optimizer/actions/workflows/build.yml/badge.svg?job=build)](https://github.com/cherninkiy/netgraph-optimizer/actions/workflows/build.yml)

> **Status:** v1.0.0 — frozen reference implementation. Семантика зафиксирована
> в [docs/model.md](docs/model.md) (`Semantics version: 1`). Проект решает
> статический MCF и служит baseline для `netgraph-rebalance`
> ([docs/roadmap.md](docs/roadmap.md)). Новые фичи не добавляются; багфиксы —
> patch-релизами. История версий — [CHANGELOG.md](CHANGELOG.md). Границы
> применимости — [docs/known-issues.md](docs/known-issues.md), окружение и
> версии зависимостей — [docs/environment.md](docs/environment.md).

Оптимизатор распределения трафика в SDN-сети: для каждого потока (flow) с требованиями по полосе и максимальной задержке выбираем путь из пула кандидатов так, чтобы минимизировать **максимальную утилизацию канала (MLU)**; `Feasible = (MLU <= 1)` — классификатор, а не жёсткое ограничение целевой функции (см. [docs/model.md](docs/model.md)).

Это задача **Multi-Commodity Flow**, решаемая комбинацией:

- **K-shortest paths (алгоритм Йена + Дейкстра)** — кандидаты путей; порядок по `Cost`, отсечение по `Latency` (`maxLatency`). A* пока только рассматривается;
- **Beam Search** — последовательная эвристика (top-N частичных решений по MLU);
- **Parallel Branch & Bound** — параллельный поиск с отсечением по текущему MLU и бюджетом узлов; оптимальность подтверждается только при завершении полного поиска;
- **Точный оракул** — `ExhaustiveSolver` для малых инстансов и path-based MIP (`NetGraph.Oracle`) с адаптерами HiGHS (`Highs.Native`, основной) и OR-Tools SCIP/CBC (кросс-проверка);
- **Harness сравнения** — `tools/NetGraph.Compare` с suite `mip-backends` (сравнение MIP-бэкендов) и `optimality-gap` (Beam/B&B/Exhaustive/MIP, gap и статусы);
- **Граф в CSR-формате** — плоские массивы, обход соседей через `Span<int>` без аллокаций;
- **PathPool** — переиспользование `int[]` в горячем цикле (минимум GC).

---

## Модель задачи

Нормативная постановка и семантика зафиксированы в [docs/model.md](docs/model.md).
Кратко:

- **Задача:** unsplittable Multi-Commodity Flow на фиксированном пуле кандидатов —
  для каждого спроса выбирается ровно один путь из его `PathCandidate[]`;
- **Цель:** минимизировать **MLU** (максимальную утилизацию линка)
  `max_e ∑ RequiredBandwidth / Link.Bandwidth` по назначению;
- **`MLU <= 1`** — классификатор `Feasible = (MLU <= 1)`, а не жёсткое
  ограничение целевой функции; значения `MLU > 1` допустимы (constrained-режим
  B&B с ограничением `MLU <= 1` рассматривается отдельно и помечается явно);
- **`Cost` и `Latency` — разные метрики:** `KShortestPathsFinder` упорядочивает
  пути по `Cost = ∑ Link.Cost`, а `maxLatency` и `PathCandidate.Latency`
  считаются по `Latency = ∑ Link.Latency`; `PathResult` содержит оба поля;
- **`PathIndices[i]`** относится к `Demands[i]` исходного инстанса (внутренняя
  перестановка спросов солвером не должна менять порядок результата);
- **`MluEvaluator`** — нормативный источник истины для `MLU`/утилизации
  (пересчёт по рёбрам из графа); `PathCandidate.Loads` — только кэш для
  солверов;
- **Термины сравнения:** `OPT_pool` (оптимум MIP по пулу), `LB_pool`,
  `LP_relax_pool` (релаксация path-based MIP, не полный splittable MCF),
  `incumbent`, `MluEvaluated` vs `MluModel`, канонические допуски `EpsAbs`/`EpsRel`;
- **Ограничения модели** (параллельные рёбра, направленность линков, неотрицательные
  веса, `maxLatency` как фильтр, пустой пул, `n = 0`, дубликаты путей) описаны в
  `docs/model.md`.

---

## Архитектура

```mermaid
flowchart LR
    TG[TrafficGenerator] --> CB
    GG[GraphGenerator] --> G[NetworkGraph CSR]
    G --> F[KShortestPathsFinder]
    F --> CB[CandidateBuilder]
    CB --> SB[SequentialBeamSolver]
    CB --> PBB[ParallelBranchAndBoundSolver]
    CB --> EX[ExhaustiveSolver]
    CB --> MO[MipOracleSolver]
    MO --> H[Highs.Native]
    MO --> OT[OR-Tools SCIP/CBC]
    PBB --> DE[DotExporter]
    SB --> CMP[NetGraph.Compare]
    PBB --> CMP
    EX --> CMP
    MO --> CMP
```

---

## Ключевые инженерные решения

| Решение | Что даёт |
|---|---|
| **CSR-граф** (`_offsets` + `_edgeIndices`) | Cache locality, обход соседей через `ReadOnlySpan<int>` без аллокаций |
| **BinaryHeap** на плоском массиве | Ручная мин-куча, ресайз как у `std::vector`, zero-alloc |
| **Алгоритм Йена** с Дейкстрой и переиспользуемыми буферами | K-кратчайших путей по `Cost`; `maxLatency` и `PathCandidate.Latency` — по `Link.Latency` (см. [docs/model.md](docs/model.md)) |
| **PathPool** на `ConcurrentBag<int[]>` | Потокобезопасный пул массивов путей для повторного использования в Beam Search |
| **Beam Search** | Последовательная эвристика, `beamWidth` лучших состояний, сортировка по MLU |
| **Parallel B&B** | `Parallel.For` на первом уровне, отсечение по `Volatile.Read(ref _best)`, бюджет узлов |
| **Span\<T\> для утилизаций** | Оценка MLU без аллокаций и копирований |
| **MIP-оракул** | Единый `MipModelBuilder`/`MpsModelWriter` (y_{d,p}, z), `MipNumericalPolicy` (`Threads=1`, `RelativeGap=0`, допуски `EpsAbs`/`EpsRel`), `SolverRunInfo` |
| **Изоляция native MIP** | Адаптеры `NetGraph.Oracle.OrTools`/`.Highs` и worker-проекты `NetGraph.Compare.*` разделены: OR-Tools runtime и `Highs.Native` поставляют несовместимые `highs.dll` |

---

## Алгоритмическое ядро

| Компонент | Реализация |
|---|---|
| **Граф сети** | CSR: `Link[]` + `_offsets` + `_edgeIndices`, обход через `ReadOnlySpan<int>` |
| **Поиск путей** | Алгоритм Йена с Дейкстрой; порядок по `Cost`, отсечение по `maxLatency` — по `Latency` (см. [docs/model.md](docs/model.md)) |
| **K путей** | Настраивается через CLI (`k`), отсечение по `maxLatency` |
| **Beam Search** | Последовательный обход спросов, `beamWidth` лучших состояний по MLU |
| **Branch & Bound** | Параллельный, отсечение по нижней границе, бюджет узлов, rollback вместо копирования |
| **Целевая функция** | Minimize MLU (Max Link Utilization) |
| **Оракул и контракты** | `ExhaustiveSolver`, `NetGraph.Oracle` (`MipOracleSolver`, `MipModelBuilder`, `MpsModelWriter`, `IMipBackend`), `SolutionValidator`/`MluEvaluator` |

---

## Оракул и сравнение решателей

- `src/NetGraph.Core/ExhaustiveSolver.cs` — точный managed-перебор по пулу
  кандидатов (для `tiny-*` и контроля оракула).
- `src/NetGraph.Oracle` — модель, солвер, численная политика и контракты MIP без
  native-пакетов; адаптеры вынесены в `src/NetGraph.Oracle.Highs`
  (`Highs.Native`, основной бэкенд) и `src/NetGraph.Oracle.OrTools`
  (SCIP/CBC, кросс-проверка/запасной путь).
- `tools/NetGraph.Compare` — CLI/оркестратор:
  - `--suite mip-backends` — сравнение OR-Tools и HiGHS через изолированные
    worker-процессы (`tools/NetGraph.Compare.OrTools`, `.Highs`);
  - `--suite optimality-gap` — матрица Beam/B&B/Exhaustive/MIP с `OPT_pool`,
    `GapToOpt_pool`, `GapToLB`, статусами и временем.
  - `--export <dir>` создаёт каталог `<dir>-YYYYMMDD-HHMMSS/` с Markdown/CSV.

Подробности и фактические результаты:
[mip-backend-bench.md](docs/mip-backend-bench.md),
[optimality-gap-bench.md](docs/optimality-gap-bench.md).

---

## Структура

```
src/NetGraph.Core                 # граф (CSR), k-путей, Beam/B&B, Exhaustive, валидатор, MPS
src/NetGraph.Cli                  # демо: генерация сети + запуск солверов + graph.dot
src/NetGraph.Oracle               # MIP-модель/оракул/политика без native-пакетов
src/NetGraph.Oracle.OrTools       # адаптер OR-Tools (SCIP/CBC)
src/NetGraph.Oracle.Highs         # адаптер HiGHS (Highs.Native)
tools/NetGraph.Compare            # CLI/оркестратор сравнения (suites mip-backends/optimality-gap)
tools/NetGraph.Compare.Common     # DTO и общий worker одного замера
tools/NetGraph.Compare.OrTools    # изолированный worker OR-Tools
tools/NetGraph.Compare.Highs      # изолированный worker HiGHS
tests/NetGraph.Tests              # managed xunit: граф, пути, солверы, инварианты
tests/NetGraph.Oracle.Tests       # модель/оракул/worker/cross-backend (Category=Oracle)
tests/NetGraph.Oracle.OrTools.Tests # SCIP/CBC adapter-тесты (Category=Oracle)
tests/NetGraph.Oracle.Highs.Tests # HiGHS adapter-тесты (Category=Oracle)
benchmarks/NetGraph.Benchmarks    # BenchmarkDotNet: Beam/B&B микробенчмарки
docs/                             # модель задачи, отчёты экспериментов и планы
```

---

## Как запустить

```bash
# Сборка solution (включает Oracle- и Compare-проекты)
dotnet build NetGraph.slnx -c Release

# Основные managed-тесты (без native MIP)
dotnet test tests/NetGraph.Tests/NetGraph.Tests.csproj -c Release

# Oracle-тесты с MIP: по одному native-пакету на процесс/проект
dotnet test tests/NetGraph.Oracle.Tests/NetGraph.Oracle.Tests.csproj -c Release --filter "Category=Oracle"
dotnet test tests/NetGraph.Oracle.OrTools.Tests/NetGraph.Oracle.OrTools.Tests.csproj -c Release --filter "Category=Oracle"
dotnet test tests/NetGraph.Oracle.Highs.Tests/NetGraph.Oracle.Highs.Tests.csproj -c Release --filter "Category=Oracle"

# Демо-запуск
dotnet run --project src/NetGraph.Cli -c Release -- 50 120 60 5 8 42
# аргументы: [узлы] [доп. рёбра] [потоки] [k путей] [beam width] [seed]

# Микробенчмарки BenchmarkDotNet
dotnet run --project benchmarks/NetGraph.Benchmarks -c Release

# Сравнение MIP-бэкендов (worker-процессы; export с timestamp-суффиксом)
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite mip-backends --scenario tiny-1 --backends highs-native \
  --time-limit 60s --repeats 1 --no-warmup \
  --export artifacts/oracle-compare/mip-backends

# Сравнение эвристик и MIP по optimality gap
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite optimality-gap --scenario tiny-1 --repeats 1 \
  --export artifacts/oracle-compare/optimality-gap

# Полная матрица optimality-gap по всем сценариям InstanceCatalog
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite optimality-gap --all --repeats 1 \
  --export artifacts/oracle-compare/optimality-gap
```

Визуализация результата:

```bash
dot -Tpng graph.dot -o network.png
```

---

## Результаты бенчмарков

### Микробенчмарки Beam/B&B (BenchmarkDotNet)

Архивный прогон `dotnet run --project benchmarks/NetGraph.Benchmarks -c Release`
(до добавления MIP-оракула и `optimality-gap` harness):

| Method | Mean | Error | StdDev | Median | Ratio | RatioSD | Gen0 | Gen1 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **SequentialBeam** | 268.5 us | 1.80 us | 1.68 us | 268.6 us | 1.00 | 0.01 | 2.9297 | 0.4883 | 120.2 KB | 1.00 |
| **ParallelBranchAndBound** | 484,531.2 us | 43,468.84 us | 128,168.87 us | 399,222.5 us | 1,804.97 | 475.35 | — | — | 14.35 KB | 0.12 |

**Что видно:**
- Beam Search — **~269 мкс** на инстансе 50 узлов / 60 потоков.
- В этом прогоне Parallel B&B занял **~485 мс**; его результат не следует
  считать точным оптимумом, если достигнут бюджет узлов до полного обхода.
- Managed-аллокации B&B — **14.35 KB** против **120.2 KB** у Beam. Это метрика данного benchmark-прогона, не оценка unmanaged-памяти.

Отчёт BenchmarkDotNet создан на Windows 10, Ryzen 7 4800H, .NET 10.0.11.
Значения характеризуют только этот прогон и могут отличаться от результатов на
другом CPU/ОС. Эти микробенчмарки не заменяют сравнение качества/`gap` и
MIP-бэкендов — актуальные фактические результаты см. в
[optimality-gap-bench.md](docs/optimality-gap-bench.md) и
[mip-backend-bench.md](docs/mip-backend-bench.md).

### Планы экспериментов

Это **предложения для проверки гипотез**, а не утверждённый roadmap.
Контур сравнения решателей и MIP-бэкенда уже реализован и проверен первыми
фактическими прогонами; новые алгоритмы из списка ниже (Bounded Best-First,
Layered Beam, A*, scratch-буферы и т.п.) пока остаются предложениями.
Сначала нужно закрепить корректность и сопоставимость вариантов.

- [Модель задачи](docs/model.md) — нормативная постановка, семантика
  `Cost`/`Latency` и `MLU <= 1`, термины оракула, инварианты валидации и
  ограничения модели.
- [Сравнение MIP-бэкендов OR-Tools и HiGHS](docs/mip-backend-bench.md) —
  выбор бэкенда оракула на path-based MIP-формулировке unsplittable MCF
  (семантика и ограничения — в [docs/model.md](docs/model.md)); выбран HiGHS
  (`Highs.Native`), OR-Tools SCIP/CBC — кросс-проверка/запасной путь.
- [Сравнение алгоритмов распределения потоков](docs/solver-algorithms-bench.md) —
  Beam ширины 1, Layered Beam, Bounded Best-First и Branch & Bound.
- [Сравнение эвристик и MIP по optimality gap](docs/optimality-gap-bench.md) —
  Beam, Branch & Bound, Exhaustive и MIP на сценариях `InstanceCatalog`:
  `GapToOpt_pool`, `GapToLB`, статусы и время; фактический прогон выполнен
  (основной набор 11 сценариев/197 строк, полный `--all` 16 сценариев/283
  строки включая `scaling-*`, `--repeats 3` — 591 строка; все
  `validation=ok`), условия и правила интерпретации — в документе.
- [Сравнение поиска кратчайших путей](docs/shortest-path-bench.md) —
  Дейкстра и A* внутри генерации кандидатов; семантика `Cost`/`Latency`
  зафиксирована в [docs/model.md](docs/model.md).
- [Сравнение scratch-буферов Beam Search](docs/beam-scratch-bench.md) —
  PathPool, ArrayPool и arena. Этот эксперимент имеет смысл после выбора
  репрезентативного алгоритма/сценария, чтобы отделить эффект памяти от
  эффекта самого алгоритма.

Эти документы появились после оценки обновлённого PoC `dotnet-arena-bench`
для этого проекта и обсуждения возможных алгоритмов. PoC включает синтетические
измерения на двух разных стендах: его абсолютные значения не переносятся на
этот проект, а повторение на другом стенде показывает, почему нужны измерения
на целевой нагрузке. В частности, в модели E03 `ArrayPool` на 12–33% дешевле
арены для scratch на узел, тогда как преимущество арены на пакетных операциях
не доказывает её выгоду для Beam Search с состояниями, живущими между слоями.

**Отдельное направление — [Roadmap: NetGraph Rebalance](docs/roadmap.md).**
Это концептуальный план нового самостоятельного проекта об эластичной
перебалансировке трафика с минимумом disruption: timeline-снапшоты, forced/
optional миграции, churn, целевая функция `MLU + λ·churn`, Pareto/λ-sweep и
собственный trajectory-aware оракул. `netgraph-optimizer` используется в нём
как frozen baseline (CSR, k-shortest paths, `MluEvaluator`, статические
солверы), а не расширяется; roadmap не входит в список экспериментов этого
репозитория и не является утверждённым roadmap текущего проекта.

### Рекомендуемый порядок реализации и тестирования

Статус по состоянию на этап 7:

1. **[выполнено]** Зафиксировать семантику задачи (`docs/model.md`): целевая
   функция, допустимость, `MLU <= 1`, раздельные `Cost`/`Latency`.
2. **[выполнено]** Добавить тестовый оракул для малых экземпляров:
   `ExhaustiveSolver`, MIP-оракул `NetGraph.Oracle`, независимый
   `SolutionValidator`/`MluEvaluator`.
3. **[выполнено]** Закрепить поведение существующих алгоритмов:
   `TinyInstanceTests`, `SolverInvariantTests`, Oracle-тесты (включая
   `overload`/пустой пул/time limit).
4. **[выполнено]** Снять baseline до новых алгоритмов: фактический прогон
   `optimality-gap` (Beam 1/8/32, B&B с бюджетами/режимами, Exhaustive, MIP);
   результаты и `gap` — в [optimality-gap-bench.md](docs/optimality-gap-bench.md).
5. **[предложение]** Реализовать Bounded Best-First (приоритет, tie-breaking,
   ограничение фронта, завершение, тесты, сравнение с оракулом и включение в
   бенчмарки).
6. **[предложение]** Отдельно проверить shortest-path поиск (Дейкстра vs A*).
7. **[предложение]** После выбора репрезентативного варианта измерять память
   (PathPool/ArrayPool/arena).
8. **[решение по результатам]** Повторить устойчивые прогоны на фиксированных
   сценариях, документировать ограничения и не менять production-поведение
   только на основании синтетического бенчмарка.

---

## Требования

- **.NET 10 SDK** (или .NET 10 Runtime)
- **Graphviz** — для визуализации (`dot -Tpng graph.dot -o network.png`)
- **BenchmarkDotNet** — подтягивается через NuGet
- **MIP-пакеты** — `Highs.Native` и `Google.OrTools` подтягиваются через NuGet
  для Oracle/Compare-проектов; основной CI (`build`) тестирует только
  `NetGraph.Tests`, отдельная job `oracle` — `Category=Oracle`
- **HiGHS CLI** (опционально) — только для внешнего MPS CLI-теста; при
  отсутствии бинарника тест печатает причину пропуска

---

## Лицензия

Проект распространяется под лицензией **MIT**. См. [LICENSE](LICENSE).

---

## Автор

**cherninkiy** — [github.com/cherninkiy](https://github.com/cherninkiy)

**Цитирование:** при использовании проекта в публикациях и отчётах ссылайтесь
на автора (`cherninkiy`) и репозиторий
[netgraph-optimizer](https://github.com/cherninkiy/netgraph-optimizer) с
указанием версии (`v1.0.0`, `Semantics version: 1`). Отдельный файл
`CITATION.cff` в репозиторий не включён.
