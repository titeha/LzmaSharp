# SPEC-PACK A7 — минимальный production-фикс M7 (best-effort RestoreBackups + staged-cleanup)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` проверены тимлидом grep/sed на HEAD `47f24f9`. При расхождении факт важнее
> spec-pack: остановиться и вернуть `BLOCKED`.
>
> **Контракт утверждён владельцем 2026-10-13 с двумя отклонениями от рекомендации тимлида**
> (M7-Q2 = б, M7-Q6 = б). Полный текст решений: `.agent/reports/M7_DESIGN_REPORT.md` §9.1.
> Переопределять решения владельца нельзя; если реализация им противоречит — это BLOCKING.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      47f24f9
Worktree:  ГРЯЗНЫЙ — незакоммиченные изменения шага A6 (RED-тест M7 + расширение fake) и его
           doc-tail. Не трогать, не откатывать, не коммитить.
Сборка:    UseArtifactsOutput=true → артефакты в artifacts/bin/<Project>/<config>/
Прогоны:   Lzma.Ui.Tests 222 total → 221 passed / 1 failed (намеренный RED A6);
           Lzma.Core.Tests 1699 / 0
```

## 2. Цель шага

Превратить красный тест A6 в зелёный минимальным изменением:
`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` → `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups`
(сейчас падает: «Инвариант 5: MoveCalls.Count должен быть 5 … фактически 4»).

## 3. Allowlist (строго)

```text
src/Lzma.Ui/Services/StagedVolumeSet.cs        — production-фикс
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs    — ТОЛЬКО если существующий тест требует правки
                                                 из-за намеренного изменения контракта (M7-Q6 = б);
                                                 каждая такая правка — явно в отчёте с обоснованием
.agent/reports/A7_FIX_REPORT.md                — отчёт (инкрементально)
```

Запрещено: менять другие файлы (csproj, sln, docs/**, план-файлы, другие тесты); создавать
коммиты; запускать `git add/reset/checkout/stash`; добавлять зависимости.

## 4. Утверждённый контракт M7 (обязателен к исполнению)

```text
M7-Q1 = а   Итоговое исключение: AggregateException с сообщением из :296 ДОСЛОВНО
            ("Ошибка backup-фазы с последующим сбоем отката резервных копий."),
            InnerExceptions = [backupFailure, restoreErr_1…N, cleanupErr_1…M];
            без дедупликации и без вложенности; InnerException == backupFailure.
            При N = M = 0 → `throw;` (rethrow primary, как сейчас на :301).
M7-Q2 = б   RestoreBackups ВОЗВРАЩАЕТ список ошибок как результат метода:
            private List<Exception> RestoreBackups(List<(string FinalPath, string BackupPath)> backups)
            Широкий `catch (Exception ex)` в вызывающем коде (:284–:291) УДАЛЯЕТСЯ.
M7-Q3 = а   Внутри restore — per-item `catch (…) when (IsControlledFailure(ex))`;
            non-controlled исключение пробрасывается как есть и НЕ агрегируется (граница M6.4B).
M7-Q5 = а   Уцелевшая резервная копия (.bak) НЕ удаляется — ни в restore, ни в cleanup.
M7-Q6 = б   Backup-фаза ВЫПОЛНЯЕТ staged-cleanup: ПОСЛЕ best-effort restore,
            best-effort удаление staged-файлов; ошибки cleanup идут в тот же агрегат
            ПОСЛЕ restore-ошибок. Успешный cleanup не добавляет inner-элементов.
