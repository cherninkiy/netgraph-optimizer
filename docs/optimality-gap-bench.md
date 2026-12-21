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

## Результаты

Фактический первый прогон выполнен 2026-12-21: **197 строк, 11 сценариев**
(`tiny-1..4`, `small-1..3`, `competition`, `control`, `k8`, `overload`),
`repeats=1`, primary `highs-native` (`60s` и `5s`), cross-check `ortools-scip`
на `tiny-*`/`small-*`; все строки `validation=ok`, предупреждений
`WARN: Mlu < OPT_pool - eps` нет. В таблице B&B колонка `Constrained` показана
без gap (`—`), так как `GapEligible=false`; флаги: `P` — `ProvenOptimal`,
`B` — бюджет исчерпан, `F` — `Feasible` без доказательства. Объединённый CSV:
`artifacts/oracle-compare/optimality-gap-stage7-combined.csv` (не коммитится).

Ручная проверка в `artifacts/oracle-compare-manual/`: smoke `tiny-1` (19 строк),
объединённый прогон 11 сценариев (197 строк; совпал с первым прогоном по
`status`/`proven`/`Mlu`/`LB`/`OPT_pool`/gap — 0 расхождений), разбивка по
частям (94+17+17+13+56), полный `--all` (**283 строки, 16 сценариев** включая
`scaling-10..100`) и `--repeats 3` (**591 строка**: все 197 групп совпали по
`status`/`proven`/`Mlu`/`LB`). Во всех ручных прогонах `invalid=0`,
`warnings=0`.

### Сводка по сценариям (лучший валидный результат)

| Scenario | Best solver | Best variant | Status | ProvenOptimal | Mlu | OptPool | GapToOpt_pool | GapToLB | ElapsedMs |
|---|---|---|---|---|---:|---:|---:|---:|---:|
| tiny-1 | beam | width=32 | Feasible | false | 0.331019 | 0.331019 | 0.0000 | — | 0.006 |
| tiny-2 | beam | width=1 | Feasible | false | 0.152251 | 0.152251 | 0.0000 | — | 0.009 |
| tiny-3 | beam | width=1 | Feasible | false | 0.057341 | 0.057341 | 0.0000 | — | 0.006 |
| tiny-4 | beam | width=32 | Feasible | false | 0.091401 | 0.091401 | 0.0000 | — | 0.089 |
| small-1 | beam | width=1 | Feasible | false | 0.218373 | 0.218373 | 0.0000 | — | 0.114 |
| small-2 | beam | width=32 | Feasible | false | 0.38997 | 0.38997 | 0.0000 | — | 0.618 |
| small-3 | beam | width=32 | Feasible | false | 0.508955 | 0.508955 | 0.0000 | — | 4.443 |
| competition | beam | width=1 | Feasible | false | 0.6 | 0.6 | 0.0000 | — | 0.004 |
| control | bnb | budget=10000,threads=1 | Feasible | false | 0.450015 | 0.450015 | 0.0000 | — | 15.754 |
| k8 | beam | width=1 | Feasible | false | 0.450015 | 0.450015 | 0.0000 | — | 0.27 |
| overload | bnb | budget=10000,threads=1 | Feasible | false | 1.350046 | 1.350046 | 0.0000 | — | 14.607 |

### Gap Beam к OPT_pool

