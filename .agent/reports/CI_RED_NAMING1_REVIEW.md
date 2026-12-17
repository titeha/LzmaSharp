# Ревью диффа «зелёный CI» (CI-RED + NAMING-1) — ревьюер: deepseek-flash

Проверяемый объект: незакоммиченный рабочий дифф из 6 файлов в ветке
`fix/sec002-multivolume-transaction`, HEAD `9d597be`.
Ревьюер: независимая семья моделей (deepseek); исполнитель: `qwen3.7-plus`.
Ограничения ревью соблюдены: код/тесты/csproj/sln/docs/README/планы не правились,
git-состояние не менялось (только чтение и `git status/diff/log/show`),
единственная запись — этот отчёт.

## 1. VERDICT: APPROVE_WITH_COMMENTS

Итог: блокирующих (BLOCKING) находок нет; цель «честно позеленить CI»
достигнута на подтверждённой платформе (Windows). Однако есть две MAJOR-находки:

- **M1** — устаревший/ложный комментарий в новом тесте `BackslashInFileName_PlatformSpecificHandling`
  утверждает, что production-код «делает безусловный `Replace('\\','/')`» и «на POSIX
  выявляет дефект». После NAMING-1 (в этом же диффе) это утверждение неверно.
- **M2** — по пункту 4: на POSIX тест `WriteArchive_PublishFailure_…` инъецирует отказ
  ДО публикации (на `StagedDestination.OpenWrite`), поэтому фаза публикации
  (`Commit` → `File.Move`) на POSIX не покрывается; имя теста вводит в заблуждение.

Обе MAJOR не блокируют микр-шаг «зелёный CI», но M1 рекомендуется исправить в том же
коммите (правило честности документации, `AGENTS.md` §9), M2 — вынести в отдельный шаг
с точным швом инъекции фазы публикации.

## 2. Независимое воспроизведение: фактические выводы команд

Команды и фактические числа (полный список — в разделе 8):

- `git build LzmaSharp.sln -c Release` → **Сборка успешно завершена. Предупреждений: 0, Ошибок: 0**
  (инкрементальная сборка поверх уже собранного дерева). Полная пересборка
  `--no-incremental` → **Предупреждений: 67, Ошибок: 0**; ни одно предупреждение не
  указывает на изменённые файлы (`grep -E "ArchiveEntryNaming|LzmaArchiveServiceWriteArchiveTests"` → NONE).
- `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build`
  → **Пройден! не пройдено 0, пройдено 226, пропущено 0, всего 226** (net10.0).
- `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build`
  → **Пройден! не пройдено 0, пройдено 1699, пропущено 0, всего 1699** (net10.0).

Сверка с заявленным тимлидом (0 ошибок; 226/0/0; 1699/0/0): **совпадает полностью**.

Локальный Linux-прогон недоступен (как и заявлено): подтверждение ubuntu/macos может
дать только CI. Это отражено в разделе 7 как PENDING.

`git status --short` ДО ревью и ПОСЛЕ совпадает: те же 6 файлов со статусом `M`,
состав и `git diff --numstat` неизменны.

## 3. Проверка по 10 пунктам (вывод, находки, EVIDENCE по каждому)

### Пункт 1. Инварианты не ослаблены — PASS
- Тест `WriteArchive_PublishFailure_PreservesExistingArchiveAndCleansStaging`: три assert'а
  сохранены без изменения:
  - `Assert.False(written);`
  - `Assert.Equal(original, File.ReadAllBytes(destination));`
  - `Assert.Equal([destination], Directory.GetFiles(dir));`
  EVIDENCE: `tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs:107–109` (текущая версия);
  дифф `@@ -96,7 +111,15 @@` добавляет только платформенную ветку инъекции и `finally`,
  строки assert'ов не входят в изменённые раскраски диффа.
