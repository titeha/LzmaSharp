# SPEC-PACK A10 — глобальный gate SEC-002 (no-bypass call graph + adversarial critic)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **сеньор соседнего отдела**
> (`deepseek/deepseek-v4-pro`). Шаг read-only по отношению к production: изменяется только отчёт.
> Стартовая карта фактов ниже получена тимлидом grep-ом на HEAD `412c563` — её нужно
> **перепроверить и дополнить**, а не переписывать. При расхождении факт важнее spec-pack.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      412c563 «Док: отразить матрицу ОС в CI и покрытие сценариев M7»
Worktree:  CLEAN
Последние коммиты (все — эта кампания):
  412c563 Док: матрица ОС в CI + покрытие сценариев M7
  437edb9 Тесты: закрепить матрицу сценариев M7
  e04c90e CI: проверять сборку и тесты на ubuntu, windows и macos
  318f91b Док: фикс M7 + контракт fault-injection fake
  d8c43e7 Безопасность: восстанавливать все резервные копии томов при сбое отката   (M7)
  47f24f9 Док: дизайн F3 + итог ревью + CWD-сценарии тестов
  c789515 Безопасность: заморозить path identity staged-томов                        (F3)
  0690945 Док: дизайн F3 + контрольная точка
  042ffeb Безопасность: запретить изменение опубликованного Manifest                 (F2)
  c718e68 Док: завершить SEC002-M6 после финальной проверки                          (граница M6)
Прогоны (факт тимлида после 437edb9): Lzma.Ui.Tests 225/0, Lzma.Core.Tests 1699/0,
  build 0 ошибок, Rebuild — 67 предупреждений baseline