| Scenario | OPT_pool | w1 Mlu | w1 Gap | w8 Mlu | w8 Gap | w32 Mlu | w32 Gap |
|---|---:|---:|---:|---:|---:|---:|---:|
| tiny-1 | 0.331019 | 0.343218 | 0.0369 | 0.331019 | 0.0000 | 0.331019 | 0.0000 |
| tiny-2 | 0.152251 | 0.152251 | 0.0000 | 0.152251 | 0.0000 | 0.152251 | 0.0000 |
| tiny-3 | 0.057341 | 0.057341 | 0.0000 | 0.057341 | 0.0000 | 0.057341 | 0.0000 |
| tiny-4 | 0.091401 | 0.116247 | 0.2718 | 0.091401 | 0.0000 | 0.091401 | 0.0000 |
| small-1 | 0.218373 | 0.218373 | 0.0000 | 0.218373 | 0.0000 | 0.218373 | 0.0000 |
| small-2 | 0.38997 | 0.510932 | 0.3102 | 0.510932 | 0.3102 | 0.38997 | 0.0000 |
| small-3 | 0.508955 | 0.545886 | 0.0726 | 0.582003 | 0.1435 | 0.508955 | 0.0000 |
| competition | 0.6 | 0.6 | 0.0000 | 0.6 | 0.0000 | 0.6 | 0.0000 |
| control | 0.450015 | 0.477496 | 0.0611 | 0.477496 | 0.0611 | 0.477496 | 0.0611 |
| k8 | 0.450015 | 0.450015 | 0.0000 | 0.450015 | 0.0000 | 0.450015 | 0.0000 |
| overload | 1.350046 | 1.432487 | 0.0611 | 1.432487 | 0.0611 | 1.432487 | 0.0611 |

### B&B: gap и доказательство

Обозначения: `gap (P)` — ProvenOptimal; `gap (B)` — бюджет исчерпан; `gap (F)` — Feasible без доказательства; `—` — строка отсутствует.

| Scenario | OPT_pool | Unconstr 10^4 | Unconstr 10^5 | Unconstr 10^6 | Unconstr 10^7 | Constr 10^7 | Parallel 10^7 (proc) |
|---|---:|---|---|---|---|---|---|
| tiny-1 | 0.331019 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| tiny-2 | 0.152251 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| tiny-3 | 0.057341 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| tiny-4 | 0.091401 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| small-1 | 0.218373 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| small-2 | 0.38997 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| small-3 | 0.508955 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| competition | 0.6 | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | 0.0000 (P) | — (P) | 0.0000 (P) |
| control | 0.450015 | 0.0000 (B) | 0.0000 (B) | 0.0000 (B) | 0.0000 (B) | — (B) | 0.0000 (B) |
| k8 | 0.450015 | 0.0176 (B) | 0.0000 (B) | 0.0000 (B) | 0.0000 (B) | — (B) | 0.0000 (B) |
| overload | 1.350046 | 0.0000 (B) | 0.0000 (B) | 0.0000 (B) | 0.0000 (B) | — | 0.0000 (B) |

### MIP: сохранённые метаданные

