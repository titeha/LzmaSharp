# Карта строк `src/Lzma.Ui/Services/StagedVolumeSet.cs` — факт на HEAD `c789515`

> Назначение: единый проверенный источник line-ссылок для шагов A5…A11 и фаз B/C.
> Все значения получены grep-ом на HEAD `c789515` (фикс F3 внесён) 2026-10-13.
> Правило: исполнителю передаются только ссылки из этой карты или freshly проверенные;
> ссылки из старых планов/отчётов (HEAD `042ffeb` и ранее) **недействительны** — после фикса
> F3 нумерация сместилась. Перед каждым новым шагом карту перепроверять (файл может измениться).

```text
Файл: src/Lzma.Ui/Services/StagedVolumeSet.cs — 585 строк (было 565 до c789515)

Класс и поля
  22   internal sealed class StagedVolumeSet : System.IDisposable
  42   private static readonly StringComparer PathComparer =        (OS-aware; НЕ менять)
  55   private readonly List<string> _manifest = [];                 (исходные строки, M6.2)
  66   private readonly List<string> _operationalPaths = [];         (frozen, добавлено в A3)
  110  public IReadOnlyList<string> Manifest => _manifest.AsReadOnly();  (observable-контракт)
  123  public void SetVolumes(IReadOnlyList<string> stagedVolumePaths)
  162  string normalized = Path.GetFullPath(path);                   (источник frozen)
  189  _manifest.AddRange(stagedVolumePaths);
  190  _operationalPaths.AddRange(frozenPaths);                      (только после всех проверок)

Commit и его фазы
  221  public void Commit()
  248  foreach (string stagedPath in _operationalPaths)              (M6.3B precheck Exists)
  264  throw new StagedVolumeConflictException(firstAdditional);     (M5.2 conflict policy)
  337  _state = State.Committed;                                     (M4B commit point)
  372  private void RollbackPublish(                                 (собирает ошибки в errors)
  398  foreach (string staged in _operationalPaths)                  (best-effort cleanup staged)
  431  private void BackupFinalVolumes(List<(string FinalPath, string BackupPath)> backups)
  452  private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)   ← ЦЕЛЬ A5/M7
  482  public void Dispose()
  500  var victims = new List<string>(_operationalPaths);
  531  private List<string> ProbeStagedVolumes()
  553  private static string BuildStagedBasePath(string destinationBasePath)
```

## Факт для шага A5 / M7 (`RestoreBackups`, `:452`–`:459`)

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

Дефект M7: цикл не имеет per-item `try/catch` — первая ошибка `Move` прерывает восстановление,
и оставшиеся независимые backup не получают попытки восстановления. Для сравнения:
`RollbackPublish` (`:372`) ошибки **собирает** (`errors.Add(ex)`) и продолжает, то есть
семантика двух откатов различается.

Смежные факты, нужные design-шагу A5:
- вызов `RestoreBackups` в `Commit` обёрнут в `try/catch (Exception backupFailure) when
  (IsControlledFailure(...))` и при сбое отката бросает `AggregateException`
  («Ошибка backup-фазы с последующим сбоем отката резервных копий»);
- `IsControlledFailure` определяет, какие исключения считаются управляемыми отказами ФС;
- `RollbackPublish` восстанавливает backup в обратном порядке и собирает ошибки без проброса;
- pin-тесты контракта `Manifest` в `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` после A2
  находятся на строках `:1388`, `:1482`, `:1489`, `:1505`–`:1518`, `:1560`, `:1570`
  (сдвиг +1 относительно HEAD `042ffeb` из-за добавленного `using System.Diagnostics;`).

## Errata к ранее выпущенным артефактам (NIT из ревью A2A3-R)

- `.agent/tasks/A3_SPEC_PACK.md` §4: ссылка `:150` на `Path.GetFullPath` была верна для
  HEAD `042ffeb`; после `c789515` фактическая строка — `:162`. Карта выше — источник истины.
- `.agent/reports/A2A3_REVIEW_PACKET.md` §4.1/§4.9: номера pin-тестов даны по HEAD `042ffeb`;
  в текущей копии сдвиг +1 (см. выше).
- `.agent/reports/A3_FIX_REPORT.md`: исполнитель заявил дифф «+28/0»; факт по `git diff --stat`
  на момент ревью — «+24/−4» (в отчёте тимлида и в пакете число верное). Артефакт не правится
  (историческая запись), расхождение зафиксировано здесь.

---

## Обновление после шага A7 (фикс M7, незакоммиченный дифф поверх HEAD `47f24f9`)

Номера строк сместились: `RestoreBackups` теперь возвращает `List<Exception>`, в backup-catch
добавлен staged-cleanup. Актуальные значения (вычислены grep-ом по рабочей копии 2026-10-13,
файл — 594 строк):

```text
PathComparer                     : 42      _manifest                : 55
_operationalPaths (frozen)       : 66      Manifest (observable)    : 110
SetVolumes                       : 123      GetFullPath              : 162
_manifest.AddRange               : 189      _operationalPaths.AddRange : 190
Commit                           : 221      precheck Exists          : 248
StagedVolumeConflictException    : 264      var backups              : 269
BackupFinalVolumes(backups) вызов: 272      backup catch (фильтр)    : 274
var restoreErrors = RestoreBackups: 283      staged-cleanup цикл      : 286
AggregateException (условие)     : 291      throw; (rethrow primary) : 298
_state = State.Committed (M4B)   : 334      finally (M6.1B)          : 351
RollbackPublish                  : 369      TryDelete                : 404
BackupFinalVolumes (определение) : 428      RestoreBackups (определение): 452
Dispose                          : 491      victims                  : 509
ProbeStagedVolumes               : 540      BuildStagedBasePath      : 562
```

После коммита A6+A7 карту пересоздать под новый SHA (этот блок — для незакоммиченного состояния).