- Три naming-теста: ожидания не изменены —
  `Assert.Equal("docs/a.txt", name)` (`:13`), `Assert.Equal("docs/sub/deep/b.txt", name)` (`:22`),
  `Assert.Equal("docs/sub/b.txt", name)` (`:31`).
  EVIDENCE: `git diff` показывает изменения только в строках формирования входных путей
  (`string rootFolder = …`/`string file = …`), строки `Assert.Equal` отсутствуют в диффе.

### Пункт 2. Нет тихих пропусков — PASS
- `grep -n "Assert.True(true)\|if (!OperatingSystem.IsWindows()) return\|return;"` по двум изменённым
  тест-файлам → **NONE FOUND**.
- Платформенные ветки обе выполняют содержательную логику: новый тест
  `BackslashInFileName_PlatformSpecificHandling` имеет содержательные assert'ы в обеих ветках —
  `Assert.Equal("docs/a/b.txt", name)` (Windows, `:57`) и `Assert.Equal("docs/a\\b.txt", name)`
  (POSIX, `:63`). EVIDENCE: `tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs:54–64`.
- В `WriteArchive_…` обе ветки `if/else` (`:91`, `:114`) меняют состояние (атрибут / права),
  пустых веток нет. EVIDENCE: `git diff -w` по файлу — обе ветки содержат вызовы `File.*`.

### Пункт 3. Корректность production-фикса — PASS
EVIDENCE: `git show HEAD:src/Lzma.Ui/Services/ArchiveEntryNaming.cs` vs рабочая копия.
- Было (HEAD): `string relative = Path.GetRelativePath(root, fileFullPath).Replace('\\', '/');`
  Стало: `string relative = Path.GetRelativePath(root, fileFullPath);` + блок
  `if (OperatingSystem.IsWindows()) { relative = relative.Replace('\\', '/'); }`.
  Замена выполняется **только** при `OperatingSystem.IsWindows()` — подтверждено.
- `string root = rootFolderPath.TrimEnd('/', '\\');` — строка не изменена.
- `string rootName = Path.GetFileName(root);` — не изменена.
- Поведение на Windows идентично прежнему: при `IsWindows()==true` замена выполняется как
  до правки; дважды-выполненная замена `'\\'→'/'` не даёт иного результата.
- XML-doc обновлён и не обещает лишнего: добавлены строки
  «На Windows '\' нормализуется в '/'; на POSIX '\' — легальный символ имени файла
  и сохраняется без замены.» — соответствует реализации.
- Не добавлены нормализация `..`/`.`, проверка rooted-путей, symlink/reparse: в диффе
  присутствует только блок `if (OperatingSystem.IsWindows())`. EVIDENCE: `git diff src/…/ArchiveEntryNaming.cs`
  содержит единственную смысловую правку + 2 строки XML-doc.
- API не изменён: сигнатура `public static string ForFileUnderFolder(string, string)` и
  `internal static class ArchiveEntryNaming` не тронуты.

### Пункт 4. Семантика инъекции на POSIX — см. отдельный раздел 4 (вывод «б»)

### Пункт 5. Корректность восстановления прав — PASS
EVIDENCE: `tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs:114–122`.
- POSIX-ветка `finally` восстанавливает права каталога до
  `UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute` (`:121`) —
  каталог снова writable, внешний `Cleanup(dir)` (`Directory.Delete(dir, recursive: true)`) выполним.
- Риск «оставить каталог только для чтения при падении assert'а» отсутствует: assert'ы лежат
  ВНУТРИ `try`, чей `finally` (`:113–123`) выполняется всегда; восстановление идёт до выхода
  из внешнего `try`, а `Cleanup` — во внешнем `finally` (`:126–131`).
- Замечание (NIT): восстановление задаёт фиксированный режим `rwx`, а не исходный; для свеже
  созданного временного каталога это корректно, group/other-биты не восстанавливаются (несущественно).