| Scenario | Role | Backend | Version | Threads | TimeLimitS | RelGap | Status | ProvenOptimal | Mlu | MluModel | Incumbent | LowerBound | Vars | Rows | ElapsedMs | Notes |
|---|---|---|---|---:|---:|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| tiny-1 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.331019 | 0.331018 | 0.331019 | 0.331019 | 5 | 5 | 573.155 | role=primary; termination=kOptimal |
| tiny-1 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.331019 | 0.331018 | 0.331019 | 0.331019 | 5 | 5 | 27.956 | role=time-limit-curve; termination=kOptimal |
| tiny-1 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.331019 | 0.331019 | 0.331019 | 0.331019 | 5 | 5 | 734.647 | role=cross-check; termination=OPTIMAL |
| tiny-2 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.152251 | 0.152251 | 0.152251 | 0.152251 | 7 | 9 | 28.018 | role=primary; termination=kOptimal |
| tiny-2 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.152251 | 0.152251 | 0.152251 | 0.152251 | 7 | 9 | 29.045 | role=time-limit-curve; termination=kOptimal |
| tiny-2 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.152251 | 0.152251 | 0.152251 | 0.152251 | 7 | 9 | 34.218 | role=cross-check; termination=OPTIMAL |
| tiny-3 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.057341 | 0.057341 | 0.057341 | 0.057341 | 9 | 13 | 27.184 | role=primary; termination=kOptimal |
| tiny-3 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.057341 | 0.057341 | 0.057341 | 0.057341 | 9 | 13 | 27.662 | role=time-limit-curve; termination=kOptimal |
| tiny-3 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.057341 | 0.057341 | 0.057341 | 0.057341 | 9 | 13 | 24.247 | role=cross-check; termination=OPTIMAL |
| tiny-4 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.091401 | 0.091401 | 0.091401 | 0.091401 | 18 | 24 | 25.076 | role=primary; termination=kOptimal |
| tiny-4 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.091401 | 0.091401 | 0.091401 | 0.091401 | 18 | 24 | 26.186 | role=time-limit-curve; termination=kOptimal |
| tiny-4 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.091401 | 0.091401 | 0.091401 | 0.091401 | 18 | 24 | 24.42 | role=cross-check; termination=OPTIMAL |
| small-1 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.218373 | 0.218373 | 0.218373 | 0.218373 | 33 | 48 | 25.077 | role=primary; termination=kOptimal |
| small-1 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.218373 | 0.218373 | 0.218373 | 0.218373 | 33 | 48 | 24.731 | role=time-limit-curve; termination=kOptimal |
| small-1 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.218373 | 0.218373 | 0.218373 | 0.218373 | 33 | 48 | 35.245 | role=cross-check; termination=OPTIMAL |
| small-2 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.38997 | 0.38997 | 0.38997 | 0.38997 | 45 | 67 | 15.699 | role=primary; termination=kOptimal |
| small-2 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.38997 | 0.38997 | 0.38997 | 0.38997 | 45 | 67 | 15.717 | role=time-limit-curve; termination=kOptimal |
| small-2 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.38997 | 0.38997 | 0.38997 | 0.38997 | 45 | 67 | 27.204 | role=cross-check; termination=OPTIMAL |
| small-3 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.508955 | 0.508955 | 0.508955 | 0.508955 | 134 | 169 | 30.191 | role=primary; termination=kOptimal |
| small-3 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.508955 | 0.508955 | 0.508955 | 0.508955 | 134 | 169 | 29.383 | role=time-limit-curve; termination=kOptimal |
| small-3 | role=cross-check | ortools-scip | 9.15.6755 | 1 | 60 | 0 | Optimal | true | 0.508955 | 0.508955 | 0.508955 | 0.508955 | 134 | 169 | 27.242 | role=cross-check; termination=OPTIMAL |
| competition | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.6 | 0.6 | 0.6 | 0.6 | 9 | 13 | 24.654 | role=primary; termination=kOptimal |
| competition | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.6 | 0.6 | 0.6 | 0.6 | 9 | 13 | 25.816 | role=time-limit-curve; termination=kOptimal |
| control | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.450015 | 0.450015 | 0.450015 | 0.450015 | 265 | 254 | 23.189 | role=primary; termination=kOptimal |
| control | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.450015 | 0.450015 | 0.450015 | 0.450015 | 265 | 254 | 24.447 | role=time-limit-curve; termination=kOptimal |
| k8 | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 0.450015 | 0.450015 | 0.450015 | 0.450015 | 411 | 273 | 24.206 | role=primary; termination=kOptimal |
| k8 | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 0.450015 | 0.450015 | 0.450015 | 0.450015 | 411 | 273 | 25.519 | role=time-limit-curve; termination=kOptimal |
| overload | role=primary | highs-native | 1.16.1 | 1 | 60 | 0 | Optimal | true | 1.350046 | 1.350046 | 1.350046 | 1.350046 | 265 | 254 | 23.869 | role=primary; termination=kOptimal |
| overload | role=time-limit-curve | highs-native | 1.16.1 | 1 | 5 | 0 | Optimal | true | 1.350046 | 1.350046 | 1.350046 | 1.350046 | 265 | 254 | 24.091 | role=time-limit-curve; termination=kOptimal |

### Полный прогон `--all`: `scaling-*`

Источник: `artifacts/oracle-compare-manual/optimality-gap-20261221-210303`
(283 строки, 16 сценариев, `repeats=1`). Флаги как выше; `Constrained` без gap
(`GapEligible=false`), поэтому указан только флаг доказательства/бюджета.

