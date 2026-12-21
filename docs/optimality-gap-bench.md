# Сравнение эвристик и MIP по optimality gap

## Цель

Сравнить качество и время решений управляемых эвристик (`Beam`, `Branch & Bound`)
и точных решателей (`Exhaustive`, `MIP`) на одних и тех же сценариях
`InstanceCatalog` и одних и тех же пулах кандидатов. Отчёт отвечает на вопросы:
насколько `Beam` близок к `OPT_pool`, при каких бюджетах `B&B` доказывает
оптимум, где MIP заметно лучше эвристик и где эвристика уже достигает оптимума.
Результаты не являются гарантией качества на произвольных графах.

## Общие условия сравнения

- Для всех решателей используется один и тот же `McfInstance` (граф, спросы,
  заранее построенные `PathCandidate[][]`); генерация не входит в замер.
- `BranchAndBoundMode` в harness задаётся явно для каждой строки; значение по
  умолчанию API не подставляется. `Constrained` допускается только для
  инстансов с `Feasible = true`, не для `overload`, и помечается
  `GapEligible = false` (не участвует в gap к `OPT_pool`/Beam/MIP).
- `Mlu` любого результата пересчитывается через `MluEvaluator` по рёбрам
  `graph`, а не по кэшу `PathCandidate.Loads`; `MluModel` (`z` MIP-модели)
  хранится отдельно и используется только для диагностики и `LowerBound`.
- `OPT_pool` — лучшее валидное доказанное значение среди `Exhaustive`, primary
  MIP и других `ProvenOptimal`-строк с `GapEligible=true` (приоритет:
  `Exhaustive` → primary MIP → прочие). Невалидные, `skipped` и ошибочные
  строки в выбор `OPT_pool` и «лучший результат» не входят.
- Для MIP используется выбранный по `docs/mip-backend-bench.md` backend
  `HiGHS` (`Highs.Native`); второй backend (`OR-Tools SCIP`) добавляется только
  как cross-check на `tiny-*`/`small-*`. Подробное сравнение backend'ов — в
  `docs/mip-backend-bench.md`.
- Время измеряется `Stopwatch` + фиксированные прогоны; аллокации памяти в
  harness не сравниваются и помечаются `n/a` (микропроизводительность — в
  BenchmarkDotNet `SolverBenchmarks`).

## Сценарии

Набор и параметры фиксированы в `InstanceCatalog` (менять после просмотра
результатов нельзя).

| Сценарий | Назначение | Параметры |
|---|---|---|
| `tiny-*` | Контроль оракула `Exhaustive` | 4–8 узлов, 2–5 спросов, `k` 2–4, произведение пулов ≤ 100 000 |
| `small-*` | Доказуемые средние инстансы | 15–40 узлов, 8–30 спросов, `k` 4–5 |
| `control` | Контрольный сценарий проекта | 50 узлов, 120 доп. рёбер, 60 потоков, `k=5`, seed 42/42 |
| `competition` | Конкуренция за общие линки | 6 узлов, 4 потока, `k=3`, узкие рёбра 1-2/2-3 |
| `k8` | Влияние размера пула | граф/трафик `control`, `k=8` |
| `overload` | Поведение при `MLU > 1` | `control` с `RequiredBandwidth *= 3` |
| `scaling-10..100` | Масштабирование | заранее заданные размеры вплоть до 100 узлов/120 потоков |

## Матрица прогонов

| Решатель/вариант | Параметры | Сценарии |
|---|---|---|
| `beam` | ширины 1, 8, 32 | все |
| `bnb` Unconstrained | бюджеты `10^4`, `10^5`, `10^6`, `10^7`, `MaxDegreeOfParallelism = 1` | все |
| `bnb` Unconstrained (parallel) | те же бюджеты, `MaxDegreeOfParallelism = ProcessorCount` (non-deterministic) | все |
| `bnb` Constrained | бюджеты `10^4..10^7`, `threads=1`; только `Feasible=true`, не `overload`, `GapEligible=false` | допустимые |
| `exhaustive` | контроль оракула, если произведение пулов ≤ `ExhaustiveSolver.DefaultMaxCombinations` | где выполнимо |
| `mip` primary | `highs-native`, `time_limit=60s`, `relative_gap=0`, `threads=1` | все |
| `mip` time-limit curve | `highs-native`, `time_limit=5s`, `relative_gap=0`, `threads=1` | все |
| `mip` cross-check | `ortools-scip` (auto), `time_limit=60s`, `relative_gap=0`, `threads=1` | `tiny-*`, `small-*` |

## Метрики

- `Feasible`, `Status`, `ProvenOptimal` — из контракта `SolverResult`.
- `Mlu` — пересчёт через `MluEvaluator`; `LowerBound`, `MluModel`,
  `IncumbentMlu` сохраняются отдельно.
- `GapToOpt_pool = (Mlu - OPT_pool) / OPT_pool` при известном `OPT_pool > 0`;
  `GapToLB = (Mlu - LowerBound) / LowerBound` при `LowerBound > 0`; если
  отрицательный gap укладывается в `EpsAbs + EpsRel * max(|Mlu|, |ref|)`, он
  записывается как `0`; при неизвестном/нулевом знаменателе поле пустое.
