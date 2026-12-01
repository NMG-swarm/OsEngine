# BUG-0807 / bug-0805 — P805StopPin: A/B пины UNSPECIFIED на стоп-статусах TInvest

Стенд: console, headless, без сети; коннектор не запускается (`Connect()` не вызывается).
Seam = `P800StreamReplica`: public `AsyncServerStreamingCall<T>(IAsyncStreamReader<T>,…)` ctor,
в `_myOrderStateDataStream` инжектится fake reader; payload — `oneof stop_order_state`
(orders.proto :319). Стрим-пины идут через живой `OrderStateMessageReader` (:5566) и
`ProcessStopOrderStateFromStream` (:5950). R5/R6 — прямые вызовы `GetHistoricalStopOrders` /
`GetStopOrderStatus` / `GetStateFromStopOrderStatus` с fake `CallInvoker` (прецедент T3).

Ожидания пинов = поведение ИСПРАВЛЕННОЙ ветки по ТЗ bug-0805 (review-20261201-017, итерация 2):
на базе стека `fix/bug-0800@3ba8441` (без прод-кода 1a/1b/S3) RED обязательны `R1` и `R5`;
`R2/R3/R4/R6/R7/R8` — characterization/контроли, GREEN на обеих базах.

## База и стек

* база A/B: `fix/bug-0800 @ 3ba8441988cefe78b2781031c61cab2e0e3f9cac` (PR 2381 открыт; верка
  вахты Прораба: `head == канон`, дрейфа tip нет — зафиксировано в карточке bug-0805);
* ветка фикса: `fix/bug-0805` от этой же базы (стек); PR base=`fix/bug-0800` до мержа 0800;
* прод-код фиксов (1a Remove-под-условием, 1b единый guard, S3 continue в истории) пишется
  следующим этапом — этот отчёт фиксирует только пины и RED-матрицу.

## Запуск

```powershell
# 1) клон к нужной базе (RED: fix/bug-0805 @ 3ba8441 без прод-правок; GREEN: та же ветка после 1a/1b/S3)
cd <клон>\.. \App\OsEngine   # путь от корня роли: ../App/OsEngine
git checkout fix/bug-0805
# 2) сборка движка и стенда (гейт свежести: пересобирать стенд --no-incremental после смены базы!)
dotnet build project\OsEngine\OsEngine.csproj --no-incremental -nodeReuse:false
cd <роля>\Artifacts\Tests\bug-0805\P805StopPin
dotnet build P805StopPin.csproj "-p:EngineProjectDir=<клон>\project\OsEngine" --no-incremental -nodeReuse:false
# 3) ГЕЙТ СВЕЖЕСТИ (урок bug-0800): sha256 bin\Debug\net10.0-windows\OsEngine.dll == sha256 движка
#    <клон>\project\OsEngine\bin\Debug\OsEngine.dll; сверить ДО прогона
.\bin\Debug\net10.0-windows\P805StopPin.exe   # exit 0 = GREEN, 1 = RED, 2 = ошибка/таймаут
```

В форк-страховке (`test/bug-0805-pins`, `TestStands/BUG-0805/P805StopPin`) путь к движку
подставляется свойством `EngineProjectDir`; дефолт — relative от корня репозитория.

## Матрица пинов

