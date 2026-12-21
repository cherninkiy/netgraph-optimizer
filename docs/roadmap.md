# NetGraph Rebalance — концептуальный roadmap

## Позиционирование

**NetGraph Rebalance** — отдельный исследовательский проект об эластичной
перебалансировке трафика с минимумом disruption: выбор маршрутов на
последовательности снапшотов с явной ценой миграции.

Это **не** расширение `netgraph-optimizer`, не RAN handover и не data-plane
load balancer. `netgraph-optimizer` (frozen baseline) даёт проверенную
статическую базу: CSR-граф, k-shortest paths, `PathPool`, `MluEvaluator`,
статические солверы, `Exhaustive`/MIP-оракул и семантику MLU. Rebalance
добавляет временну́ю ось, миграции, λ-ось и собственные алгоритмы/оракул.

## Ядро концепции

- **Снапшот `t`:** граф `G_t`, потоки `D_t`, пул кандидатов
  `P_t(d) = KShortestPaths(d) ∪ {A_{t-1}(d), если путь валиден}`. Старый путь
  добавляется в пул всегда, если он валиден, — иначе «keep if it works»
  невозможно.
- **Назначение `A_t`:** один путь на поток; `Feasible_t = (MLU_t <= 1)`,
  перегрузка `MLU > 1` допустима и не является отдельным ограничением модели.
- **Миграции:** для общих потоков `D_t ∩ D_{t-1}` различаются *forced*
  (старый путь стал невалиден) и *optional* (валиден, но выбран другой).
  Forced-миграции — константа для перехода `t-1 → t`, не зависящая от
  алгоритма; это sanity-check корректности.
- **Churn:** доля мигрировавшего трафика среди общих потоков, `[0, 1]`;
  дополнительно считаются `optional_churn`, счётчики миграций и `stability`.
- **Цель:** `minimize [ MLU(A_t) + λ · churn_t(A_t, A_{t-1}) ]`.
  `λ` безразмерна: `λ=0` — чистая минимизация MLU (tie-break в пользу
  сохранения старого пути), `λ=∞` — мигрировать только forced.
- **Режим:** online, myopic one-step. Offline horizon/MPC — future work.
- **Сравнение:** Pareto frontier `(MLU, churn)` по сетке `λ`, а не один
  произвольно выбранный `λ`.

## Scope и non-goals

**В scope v0.1–v1.0:** дискретные снапшоты и timeline-сценарии, бинарный выбор
пути, capacity/MLU, forced/optional миграции, churn, k-shortest + предыдущий
путь, λ-sweep, single-step/trajectory оракул, воспроизводимые бенчмарки.

**Вне scope:** RAN handover, splittable flows, segment routing/MPLS, предикция
спроса, real-time control plane, sub-second granularity, execution ordering
миграций (порядок применения без транзиентных перегрузок), per-link migration
cost, offline horizon в v0.1.

## Вехи

### v0.1 — Semantics + baselines + oracle (MVP)

- Зафиксировать `semantics.md` (snapshot, timeline, assignment, forced/optional
  миграции, churn, `MLU + λ·churn`, tie-breaking) и `scope.md`.
- `Core`: типы `Snapshot`, `Timeline`, `Assignment`, `Migration`, `Churn`.
- Baseline-солверы: `AlwaysRecompute` (`λ=0`, ссылка на статический солвер
  `netgraph-optimizer`) и `NeverMigrate` (`λ=∞`).
- `ExhaustiveOracle` single-step + sanity-проверки и `InstanceCatalog V2`
  (отдельный от V1, заморожен до просмотра результатов).
- Тесты семантики, инвариантов, оракула и baseline; первый λ-sweep на малых
  инстансах.

**Критерий успеха:** при `λ=0` оракул совпадает с оракулом
`netgraph-optimizer`; `NeverMigrate` строго лучше по churn и хуже по MLU хотя
бы на одном инстансе; forced-миграции одинаковы у всех алгоритмов; инварианты
зелёные.

### v0.2 — Migration-aware Beam

- `MigrationAwareBeamSolver`: состояние = частичное назначение + накопленные
  MLU/churn, score `MLU + λ·churn`, ширина `beamWidth` (default 8).
- Тесты: совпадение с оракулом на малых при большой ширине, с
  `AlwaysRecompute` при `λ=0`, с `NeverMigrate` при `λ=∞`, детерминизм.
- Бенчмарк: Beam vs baselines по λ-sweep.

**Критерий успеха:** Beam доминирует оба baseline на Pareto frontier хотя бы в
одном сценарии; при достаточной ширине совпадает с оракулом на малых
инстансах.

### v0.3 — Timeline + Pareto

- Multi-step сценарии (`demand-growth`, `demand-shift`, `link-failure`,
  `link-recovery`, `mixed`, `stable`), horizon-метрики.
- Pareto frontier `(MLU, churn)` и отчёты `optimality-gap-bench.md`,
  `lambda-axis-bench.md`.

**Критерий успеха:** полный λ-sweep на ≥3 сценариях; явный «knee» на
trade-off; документированная рекомендация `λ` для типового случая.

### v0.4 — Migration-aware B&B (опционально)

- `MigrationAwareBBSolver` с migration-aware lower bound и параллелизмом
  (`Interlocked.CompareExchange` для обновления `_best`).
- Тесты: совпадение с оракулом на малых, улучшение Beam на средних.

### v1.0 — Reproducible reference

- Полный benchmark suite: все сценарии, повторы, статистика.
- `semantics.md` версии 1.0 зафиксирована; pinned seeds, даты и окружение.
- Воспроизводимые отчёты и рекомендации по `λ`/алгоритмам.

## Связь с `netgraph-optimizer`

Переносится через ссылку/пакет: CSR-граф, `BinaryHeap`, `Span<int>`-обход,
`PathPool`, `MluEvaluator`, тесты графа/путей, статические солверы как
baseline. Не переносятся: `docs/*-bench.md` как roadmap, `InstanceCatalog V1`
(заморожен; нужен V2), `NetGraph.Oracle` (в Rebalance — свой
trajectory-aware оракул), текущий CLI-демо.
