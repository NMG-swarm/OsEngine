# bug-0930 stand — trade-beep isolation in AServer (headless)

Стенд роли Fixer. В PR не попадает: тест-коммиты на ветке `fix/bug-0930`,
PR несёт только фикс `AServer.cs`.

## Покрытие

P0 characterization (source-греп прямого `SystemSounds.Asterisk.Play()` в теле
`MyTradesBeepThread`, инвертируется; IL-присутствие System.Media — smoke, не решающий:
SystemSounds есть и через `Log.cs`, пин вакуумен).
P0.1 positive-пин дефолта шва `TradeBeepAction = () => SystemSounds.Asterisk.Play();`
(декларация поля). P0.2 positive-пин `TryStartTradeBeep(` в теле цикла (delete-mutation).
P0.3 source-пин release-before-journal в `catch` вокруг `Thread.Start`.
T1 (блокирующий fake: входы ≤1, немедленный возврат, дельта =1, GC warm-up до baseline),
T2 (бросающий fake: Error при освобождённом гейде, retry), T2v (`TradeBeepAction = null`:
гейд 0, журнал, retry), T3 (coalescing), T4 (single release: ре-ентраный бип держит гейд
пока играет, третий запрос подавлен; fail = два одновременных игрока),
T5 (crash-safety: бросающий подписчик журнала не рвёт поток TradeBeep, гейд уже 0, retry).
`--tests a,b,c` — выбор подмножества для RED-анкорных прогонов.

## RED-анкоры

T4 обязан FAIL на `8f93339` (unconditional finally обнуляет чужой гейд):
`red-anchor-T4-on-8f9333920-20261205.txt`.
T5 обязан FAIL на `4a8c7a1` (нет обёртки журнала):
`red-anchor-T5-on-4a8c7a1d4-20261205.txt` (UNHANDLED + стек `SendNewLogMessage → RunTradeBeep`).

## Пины

- Source-пин инвертируется после фикса: в теле цикла прямого вызова быть не должно.
- IL-пин — только «присутствует»: шов по умолчанию сам зовёт `SystemSounds.Asterisk.Play()`,
  токен остаётся в сборке, не инвертируется.
- `--sha-pin` обязателен: загружаемая dll сверяется с immutable-копией redpin, подмена валит прогон.

## Запуск

```powershell
dotnet build project\OsEngine\OsEngine.csproj -c Debug
dotnet build TestStands\bug-0930\bug-0930-red.csproj -c Debug
TestStands\bug-0930\bin\Debug\bug0930-red.exe `
  --engine-bin <wt>\project\OsEngine\bin\Debug `
  --aserver-cs <wt>\project\OsEngine\Market\Servers\AServer.cs `
  --sha-pin <role>\Artifacts\Tests\bug-0930\redpin\OsEngine.base-35a89cd.dll.sha256 `
  --pin-mode unfixed
```

`--pin-mode unfixed` — RED-форма (прямой вызов в теле цикла присутствует), `fixed` —
инвертируемый гейд после кода. На незафиксированной базе T1..T3 честно падают
`RED(member-absent)`; это ожидаемая матрица до кода.

## Ограничения

- Цикл `MyTradesBeepThread` целиком юнитом не исполняется: он `async void` на 2-секундном
  опрашивателе; контракт цикла закреплён source-пином и ревью порядка гейдов.
- Неудачный `Thread.Start` (OOM) headless не воспроизводится; сброс гейда в `catch`
  вокруг `Start` покрывается ревью кода и комментарием-инвариантом.
- Журнал Error наблюдается подпиской на `ServerMaster.LogMessageEvent` (синхронный вызов
  в catch бип-потока) — порядок «гейт до журнала» измеряется снапшотом флага в обработчике.
