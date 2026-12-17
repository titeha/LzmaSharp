# A5. M7 — design (read-only)

## Тип задачи
Read-only дизайн recovery-контракта. **Production/test не менять, коммиты не создавать.**

## Контекст

`src/Lzma.Ui/Services/StagedVolumeSet.cs`, метод `RestoreBackups`:

```csharp
private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)
{
  for (int i = backups.Count - 1; i >= 0; i--)
  {
    (string finalPath, string backupPath) = backups[i];
    _fileOperations.Move(backupPath, finalPath, overwrite: false);
  }
}
```

Проблема M7: при отказе `Move` (restore одного backup) исключение пробрасывается и цикл
прерывается — **остальные независимые backup не получают попытку восстановления**.

Сейчас `RestoreBackups` вызывается только в controlled backup-catch (`IsControlledFailure`).
При этом `RollbackPublish` уже собирает ошибки по элементам (`TryDelete`, try/catch на
`Move`), т.е. в проекте уже есть «best-effort + агрегация» образец.

## Что сделать

1. Прочитать `StagedVolumeSet.cs` целиком (Commit, BackupFinalVolumes, RestoreBackups,
   RollbackPublish, TryDelete, IsControlledFailure).
2. Прочитать тесты `StagedVolumeSetTests.cs` (особенно `Commit_BackupFailureAfterFirstBackup_…`
   и `Commit_BackupNonControlledFailure_…`).
3. Прочитать fake `StagedFileOperationsFake` и зафиксировать его ограничение: только один
   `failMoveIndex` (для M7 потребуется расширение до двух точек отказа).
4. Спроектировать контракт M7 и письменно ответить:
   - Каков точный инвариант при double fault (backup phase fail + restore fail)?
   - Как выполнять best-effort restore **всех** уже созданных backup без потери primary?
   - Как агрегировать несколько restore-ошибок (тип, порядок, primary первым)?
   - Что делать с единственной surviving backup copy, если restore не удался?
   - Как запретить retry после attempted commit (не ломая M6)?
   - Какую форму исключения возвращать наружу (одиночное vs AggregateException)?
   - Что происходит с staged-файлами после частичного recovery?
5. Указать, где M6-граница остаётся неизменной: non-controlled exception backup-фазы
   **не** попадает в controlled rollback.

## Deliverable

Markdown-отчёт `M7_DESIGN_REPORT.md` (в ту же папку). Разделы:

1. Текущий control flow и дефект (file:line).
2. Инвариант M7 (что достижимо, что нет).
3. Форма исключения и порядок primary/secondary.
4. Требуемое расширение тестового fake (две точки отказа).
5. Минимальный RED-тест (описание, не код).
6. Матрица сценариев M7 (backup-fail + restore-fail; delete-fail; staged-cleanup-fail).

## Критерии приёмки

- Отчёт покрывает все 5 пунктов «Что сделать».
- Явно указано: не обещается crash/power-loss recovery и «complete recovery при любой
  недоступной ФС».
- Не предлагается широкий `catch (Exception)` в backup-фазе.
- Production/test не изменены (`git status --short` пуст, кроме нового .md).

## Проверки

```bash
git status --short
git branch --show-current
```

## Формат отчёта

Стандартный. После шага — остановиться и ждать решения владельца по контракту M7.