```

Уточнения тимлида (проверены по коду, обязательны):

1. Cleanup выполняется по **frozen-путям** `_operationalPaths` (поле `:66`, заполняется `:190`),
   а НЕ по исходным строкам `_manifest` — это требование уже внесённого фикса F3 (коммит `c789515`).
   Образец: `RollbackPublish` делает так же (`:398`).
2. Для cleanup использовать существующий `TryDelete(path, errors)` (он собирает контролируемые
   ошибки в список и не пробрасывает их) — не писать новый механизм.
3. Порядок внутри backup-catch: **сначала restore всех backup, затем staged-cleanup**.
   Обоснование: данные важнее чистоты; при отказе restore уцелевшие `.bak` остаются (M7-Q5).
4. Повторный cleanup в `Dispose` (состояние Failed) сохраняется: `File.Delete` для отсутствующего
   файла не бросает, двойная попытка безопасна. Журнал `DeleteCalls` при этом растёт —
   существующие тесты `:122` и `:196` его не ассертят (проверено тимлидом), но это нужно
   подтвердить прогоном.
5. Фильтр backup-фазы `:274` (`when (IsControlledFailure(backupFailure))`) НЕ менять.
6. Форма агрегата — по существующему образцу `:330` (`[publishFailure, .. rollbackErrors]`),
   то есть допустимо: `new AggregateException(msg, [backupFailure, .. restoreErrors, .. cleanupErrors])`.

## 5. Факты кода на HEAD `47f24f9` (проверены)

```text
:42–43  PathComparer (OS-aware)                                   — НЕ менять
:55     _manifest (исходные строки)                               — НЕ менять
:66     _operationalPaths (frozen, фикс F3)                       — источник путей для cleanup
:110    Manifest => _manifest.AsReadOnly()  (M6.2)                — НЕ менять
:221    Commit()
:248    precheck Exists по _operationalPaths                      — НЕ менять
:264    StagedVolumeConflictException(firstAdditional) (M5.2)     — НЕ менять
:269    var backups = new List<(string FinalPath, string BackupPath)>();
:272    BackupFinalVolumes(backups);
:274    catch (Exception backupFailure) when (IsControlledFailure(backupFailure))   — НЕ менять
:283    Exception? restoreFailure = null;                         — УДАЛИТЬ (заменить на список)
:284    try { RestoreBackups(backups); }                          — ПЕРЕПИСАТЬ (см. §4)
:288    catch (Exception ex) { restoreFailure = ex; }             — УДАЛИТЬ (широкий catch)
:293    if (restoreFailure is not null)
:295    throw new AggregateException(
:296    "Ошибка backup-фазы с последующим сбоем отката резервных копий.",   — сообщение сохранить
:299    }
:301    throw;   (rethrow primary при отсутствии secondary-ошибок) — сохранить семантику
:330    образец: throw new AggregateException(msg, [publishFailure, .. rollbackErrors]);
:337    _state = State.Committed;  (M4B commit point)             — НЕ менять
:354–363 finally → State.Failed (M6.1B, запрет retry)             — НЕ менять
:372    RollbackPublish(published, backups, errors)               — НЕ менять
:384–395 restore-цикл в RollbackPublish: образец per-item catch + errors.Add(ex)
:398    foreach (string staged in _operationalPaths) → TryDelete(staged, errors)   — образец cleanup
:411    BackupFinalVolumes(...)  :443 backups.Add((finalPath, backupPath))
:452–459 RestoreBackups(...) — ЦЕЛЬ ШАГА (сейчас fail-fast, без per-item catch):
             for (int i = backups.Count - 1; i >= 0; i--)
             {
               (string finalPath, string backupPath) = backups[i];
               _fileOperations.Move(backupPath, finalPath, overwrite: false);
             }