### Пункт 6. Пункт C (разница 1699/1697) — PASS
EVIDENCE: `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractUnsafePath.Tests.cs:25–28`:
```
    if (OperatingSystem.IsWindows())
    {
      yield return ["C:/evil.bin"];
      yield return ["file.bin:ads"];
    }
```
- Причина подтверждена фактом кода: `MemberData`-энумератор `InvalidEntryNames()` порождает
  2 дополнительных кейса только на Windows ⇒ xUnit обнаруживает их только на Windows ⇒
  разница 1699 (Windows) / 1697 (POSIX) = 2. Это видимое решение в данных, а не тихий пропуск
  в теле теста (`if (!…IsWindows()) return;` в этом файле отсутствует).
- Запись в `docs/TESTS_PLAN.md` (раздел «Платформенно-зависимые theory-данные (Windows-only)»)
  **не** утверждает «всё покрыто»: прямо сказано «данные не генерируются на не-Windows
  платформах, поэтому xUnit не обнаруживает соответствующие кейсы» и что это отличие
  объясняет разницу 1699/1697.
- Дополнительно проверен claim из той же вставки: аналогичные Windows-only тесты действительно
  используют `if (!OperatingSystem.IsWindows()) return;` в теле —
  `SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs:15`,
  `…InvalidCharacters.Tests.cs:30`, `…ReservedNames.Tests.cs:32`,
  `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs:12`. Заявление соответствует коду.

### Пункт 7. Соответствие allowlist — PASS
EVIDENCE: `git diff --name-only` →
```
docs/TESTS_PLAN.md
docs/plans/CURRENT_WORK_STATE.md
src/Lzma.Core/README.md
src/Lzma.Ui/Services/ArchiveEntryNaming.cs
tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs
tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs
```
- Среди production изменён **только** `src/Lzma.Ui/Services/ArchiveEntryNaming.cs`.
- Тесты — **только** два разрешённых файла; `tests/Lzma.Core.Tests/**` не тронуты
  (проверено составом `git diff --name-only`).
- `.github/**`, `*.csproj`, `*.sln` в диффе отсутствуют. Untracked-файлов нет
  (`git status --porcelain -uall | grep '^??'` → «no untracked»).

### Пункт 8. Минимальность диффа — PASS
EVIDENCE: `git diff --stat -w --numstat`.
- Ни один файл не содержит правок незатронутых строк: `git diff -w` по
  `LzmaArchiveServiceWriteArchiveTests.cs` показывает, что изменились только блоки инъекции,
  `finally` и XML-doc; строки `File.SetAttributes(...)` остались как были.
- Whitespace-only разница (28/5 → 26/3 при `-w`) = два добавленных пустых разделителя
  между блоками `if/else`; переформатирования существующего кода нет.
- Нет «попутной» чистки предупреждений и правок форматирования: полная пересборка
  `--no-incremental` даёт 67 предупреждений, ни одно не относится к изменённым файлам.

### Пункт 9. Независимое воспроизведение — PASS
Все три команды выполнены, числа совпадают с заявленными (см. раздел 2):
0 ошибок; `Lzma.Ui.Tests` 226/0/0; `Lzma.Core.Tests` 1699/0/0.

### Пункт 10. Границы честности — PASS (с оговоркой)
- В диффе и новых комментариях нет заявлений об атомарности, «полной кроссплатформенности»,
  «работает везде», закрытии SEC-001/SEC-002. Поиск по диффу запрещённых формулировок
  (`атомарн`, `работает везде`, `полностью кроссплатформ`, `SEC-00N closed`, `закрыт`)
  даёт только нейтральные упоминания из существующего текста («атомарность набора томов
  отсутствует», «закрыто (M4B)»), не относящиеся к нашим правкам.
- Изменённые doc-файлы **не** заявляют green на ubuntu/macos: `CURRENT_WORK_STATE.md` и
  `src/Lzma.Core/README.md` описывают последний фактический прогон (run `38773220694`,
  HEAD `a25a411`): «windows-latest — success; ubuntu-latest и macos-latest — failure».
  Это честная фиксация факта, не ложное «пройдено».
