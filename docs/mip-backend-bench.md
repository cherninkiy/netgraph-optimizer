# Сравнение MIP-бэкендов OR-Tools и HiGHS для оракула

## Цель

Сравниваются MIP-бэкенды **OR-Tools** и **HiGHS**, выбранные для оракула
проекта, именно на **path-based MIP-формулировке unsplittable Multi-Commodity
Flow**: для каждого спроса выбирается ровно один путь из фиксированного пула
кандидатов (`y[d,p] ∈ {0,1}`), утилизация каждого ребра ограничена общей
переменной `z` (MLU), цель — минимизировать `z`. Оба бэкенда получают одну и
ту же модель, одни и те же инстансы и одинаковые настройки решателя; сравнение
не подменяется другими постановками (splittable MCF, LP-релаксация, эвристики
Beam/B&B) и не смешивается с ними.

Сравнение отвечает на вопросы: какой бэкенд корректно решает эту MIP-модель и
совпадает с эталонным полным перебором на малых инстансах; на каких размерах
каждый доказывает оптимальность в заданном лимите времени; сколько времени
уходит до первого допустимого решения и до доказательства; какие `LB`
получаются при исчерпании лимита; каковы требования к памяти, платформам,
лицензии и интеграции в тесты/CI. Результат сравнения фиксируется в этом
документе и определяет бэкенд по умолчанию для оракула (`MipOracleSolver`) и
для отчёта [optimality-gap-bench.md](optimality-gap-bench.md). Сам измеритель качества решений
относительно оптимума и единый контур сравнения решателей описаны в
[optimality-gap-bench.md](optimality-gap-bench.md) и в плане реализации.

## Формулировка модели

Модель строится один раз из `McfInstance` (`Graph`, `Demands`,
`PathCandidate[][]`) и для обоих бэкендов использует одни и те же
коэффициенты в `double`.

Переменные:

- `y[d,p] ∈ {0,1}` — спрос `d` использует путь `p` из своего пула;
- `z ≥ 0` — MLU (максимальная утилизация линка).

Ограничения:

- `∑_p y[d,p] = 1` для каждого спроса `d`;
- для каждого ребра `e`:
  `∑_{d,p: e∈p} load(d,p,e) · y[d,p] − z ≤ 0`,
  где `load(d,p,e) = RequiredBandwidth_d / Bandwidth_e` — доля утилизации
  ребра (при повторном прохождении ребра в пути учитываются все вхождения);
- латентность: пул уже отфильтрован по `MaxLatency` при корректной семантике
  `Link.Latency` (см. [model.md](model.md)); ограничение по латентности в
  базовую модель не добавляется;
- `z ≤ 1` в базовую модель не добавляется: целевая функция — безусловная
  минимизация MLU, `Feasible = (MLU ≤ 1)`; constrained-вариант с `z ≤ 1`
  сравнивается отдельно, если он нужен для B&B.

Целевая функция: `min z`.

Модель, размерность (`#vars`, `#rows`), коэффициенты и RHS должны быть
идентичными для обоих бэкендов (см. «Условия честного сравнения»). Оракул по
построению решает задачу по пулу и даёт `OPT_pool`, а не оптимум по всей сети.

## Сравниваемые бэкенды