| Пин | Что закрепляет | База 3ba8441 | Фикс 1a/1b/S3 |
|-----|----------------|--------------|---------------|
| R1.no_event | стрим UNSPECIFIED своего стопа -> `MyOrderEvent=0` (base: 1 шт State=None) | **RED** | GREEN |
| R1.stop_kept | живой стоп НЕ вытеснен из `_activeStopOrders` (base: Remove :6022) | **RED** | GREEN |
| R1.numbers_intact | `_stopOrderNumbers` цел | GREEN | GREEN |
| R1.log_skip_marker | форензик до skip: лог-строка со `NumberMarket` стопа и подстрокой `UNSPECIFIED` (маркерный контракт 1b) | **RED** | GREEN |
| R1.consumed / R1.no_error_logs | читалка съела событие; без Error | GREEN | GREEN |
| R2 | no-over-block: ACTIVE -> 1 событие Active, стоп жив | GREEN | GREEN |
| R3 | no-over-block: CANCELED -> 1 событие Cancel + легитимные вытеснение/чистка | GREEN | GREEN |
| R4 | чужой стоп UNSPECIFIED -> молчание, без исключения, реестры целы | GREEN | GREEN |
| R5.no_none_row / R5.count3 | история: UNSPECIFIED-строки нет (S3 continue), выдача = C,E,X | **RED** | GREEN |
| R5.bc_cancelled / R5.bc_executed / R5.bc_expired / R5.active_filtered | BC форма выдачи легитимных строк | GREEN | GREEN |
| R6.poll_* | S2 fail-closed: UNSPECIFIED -> return None, эмиссия 0, состояние не мутируется | GREEN | GREEN |
| R6.h_* | хелпер H: таблица + Unknown(999)/ALL/Unspecified -> None-sentinel (PR-note) | GREEN | GREEN |
| R7 | Executed -> Enqueue (:6060) + return; живой reader после refetch-ошибки (:8513/:6133) испускает 1 событие Cancel (:6117), вытеснение, `_stopOrderNumbers` цел (characterization асинхронного пути; фиксы ветку не трогают) | GREEN | GREEN |
| R8 | ALL=1 characterization (зеркало S2.C8): 1 событие State=None + вытеснение; guard НЕ шире UNSPECIFIED | GREEN | GREEN |
| R9 (блокер covered) | fallback: стоп только в `_stopOrderNumbers`; UNSPECIFIED -> 0 событий + форензик-маркер + номер цел; в том же стенде ALL(1) -> РОВНО 1 событие None (base: 2 None) | **RED** (`no_event`, `log_skip_marker`, `all_emitted_none`) | GREEN |
| R10 | секвенция UNSPECIFIED -> CANCELED: залипания нет, ровно 1 событие Cancel + вытеснение + чистка (base: None+Cancel = 2) | **RED** (`one_cancel`) | GREEN |
| R11 | Unknown(999) сквозным путём стрима: default None + эмиссия, база==фикс (guard строго ==Unspecified) | GREEN | GREEN |

`R1.log_skip_marker` — маркерный контракт прод-кода: guard обязан звать
`LogOrderInFullLog(order, "<текст с UNSPECIFIED>")` до `return` (ТЗ 1b). Переворот `R8`
(расширение guard'а на ALL=1) запрещён без отдельного решения: ALL=1 — фильтр запроса, в
ответах не бывает (док-чек stoporders.proto :142-149).

## Результаты прогонов

* RED (база 3ba8441, harness dll `A8F9E27B…E0669`): `./red-run-3ba8441.log` —
  `EXIT=1 checks=59 failures=9`: R1.no_event, R1.stop_kept, R1.log_skip_marker, R5.no_none_row,
  R5.count3, R9.no_event (fallback на базе эмитит 1 None через :6066), R9.log_skip_marker,
  R9.all_emitted_none (base: 2 события None), R10.one_cancel (base: None+Cancel). Остальные 50 — GREEN;
* `no_error_logs` скоупнут путь-багом: фоновый NRE connect-пайплайна (`GetPortfolioRecursion`
  :1648, триггер `ServerStatus=Connect` на неинициализированном клиенте) игнорируется явно
  в обработчике `LogMessageEvent`; в дампе `[dump] Error|` он виден — атрибутирован;
* отклонение от буквы ТЗ: R7 «без события» переписан по факту базы — живой `StopOrderExecutionsReader`
  Consumes очередь сразу, refetch без клиента падает (логируется, не Error-тип) и даёт Cancel-событие
  (:6117). Поведение база==фикс, пин characterization;
* GREEN (фикс `7b00532` на `fix/bug-0805`, прод-код 1a+1b+S3, без правок прод-кода ради пинов):
  `./green-run-7b00532.log` — `EXIT=0 checks=59 failures=0`, гейт свежести harness==engine MATCH,
  sha256 `4BDDD7B3…E608` (пересборка --no-incremental на clean 7b00532). Переворот RED->GREEN:
  R1.*, R5.*, R9.* , R10.one_cancel; R11 characterization (база==фикс); R8 без переворота
  (1 событие State=None + вытеснение — guard не шире UNSPECIFIED). R9 подтверждает placement
  guard'а :6048 ПОСЛЕ fallback :6030-6040: «guard только в активной ветке» дал бы FAIL R9.no_event;
* форк-страховка прод-кода: `fix/bug-0805 @ 7b005328088a` в fork, НЕ PR.