- `Mode` (`BranchAndBoundMode` для B&B), `ElapsedMs`, `ExploredNodes`,
  `BudgetExhausted`, `TimeToFirstIncumbentMs`, `TimeToProofMs`.
- `Validation`: `ok` или текст ошибки/отчёта валидатора; невалидные строки не
  участвуют в `OPT_pool` и сводке «лучший валидный результат».
- `Allocations`: `n/a` для harness (диагностика памяти не является метрикой
  сравнения; для микробенчмарков используется BenchmarkDotNet).

## Правила интерпретации

- Сравнение корректно только на одних и тех же кандидатах (`PathCandidate[][]`)
  и при одной семантике задачи: `MLU <= 1` как ограничение или только как
  метрика, а также `BranchAndBoundMode` для B&B должны быть указаны явно.
  Строки с разной семантикой (включая `Constrained`) не смешиваются с
  `GapToOpt_pool`/`GapToLB` по умолчанию.
- `Beam`, `B&B` и `MIP` сравниваются по `Mlu`, пересчитанному `MluEvaluator` по
  рёбрам `graph`; `MluModel` (`z` MIP) и `LowerBound` используются только как
  диагностика/граница, а не для подмены `Mlu`.
- Если `Mlu` эвристики меньше `OPT_pool - eps` (`eps = EpsAbs + EpsRel *
  max(|Mlu|, |OPT_pool|)`), это баг или разная семантика, а не «эвристика
  лучше оракула». Такая строка помечается в `Notes` как
  `WARN: Mlu < OPT_pool - eps` и разбирается отдельно; отрицательный gap за
  пределами `eps` не округляется до нуля.
- «Плохой пул» оценивается отдельным экспериментом с разными `k`, а не по
  одному прогону; результаты с разными `k` не смешиваются в одну сводку.
- MIP с `time_limit` без `ProvenOptimal` — это incumbent + `LB`, а не
  `OPT_pool`; он не используется как эталон оптимума и не подменяет
  доказанный `OPT_pool`.
- Для параллельного B&B (`MaxDegreeOfParallelism > 1`) и MIP с `threads > 1`
  явно указывается недетерминированность: такие строки помечаются в
  `Notes`/матрице и не выдаются за воспроизводимый базовый прогон.

## Запуск harness

```bash
# smoke на одном сценарии с выгрузкой
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite optimality-gap --scenario tiny-1 \
  --export artifacts/oracle-compare/optimality-gap

# полная матрица по всем сценариям
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite optimality-gap --all --repeats 1 \
  --export artifacts/oracle-compare/optimality-gap
```

Экспортируются `optimality-gap.md` и `optimality-gap.csv` в каталог с
timestamp-суффиксом `<export>-YYYYMMDD-HHMMSS/` в `artifacts/` (каталог не
коммитится; при совпадении имён добавляется числовой суффикс). Опции:
`--scenario`, `--all`, `--export`, `--repeats`,
`--mip-backend`, `--mip-cross-backend`, `--mip-time-limit`, `--mip-threads`,
`--relative-gap`.

## Окружение

| Компонент | Значение |
|---|---|
| ОС/платформа | Windows x64 |
| CPU | AMD Ryzen 7 4800H |
| RAM | 15.4 GiB |
| .NET SDK / TFM | 10.0.404 / `net10.0` |
| Primary MIP | HiGHS (`Highs.Native`) 1.16.1 |
| Cross-check MIP | OR-Tools 9.15.6755 (SCIP) |

## Пустые таблицы результатов

Заполняются только после фактического прогона; прогнозы не подставляются.

### Сводка по сценариям (лучший валидный результат)

| Scenario | Best solver | Best variant | Status | ProvenOptimal | Mlu | OptPool | GapToOpt_pool | GapToLB | ElapsedMs |
|---|---|---|---|---|---:|---:|---:|---:|---:|

### Детально по строкам матрицы

| Scenario | Repeat | Solver | Variant | Role | Backend | Version | Mode | Budget | Threads | TimeLimitS | RelGap | Status | Feasible | ProvenOptimal | Mlu | MluModel | Incumbent | LowerBound | OptPool | OptPoolSource | GapToOpt_pool | GapToLB | Vars | Rows | ElapsedMs | TimeToFirstMs | TimeToProofMs | ExploredNodes | BudgetExhausted | GapEligible | Allocations | Validation | Notes |
|---|---|---|---|---|---|---|---|---:|---:|---:|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|---|---|---|

### MIP: сохранённые метаданные

| Scenario | Backend | Version | Threads | TimeLimitS | RelGap | Status | ProvenOptimal | Mlu | MluModel | Incumbent | LowerBound | Vars | Rows | ElapsedMs | Notes |
|---|---|---|---:|---:|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---|

## Вывод

Заполняется после фактического прогона и анализа по правилам этапа 7.

## Связь с другими отчётами

- [mip-backend-bench.md](mip-backend-bench.md) — выбор и сравнение MIP-backend'ов.
- [solver-algorithms-bench.md](solver-algorithms-bench.md) — алгоритмы эвристик.
- [model.md](model.md) — контракты модели и результата.

