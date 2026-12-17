# A7. M7 — минимальный fix (GREEN)

## Предусловие
A6 дал meaningful RED; контракт M7 утверждён владельцем.

## Тип задачи
Минимальный fix `RestoreBackups` (и, при необходимости, вызов из controlled backup-catch),
чтобы восстановление выполнялось best-effort для всех backup, без потери primary.

## Allowlist
- `src/Lzma.Ui/Services/StagedVolumeSet.cs`

Запрещено менять другие файлы.

## Что сделать

1. `RestoreBackups` должен **попытаться** восстановить каждый созданный backup (в обратном
   порядке), даже если восстановление одного из них падает.
2. Ошибки восстановления собираются (список/агрегация) без проброса на первом сбое.
3. Primary-исключение backup-фазы сохраняется первым; restore-ошибки — как secondary.
   Точная форма (single vs `AggregateException`) — строго по утверждённому контракту A5.
4. Единственная surviving backup copy при неудачном restore **не уничтожается** и остаётся
   диагностируемой.
5. Повторный `Commit` после attempted commit запрещён (lifecycle `Failed`), без файловых
   операций.
6. Non-controlled backup exception по-прежнему **не** попадает в controlled rollback
   (граница M6.4B не меняется).

## Требования к реализации

- Минимальный diff; не менять `RollbackPublish`/`TryDelete`/`IsControlledFailure`, если это
  не требуется контрактом.
- Не вводить широкий `catch (Exception)` в backup-фазе.
- Не обещать crash/power-loss recovery.

## Критерии приёмки (GREEN)

- Новый тест A6 зелёный.
- Все `StagedVolumeSetTests` зелёные.
- `Lzma.Ui.Tests` зелёные.
- Diff ограничен allowlist-файлом, без попутных изменений.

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

Стандартный. Указать: форма исключения, что primary первым, что surviving backup сохранён.
Передать диф на review (A9).