| Scenario | OPT_pool | Beam w1 Gap | Beam w8 Gap | Beam w32 Gap | B&B Unconstr 10^7 | B&B Constr 10^7 | B&B parallel 10^7 | MIP primary | Exhaustive |
|---|---:|---:|---:|---:|---|---|---|---|---|
| `scaling-10` | 0.278029 | 0.0000 | 0.0000 | 0.0000 | 0.0000 (P) | P | 0.0000 (P) | Optimal, 25.3 ms | да (1458) |
| `scaling-25` | 0.591591 | 0.1731 | 0.1314 | 0.1314 | 0.0000 (B) | B | 0.0000 (B) | Optimal, 24.7 ms | — |
| `scaling-50` | 0.359186 | 0.0229 | 0.0229 | 0.0229 | 0.0000 (P) | P | 0.0000 (P) | Optimal, 59.1 ms | — |
| `scaling-75` | 0.535687 | 0.5608 | 0.5608 | 0.5608 | 1.3957 (B) | B | 1.3957 (B) | Optimal, 26.1 ms | — |
| `scaling-100` | 0.916068 | 0.0000 | 0.0000 | 0.0000 | 0.7684 (B) | B | 0.7684 (B) | Optimal, 27.4 ms | — |

Дополнительно: `scaling-50` B&B Unconstrained доказывает оптимум при `10^7`
за 848 246 узлов (~56.6 ms), немного быстрее MIP (~59.1 ms); на `scaling-25`
B&B при `10^7` находит оптимум, но исчерпывает бюджет; на `scaling-75` и
`scaling-100` B&B с исчерпанным бюджетом остаётся с плохим incumbent
(`1.283327` и `1.619993` против `OPT_pool` `0.535687`/`0.916068`), тогда как
HiGHS доказывает оптимум за ~26–27 ms.

### Численные наблюдения

- B&B Unconstr budget=10000 (threads=1): proven 8/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, small-1, small-2, small-3
- B&B Unconstr budget=100000 (threads=1): proven 8/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, small-1, small-2, small-3
- B&B Unconstr budget=1000000 (threads=1): proven 8/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, small-1, small-2, small-3
- B&B Unconstr budget=10000000 (threads=1): proven 8/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, small-1, small-2, small-3
- Beam width=1: gap=0 on 5/11: tiny-2, tiny-3, competition, k8, small-1
- Beam width=8: gap=0 on 7/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, k8, small-1
- Beam width=32: gap=0 on 9/11: tiny-1, tiny-2, tiny-3, tiny-4, competition, k8, small-1, small-2, small-3
- MIP primary: 11 rows, proven 11/11, statuses=['Optimal']
- MIP cross-check rows: 7, proven 7/7
- control: OPT_pool=0.450015, beam gaps=['0.0611', '0.0611', '0.0611']
- k8: OPT_pool=0.450015, beam gaps=['0.0000', '0.0000', '0.0000']
- overload: OPT_pool=1.350046, beam gaps=['0.0611', '0.0611', '0.0611']

## Анализ и решение (этап 7)

### 1. Gap Beam и B&B относительно OPT_pool

- На целевых сценариях этапа 7:
  - `tiny-1..4` и `competition`: `OPT_pool` равен `0.331019`, `0.152251`,
    `0.057341`, `0.091401` и `0.6` соответственно; `Beam width=8/32`
    совпадает с `OPT_pool` везде, `width=1` отстаёт на `tiny-1` (`3.69%`) и
    `tiny-4` (`27.18%`); B&B Unconstrained доказывает оптимум уже при бюджете
    `10^4` узлов.
  - `control`: `OPT_pool=0.450015` (HiGHS, Optimal); все `Beam` ширины
    `1/8/32` дают `0.477496` — gap `6.11%`; B&B находит `0.450015`, но ни
    один бюджет `10^4..10^7` (single и parallel) не доказывает оптимум
    (`BudgetExhausted=true`); MIP доказывает оптимум за ~23 ms.
  - `k8`: `OPT_pool=0.450015` (совпадает с `control`); `Beam width=1/8/32`
    уже достигает оптимума (gap `0`); B&B при `10^4` даёт `0.457930`
    (`1.76%`, бюджет исчерпан), при `10^5..10^7` находит `0.450015`, но не
    доказывает; MIP доказывает за ~24 ms.
  - `overload`: `OPT_pool=1.350046` (`Feasible=false` для всех решателей);
    все `Beam` ширины дают `1.432487` — gap `6.11%`; B&B находит оптимум, но
    не доказывает до `10^7`; MIP доказывает за ~24 ms.