| Бэкенд | Вариант | Как подключается | Статус проверки (спайк 2026-12-18) |
|---|---|---|---|
| OR-Tools | SCIP | `Google.OrTools` 9.15.6755 (net8.0/net462, совместим с net10.0), in-process; runtime-пакеты win-x64/linux-x64/linux-arm64/osx-* | **Проверено:** restore на net10.0/win-x64, тестовая MIP решена: `OPTIMAL`, obj=0.2; доступны `SetTimeLimit`, `SetSolverSpecificParametersAsString`, `SetHint`, `Objective.BestBound`, `NumVariables/NumConstraints` |
| OR-Tools | CBC | то же (`Google.OrTools` 9.15.6755) | **Проверено:** тестовая MIP решена: `OPTIMAL`, obj=0.2; тот же C#-интерфейс |
| HiGHS | standalone .NET | `Highs.Native` 1.16.1 (ERGO-Code, MIT, .NET Standard 2.0, 23.18 MiB; runtimes win-x64/linux-x64/linux-arm64/arm/win-arm64/win-x86/osx-*) | **Проверено:** restore на net10.0/win-x64, `readModel(MPS)` → `kOptimal`, obj=0.2, dual=0.2, MipGap=0; API `setOptionValue`, `run`, `GetModelStatus`, `getInfo`, `getSolution`, `setSolution` |
| HiGHS | standalone CLI | официальный релиз HiGHS v1.16.1 (GitHub): `highs-1.16.1-x86_64-windows-mit.zip` (6.2 MB), `highs-1.16.1-x86_64-linux-gnu-static-mit.tar.gz` (8.5 MB); MIT | **Проверено (win-x64):** `highs.exe --version` → 1.16.1, MPS решён: `Status Optimal`, primal/dual 0.2, solution file; CLI-опции `--model_file`, `--time_limit`, `--threads`, `--solution_file`, `--options_file`; `mip_rel_gap` — через options file. Linux-бинарник не запускался (наличие релиза проверено) |
| HiGHS | через OR-Tools | — | **Недоступно в OR-Tools 9.15.6755:** C#-обёртка `LinearSolver` экспортирует `SCIP_MIXED_INTEGER_PROGRAMMING`, `CBC_MIXED_INTEGER_PROGRAMMING`, `SAT_INTEGER_PROGRAMMING`; `HIGHS` в enum отсутствует — строка снимается |

Версии бэкендов и библиотек фиксируются до прогона и указываются в разделе
«Окружение». Если бэкенд недоступен на стенде, это фиксируется как отдельный
результат с причиной, а не скрывается.

### Спайк доступности (2026-12-18)

Условия: Windows x64, .NET SDK 10.0.404, target `net10.0`; временные проекты
вне репозитория; одинаковый минимальный MPS (2 binary `y`, continuous `z`,
assignment + link-ограничение, оптимум 0.2 — проверка `ExhaustiveSolver`-стиля).

**OR-Tools 9.15.6755** (последняя стабильная на NuGet; 10.0.0-rc.1 — prerelease):
- лицензия Apache-2.0; core-пакет ~1.4 MB, но зависимости тянут runtime-пакеты
  для всех платформ (`win-x64` ~20.0 MB, `linux-x64` ~25.2 MB, а также
  linux-arm64/osx-arm64/osx-x64) и `Google.Protobuf` 3.33.1;
- `Solver.CreateSolver("SCIP")` и `"CBC"` возвращают рабочие солверы, тестовая
  MIP решается `OPTIMAL` с obj=0.2;
- для оракула доступны статус, objective, `BestBound` (dual bound), time limit,
  hint (`SetHint`), solver-specific parameters; статусы/списки переменных;
- HiGHS в C#-обёртке 9.15 отсутствует.

**HiGHS 1.16.1** (релиз GitHub от 2026-12-02; MIT):
- `Highs.Native` 1.16.1 (ERGO-Code, .NET Standard 2.0, MIT): `.NET`-сборка
  ~27 KB + нативные `highs.dll` (~13.3 MB win-x64), `highs.so` (~7.3 MB
  linux-x64) и др.; NuGet-пакет ~23.18 MiB;
- C# API: `HighsLpSolver` + `readModel` (MPS), `setOptionValue`/`setStringOptionValue`,
  `run`, `GetModelStatus` (`kOptimal`, `kTimeLimit`, `kInfeasible`, ...),
  `getInfo` (`ObjectiveValue`, `DualBound`, `MipGap`, `NodeCount`,
  `PrimalSolutionStatus`), `getSolution`, `setSolution` (warm start);
  поддерживаются `time_limit`, `mip_rel_gap`, `mip_abs_gap`, `threads`,
  `presolve`, `output_flag`; замечено deprecation-предупреждение для
  `setOptionValue(string,string)` (предлагается `setStringOptionValue`);
- standalone CLI v1.16.1 также решает MPS (`--model_file`, `--time_limit`,
  `--threads`, `--solution_file`, `--options_file`) и пишет solution/status;
  Windows-архив проверен фактически, Linux-архив — по наличию релиза
  (запуск Linux-бинарника — задача CI-job/стенда).

