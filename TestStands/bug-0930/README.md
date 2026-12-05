# bug-0930 stand — trade-beep isolation in AServer (headless)

Стенд роли Fixer. В PR не попадает: тест-коммиты на ветке `fix/bug-0930`,
PR несёт только фикс `AServer.cs`.

## Покрытие

P0 characterization (source-греп прямого `SystemSounds.Asterisk.Play()` в теле
`MyTradesBeepThread` + IL-присутствие System.Media), T1 (блокирующий fake: входы ≤1,
немедленный возврат, дельта потоков при удержании =1, имя потока TradeBeep),
T2 (бросающий fake: журнал Error при уже освобождённом гейде, флаг=0, следующая
попытка стартует), T3 (coalescing: повторы гасятся при удержании, ровно один
проигрывательный вызов после освобождения).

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