- **Оговорка (вне сути диффа, но важно для «зелёного CI»):** после этого незакоммиченного
  фикса факт green на ubuntu/macos НЕ подтверждён — он появится только после push и повторного
  прогона CI. Ни в диффе, ни в док-правках это не помечено явным `PENDING`; сам факт
  отсутствует как утверждение, поэтому нарушения честности нет, но в коммит-сообщении/отчёте
  статус Linux/macOS должен остаться PENDING.

## 4. Отдельный вывод по пункту 4: семантика инъекции на POSIX

**Вывод: (б) — приемлемо для достижения цели «зелёный CI», но это ослабление покрытия
конкретной фазы публикации на POSIX; требуется отдельный шаг с точным швом инъекции.
Не является основанием для REJECT.**

Обоснование фактами кода:

- `src/Lzma.Ui/Services/LzmaArchiveService.cs:166–196` — `WriteArchiveAsync`:
  `new StagedDestination(path)` (`:172`), `staged.OpenWrite()` (`:175`, внутри `try`),
  запись байтов (`:177`), `staged.Commit()` (`:180`); перехват `IOException` (`:183`) и
  `UnauthorizedAccessException` (`:187`) → `return false`; `finally { staged.Dispose(); }` (`:194`).
- `src/Lzma.Ui/Services/StagedDestination.cs:53–55` — `OpenWrite()`:
  `return new FileStream(_stagedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);`
- `src/Lzma.Ui/Services/StagedDestination.cs:63–66` — `Commit()`:
  `File.Move(_stagedPath, _destinationPath, overwrite: true);`

| Платформа | Что инъецируется | Где фактически падает | Фаза |
|---|---|---|---|
| Windows | `FileAttributes.ReadOnly` на файле назначения | `Commit` → `File.Move(overwrite:true)` (`LzmaArchiveService.cs:180` → `StagedDestination.cs:65`) | публикация |
| POSIX | каталог без `UserWrite` (`File.SetUnixFileMode(dir, UserRead\|UserExecute)`) | `OpenWrite` → `new FileStream` (`LzmaArchiveService.cs:175` → `StagedDestination.cs:55`) | до публикации |

Фактический вывод:
1. На POSIX отказ происходит на создании staged-файла, то есть ДО записи байтов и ДО `Commit`.
   Ветка «staged-файл полностью записан, но публикация (`File.Move` поверх существующего
   назначения) падает» на POSIX не выполняется вообще. Это реальная потеря покрытия
   фазы публикации на не-Windows.
2. Имя теста `WriteArchive_PublishFailure_…` на POSIX становится неточным: падение
   происходит не на публикации. Комментарий к тесту это честно описывает
   («Это блокирует создание staged-файла в каталоге»), но имя осталось прежним.
3. При этом три заявленных инварианта (written == false; байты назначения целы; в каталоге
   только назначение) на POSIX **реально проверяются** и проходят, то есть тест не стал
   ложно-зелёным и продолжает покрывать контракт «отказ записи ⇒ назначение цело, staged
   убран». Он лишь не покрывает именно фазу публикации.

Почему не (а): утверждение «приемлемая адаптация» верно лишь для зелёного CI как такового,
но по существу покрытие конкретной ветки `Commit`/`File.Move` на POSIX утрачено —
это не эквивалентная замена, а смена проверяемой фазы.

Почему не (в): REJECT был бы оправдан при ложно-зелёном результате, ослаблении инвариантов
или скрытом пропуске. Ничего из этого нет: инварианты сохранены, отказ честный (тест падает
при успешной записи), платформенная адаптация прокомментирована. Цель микр-шага — честно
позеленить CI — достигнута.

Практический вывод (рекомендация для отдельного шага, не для этого коммита): добавить шов
для точной инъекции фазы публикации на POSIX — например, сделать назначением каталог
(тогда `File.Move` падает после успешной staged-записи) либо ввести инъецируемый отказ
`Commit`. Дополнительно — переименовать тест так, чтобы имя сигнализировало платформенную
семантику инъекции (или разнести на два платформенных теста).

## 5. Новое, не покрытое диффом