**Вывод спайка:** оба бэкенда доступны и работоспособны на `net10.0/win-x64`.
Для HiGHS основной путь для адаптера — `Highs.Native` (in-process: нет
процесса/парсинга MPS, есть dual bound и `setSolution`), CLI оставить
запасным/внешним runner'ом для MPS-воспроизводимости. Для OR-Tools —
`Google.OrTools` с SCIP/CBC. Основной CI не должен требовать нативных
MIP-библиотек; проверка на linux-x64 (`Highs.Native`/CLI и OR-Tools) —
отдельная CI-job этапа 5.

**Ограничение совместного использования (обнаружено при 3.3):**
`Google.OrTools.runtime.win-x64` и `Highs.Native` оба содержат
`runtimes/win-x64/native/highs.dll` с разными версиями/ABI (8.5 MiB vs
13.3 MiB). Если оба пакета попадают в один output/процесс, один
перезаписывает другой, и OR-Tools падает при загрузке
`google-ortools-native.dll`: `DllNotFoundException` / `0x8007007F`
(«procedure not found»). Поэтому адаптеры вынесены в отдельные проекты
`NetGraph.Oracle.OrTools` и `NetGraph.Oracle.Highs`; общие контракты,
`MipModelBuilder` и `MipOracleSolver` — в `NetGraph.Oracle`. Прогоны
сравнения бэкендов следует выполнять в изолированных процессах/приложениях
(один native-пакет на процесс). Для HiGHS-адаптера используется `passMip`
(`passLp` игнорирует integrality и решает LP-релаксацию) и
`setStringOptionValue`.

### Участники и версии (этап 4.1, зафиксировано 2026-12-20)

Участники сравнения и фактические параметры подключения (проверено на
`net10.0`/win-x64; размеры — фактические `.nupkg` и извлечённых файлов из
локального NuGet cache, а не оценки):

| Участник | Версия | Подключение / проект | Лицензия | Платформы (runtime-пакеты) | Размер (факт) | Статус проверки |
|---|---|---|---|---|---|---|
| OR-Tools / SCIP | `Google.OrTools` 9.15.6755 | `src/NetGraph.Oracle.OrTools`, `OrToolsMipBackend("SCIP")`, in-process MIP через C# `LinearSolver` | Apache-2.0 | win-x64, linux-x64, linux-arm64, osx-x64, osx-arm64 (пакеты `Google.OrTools.runtime.*`) | core `.nupkg` 1.4 MiB (extracted 5.95 MiB); `runtime.win-x64` `.nupkg` 20.02 MiB (extracted 70.68 MiB); `runtime.linux-x64` `.nupkg` 25.22 MiB (extracted 68.07 MiB); зависимость `Google.Protobuf` 3.33.1 (BSD-3-Clause, `.nupkg` 1.35 MiB) | **Проверено:** Oracle-тесты SCIP 4/4 (tiny/small), `OPT_pool` совпадает с `ExhaustiveSolver`, warm start, `RunInfo`; linux-x64 runtime присутствует, запуск — CI-job этапа 5 |
| OR-Tools / CBC | то же (`Google.OrTools` 9.15.6755) | тот же проект, `OrToolsMipBackend("CBC")`, in-process | Apache-2.0 | те же runtime-пакеты | те же пакеты/размеры, что для SCIP | **Проверено:** Oracle-тесты CBC 4/4 (tiny/small), паритет с `ExhaustiveSolver`, warm start, `RunInfo`; linux-запуск — этап 5 |
| HiGHS / `Highs.Native` | `Highs.Native` 1.16.1 (ERGO-Code/HiGHS 1.16.1) | `src/NetGraph.Oracle.Highs`, `HighsMipBackend`, in-process через `passMip` (hint — `setSolution`); **основной путь HiGHS** | MIT | win-x64, linux-x64, linux-arm64, linux-arm, win-arm64, win-x86, osx-x64, osx-arm64 | NuGet `.nupkg` 23.18 MiB (extracted 64.28 MiB); native `win-x64/highs.dll` 12.7 MiB, `linux-x64/highs.so` 6.9 MiB | **Проверено:** Oracle-тесты HiGHS 4/4 (tiny/small), `passMip` даёт integer-решения, паритет с `ExhaustiveSolver`, warm start, `RunInfo`; linux-запуск — этап 5 |
| HiGHS / CLI | HiGHS v1.16.1 (официальный релиз GitHub) | внешний `highs`/`highs.exe` через MPS; запасной/внешний runner, **не основной адаптер** | MIT | win-x64 (zip 6.2 MB), linux-x64 static-mit (tar.gz 8.5 MB) | архив win-x64 6.2 MB; архив linux-x64 8.5 MB; бинарник в репозиторий не входит | **Проверено в спайке (win-x64):** `highs.exe --version` → 1.16.1, MPS решён (`Status Optimal`, primal/dual 0.2); Linux-бинарник не запускался; в текущем `HighsMipBackend` не используется |
| HiGHS через OR-Tools | — | `Google.OrTools` 9.15.6755 | — | — | — | **Недоступно:** в C#-обёртке `LinearSolver` 9.15.6755 нет solver id `HIGHS` (есть SCIP/CBC/SAT); строка снята, HiGHS им не подменяется |

