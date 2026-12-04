# bug-0906 RED stand — UI beep offload protocol (headless-WPF)

Стенд роли Fixer. В PR не попадает: commit с этим каталогом — backup-ветка
`fix/bug-0906`, PR формируется только с фиксом `Log.cs`.

## Что покрывает

Характерization-пин P0 + T1..T5 по ТЗ v2 (BUG-0906): « два флага + персистентный
pump-поток», шов `BeepAction`, гейд `ErrorLogBeepIsActive`, коалесинг pending,
живучесть цикла при выбросе шва.

- Хост: console `net10.0-windows` + `UseWPF` + `UseWindowsForms`, реальный
  `Dispatcher` (`Dispatcher.Run`), STA main.
- `MainWindow._window` — инъекция `GetUninitializedObject` + поле
  `DispatcherObject._dispatcher`; UI-путь `MainWindow.GetDispatcher` живой.
- `_gridErrorLog` — синтетический 3-колоночный DataGridView (реплика формы,
  темизация фабрики вне beep-пути).
- `ServerMaster.LogMessageEvent` подписан — канал наблюдения «пилится лог» для T5.
- Гейд MessageBox выключен на бутстрапе (поле) — F2 зона, окно не может появиться.
- Модальные окна — watchdog `#32770`/`WM_CLOSE`; AppDomain/TaskScheduler/
  DispatcherUnhandledException — логируются, ловятся, валят итог.
- Реальный звук не вызывается: до кода тесты останавливаются на отсутствии шва,
  после кода путь идёт только через подменный `BeepAction`.

## Запуск (RED на unfixed-базе)

```powershell
dotnet build project\OsEngine\OsEngine.csproj -c Debug
dotnet build TestStands\bug-0906\bug-0906-red.csproj -c Debug
# redpin: immutable-копия собранного OsEngine.dll вне engine-слотов + sha256
TestStands\bug-0906\bin\Debug\bug0906-red.exe all `
  --engine-bin <wt>\project\OsEngine\bin\Debug `
  --log-cs <wt>\project\OsEngine\Logging\Log.cs `
  --sha-pin <role>\Artifacts\Stands\bug-0906\redpin\OsEngine.dll.sha256 `
  --pin-mode unfixed
```

`--sha-pin` обязателен: загруженная `OsEngine.dll` сверяется с redpin-копией,
подмена сборки валит прогон. `--pin-mode fixed` — инвертируемый гейд-пин после
кода (вызова `SystemSounds.Beep.Play` на UI-пути нет).

## Матрица и кодинг

| id | смысл | unfixed |
|---|---|---|
| P0 | пин: source-скоуп тела SetNewErrorMessage + IL-маркер System.Media | PASS (risk present) |
| T3 | гейд off: шов молчит, pump не создан (`_pumpStarted==0`) | FAIL RED (членов нет) |
| T1 | шов блокирует, 1000 Error: UI жив, threads ≤ +1 | FAIL RED |
| T2 | залипший шов: calls≤1, pending≤1, поток не второй | FAIL RED |
| T4 | шторм 10k: UI жив, calls << досягаемых ~501 (лимит 500 строк) | FAIL RED |
| T5 | throw шва: лог записан, цикл жив, следующий бип сыгран | FAIL RED |

Порядок фиксирован: T3 идёт раньше T1/T2/T4/T5 — `_pumpStarted` sticky на
жизнь процесса, «pump не создан» проверяемо только до первого бипа.
GREEN не исполним до кода фикса; до кода честный EXIT=1 с RED-причинами
`member-absent`.

## Ограничения покрытия

- Файл-лог (`Log.Activate`) не активируется, ServerMaster не поднимается — бип-путь
  вызывается рефлексией напрямую, как это делает `ProcessMessage` на UI-потоке.
- `LogErrorUi`/MessageBox не создаются (гейд off) — автопоказ F2 не покрыт здесь.
- T4: после 500-строки UI-путь дронть: до бип-места доходит ≤501 из 10k — коалесинг
  оценивается против этого потолка.
