# ADX zero-length unit tests (test-code commit, never enters a product PR)

Стек: BUG-0907 / bug-0907. Харнесс — console net10.0-windows, ссылка HintPath на
`..\..\OsEngine\bin\Debug\OsEngine.dll` (store в git отстаёт от исходников: перед прогоном пересобирать OsEngine).
В solve не входит, собирается отдельно:

```powershell
dotnet build project\Tests\AdxZeroLengthUnits\OsEngine.AdxZeroLengthUnits.csproj
# baseline-эталон (только на дофиксовой сборке!):
.\OsEngine.AdxZeroLengthUnits.exe capture-golden <report> <golden-path>
.\OsEngine.AdxZeroLengthUnits.exe run <report>
```

Exit code: 0 — все PASS, 1 — есть FAIL. Отчёт — ASCII-строки `T<id> PASS|FAIL ...`.

## Матрица (ТЗ v1 п.5 + пожелание ОдБ-1)

| id | что проверяет | до фикса | после фикса |
|---|---|---|---|
| T1 | `length=0` через `Process`: нет исключения, ADX/+DI/−DI = 0 на всех барах | FAIL, DivideByZeroException | PASS |
| T2 | `length=-5`: нет исключения, выходные серии и внутреннее сглаживание = 0 (не мусор) | FAIL, мусор в `_smoothed*` | PASS |
| T3 | страж паритета `length=14` vs `AdxLength14Golden.txt` (byte-identical) | PASS | PASS |
| T4 | восстановление: старт с `length=0`, затем параметр 14 + `Reload()` — паритет с прогоном с нуля и с золотом (нет шрама) | FAIL, DivideByZeroException | PASS |
| T5 | страж потребителя: `PriceChannelAdaptive` на нулевой серии ADX не бросает и пропускает бары (:68-71) | PASS | PASS |
| T2b | критерий ТЗ `length=1`: не падает | PASS | PASS |

`AdxLength14Golden.txt` — characterization-эталон, снят `capture-golden` на baseline-сборке до всякого кода
фикса; менять только вместе с перепином RED.

Примечание к T5: буквальный кейс «Adx Period=0» end-to-end до фикса сам роняет ADX (это и есть баг, T1),
поэтому дофиксовым стражем идёт нулевая серия ADX в тёплой фазе (`length=10`, бары 0..18 нулевые):
бар 18 проходит гейт :60 и отсекается ровно по `adxOnIndex == 0` (:68-71). Буквальный Period=0 e2e
(все нули, `Last == 0`) прогоняется на GREEN вместе с T1.

## Оракулы

* Выходные серии читаются через публичные `ValuesADX` / `ValuesDiPlus` / `ValuesDiMinus`.
* Внутреннее состояние T2 — reflection по приватным `List<decimal>` полям ADX (урок: инжект по имени поля).
* Свечи — детерминированные, целочисленная арифметика без float.
