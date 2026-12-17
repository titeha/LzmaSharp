# Задание ревьюеру — F3 / AUD-005 (validate/use consistency)

## Контекст

`StagedVolumeSet.SetVolumes` валидирует staged-пути через `Path.GetFullPath`, но сохраняет
оригинальные строки в `_manifest`; последующие `Exists`/`Move`/`Delete` используют оригинальные
строки. При смене `Environment.CurrentDirectory` между `SetVolumes` и `Commit`/`Dispose`
множество проверенных путей может отличаться от множества путей, над которым выполняется I/O.

Цель фикса: ввести внутренний frozen operational path (вычисляется один раз в `SetVolumes`),
при этом observable `Manifest` продолжает возвращать оригинальные строки (контракт M6.2).

## Что передаётся на review

- Diff изменения в `src/Lzma.Ui/Services/StagedVolumeSet.cs` (шаг A3).
- Новый тест из `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (шаг A2).
- Отчёт `tasks/A1_F3_design.md` (F3_DESIGN_REPORT) для сверки выбранного варианта.
- Результаты проверок исполнителя (build/test).

## Проверить обязательно

1. `Manifest` возвращает исходные строки и не возвращает mutable backing list (не сломан F2).
2. Валидация в `SetVolumes` и I/O в `Commit`/`Dispose` используют одну и ту же замороженную
   path identity.
3. Для уже-абсолютных путей поведение не изменилось.
4. Не добавлено symlink/reparse разрешение (никакого `ResolveLinkTarget` и т.п.).
5. Решено и зафиксировано: `FileNotFoundException.FileName` содержит original или frozen путь;
   соответствует ли это A1.
6. Тест действительно изолирует CWD (не меняет глобальный CWD тест-раннера) и проверяет байты
   sentinel/состав файлов, а не только отсутствие исключения.
7. OS-aware comparer не изменён.
8. Lifecycle M6 и M4B commit point не затронуты.

## Design-review (шаг A1-R) — ревью отчёта дизайна БЕЗ диффа

Передаётся: `tasks/F3_DESIGN_REPORT.md`, этот файл, решения владельца ниже. Ревьюер **не**
пишет код, **не** правит отчёт и план, **не** запускает сборку/тесты; вывод — VERDICT +
находки. Отчёт ревью писать инкрементально в `.agent/reports/A1R_F3_DESIGN_REVIEW.md`.

Решения владельца (2026-10-13, обязательны к соблюдению, переопределять нельзя):

```text
F3-Q1  = Вариант B (frozen operational path; observable Manifest не меняется)
F3-Q2  = FileNotFoundException.FileName содержит frozen (канонический) путь
F3-Q3  = destination-сторона не расширяется; формулировка закрытия ограниченная
F3-Q4  = H2: новый test-only проект tests/Lzma.Ui.CwdProbe + одна строка
         InternalsVisibleTo в src/Lzma.Ui/Lzma.Ui.csproj
F3-Q4a = проба включается в LzmaSharp.sln и CI; при отсутствии бинарника — capability-skip
         с явной причиной (тихий return запрещён)
F3-Q5  = in-process seam-тест отложен до TST-003
F3-Q6  = severity AUD-005: Medium (conditional) с оговоркой про внешнюю оценку High
F3-Q7  = коррекция ссылок выполняется (A1-cite готов, A1-cite-2 — остальные карточки)
F3-Q8  = окно записи томов — отдельное известное ограничение, не исправляется в A3
```

Проверить обязательно:

1. Не менее 10 ссылок `file:line` из отчёта (обязательно из §0, §1.4, §4, §6) сверены
   **самостоятельно** grep/чтением с HEAD `042ffeb`; все расхождения перечислены.
2. Вариант B действительно сохраняет: observable `Manifest` (M6.2), M6 lifecycle,
   M4B commit point, M5.2 conflict policy, M6.3B existence precheck; имена и строки
   pin-тестов, на которые ссылается отчёт, существуют.
3. Отклонение вариантов A/C1/C2/C3 обосновано фактами из кода, а не предпочтениями.
4. Границы честности заявлены явно: freeze лексический (не symlink/reparse/TOCTOU), класс не
   становится CWD-независимым целиком, гарантий атомарности/сохранения архива/обязательной
   очистки нет.
5. RED-тест (§5.1/§5.2) различает base и future поведение, не меняет глобальный CWD раннера,
   проверяет байты/состав файлов, реализуем в allowlist A2 (H2), не assert-only и не
   self-referential.
6. Exception semantics (§2c) полны: типы исключений и их `FileName`/сообщения до и после
   фикса; нет не описанной в отчёте смены наблюдаемого поведения.
7. Раздел §7 отчёта закрыт решениями владельца; новых неучтённых рисков не появилось.
8. В отчёте нет запрещённых формулировок (атомарность, symlink-safe, «без риска»,
   «любого размера», «SEC-002 закрыт», «mobile supported»).
9. Compatibility impacts (§6) оценены, а не заявлены: влияние на существующие тесты и на
   внешних потребителей `IArchiveService`.

VERDICT: `APPROVE` / `APPROVE_WITH_COMMENTS` / `REJECT`. Пункты 1, 2, 4, 5 — блокирующие:
при их нарушении только `REJECT` (шаги A2/A3 не выдаются).

## Формат ответа

По `REVIEWER_GUIDE.md` (VERDICT + BLOCKING/MAJOR/MINOR/NIT + EVIDENCE).