Оба рабочих участника (`OR-Tools` SCIP/CBC и `HiGHS.Native`) доступны на
`net10.0`/win-x64; других исключённых участников нет. Из-за конфликта native
`highs.dll` (см. ниже) `NetGraph.Oracle.OrTools` и `NetGraph.Oracle.Highs`
собираются в отдельных проектах; прогоны сравнения должны выполняться в
изолированных процессах/приложениях (один native-пакет на процесс). Версии
пакетов фиксированы на момент 4.1 и не меняются во время прогонов этапа 4;
проверка linux-x64 остаётся задачей CI-job этапа 5.

## Условия честного сравнения

- Один и тот же `McfInstance` (граф, спросы, пул кандидатов), одни и те же
  seed'ы и параметры генерации для всех строк.
- Одна и та же MIP-модель: коэффициенты, строки, границы, integrality и
  целевая функция строятся из общего `MipModel`/`MipModelBuilder`; для
  CLI-варианта это тот же MPS-файл, полученный из того же `MipModel`. Перед
  прогоном проверяется совпадение размерности и коэффициентов (хэш/побайтовое
  сравнение или тест эквивалентности моделей).
- Одинаковые настройки решателя по умолчанию: `time_limit`, `relative_gap`,
  `threads` (основной прогон — `threads = 1`, отдельно — многопоточный),
  presolve — по умолчанию бэкенда, без специального отключения; warm start в
  основном прогоне не используется, отдельные строки — с `InitialAssignment`.
- Для внешнего CLI отдельно учитываются и публикуются: время записи MPS,
  время чтения/загрузки модели решателем, время собственно решения. Для
  in-process бэкенда — время сборки модели в API, время решения. Сравнение
  «solver time» и «end-to-end time» не смешивается.
- Процессы/строки запускаются изолированно; перед замером — прогрев JIT/CLR
  (где применимо), сброс GC для managed-части; порядок бэкендов чередуется
  между повторами, чтобы снизить влияние нагрева/фоновых задач.
- Повторы: не менее 5 (для неустойчивых/долгих — по возможности 3), в отчёте
  указываются median, min/max (или mean/stddev), а также число таймаутов и
  ошибок. Единичный прогон не является основанием для вывода.
- Генерация графа, спросов и кандидатов не входит в измеряемое время; она
  выполняется один раз на сценарий и переиспользуется.
- `Mlu` результата всегда пересчитывается через `MluEvaluator` (источник
  истины) по `PathCandidate.Edges` из `graph` (`RequiredBandwidth /
  link.Bandwidth`), а не суммированием `PathCandidate.Loads`; `Loads` — только
  `float`-кэш для солверов. `z` модели сохраняется отдельно как `MluModel`.

### Фиксация численной политики в результате