:482    Dispose()   :500 victims = new List<string>(_operationalPaths)   — НЕ менять
:531    ProbeStagedVolumes()   :553 BuildStagedBasePath()                — НЕ менять
IsControlledFailure(Exception ex) => ex is IOException or UnauthorizedAccessException;
```

## 6. Запрещено (нарушение = REJECT)

- менять `RollbackPublish`, `TryDelete`, `IsControlledFailure`, фильтр `:274`, commit point `:337`,
  `finally` `:354–363`, `ProbeStagedVolumes`, `BuildStagedBasePath`, `PathComparer`,
  observable `Manifest` и `_manifest`;
- замораживать destination-сторону или менять `finalPath`/`firstAdditional` (это F3-Q3, закрыт);
- добавлять symlink/reparse/TOCTOU-митигации, бюджеты ресурсов, новые типы исключений;
- менять публичный/internal API (сигнатуры `Commit`/`Dispose`/`SetVolumes`/`Manifest`);
  `RestoreBackups` — private, его сигнатура меняется согласно M7-Q2 = б;
- удалять уцелевшие `.bak` (M7-Q5);
- агрегировать non-controlled исключения (M7-Q3);
- вводить широкий `catch (Exception)` где-либо ещё;
- рефакторить соседний код, чистить предупреждения, менять форматирование незатронутых строк;
- править существующие тесты, кроме случая §3 (намеренное изменение контракта M7-Q6 = б) —
  и тогда каждая правка обязана быть явно описана в отчёте с обоснованием;
- создавать коммиты; выдумывать числа тестов (только из фактического прогона).

## 7. Критерии приёмки (DoD) — проверить фактическими командами

- [ ] `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups` **зелёный**.
- [ ] Все тесты `StagedVolumeSetTests` зелёные (включая 8 backup/rollback: `:22`, `:122`, `:196`,
      `:279`, `:370`, `:467`, `:557`, `:1267`, и pin-тесты `Manifest`).
- [ ] `Lzma.Ui.Tests`: **222 пройдено / 0 падений** (до фикса было 221/1).
- [ ] `Lzma.Core.Tests`: **1699 / 0**.
- [ ] `dotnet build LzmaSharp.sln -c Release`: 0 ошибок; новых предупреждений нет
      (baseline полной пересборки — 67 уникальных).
- [ ] `git diff --name-only`: среди production-файлов только `StagedVolumeSet.cs`
      (+ тестовый файл только при обоснованной правке по §3).
- [ ] Дифф минимальный: нет попутных правок; `git diff --check` пусто.
- [ ] Коммит НЕ создан.
- [ ] В отчёте явно: как обеспечен порядок inner-исключений `[backupFailure, restoreErr…, cleanupErr…]`;
      что cleanup идёт по `_operationalPaths`; что `.bak` не удаляется; что non-controlled
      пробрасывается без агрегации.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StagedVolumeSetTests"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs
git diff --name-only
git diff --check
```

## 9. Ловушки

- **Существующие тесты `:122` и `:196` ожидают `Assert.Throws<IOException>`** (одиночный rethrow
  primary), потому что в их сценариях restore проходит без ошибок. Если после фикса они начнут
  получать `AggregateException` — значит нарушен M7-Q1 (при N=M=0 обязателен `throw;`).
- Тест A6 ассертит `ex.InnerExceptions.Count == 2`: в его сценарии cleanup проходит успешно,
  поэтому cleanup-ошибок нет. Если получится 3 — ищите причину в cleanup, не правьте тест.
- Тест A6 ассертит `Assert.DoesNotContain(backupB, fake.DeleteCalls)` — cleanup обязан удалять
  только staged-файлы, не `.bak` (M7-Q5).
- Не переносить cleanup ДО restore: порядок зафиксирован (§4.3).
- После фикса номера строк в `StagedVolumeSet.cs` сместятся — в отчёте указывать фактические
  строки ПОСЛЕ правки (тимлид обновит карту строк).
- Отчёт писать инкрементально; раздел «СТАТУС» — первым.

## 10. Финальный ответ (текстом, на русском)

```text
1. STATUS: DONE | BLOCKED
2. TASK: A7 — production-фикс M7 (best-effort restore + staged-cleanup)
3. CHANGED FILES:
4. VERIFICATION: (фактические числа всех прогонов, git status --short, git diff --stat,
   git diff --name-only, git diff --check)
5. SELF REVIEW: (как реализованы M7-Q1/Q2=б/Q3/Q5/Q6=б; порядок inner-исключений;
   почему cleanup по _operationalPaths; правились ли существующие тесты и почему;
   что осталось неясным)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида и кросс-семейного ревью диффа A6+A7)
```
