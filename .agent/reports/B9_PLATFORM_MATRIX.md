# B9 (SEC-001). Платформенная матрица и документационная часть шага

Дата: 2026-10-19. Автор: тимлид `qwen3.8-max` (без субагентов — правило экономии 3).
Ветка: `fix/sec002-multivolume-transaction`. База: `b714dc5` (doc-tail todo #44 + B8),
оба предшествующих коммита (`1c09fe1`, `78ccc2d`) запушены и зелёные в CI.

## 1. Платформенная матрица SEC-001 (факты, а не оценки)

### 1.1 Локальный хост разработки (измерено в этом шаге)

```text
ОС:             Microsoft Windows 11 Pro, 10.0.28000 Build 28000 (x64)
SDK:            dotnet --version = 10.0.112; global.json фиксирует 10.0.101
Конфигурация:   Release
HEAD:           b714dc5
Lzma.Core.Tests: 1760 passed / 0 failed / 0 skipped (полный прогон)
Lzma.Ui.Tests:   239 passed / 0 failed / 0 skipped (полный прогон)
Целевые SEC-001: 55 passed / 0 failed / 0 skipped
                 (фильтр Transactional|Journal|Preflight|PathLength|PreFlight в Core)
LongPathsEnabled: 1 (хост разработки) — RED для длинных путей без opt-in здесь не наблюдаем
```

### 1.2 Linux и macOS (CI; доказательство — только выводы job'ов)

```text
Workflow:       .github/workflows/ci.yml, матрица [ubuntu-latest, windows-latest, macos-latest],
                SDK из global.json (10.0.101), 7-Zip (7zz 26.04) ставится для interop-тестов
Run 39287836382 (HEAD 78ccc2d, todo #44 + B8): ubuntu success, windows success, macos success
Run 39290490314 (HEAD b714dc5, doc-tail):      ubuntu success, windows success, macos success
```

Ограничение доказательства: анонимный доступ к логам и артефактам jobs (TRX) — 403, поэтому
точные числа passed/skipped по ubuntu и macos в этом отчёте НЕ приводятся (прецедент B3/B4 —
в документации POSIX-числа помечаются как «ожидается»). Ожидаемая дельта по
`docs/TESTS_PLAN.md`: `Lzma.Core.Tests` 1752 passed / 6 skipped (всего 1758) — Windows-only
кейсы с видимым пропуском; дельта в этом шаге не менялась (ядро не правилось).
`Lzma.Ui.Tests` на POSIX локально не измерялся.

### 1.3 Что НЕ измерено (долг, не пробел отчёта)

- capability-probe `NAME_MAX`/`PATH_MAX`, семантика `File.Move` и атрибутов на ubuntu/macos —
  todo #39, ОТЛОЖЕН отдельным решением владельца (пункт 2 плана B9 в этой сессии не выполнялся);
- хост с `LongPathsEnabled=0` (поведение подтверждено кодом и ревью, не замером);
- UNC-пути и `FullPathLimit`-сценарии (todo #39).

## 2. Documentation lint (приёмка B9, п.1)

Проверка по списку `docs/plans/04_DOCUMENTATION_AUDIT.md` §7 на current-документах
(`README.md`, `src/Lzma.Core/README.md`, `src/Lzma.Core/Lzma.Core.csproj`, `docs/SDL.md`,
`docs/ARCHITECTURE.md`, `docs/ROADMAP.md`, `docs/TESTS_PLAN.md`,
`docs/plans/CURRENT_WORK_STATE.md`, `docs/plans/SECURITY_REMEDIATION_PLAN.md`):

```text
«любого размера», «работает везде», «полностью атомарно», «без риска»,
«не держит файл в памяти», «поддерживает > 2 ГиБ» → 0 совпадений
(единственные вхождения — сам реестр 04_DOCUMENTATION_AUDIT.md, где фразы перечислены как
запрещённые, и историческая строка DOC-003 про уже снятое обещание)
```

Вхождения корня «атомарн» в current-документах (SDL 1, CWS 12, SECURITY_REMEDIATION_PLAN 2,
04_DOCUMENTATION_AUDIT 2) проверены построчно: все — отрицания или запреты
(«атомарности набора имён на уровне ОС нет», «не заявляются», «заявлять атомарность … нельзя»).
DOC-001 в части **документации** закрыт; остаток — формулировки в комментариях ядра (раздел 4).

## 3. Изменения документации в этом шаге (docs-only дифф)

- `docs/plans/CURRENT_WORK_STATE.md` §6 «Текущий рабочий пакет»: пакет SEC-002 заменён на
  фактический SEC-001 (фаза B), статус SEC-002 зафиксирован как завершённый по production-коду
  с ручным merge (A12), список «вне scope» приведён к текущим границам и к отложенным владельцем
  пунктам; строка «documentation synchronization вне scope» удалена — она противоречила правилу
  владельца от 2026-10-12 (doc-tail после каждого шага) и фактической практике.
- `docs/plans/CURRENT_WORK_STATE.md` front matter: `last_verified_date`, `active_work_commit`,
  `next_task` (остаток B9 в production-файлах).
- `docs/plans/CURRENT_WORK_STATE.md`: раздел с фактами шага (этот же шаг, числа из раздела 1).
- `docs/SDL.md`, `docs/TESTS_PLAN.md`, `docs/STAGE4_UI_STATUS.md` в этом шаге НЕ правились:
  SDL уже содержит точный scope и отказ от гарантий атомарности/crash-recovery (строки 60–72),
  TESTS_PLAN не менялся (ядро не правилось, дельта POSIX та же), STAGE4 получил пометку
  в предыдущем doc-tail (`b714dc5`).

## 4. Остаток B9 — отдельные шаги в production-файлах (НЕ выполнены)

Allowlist шага B9 в `tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md` ограничен одним test-файлом и
docs-файлами, поэтому перечисленное ниже в docs-only шаг не включалось (правило allowlist,
`AGENTS.md` §6) и требует отдельного решения:

| Пункт | Файл:строка (проверено 2026-10-19) | Характер |
|---|---|---|
| формулировка «с атомарным откатом» в комментарии общего ядра | `SevenZipArchiveDecoder.cs:809` | comments-only |
| «атомарный откат» в XML-доке потокового маршрута | `SevenZipArchiveDecoder.cs:1428` | comments-only (XML-док публичного API) |
| «на диске „ничего не остаётся“» — неточно при откате заменённых файлов | `SevenZipArchiveDecoder.cs:1030` | comments-only |
| неточный XML-док `ZipExtractResult.PathTooLong` (лимит 32767 против фактических 32759 и запаса на суффикс стадии) | `Zip/ZipExtractResult.cs:31–43` | comments-only |
| мёртвая ветвь `TrackAttributeChange` (определение есть, вызовов в `src` и `tests` нет — grep 1 совпадение) | `StagedExtractionJournal.cs:338` | удаление кода (поведения не меняет, но это production-дифф) |
| capability-probe (ReadOnly/атрибуты, `File.Move`, `NAME_MAX`/`PATH_MAX`, UNC, `LongPathsEnabled=0`) | новый test-файл | ОТЛОЖЕНО владельцем (todo #39) |

По правилу «один шаг = одна причина изменения» comments-only правки и удаление мёртвой ветви —
разные шаги; смешивать их с документацией запрещено (`AGENTS.md` §5).

## 5. Верификация шага

```text
git diff --check        → чисто
git diff --numstat      → только docs/plans/CURRENT_WORK_STATE.md (docs-only, без кода)
Build/тесты             → не запускались повторно: дифф markdown-only, кода не касается;
                           последние прогоны на этом HEAD — раздел 1.1
```