`SolverResult.RunInfo` (`SolverRunInfo`) сохраняет для каждого прогона:
`Backend`, `Version`, `Threads`, `TimeLimit`, `RelativeGap`, `EpsAbs`,
`EpsRel`, `ModelVariables`, `ModelRows`, `TerminationReason`,
`WarmStartHintProvided`. `MipNumericalPolicy` задаёт тестовый профиль
(`Threads = 1`, `RelativeGap = 0`), валидирует опции (`Threads >= 1`,
конечный `RelativeGap >= 0`, положительные лимиты) и проверяет gap по
каноническим `ModelTolerances`. `ProvenOptimal = true` выставляется только
при `Status = Optimal`, `RelativeGap = 0` и `|objective - best_bound|` в
пределах `EpsAbs`/`EpsRel`; иначе результат помечается `Feasible`, а
`LowerBound` берётся из `best_bound`. `MluModel` (`z`) не участвует в
сравнении качества — только диагностика и `LowerBound`.

## Сценарии

Параметры и seed'ы фиксируются до прогона; набор не меняется после просмотра
результатов.

| Сценарий | Назначение | Параметры |
|---|---|---|
| `tiny-*` | Совпадение с `ExhaustiveSolver`, проверка статусов/оптимума | 4–8 узлов, 2–5 спросов, `k` 2–4, произведение пулов ≤ 100 000 |
| `small-*` | Доказуемый оптимум за секунды, сравнение времени | малые/средние инстансы с ограниченным произведением пулов |
| `control` | Контрольный сценарий проекта | 50 узлов, 120 доп. рёбер, 60 потоков, `k=5`, seed графа 42, seed трафика 42 |
| `competition` | Высокая конкуренция за общие линки | 6 узлов `0..5`: цепочка `0-1-2-3-4`, рёбра `1-2` и `2-3` с `Bandwidth = 150` (остальные линки цепочки — 300), обход `0-5-4` с `Bandwidth = 300`, `Latency = 1`, `Cost = Latency`; 4 потока `RequiredBandwidth = 60`, `MaxLatency = 1000`: `0→4`, `1→4`, `0→3`, `2→4`; `k = 3` |
| `k8` | Влияние размера пула | граф/трафик `control`, `k=8` |
| `overload` | Поведение при `MLU > 1` | точная копия `control` (seed 42), у всех спросов `RequiredBandwidth *= 3`, `MaxLatency` не меняется |
| `scaling-*` | Граница применимости по размеру | серия заранее заданных размеров (узлы/потоки/`k`) до целевых и выше |

Лимиты времени: не менее двух значений (например, `5s` и `60s`) для одного и
того же сценария, чтобы увидеть и incumbent/LB при лимите, и доказательство
оптимума там, где оно достижимо.

## Матрица прогонов

| Бэкенд | Вариант | Сценарий | `time_limit` | `threads` | Warm start | Повторы |
|---|---|---|---:|---:|---|---:|
| OR-Tools | SCIP | все из набора | 5s / 60s | 1 | нет | ≥5 |
| OR-Tools | SCIP | `control`, `scaling-*` | 5s / 60s | auto | нет | ≥3 |
| OR-Tools | CBC | все из набора | 5s / 60s | 1 | нет | ≥5 |
| HiGHS | standalone | все из набора | 5s / 60s | 1 | нет | ≥5 |
| HiGHS | standalone | `control`, `scaling-*` | 5s / 60s | auto | нет | ≥3 |
| OR-Tools | SCIP | `control` | 60s | 1 | Beam incumbent | ≥3 |
| HiGHS | standalone | `control` | 60s | 1 | Beam incumbent | ≥3 |

Строки с warm start и многопоточностью помечаются как дополнительные и не
заменяют основной воспроизводимый прогон. Если отдельные сценарии слишком
велики для доказательства оптимума за 60s, они всё равно входят в отчёт как
результат с `feasible`/`LB`, а не исключаются.

## Метрики

### Корректность

- статус завершения (`optimal`, `feasible`/time limit, `infeasible`,
  `unknown`/ошибка) и `ProvenOptimal`;
- согласие бэкендов между собой и с `ExhaustiveSolver` на `tiny-*`/`small-*`
  по `OPT_pool` в пределах `eps`;
- `MluEvaluated` (через `MluEvaluator`) и `MluModel` (`z`), их расхождение;
- `LowerBound` (dual bound) при лимите и его согласованность:
  `LowerBound ≤ incumbent + eps`;
- валидность назначения через `SolutionValidator`;
- в базовой модели (без `z ≤ 1`) статус `infeasible` допустим только при
  пустом пуле хотя бы у одного спроса; `infeasible` при непустом пуле —
  ошибка модели/бэкенда, фиксируется явно, а не как обычный результат.