- Дополнительно на `small-1..3`: B&B Unconstrained доказывает оптимум при
  `10^4` узлов; `Beam width=32` совпадает с `OPT_pool` на всех трёх; при этом
  `small-2` даёт gap `31.02%` для `width=1/8`, `small-3` — `7.26%` для
  `width=1` и `14.35%` для `width=8` (ширина 8 хуже ширины 1), `width=32`
  закрывает gap до нуля.
- Доля инстансов, где B&B Unconstrained (`threads=1`) доказал оптимальность:
  **8/11** на каждом бюджете `10^4..10^7` — `tiny-1..4`, `small-1..3`,
  `competition`; на `control`, `k8`, `overload` доказательства нет ни при
  каком бюджете до `10^7` (рост бюджета не увеличивает долю доказанных).
  Parallel-строки демонстрируют ту же картину (и помечены non-deterministic).
- Совпадение `OPT_pool` с `Beam`: `width=1` — 5/11 сценариев, `width=8` —
  7/11, `width=32` — 9/11; `control` и `overload` не закрываются ни одной
  шириной (`6.11%`), `k8` достигается уже при `width=1`.
- `scaling-*` (полный `--all`): `scaling-10` — все решатели дают оптимум;
  `scaling-25` — Beam gap `13.14–17.31%`, B&B не доказывает при `10^7`
  (находит оптимум), MIP `24.7 ms`; `scaling-50` — Beam gap `2.29%`, B&B
  доказывает за 848 246 узлов (~56.6 ms), MIP `59.1 ms`; `scaling-75` —
  Beam gap `56.08%`, B&B с исчерпанным бюджетом даёт `1.283327` (gap
  `139.57%`), MIP `26.1 ms`; `scaling-100` — Beam `width=1` уже оптимум,
  B&B с исчерпанным бюджетом даёт `1.619993` (gap `76.84%`), MIP `27.4 ms`.
- MIP: primary `highs-native` — **16/16** `Optimal`/`ProvenOptimal` на полном
  `--all` (и 11/11 на основном наборе); cross-check `ortools-scip` на
  `tiny-*`/`small-*` — **7/7** совпадение `OPT_pool`/статуса; невалидных строк
  и предупреждений `WARN: Mlu < OPT_pool - eps` нет (197/197 и 283/283
  `validation=ok`).
- Где MIP заметно лучше: на `control`, `k8`, `overload` он доказывает
  оптимум за ~23–25 ms, тогда как B&B не доказывает его при `10^7` узлов;
  на `small-2/3` MIP лучше узкого Beam (`15.7–30.2 ms`), но B&B доказывает
  оптимум уже при `10^4` узлах и часто быстрее. На `tiny`/`competition` B&B
  и Exhaustive дают оптимум практически мгновенно.

### 2. Решения по данным

- **Bounded Best-First / Layered Beam:** да, прототипирование имеет смысл для
  крупных сценариев: на `control`/`overload` gap Beam `6.11%` при всех
  ширинах, а B&B не доказывает оптимум до `10^7`; на `scaling-75` gap Beam
  `56.08%`, B&B с исчерпанным бюджетом даёт `139.57%` gap; на `scaling-25`
  Beam gap `13.14–17.31%`; на `small-2/3` `width=8` даёт gap
  `31.02%/14.35%` (хотя `width=32` и B&B закрывают его). Оговорка: HiGHS MIP
  уже доказывает `OPT_pool` на всех 16 сценариях полного `--all` за ~15–59 ms,
  поэтому приоритет эвристик зависит от ограничений продакшн-среды (если MIP
  доступен и приемлем по времени, улучшение эвристик не блокирует использование).
- **Выбор MIP-бэкенда:** выбор HiGHS (`Highs.Native`) по `docs/mip-backend-bench.md`
  подтверждается: primary HiGHS доказал оптимум на всех 16 сценариях полного
  `--all` (11/11 на основном наборе), cross-check OR-Tools SCIP совпал на 7
  `tiny/small`; OR-Tools остаётся для кросс-проверок и как запасной путь.
