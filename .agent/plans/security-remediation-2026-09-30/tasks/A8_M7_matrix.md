# A8. M7 — матрица сценариев

## Предусловие
A6–A7 завершены (первый double-fault сценарий зелёный), review A9 ещё не обязателен для
написания тестов, но каждый новый сценарий — отдельный узкий шаг с own review при изменении
production.

## Тип задачи
Добавить **по одному** тесту на каждый оставшийся сценарий M7. Если сценарий требует
production-изменения — сначала RED, затем минимальный fix, затем review (не смешивать).

## Allowlist
- `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`
- `src/Lzma.Ui/Services/StagedVolumeSet.cs` (только если сценарий доказал дефект и утверждён)

## Матрица (порядок обязателен)

| # | Сценарий | Инвариант |
|---|---|---|
| M7-B | backup0+backup1 успешны; backup2 fail; restore1 fail | restore0 выполнен; backup1 (old bytes) сохранён; primary первым; retry запрещён |
| M7-P | publish частично успешен; publish fail; restore fail | опубликованные новые удалены; независимые restore выполнены; old bytes там, где удалось |
| M7-C | staged cleanup fail во время rollback | cleanup-ошибка не маскирует primary; оставшиеся staged диагностируемы |
| M7-L | Delete опубликованного нового fail | ошибка собрана; остальные удалены; primary первым |
| M7-N | non-controlled fail после успешных backup | НЕ запускается controlled restore; surviving backup сохранён; retry запрещён (уже покрыт M6.4, проверить) |

## Требования к каждому тесту

- Тест проверяет наблюдаемый инвариант (байты, журнал Move/Delete, порядок primary,
  наличие/отсутствие backup и staged).
- Не «тест ради теста»: каждый сценарий соответствует конкретной строке матрицы и реальному
  дефекту/контракту.
- Cleanup в `finally`.

## Критерии приёмки

- Все сценарии матрицы покрыты и зелёные (если сценарий вскрыл дефект — минимальный fix
  оформлен отдельным шагом с review).
- Полный `Lzma.Ui.Tests` зелёный.
- Diff без попутных изменений.

## Проверки

```bash
git diff --check
git diff --name-only
dotnet build src/Lzma.Ui/Lzma.Ui.csproj -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StagedVolumeSetTests"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

## Формат отчёта

Стандартный; перечислить покрытые строки матрицы и их результат.