### Производительность

- время сборки/загрузки модели, записи/чтения MPS (где применимо);
- время решения (wall-clock) и, если бэкенд отдаёт, solver-reported time;
- время до первого допустимого решения (incumbent) и до доказательства
  оптимальности;
- end-to-end время (сборка модели + решение);
- число раскрытых узлов/B&B-итераций, если доступно через API;
- поведение на `time_limit`: успел ли бэкенд вернуть incumbent и/или bound.

### Память и ресурсы

- пиковый RSS/working set процесса (для CLI — процесс решателя, для
  in-process — процесс теста/бенчмарка; указывать, что именно измерялось);
- размер нативных библиотек/пакета и время restore/загрузки;
- `Allocated` BenchmarkDotNet для managed-части не путать с памятью
  нативного решателя и не подменять им RSS.

### Надёжность и применимость

- доля таймаутов, ошибок, падений, невалидных/недоказанных результатов;
- детерминизм: одинаковый `OPT_pool`/статус при повторных запусках с
  `threads = 1`; для многопоточных прогонов — пометка о возможной
  недетерминированности;
- поддержка warm start/подсказок, лимитов по времени/узлам, извлечения dual
  bound;
- лицензия, поддерживаемые платформы (win-x64, linux-x64), совместимость с
  `net10.0`, размер и сложность интеграции в CI.

## Критерии выбора

Бэкенд для оракула выбирается по данным, без заранее назначенного победителя:

1. **Корректность обязательна:** совпадение с `ExhaustiveSolver` на малых
   инстансах, валидность результатов, корректные статусы и bounds.
2. **Способность доказывать оптимум** на целевых сценариях в разумном лимите
   времени (доля доказанных `OPT_pool`).
3. **Время до первого решения и до доказательства**, устойчивость на
   повторах; при лимите — качество `LB` и incumbent.
4. **Надёжность и воспроизводимость** (таймауты, падения, детерминизм).
5. **Применимость:** платформа/CI, лицензия, размер зависимости, наличие
   warm start и dual bound.

Если бэкенды близки по времени и качеству в пределах шума, это фиксируется как
отсутствие значимого различия; выбор тогда определяется применимостью
(интеграция, лицензия, платформы). Результат выбора и запасной вариант
(например, MPS + внешний CLI) записываются в выводе.

## Результаты

Заполнить после реализации и фактических прогонов. Не подставлять прогнозы,
оценки по документации или результаты других проектов.

### Сводка по бэкендам

| Бэкенд | Вариант | Версия | Сценарии | Доказано `OPT_pool` | Median solve, ms | Median time-to-proof, ms | Peak RSS | Ошибки/таймауты | Лицензия/платформы |
|---|---|---|---:|---:|---:|---:|---:|---:|---|
| OR-Tools | SCIP | — | — | — | — | — | — | — | — |
| OR-Tools | CBC | — | — | — | — | — | — | — | — |
| HiGHS | standalone | — | — | — | — | — | — | — | — |

### Модель и проверка эквивалентности

| Проверка | OR-Tools | HiGHS | Результат |
|---|---|---|---|
| Совпадение `#vars`/`#rows` и коэффициентов | общая `MipModel` (`MipModelBuilder`) | `MipModelBuilder` + MPS-экспорт из `MpsModelWriter` (тот же `McfInstance`/options) | **Предпроверка 4.2 выполнена:** точное совпадение переменных, границ, integrality, objective, строк, коэффициентов и RHS в `MipModelMpsEquivalenceTests` (3 конфигурации, вкл. latency/UP z/warm start) |
| `tiny-*` == `ExhaustiveSolver` | SCIP 5/5, CBC 5/5 (`tiny-1..4`, `small-1`) | 5/5 (`tiny-1..4`, `small-1`) | **Предпроверка 4.2 выполнена:** `OPT_pool` совпадает в пределах eps, назначение валидно (`SolutionValidator`), warm start/`RunInfo` проверены |
| `control`: `OPT_pool`/incumbent и `LB` | — | — | не выполнен (нужен прогон 4.3 в изолированных процессах) |
| `time_limit`: статус, incumbent, `LB` | unit-маппинг `Feasible/BestBound` | unit-маппинг `Feasible/BestBound` | маппинг статуса/incumbent/best_bound и `RunInfo.TimeLimit`/`TerminationReason` проверен unit-тестом; реальный time limit на `control` — 4.3 |

