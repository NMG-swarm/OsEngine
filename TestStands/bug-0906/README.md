# bug-0906 stand — UI beep offload protocol (headless-WPF)

Стенд роли Fixer. В PR не попадает: тест-коммиты на backup-ветке `fix/bug-0906`,
PR несёт только фикс `Log.cs`.

## Покрытие

P0 characterization (source+IL), P1 sticky-CAS source-пин, T1..T7, S6 (G1),
S7 (G2). Матрица: `all` — родительский прогон; S6/S7 исполняются в дочерних
процессах этого же exe (`child-s6 idle|stuck`, `child-s7`, `child-s7x`),
родитель ждёт с watchdog-таймаутом и классифицирует выход.

Хост: console `net10.0-windows` + UseWPF + UseWindowsForms, реальный
`Dispatcher.Run`, STA main. `MainWindow._window` — GetUninitializedObject +
инъекция `DispatcherObject._dispatcher`. `_gridErrorLog` — реплика 3-колоночного
боевого Error-грида: оригинал `CreateErrorLogGreed` (Log.cs:1198-1213) и баннер
shutdown (Log.cs:1285-1292) вставляют по 3 ячейки; замечание ОДТС про «4 ячейки»
с оригиналом не сверяется, replica держится оригинала. Гейд MessageBox off +
`_isLoad` frozen; watchdog `#32770`/`WM_CLOSE`; unhandled-обработчики с flush.

## G-разрывы

G1 S6: предусловие — шов входил (`PUMP_ALIVE`), затем управляемый `Environment.Exit(0)`;
приёмка — дочерний процесс вышел сам (убийство по таймауту родителя = FAIL),
exit 0, маркер `EXIT_INTENT|0`. stuck-фаза: шов `Thread.Sleep(Infinite)` и НЕ
отпускается до выхода — managed-залипание, native-залипание (EB1) здесь не покрывается.

G2 S7: seam бросает всегда, обработчик `ServerMaster.LogMessageEvent` играет
подписчика-ретранслятора (реплика Error-ветки ProcessMessage: очередь файла и
кольцо в стенде выключены); оракулы: вызовы >=2 (каскад доказан), стабилизация,
`_errorLogShutDown==true`, строки <=501, UI ping <1500 мс, после shutdown шов
молчит. Дочерняя фаза двойного отказа (`child-s7x`): seam бросает + подписчик
лога бросает => unhandled на pump-потоке => fail-fast, ненулевой естественный
выход (унаследованное поведение ServerMaster, форма «pump мёртв, UI жив» не требуется).

G3: T6 — post-release ровно +1 вызов шва (легитимный Set между Reset и drain);
T7 — off-после-on: гейд off после бипа => тишина и `_beepPending==0` (гейд
читается до Exchange, «off => Exchange не выполняется»), post-on — ровно один
бип; P1 — source-пин sticky-CAS: все `CompareExchange(ref _pumpStarted, ...)`
= (value 1, comparand 0), записи 0 вне декларации отсутствуют.

## Запуск

```powershell
dotnet build project\OsEngine\OsEngine.csproj -c Debug
dotnet build TestStands\bug-0906\bug-0906-red.csproj -c Debug
TestStands\bug-0906\bin\Debug\bug0906-red.exe all --pin-mode fixed `
  --engine-bin <wt>\project\OsEngine\bin\Debug `
  --log-cs <wt>\project\OsEngine\Logging\Log.cs `
  --sha-pin <role>\Artifacts\Stands\bug-0906\redpin\OsEngine.fixed.dll.sha256
```

`--sha-pin` обязателен и наследуется дочерними процессами: загруженная dll
сверяется с immutable-пином, подмена валит прогон. `--pin-mode unfixed` —
исходная RED-форма пина (commit 3a0090d755d), `fixed` — инвертируемый гейд
«SystemSounds.Beep.Play на UI-пути отсутствует».

## Ограничения

- Файл-лог `Log.Activate` и `MessageSender` не поднимаются; бип-путь вызывается
  рефлексией как на UI-потоке. Каскад S7 идёт через реальный pump-catch →
  `ServerMaster.SendNewLogMessage` → подписчик-ретранслятор → `SetNewErrorMessage`;
  тело `ProcessMessage` (файльная очередь, кольцо) — реплика, вне контракта pump.
- T4: UI-путь дронть после 500 строк, до бип-места доходит ≤501 из 10k.
- S6 покрывает managed-залипание; native MessageBeep-залипание — EB1, вне здесь.