1. **Проверка green на ubuntu/macos отсутствует.** Все числа получены на Windows; CI-фикс
   (CI-RED + NAMING-1) в этих условиях не подтверждён для POSIX. Ожидание для POSIX:
   Core 1697/0/0, Ui 226/0/0 — но это ожидание, а не факт. Обязательно пометить как PENDING
   до повторного прогона CI.
2. **Inject-через-права каталога обходится root-ом.** Если тесты когда-либо пойдут под
   root (self-hosted/контейнерный Linux), `File.SetUnixFileMode(dir, UserRead|UserExecute)`
   не помешает созданию staged-файла (root игнорирует write-бит каталога), и тест
   `WriteArchive_PublishFailure_…` станет красным из-за `written == true`. GitHub-hosted
   runners (`ubuntu-latest`, `macos-latest`) работают под non-root, поэтому для текущего CI
   это не блокер, но ограничение стоит знать.
3. **Расхождение отчётов исполнителя по числу предупреждений.** `CI_RED_REPORT.md` заявляет
   «67 предупреждений (baseline)», `NAMING1_FIX_REPORT.md` — «5 (все baseline)». Моя полная
   пересборка `--no-incremental`: **67 предупреждений, 0 ошибок** (инкрементальная сборка
   поверх собранного дерева показывает 0 — MSBuild не переэмитит предупреждения). Верным
   является 67; отчёт NAMING-1 по этому пункту неточен. На сам дифф это не влияет.
4. **Расхождение счётчика тестов в doc-правках.** `src/Lzma.Core/README.md` и
   `docs/plans/CURRENT_WORK_STATE.md` заявляют «локально на Windows полный прогон зелёный —
   1924 теста». Это число относится к состоянию ДО этого диффа (225 UI + 1699 Core).
   После добавленного теста фактический Windows-итог = 226 + 1699 = **1925**. Число 1924
   было верным для HEAD `9d597be`, но станет устаревшим сразу после коммита этого диффа.
   (Файлы помечены как «вне сути ревью», но числовой claim зафиксирован.)
5. **Устаревшее описание CI-статуса в doc-правках.** `CURRENT_WORK_STATE.md` и `README.md`
   описывают ubuntu/macos как «падают», что соответствует последнему прогону (до фикса).
   После push + зелёного Linux этот текст снова потребует правки; сейчас он честен.

## 6. Итоговый перечень находок (BLOCKING / MAJOR / MINOR / NIT)

### BLOCKING
- Нет.

### MAJOR
- **M1 (документация/честность).** Комментарии нового теста `BackslashInFileName_PlatformSpecificHandling`
  утверждают поведение, которого уже нет. EVIDENCE: `tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs:38–45`
  («Production-код делает безусловный `Replace('\\', '/')` … на POSIX он выявляет дефект»)
  и `:60–62` («Production-код делает `Replace('\\','/')` → дефект: "docs/a/b.txt" вместо "docs/a\b.txt"»).
  Но production-код в этом же диффе (NAMING-1) заменил безусловный `Replace` на условный
  `if (OperatingSystem.IsWindows())`, поэтому на POSIX тест **проходит**, а не «выявляет дефект».
  Ложное утверждение о текущем состоянии production. Рекомендация: переписать комментарий
  в прошедшем времени / как «regression-guard для устранённого дефекта» (`AGENTS.md` §9).
- **M2 (покрытие).** На POSIX фаза публикации (`Commit`/`File.Move`) тестом
  `WriteArchive_PublishFailure_…` не покрывается — отказ инъецируется раньше, на `OpenWrite`
  (см. раздел 4). Требуется отдельный шаг с точным швом инъекции фазы публикации и/или
  корректировкой имени теста. Не блокирует текущий микр-шаг.

### MINOR
- **m1.** Имя нового теста `BackslashInFileName_PlatformSpecificHandling` — латиницей, тогда как
  остальные тесты в файле названы по-русски (`Файл_ВКорнеПапки_ИмяПапкиПлюсФайл` и т.п.).
  Нарушение локальной конвенции именования тестов.
