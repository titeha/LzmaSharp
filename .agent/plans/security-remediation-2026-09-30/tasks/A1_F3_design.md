> **ПОПРАВКА 2026-10-13 (A1-cite):** file:line-ссылки и имена тестов, переданные вместе с этим
> заданием (аудиторские карточки F3 / AUD-004…AUD-007), частично не соответствуют HEAD
> `042ffeb`. Фактические значения — `tasks/F3_DESIGN_REPORT.md` §0 и
> `05_EXTERNAL_AUDIT_VERIFICATION.md` §3.5; коррекция ссылок в планах — `.agent/reports/A1_CITE_FIXES.md`.
> Задание выполнено 2026-10-12/13, отчёт: `tasks/F3_DESIGN_REPORT.md`. Текст задания ниже не переписан.

# A1. F3 / AUD-005 — design (read-only)

## Тип задачи
Read-only исследование и дизайн. **Запрещено менять production-код, тесты и создавать коммиты.**

## Контекст (что известно)

`src/Lzma.Ui/Services/StagedVolumeSet.cs`:

- `SetVolumes(IReadOnlyList<string> stagedVolumePaths)` нормализует каждый путь через
  `Path.GetFullPath(path)` только для валидации (дубликаты, коллизии с финальными путями).
- В `_manifest` сохраняются **исходные строки** (это действующий контракт M6.2 — менять его
  нельзя без отдельного решения).
- `Commit()` и `Dispose()` выполняют файловые операции (`Exists`/`Move`/`Delete`) по
  **исходным строкам** `_manifest`, а `Dispose` дополнительно сканирует по `_stagedBasePath`.

Проблема (F3/AUD-005): если путь относительный, `Path.GetFullPath` в `SetVolumes` разрешает
его относительно CWD на момент валидации, а поздние файловые операции разрешают ту же
относительную строку относительно **нового** CWD. Множество путей, которое проверено, может
отличаться от множества, над которым выполняется I/O (validate/use inconsistency).

## Что сделать

1. Прочитать `src/Lzma.Ui/Services/StagedVolumeSet.cs` целиком.
2. Прочитать `src/Lzma.Ui/Services/StagedDestination.cs` и
   `src/Lzma.Ui/Services/StagedVolumeFileOperations.cs`.
3. Найти все места, где `_manifest` используется после `SetVolumes` (Commit, Dispose,
   ProbeStagedVolumes, BuildStagedBasePath).
4. Найти реальные call sites создания `StagedVolumeSet`/`StagedDestination` и ответить:
   передаются ли туда относительные пути в production (см. `LzmaArchiveService.cs` —
   `CreateArchiveToFileAsync`, `CreateZipToFileAsync`, `WriteArchiveAsync`)?
5. Ответить письменно на обязательные вопросы:
   - Есть ли сейчас реальные relative-path call sites?
   - Может ли `Environment.CurrentDirectory` измениться между `SetVolumes` и `Commit`,
     и между `SetVolumes` и `Dispose`, в текущем процессе?
   - Какие exception semantics изменятся при замораживании канонических путей
     (например, что должно быть в `FileNotFoundException.FileName` — original или frozen)?
   - Как сохранить текущее поведение `Manifest` (исходные строки)?
   - Нужен ли отдельный internal список/record для operational paths?

6. Сравнить три варианта и выбрать **рекомендуемый** с обоснованием:
   - Вариант A: запретить относительные staged-пути (новый input contract).
   - Вариант B: хранить два представления — observable `Manifest` (оригинальные строки) и
     внутренний frozen I/O-путь, вычисленный один раз в `SetVolumes`.
   - Вариант C: иной минимальный freeze-path дизайн (только при сохранении публичного
     контракта и отсутствии symlink/reparse гарантий).

7. Сформулировать **минимальный RED-тест**, который однозначно различает текущее (base)
   и целевое (future) поведение, БЕЗ изменения глобального CWD параллельного тест-раннера
   (CWD-тест — в отдельном процессе).

## Ограничения

- Не добавлять symlink/reparse/TOCTOU гарантий (это SEC-003).
- Не менять observable `Manifest` (M6.2).
- Не менять OS-aware comparer (`OrdinalIgnoreCase` Windows / `Ordinal` иначе).
- Не менять публичный API.

## Deliverable

Markdown-отчёт `F3_DESIGN_REPORT.md` (положить в ту же папку, что и этот файл). Разделы:

1. Реальные call sites (с file:line).
2. Ответы на обязательные вопросы.
3. Сравнение вариантов A/B/C.
4. Рекомендуемый вариант + обоснование.
5. Предлагаемый RED-тест (описание, не код).
6. Возможные compatibility impacts.

## Критерии приёмки (Definition of Done)

- Отчёт покрывает все 7 пунктов «Что сделать».
- Для каждого утверждения о call site указан file:line.
- Рекомендация явно сохраняет: observable original `Manifest`; M6 lifecycle; M4B commit point.
- Ни один production/test-файл не изменён (`git status --short` пуст после шага).
- Отчёт не утверждает symlink/TOCTOU-защиту.

## Проверки (команды)

```bash
git status --short      # должно быть пусто (кроме нового .md отчёта, если он не игнорируется)
git branch --show-current
```

## Формат отчёта исполнителя

Стандартный (см. `00_ENVIRONMENT.md` §7). После этого шага — остановиться и ждать решения
владельца по выбору варианта (A/B/C). Implementation не начинать.