- **Улучшение пула (`k`):** на `control` и `k8` `OPT_pool` одинаков
  (`0.450015`), поэтому доказательств необходимости увеличивать `k` ради
  снижения `OPT_pool` нет; `k=8` меняет поведение Beam (`width=1` сразу
  достигает оптимума), но отдельный эксперимент с альтернативными путями/`k`
  остаётся низкоприоритетным.
- **Constrained-режим B&B:** для gap/оптимизации не нужен; на `overload`
  `OPT_pool=1.350046 > 1`, `Feasible=false`, а constrained-режим по контракту
  даёт `Infeasible` (проверено тестами) и намеренно исключён из gap-строк.
  Оставить только как явный режим проверки выполнимости, не как default и не в
  основных строках gap.
- **CI-гейт по gap:** пока не вводить; сначала нужны повторы (`repeats >= 3`),
  стабилизация набора сценариев и прогон `scaling-*`; это отдельное решение
  после стабилизации.

### 3. Ограничения и проверка повторов

- Основные таблицы — `repeats=1` (один прогон на строку); времена MIP/B&B
  являются одиночными измерениями и зависят от JIT/загрузки машины. Первый
  MIP-worker на `tiny-1` показывает выброс прогрева (`573 ms` HiGHS,
  `734 ms` SCIP), последующие `tiny/small/scaling` — `15–59 ms`.
- Ручной `--repeats 3` (591 строка, `artifacts/oracle-compare-manual/optimality-gap-20261221-210416`)
  подтвердил воспроизводимость решений: все 197 групп совпали по
  `status`/`proven`/`Mlu`/`LB`; расхождений MLU/статуса нет.
- Основной набор — 11 сценариев (`tiny-1..4`, `small-1..3`, `competition`,
  `control`, `k8`, `overload`); ручной полный `--all` добавил
  `scaling-10..100` (283 строки, 16 сценариев) — см. отдельную таблицу выше.
- `time_limit=5s` на этих инстансах не был активен: все MIP-строки (включая
  `scaling-*`, максимум ~59 ms) доказали оптимум быстрее 5s, поэтому кривая
  `LB` при лимите на данных сценариях не проявилась; жёсткий time-limit стресс
  требует более крупных/искусственно затруднённых сценариев.
- Полный объединённый CSV основного набора (197 строк):
  `artifacts/oracle-compare/optimality-gap-stage7-combined.csv`; ручные
  артефакты — в `artifacts/oracle-compare-manual/optimality-gap-*` (не
  коммитятся).

## Вывод

Первый фактический прогон `optimality-gap` (11 сценариев/197 строк, плюс
ручной полный `--all` 16 сценариев/283 строки и `--repeats 3` 591 строка; все
`validation=ok`, повторы совпали по MLU/статусу/LB) показал: на малых/средних
сценариях (`tiny-*`, `small-*`, `competition`) B&B доказывает оптимум при
бюджете `10^4`, а `Beam width=32` достигает `OPT_pool`; на крупных
(`control`, `k8`, `overload`) `Beam` даёт gap до `6.11%`, B&B не доказывает
оптимум до `10^7`, а HiGHS MIP доказывает его за ~23–25 ms; на
`scaling-25/75/100` B&B с исчерпанным бюджетом может давать плохой incumbent
(gap до `139.57%`), тогда как HiGHS доказывает оптимум на всех 16 сценариях за
~15–59 ms. HiGHS подтверждён как основной MIP-бэкенд, OR-Tools SCIP —
cross-check/fallback; constrained-режим оставлен только для проверки
выполнимости; улучшение пула по `k` по этим данным не требуется. Следующий
кандидат на прототип при необходимости эвристического решения без MIP —
Bounded Best-First / Layered Beam; перед CI-гейтом по gap нужны повторы и
`scaling-*` (ручной прогон уже покрывает их, но для стабильных времен нужны
повторы и отдельное решение).

## Связь с другими отчётами

- [mip-backend-bench.md](mip-backend-bench.md) — выбор и сравнение MIP-backend'ов.
- [solver-algorithms-bench.md](solver-algorithms-bench.md) — алгоритмы эвристик.
- [model.md](model.md) — контракты модели и результата.