- **m2.** Внутренний комментарий нового теста (`:47–49`) заявляет «На обоих платформах подаём
  одну и ту же строку пути» и приводит пример `/data/docs/a\b.txt`, но фактически входы РАЗНЫЕ:
  Windows `@"C:\data\docs\a\b.txt"`, POSIX `"/data/docs/a\\b.txt"` (`:49–50`). Комментарий неточен.
- **m3.** Число «1924 теста» в `README.md`/`CURRENT_WORK_STATE.md` устареет до 1925 после
  коммита (см. §5.4).
- **m4.** POSIX-инъекция через права каталога не работает под root (см. §5.2) — риск для
  будущих self-hosted/контейнерных прогонов.

### NIT
- **n1.** Для проверки платформы используется `OperatingSystem.IsWindows()` вместо
  `Path.DirectorySeparatorChar == '\\'`; функционально эквивалентны, менять не требуется.
- **n2.** POSIX-`finally` задаёт фиксированный режим `rwx`, а не исходный; для свежего
  временного каталога это корректно.
- **n3.** `Assert.Equal("docs/a\\b.txt", name)` на POSIX фактически проверяет «замена не выполнена» —
  это осмысленно, но формулировка неочевидна без контекста.

## 7. Готовность к коммиту и push: условно ДА

- BLOCKING-находок нет; allowlist соблюдён; минимальность соблюдена; build 0 ошибок;
  Windows-прогоны зелёные (226/0/0, 1699/0/0); инварианты сохранены; тихих пропусков нет.
- Рекомендация перед коммитом: исправить **M1** (правка комментария в одном тест-файле —
  единственная строка-замечание, при этом файл уже в allowlist диффа). Это устранит
  противоречие «production-фикс ↔ комментарий» внутри одного коммита.
- **M2** не блокирует коммит, но должна быть заведена отдельным шагом; в сообщении коммита
  уместно зафиксировать «POSIX publish-phase coverage отложена».
- Push допустим только с явной оговоркой: **зелёный статус ubuntu/macos пока PENDING**,
  подтверждение — повторный прогон CI после push. Локально POSIX не проверялся.

## 8. Выполненные команды

```text
git status --short                      # ДО: 6 × M
git branch --show-current               # fix/sec002-multivolume-transaction
git log --oneline -3                    # HEAD 9d597be
git diff --numstat                      # 6 файлов, числа совпадают со спеком
git diff (по каждому из 6 файлов)
git diff --name-only                    # allowlist: 6 файлов, production — только ArchiveEntryNaming.cs
git diff --check                        # без ошибок (только informational LF/CRLF)
git diff -w --numstat                   # whitespace-only: 2/2 для write-теста
git diff -w -- tests/.../LzmaArchiveServiceWriteArchiveTests.cs
git show HEAD:src/Lzma.Ui/Services/ArchiveEntryNaming.cs
git status --porcelain -uall | grep '^??'   # нет untracked
sed -n '1,45p' tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractUnsafePath.Tests.cs
sed -n '10,35p' .../SevenZipArchiveDecoderExtractWindows{CaseCollision,InvalidCharacters,ReservedNames}.Tests.cs
sed -n '8,20p'  .../SevenZipReal7zExtractOverwriteReadOnly.Tests.cs
sed -n '150,230p' src/Lzma.Ui/Services/LzmaArchiveService.cs
grep -n "OpenWrite|File.Move|Commit" src/Lzma.Ui/Services/StagedDestination.cs
grep -n "Assert.True(true)|if (!OperatingSystem.IsWindows()) return|return;" tests/...   # NONE
grep -in "<запрещённые формулировки>" (по диффу)                                        # нет запрещённых claims
dotnet build LzmaSharp.sln -c Release                       # 0 ошибок, 0 предупреждений (инкрементально)
dotnet build LzmaSharp.sln -c Release --no-incremental      # 0 ошибок, 67 предупреждений (baseline)
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build   # 226/0/0
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build # 1699/0/0
git status --short                      # ПОСЛЕ: те же 6 × M (без изменений)
```