Статус предварительных проверок 4.2 (2026-12-18): спайк 3.5 завершён,
подключение обоих бэкендов рабочее; общая модель и MPS эквивалентны по
каноническому составу; на `tiny-*` оба бэкенда дают `OPT_pool`, совпадающий с
`ExhaustiveSolver`, и проходят валидатор; извлечение статуса/incumbent/
`best_bound`/`threads`/`time_limit`/`relative_gap`, наличие и отсутствие
warm start проверены тестами. Прогон реальных лимитов времени/`control` и
повторов — этап 4.3.

### Детально по сценариям

| Сценарий | Бэкенд | `time_limit` | `threads` | Статус | `OPT_pool`/incumbent | `LowerBound` | Gap к `OPT_pool` | Solve ms | Time-to-first ms | Time-to-proof ms | `MluEvaluated` vs `MluModel` | Валидация |
|---|---|---:|---:|---|---:|---:|---:|---:|---:|---:|---|---|
| — | — | — | — | — | — | — | — | — | — | — | — | — |

### Масштабирование

| Сценарий | Размерность (`#vars`/`#rows`) | Бэкенд | `time_limit` | Статус | Solve ms | Доказано | `LowerBound` |
|---|---|---:|---:|---|---:|---|---:|
| — | — | — | — | — | — | — | — |

**Окружение (спайк/текущие проверки; этап 4.1):** ОС — Windows x64
(`Microsoft Windows NT 10.0.19045.0`); CPU — `AMD Ryzen 7 4800H with Radeon
Graphics`; .NET SDK — `10.0.404`, runtime — `Microsoft.NETCore.App 10.0.15`,
target — `net10.0`; OR-Tools — `Google.OrTools` 9.15.6755 (SCIP/CBC);
HiGHS — `Highs.Native` 1.16.1 (in-process, `passMip`), CLI v1.16.1 — запасной
внешний runner; параметры решателей для тестового профиля — `threads = 1`,
`relative_gap = 0` (`MipNumericalPolicy`); дата фиксации участников —
2026-12-20. Параметры и стенд сравнительных прогонов этапа 4 (time limit,
повторы, RSS) фиксируются отдельно перед запуском; Linux-проверка — задача
CI-job этапа 5.

**Спайк доступности (зафиксировано до прогонов):** 2026-12-18, Windows x64,
.NET SDK 10.0.404, target `net10.0`; проверены OR-Tools 9.15.6755 (SCIP/CBC,
`Google.OrTools`, Apache-2.0) и HiGHS 1.16.1 (`Highs.Native` 1.16.1 MIT и CLI
`highs.exe` v1.16.1 MIT); подробности — в разделе «Спайк доступности» выше.
Linux-проверка (`Highs.Native`/CLI, OR-Tools) остаётся задачей CI-job этапа 5.

**Правило допустимости и целевая функция:** path-based MIP unsplittable MCF,
безусловная минимизация MLU по пулу кандидатов, `Feasible = (MLU ≤ 1)`;
ссылка на [model.md](model.md).

**Вывод и выбранный бэкенд:** не заполнены. Указать, какой бэкенд становится
основным для `MipOracleSolver`/тестов/CI, какой — запасным/для кросс-проверок,
и какие ограничения остаются (размеры, где оптимум не доказывается, платформы).

## Связь с другими отчётами

- [model.md](model.md) — формальная постановка, семантика `Cost`/`Latency`,
  `MLU ≤ 1`, пул кандидатов.
- [optimality-gap-bench.md](optimality-gap-bench.md) — сравнение эвристик (Beam, B&B) и MIP с
  `gap` относительно `OPT_pool`; использует выбранный по этому отчёту бэкенд.
- [solver-algorithms-bench.md](solver-algorithms-bench.md),
  [shortest-path-bench.md](shortest-path-bench.md),
  [beam-scratch-bench.md](beam-scratch-bench.md) — отдельные эксперименты,
  результаты которых не смешиваются с данным сравнением.