Сборка:    UseArtifactsOutput=true → артефакты в artifacts/bin/<Project>/<config>/
```

## 2. Цель шага

Финальный gate SEC-002, а не новая фича. Четыре обязательных результата:

1. **No-bypass call graph**: доказать, что все path-based create entry points идут через
   staging (`StagedDestination` / `StagedVolumeSet`), с `file:line` для каждой точки;
   отдельно доказать отсутствие прямой записи/truncate конечного архива.
2. **Полный прогон** решения: 0 failed, 0 skipped, фактические числа.
3. **Adversarial critic** всего диапазона `c718e68..HEAD` (M6 → HEAD): попытка найти обходной
   маршрут создания архива, потерю данных, регрессию гарантий, расхождение между заявленным
   и фактическим.
4. **Сводка known limitations** — честная, без запрещённых формулировок.

## 3. Allowlist (строго)

```text
.agent/reports/SEC002_GATE_REPORT.md   — единственный создаваемый файл
```

(Задание `tasks/A10_sec002_global_gate.md` говорит «в ту же папку»; тимлид унифицировал место
хранения отчётов в `.agent/reports/` — отклонение зафиксировано в журнале.)

Запрещено: менять production-код, тесты, csproj, sln, `.github/**`, `docs/**`, план-файлы;
создавать коммиты; выполнять push; запускать `git add/reset/checkout/stash/branch`;
устанавливать пакеты. Разрешено: чтение, grep/rg/find/sed/awk/wc, `git log/diff/show/status`,
`dotnet build`, `dotnet test`.

## 4. Стартовая карта фактов (получена тимлидом, ТРЕБУЕТ перепроверки и дополнения)

Публичные create/write entry points `src/Lzma.Ui/Services/LzmaArchiveService.cs`:

```text
:150  CreateArchiveAsync(...)          → in-memory (ArchiveCreateOutcome) — проверить,
                                         пишет ли на диск вообще
:166  WriteArchiveAsync(byte[], path)  → staging :172 (new StagedDestination(path))
:200  CreateArchiveToFileAsync(...)    → :217 StagedDestination (volumeSize == 0)
                                         :218 StagedVolumeSet (volumeSize > 0)
                                         :226 VolumeSpanningWriteStream(stagedVolumes.StagedBasePath, …)
                                         :257 SetVolumes(spanning.VolumePaths())
:392  CreateZipToFileAsync(...)        → staging :406 (new StagedDestination(destinationPath))
```

Контракт `IArchiveService` (create/write-методы): `:143` CreateArchiveAsync, `:153` WriteArchiveAsync,
`:161` CreateArchiveToFileAsync, `:217` CreateZipToFileAsync.

Прямые записи: `grep -rnE "FileMode\.Create|File\.WriteAllBytes|File\.Create|new FileStream" src/Lzma.Ui/`
за исключением `src/Lzma.Ui/Services/Staged*` дал **0 совпадений** — это надо подтвердить
и распространить проверку на все записи конечного архива (включая `File.Move`/`File.Copy`
и любые пути в `MainViewModel`, `Program.cs`, других сервисах).

Staging-примитивы:
```text
src/Lzma.Ui/Services/StagedDestination.cs       (111 строк; OpenWrite :53, Commit :63, Dispose :73,
                                                 BuildStagedPath — уникальный суффикс .{Guid:N}.tmp)
src/Lzma.Ui/Services/StagedVolumeSet.cs         (594 строки; карта строк —
                                                 .agent/reports/STAGEDVOLUMESET_LINE_MAP_c789515.md
                                                 + блок «Обновление после шага A7»)
src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs (:41 VolumePath, :129 открытие тома)
```

UI-вызовы: `src/Lzma.Ui/ViewModels/MainViewModel.cs:1828` → `CreateArchiveToFileAsync`;
проверить и остальные вызовы create-методов из ViewModel/Program (все ли они идут через сервис).

## 5. Что именно доказать по пункту 1 (минимальный обязательный набор)

1. Перечислить ВСЕ публичные точки, способные создать/перезаписать файл архива на диске
   (сервис + ViewModel + любые helper'ы), с `file:line`.
2. Для каждой показать цепочку до staging-примитива и точку публикации
   (`StagedDestination.Commit` / `StagedVolumeSet.Commit`).
3. Доказать отсутствие записи конечного архива МИНУЯ staging: поиск по
   `FileMode.Create|FileMode.CreateNew|File.WriteAllBytes|File.Create|new FileStream|File.Move|File.Copy`
   во всём `src/` с классификацией каждого вхождения (staging-внутреннее / test-only / product).
4. Отдельно проверить in-memory маршрут `CreateArchiveAsync` (`:150`) и `WriteArchiveAsync` (`:166`):
   где именно создаётся файл и есть ли truncate существующего.
5. Проверить, что `overwrite`-семантика нигде не затирает существующий архив до публикации
   (`StagedVolumeSet` использует `overwrite: false` в publish — подтвердить; для
   `StagedDestination.Commit` — проверить фактическую семантику `File.Move`).
6. Любая найденная лазейка — BLOCKING-находка gate (не «стилистическое замечание»).

## 6. Полный прогон (пункт 2)

```bash
dotnet build LzmaSharp.sln -c Release
dotnet test LzmaSharp.sln -c Release --no-build
```

Требования: 0 failed, **0 skipped** (тихие skip — это TST-001, он известен и закрывается G2;
если прогон покажет skipped > 0 — зафиксировать факт и причину, не замалчивать).
Числа тестов брать только из фактического вывода. Ожидание тимлида (сверить, не предполагать):
`Lzma.Ui.Tests` 225 passed, `Lzma.Core.Tests` 1699 passed, build 0 ошибок,
67 уникальных предупреждений при полной пересборке.

Дополнительно: interop-тесты с хардкодом `C:\Program Files\7-Zip\7z.exe` (8 штук:
`BZip2Encoder.Tests.cs:98`, `Ppmd7Encoder.Tests.cs:77`, `SevenZipArchiveWriterAesEncryption.Tests.cs:132`,
`…AesStreaming.Tests.cs:71`, `…Bcj2.Tests.cs:117`, `…Bcj2Streaming.Tests.cs:120`,
`…Lzma2.Tests.cs:185`, `…Ppmd.Tests.cs:91`) — проверить, что они делают при отсутствии файла
(тихий выход = ложно-зелёные). Это НЕ дефект gate, а известный TST-001 → шаг G2; но в отчёте
gate обязан быть честный вывод: «interop-совместимость в этом прогоне фактически не проверялась».

## 7. Adversarial critic (пункт 3)

Диапазон: `c718e68..HEAD` (граница M6 → текущий HEAD). Команды:

```bash
git log --oneline c718e68..HEAD
git diff --stat c718e68..HEAD
git diff c718e68..HEAD -- src/
git diff c718e68..HEAD -- tests/ .github/ docs/
```

Критерии критика — `review/REVIEWER_SEC002_GLOBAL.md` (прочитать полностью) плюс:

1. Обходные маршруты создания архива (пункт 5).
2. Потеря данных: любой сценарий, в котором прежние байты конечного архива уничтожаются
   без возможности восстановления (включая `.bak`-остатки, overwrite-семантику, Dispose-очистку).
3. Регрессия ранее закреплённых гарантий: F1 (disposed-guard раньше null-guard), F2 (Manifest
   immutability), M4B (commit point), M5.2 (conflict policy), M6.1B (lifecycle/one-shot),
   M6.4B (non-controlled не откатывается), F3 (frozen path identity), M7 (best-effort restore).
4. Расхождение «заявлено ↔ фактически» в документации и XML-доках (включая соблазн заявить
   атомарность/полное восстановление).
5. Тестовая честность: нет ли assert-only/self-referential тестов, нет ли тихих skip,
   покрывают ли тесты заявленные сценарии (включая матрицу M7 и CWD-пробу F3).
6. CI: матрица ОС добавлена, но **не проверена прогоном** (push не выполнялся) — указать как
   ограничение gate, а не как доказанную кроссплатформенность.

Вердикт критика: `APPROVE` (gate пройден) / `APPROVE_WITH_FINDINGS` (gate пройден, находки
оформляются отдельными шагами) / `REJECT` (есть BLOCKING — перечислить).

## 8. Known limitations (пункт 4) — обязательный минимум

Сформулировать честно, без запрещённых формулировок («атомарно», «полностью безопасно»,
«любого размера», «работает везде», «SEC-001/SEC-002 закрыт», «symlink-safe», «mobile supported»):

- отсутствие crash/power-loss recovery (журналы staging/backups живут в памяти процесса);
- отсутствие атомарности набора томов (серия независимых `File.Move`);
- SEC-001 (транзакционное извлечение) не реализован — потеря прежних байтов при overwrite
  в маршрутах извлечения остаётся открытым риском;
- link/reparse/TOCTOU не закрыты (SEC-003, фаза D);
- бюджеты ресурсов не реализованы (SEC-004/SEC-010, RES-001/002/003, фаза C);
- destination-сторона `StagedVolumeSet` остаётся CWD-зависимой (F3-Q3) и окно «CWD меняется
  во время записи томов» (F3-Q8);
- уцелевшие `.bak` могут оставаться в каталоге назначения (M7-Q5) — намеренно;
- interop-совместимость с внешним 7-Zip в CI фактически не проверяется (TST-001 → G2);
- матрица ОС в CI не подтверждена фактическим прогоном (push не выполнялся).

## 9. Критерии приёмки (DoD)

- [ ] Все create entry points перечислены с `file:line` и доказательно проходят через staging;
      прямых записей/truncate конечного архива вне staging нет (или каждая находка помечена BLOCKING).
- [ ] Полный прогон решения выполнен: 0 failed; фактическое число skipped указано и объяснено.
- [ ] Adversarial critic выполнен по всему диапазону `c718e68..HEAD` с вердиктом и находками
      (BLOCKING/MAJOR/MINOR/NIT), каждая находка — с `file:line` и доказательством.
- [ ] Known limitations перечислены (§8 — минимум) без запрещённых формулировок.
- [ ] Изменён только отчёт; `git status --short` пуст; `git diff HEAD --stat` пуст; коммитов нет.
- [ ] Отчёт написан инкрементально (раздел «0. СТАТУС/VERDICT» — первым и обновляется по ходу).

## 10. Структура отчёта `.agent/reports/SEC002_GATE_REPORT.md`

```text
# SEC-002 — глобальный gate (отчёт)
## 0. СТАТУС / ИТОГОВЫЙ VERDICT GATE (обновлять по ходу)
## 1. No-bypass call graph (таблица: entry point → staging → публикация, file:line)
## 2. Поиск обходных маршрутов (команды, вхождения, классификация каждого)
## 3. Полный прогон (фактические числа, skipped и его причина)
## 4. Adversarial critic диапазона c718e68..HEAD (находки по уровням)
## 5. Проверка сохранности ранее закреплённых гарантий (F1/F2/M4B/M5.2/M6.1B/M6.4B/F3/M7)
## 6. Known limitations (честный список)
## 7. Что gate НЕ доказывает (границы: CI-матрица без push, interop без 7-Zip, in-memory маршруты)
## 8. Рекомендации: какие находки оформить отдельными шагами (id, роль, оценка)
## 9. Выполненные команды
```

## 11. Финальный ответ (текстом, на русском)

```text
1. STATUS: DONE | BLOCKED
2. TASK: A10 — глобальный gate SEC-002
3. CHANGED FILES: (только отчёт)
4. VERIFICATION: (фактические числа прогона; git status --short; git diff HEAD --stat;
   сколько entry points проверено; сколько находок по уровням)
5. SELF REVIEW: (что доказано, а что нет; где граница доказательности)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (вердикт gate; какие находки требуют отдельных шагов; готов ли SEC-002
   к A11 doc sync и A12 merge)
8. ИТОГОВЫЙ VERDICT GATE: APPROVE | APPROVE_WITH_FINDINGS | REJECT — 5–15 строк обоснования
```

Язык отчёта — русский; код, пути, идентификаторы, точные сообщения — в оригинале.
Догадки и непроверенные утверждения запрещены: каждая ссылка — результат grep/чтения.
