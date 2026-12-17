# A2A3-R — независимое ревью диффа F3 (ревьюер: deepseek-v4-pro)

## 1. VERDICT: APPROVE_WITH_COMMENTS

Комментарии — только NIT (неточные line-ссылки в пакете/отчёте исполнителя), ни один из них
не относится к самому диффу и не требует правки кода перед коммитом. BLOCKING и MAJOR нет.

## 2. Независимое воспроизведение: фактические выводы команд

Начальное состояние (до любых проверочных действий):

```text
git status --short:
 M LzmaSharp.sln
 M docs/TESTS_PLAN.md
 M docs/plans/CURRENT_WORK_STATE.md
 M docs/plans/F3_PATH_IDENTITY_DESIGN.md
 M src/Lzma.Ui/Lzma.Ui.csproj
 M src/Lzma.Ui/Services/StagedVolumeSet.cs
 M tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
?? tests/Lzma.Ui.CwdProbe/

git log --oneline -3:
0690945 Док: зафиксировать дизайн F3 (frozen path identity) и обновить контрольную точку
042ffeb Безопасность: запретить изменение опубликованного Manifest
c718e68 Док: завершить SEC002-M6 после финальной проверки

git branch --show-current: fix/sec002-multivolume-transaction
git rev-parse HEAD: 06909457834cd741a3ae13d9a1c5ac0be35c1b24
```

Команды воспроизведения (фактический вывод):

```text
$ git diff --stat
 LzmaSharp.sln                               |  15 ++
 docs/TESTS_PLAN.md                          |  15 ++
 docs/plans/CURRENT_WORK_STATE.md            |  41 +++++-
 docs/plans/F3_PATH_IDENTITY_DESIGN.md       |  12 +-
 src/Lzma.Ui/Lzma.Ui.csproj                  |   1 +
 src/Lzma.Ui/Services/StagedVolumeSet.cs     |  28 +++-
 tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs | 211 ++++++++++++++++++++++++++++
 7 files changed, 309 insertions(+), 14 deletions(-)

$ dotnet build LzmaSharp.sln -c Release
Сборка успешно завершена.
    Предупреждений: 0
    Ошибок: 0

$ dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
Пройден!   : не пройдено     0, пройдено   221, пропущено     0, всего   221

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
Пройден!   : не пройдено     0, пройдено  1699, пропущено     0, всего  1699

$ git diff --check
(пусто; единственное сообщение — LF→CRLF warning, не является дефектом diff --check)
exit=0
```

Финальное состояние (после всех проверок):

```text
git status --short:
 M LzmaSharp.sln
 M docs/TESTS_PLAN.md
 M docs/plans/CURRENT_WORK_STATE.md
 M docs/plans/F3_PATH_IDENTITY_DESIGN.md
 M src/Lzma.Ui/Lzma.Ui.csproj
 M src/Lzma.Ui/Services/StagedVolumeSet.cs
 M tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
?? tests/Lzma.Ui.CwdProbe/
```

Состав рабочей копии до и после **полностью совпадает**; ни одного файла не создано/не изменено
сверх единственного разрешённого `.agent/reports/A2A3_REVIEW_REPORT.md`.

Проверка отсутствия остатков временных каталогов теста:

```text
$ find "${TEMP}" -maxdepth 1 -type d -name "lzmasharp-f3-cwd-*"
(пусто; count = 0)
```

## 3. Проверка по 16 пунктам пакета (по каждому: вывод, находки, EVIDENCE)

### П.1 — Manifest возвращает исходные строки, не mutable backing list (M6.2, F2)
ВЫВОД: выполняется.

- `Manifest => _manifest.AsReadOnly()` (строка 110) — **не изменено** диффом.
- `_manifest.AddRange(stagedVolumePaths)` (строка 189) — **не изменено** диффом; в `_manifest`
  по-прежнему кладутся исходные строки, а канонические идут в отдельное поле `_operationalPaths`.
- Pin-тесты существуют и зелёные (в рабочей копии, после добавления `using System.Diagnostics;`
  нумерация сдвинута на +1 относительно HEAD `042ffeb`): `:1388` `Assert.Equal(firstManifest, set.Manifest)`,
  `:1482` `Assert.Empty(setCreated.Manifest)`, `:1489` `Assert.Equal(createdManifest, setCreated.Manifest)`,
  `:1518` `Assert.Equal(manifestAfterDispose, setDisposed.Manifest)`, `:1559–1560` (immutability через
  `IList<string> mutableView`), `:1570` `Assert.Equal(expectedManifest, set.Manifest)`.

EVIDENCE: `grep -n "_manifest\|Manifest =>" src/Lzma.Ui/Services/StagedVolumeSet.cs`;
`grep -n "firstManifest\|createdManifest\|manifestAfterDispose\|mutableView\|expectedManifest" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`;
прогон `Lzma.Ui.Tests` = 221/0.

### П.2 — валидация и поздний I/O используют одну и ту же frozen path identity; нет частичных состояний
ВЫВОД: выполняется.

- `string normalized = Path.GetFullPath(path);` (строка 162) — тот же `normalized`, что используется
  в проверке дубликатов (`normalizedPaths.Add`) и коллизий (`PathComparer.Equals`), накапливается
  в локальный `frozenPaths.Add(normalized)` (строка 163).
- Запись в поле `_operationalPaths.AddRange(frozenPaths)` (строка 190) выполняется **только после**
  прохождения всех проверок, рядом с `_manifest.AddRange(stagedVolumePaths)` (строка 189) и до
  `_state = State.Ready;` (строка 191). При любом отказе валидации (null/empty/whitespace/дубликат/
  коллизия — все бросают до строки 189) ни `_manifest`, ни `_operationalPaths` не заполняются,
  `_state` остаётся `Created`.

EVIDENCE: `sed -n '155,192p' src/Lzma.Ui/Services/StagedVolumeSet.cs`; чтение полного метода `SetVolumes`.

### П.3 — ровно четыре точки позднего I/O
ВЫВОД: выполняется, ровно четыре замены `_manifest` → `_operationalPaths`:

- строка 248 — precheck `foreach (string stagedPath in _operationalPaths)` → `Exists` (:250) + `FileNotFoundException` (:252);
- строка 313 — источник `_fileOperations.Move(_operationalPaths[i], finalPath, overwrite: false);`;
- строка 398 — cleanup staged в `RollbackPublish` `foreach (string staged in _operationalPaths)`;
- строка 500 — `var victims = new List<string>(_operationalPaths);` в `Dispose`.

EVIDENCE: `grep -n "_operationalPaths" src/Lzma.Ui/Services/StagedVolumeSet.cs` — ровно 5 вхождений
(объявление :66 + 4 использования); `git diff src/Lzma.Ui/Services/StagedVolumeSet.cs` — 4 строки
`-_manifest` / 4 строки `+_operationalPaths` в точках I/O.

### П.4 — destination-сторона НЕ заморожена (F3-Q3, выход за scope = BLOCKING)
ВЫВОД: выполняется, заморозки destination нет.

- `finalPath = VolumeSpanningWriteStream.VolumePath(_destinationBasePath, i)` — в цикле публикации
  (:312) и в `BackupFinalVolumes` (:435) остаются на `_destinationBasePath` (не frozen).
- `firstAdditional = VolumeSpanningWriteStream.VolumePath(_destinationBasePath, _manifest.Count)` (:261) — не тронут.
- `ProbeStagedVolumes()` (:536, `_stagedBasePath`) и `BuildStagedBasePath(destinationBasePath)` — не тронуты.

EVIDENCE: `grep -n "VolumePath\|firstAdditional\|_stagedBasePath\|_destinationBasePath" src/Lzma.Ui/Services/StagedVolumeSet.cs`;
дифф не содержит изменений этих строк.

### П.5 — PathComparer / lifecycle / M4B / M5.2 не затронуты
ВЫВОД: выполняется.

- `PathComparer` — объявление на :42–43 (без изменений), используется на :146 и :179 (без изменений).
- `State`-машина, one-shot `Commit` (guard :228–236, finally :343–350), M4B commit point
  (`_state = State.Committed` на :334), M5.2 conflict policy (:261–265) — в диффе не изменены.

EVIDENCE: `git diff src/Lzma.Ui/Services/StagedVolumeSet.cs` — изменены только поле,
`SetVolumes` (frozenPaths) и 4 точки I/O + XML-док `Commit`; `grep -n "PathComparer\|State.Committed\|firstAdditional"`.

### П.6 — нет symlink/reparse/TOCTOU-митигаций; API не изменён; новых типов исключений нет
ВЫВОД: выполняется.

- `grep -rn "ResolveLinkTarget\|ReparsePoint\|IsSymbolicLink\|GetLinkTarget" src/` — пусто.
- `grep -rn "IsPathRooted\|DirectoryNotFoundException\|GetTempFileName" src/ tests/` — пусто.
- Публичный/internal API не изменён: сигнатуры `SetVolumes`/`Commit`/`Dispose`/`Manifest`/
  `DestinationBasePath`/`StagedBasePath` прежние; `IStagedVolumeFileOperations` не тронут.
- Единственный новый текст — `<exception cref="FileNotFoundException">` в XML-доке `Commit`
  (документация уже существующего исключения, не новый тип). Новых `class …Exception` нет
  (единственный — существовавший `StagedVolumeConflictException` на :575).

EVIDENCE: grep-команды выше; `git diff` не содержит сигнатур/видимостей.

### П.7 — F3-Q2: FileNotFoundException.FileName = frozen + XML-док
ВЫВОД: выполняется.

- `throw new FileNotFoundException(сообщение, stagedPath)` (:252), где `stagedPath` теперь итерируется
  по `_operationalPaths` (:248) → `FileName` содержит канонический (frozen) путь.
- XML-док `Commit` дополнен `<exception cref="FileNotFoundException">` (:215–221) с явной формулировкой:
  «Свойство `FileName` содержит канонический (frozen) путь … а не исходную строку manifest».
- Текст самого сообщения исключения не изменён (соответствует F3-Q2 «текст сообщения не меняется»).

EVIDENCE: `sed -n '245,256p'` и `sed -n '212,222p' src/Lzma.Ui/Services/StagedVolumeSet.cs`.

### П.8 — дифф минимальный
ВЫВОД: выполняется.

- A3 (production): `src/Lzma.Ui/Services/StagedVolumeSet.cs` = +24/−4 (по hunk-ам: +11 поле,
  +1 frozenPaths var, +1 frozenPaths.Add, +1 _operationalPaths.AddRange, +6 XML-док, +4 замены; −4 замены).
  Нет попутного рефакторинга, чистки предупреждений, правок форматирования незатронутых строк.
- Сборка в изменённых файлах: 0 предупреждений (инкрементальный `dotnet build` пересобрал изменённые
  проекты — 0 warnings).

EVIDENCE: `git diff --stat` и полный `git diff src/Lzma.Ui/Services/StagedVolumeSet.cs`; `dotnet build` → «Предупреждений: 0».

### П.9 — CWD меняется только в процессе пробы, не в тест-раннере
ВЫВОД: выполняется.

- `grep -rn "CurrentDirectory" tests/Lzma.Ui.Tests/ src/Lzma.Ui/` — пусто.
- `grep -rn "SetCurrentDirectory" --include=*.cs` — только `tests/Lzma.Ui.CwdProbe/Program.cs:35` и `:43`.
- Тест-родитель запускает пробу через `ProcessStartInfo.WorkingDirectory = initialCwd` (не меняет
  `Environment.CurrentDirectory` раннера), а смена CWD внутри пробы изолирована дочерним процессом.

EVIDENCE: grep-команды; чтение `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (метод `RunCwdProbe`)
и `tests/Lzma.Ui.CwdProbe/Program.cs`.

### П.10 — инварианты проверяются по фактической ФС (не assert-only, не self-referential)
ВЫВОД: выполняется.

Тест проверяет: `File.Exists(publishedInValidated)`, `File.ReadAllText(publishedInValidated) == "A1"`
(И1); sentinel существует и `== "B1"` (И2); отсутствие публикации в switchedDir (И2б); отсутствие
staged-тома в validatedDir (И3, «перенесён, а не скопирован»); `Assert.Empty(*.bak)` (И4).
Всё по реальной ФС, а не по сообщениям production-кода (stdout/stderr пробы прикладываются только
к диагностике отказа).

EVIDENCE: `git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` — тело теста.

### П.11 — тест различает base и future поведение
ВЫВОД: выполняется (по логике кода; повторный RED-прогон невозможен без revert, что запрещено).

- До фикса `_manifest` хранил относительное `"staged.001"`; `Move(_manifest[i], …)` в `Commit`
  резолвил его относительно нового CWD (switchedDir) → переносил sentinel `"B1"` → нарушал И1/И2/И3
  (совпадает с заявленным RED `Expected: "A1", Actual: "B1"`).
- После фикса `_operationalPaths[i]` — абсолютный путь `validatedDir\staged.001`, независимый от CWD → И1–И4 зелёные.
- Фактически тест зелёный (221/0), и его ассерт на байты `"A1"`/`"B1"` неустранимо отличил бы base-поведение.

EVIDENCE: чтение production-кода до/после фикса (дифф); чтение тела теста; прогон 221/0.

### П.12 — единственная production-правка A2 = одна строка InternalsVisibleTo
ВЫВОД: выполняется.

- `git diff src/Lzma.Ui/Lzma.Ui.csproj` — ровно одна добавленная строка
  `<InternalsVisibleTo Include="Lzma.Ui.CwdProbe" />`; `OutputType`/`TargetFramework`/пакеты не менялись.

EVIDENCE: `git diff src/Lzma.Ui/Lzma.Ui.csproj`.

### П.13 — отсутствие тихого skip (отклонение F3-Q4a)
ВЫВОД: выполняется (fail-fast, тихий skip отсутствует).

- `LocateCwdProbe()` при отсутствии сборки бросает `FileNotFoundException` с перечнем проверенных
  путей и инструкцией «Соберите решение целиком» (:1717–1721); тихого `return` нет.
- Фактический прогон: `пропущено 0` (skip = 0) — тест реально выполнился, а не пропущен.
- См. отдельную оценку отклонения в §4.

EVIDENCE: `git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (метод `LocateCwdProbe`);
вывод `dotnet test` («пропущено 0»).

### П.14 — cleanup временных каталогов
ВЫВОД: выполняется.

- Тест оборачивает сценарий в `try/finally` с `Directory.Delete(root, recursive: true)`
  (+ `catch (IOException/UnauthorizedAccessException)` для best-effort).
- После фактического прогона в `%TEMP%` нет каталогов `lzmasharp-f3-cwd-*` (count = 0).

EVIDENCE: `git diff` (блок `finally`); `find "${TEMP}" -maxdepth 1 -type d -name "lzmasharp-f3-cwd-*"`.

### П.15 — честность документации (doc-tail)
ВЫВОД: выполняется.

- `docs/plans/CURRENT_WORK_STATE.md` (diff): статус F3 «фикс внесён, ожидает независимого ревью»,
  «**не закрыт**», «SEC-002 остаётся открытым (впереди M7, global gate)». Остаточные ограничения
  перечислены явно (freeze лексический/SEC-003, destination-сторона зависит от CWD, окно записи томов,
  повторный `Delete` при не-rooted destination). Числа 221/1699 — из фактического прогона.
- `docs/plans/F3_PATH_IDENTITY_DESIGN.md` (diff): «ожидает независимого кросс-семейного ревью»,
  «SEC-002 остаётся открытым». Запрещённых формулировок нет.
- grep запрещённых формулировок по трём изменённым `.md`: единственные совпадения — это отрицания
  («Никаких гарантий атомарности…», «не заявлять atomicity», «не заявляется») и историческая заметка
  «После объявления SEC-002 закрытым в `main`…» (строка :54, вне диффа, относится к уже закрытому
  подэтапу SEC002-M6). Ни одного утверждения о закрытии F3/SEC-002 или «полной безопасности» нет.

EVIDENCE: `git diff` трёх doc-файлов; `grep -niE "(атомарн|atomic|…)"` по изменённым `.md` (см. §9).

### П.16 — allowlist соблюдён
ВЫВОД: выполняется.

- Изменённые/добавленные файлы — ровно те, что перечислены в §2 пакета: 7 tracked `M` + 1 `??`
  (`tests/Lzma.Ui.CwdProbe/` с 2 файлами). Сверх списка — только разрешённый отчёт ревью.
- `git diff --name-only` (tracked): LzmaSharp.sln, docs/TESTS_PLAN.md, docs/plans/CURRENT_WORK_STATE.md,
  docs/plans/F3_PATH_IDENTITY_DESIGN.md, src/Lzma.Ui/Lzma.Ui.csproj, src/Lzma.Ui/Services/StagedVolumeSet.cs,
  tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs. Новый каталог — `tests/Lzma.Ui.CwdProbe/` (csproj + Program.cs).

EVIDENCE: `git status --short`, `git diff --name-only`, `find tests/Lzma.Ui.CwdProbe -type f`.

## 4. Оценка отклонения F3-Q4a (fail-fast вместо skip)

**Вывод: fail-fast приемлем и предпочтителен; требовать именно skip не нужно.**

Факты:

- `Assert.Skip` отсутствует в `xunit 2.9.3` (`tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj:13`
  `<PackageReference Include="xunit" Version="2.9.3" />`). Проверка бинарника
  `artifacts/bin/Lzma.Ui.Tests/release/xunit.assert.dll` через `strings | grep -iE
  "SkipException|DynamicSkip|Assert.Skip"` — вхождений нет (символ `Skip` появился в xUnit v3).
- `Xunit.SkippableFact` — новая зависимость и правка вне allowlist A2 (allowlist разрешает только
  добавление `InternalsVisibleTo` одной строкой; пакет в списке отсутствует).
- Реализованный fail-fast строже skip: при несобранной пробе тест **падает** с явным сообщением и
  перечнем проверенных путей, а не становится ложно-зелёным/пропущенным. Это консервативнее
  «capability-skip» и исключает маскировку неполной сборки решения.
- Фактический прогон показал `пропущено 0` — тихого skip нет, тест реально исполнялся и прошёл.

Формально это отклонение от буквы F3-Q4a, но оно не требует новой зависимости, не выходит за
allowlist и делает проверку строже. Рекомендую владельцу явно зафиксировать fail-fast как принятую
форму F3-Q4a (без изменения кода). BLOCKING это не является.

## 5. Дополнительный анализ

### 5.1 Расхождение `_operationalPaths` и `_manifest` по длине/порядку
ВЫВОД: расхождение невозможно в нормальных путях выполнения.

- Повторный `SetVolumes`: невозможен — guard `_state != State.Created` (:135–138) бросает
  `InvalidOperationException`; после успеха `_state = Ready`, после `Commit`/`Dispose` — `Committed`/
  `Failed`/`Disposed`. Метод исполняется ровно один раз.
- Отказ валидации: `_manifest.AddRange` (:189) и `_operationalPaths.AddRange` (:190) находятся
  **после** всех проверок; при любом `ArgumentException` до строки 189 оба списка остаются пустыми.
- `Dispose` до `SetVolumes`: оба списка пусты; `Dispose` оперирует только `ProbeStagedVolumes()`.
- Порядок: `frozenPaths.Add(normalized)` добавляется в том же цикле `for (int i …)`, что и исходный
  `stagedVolumePaths[i]` → порядок `_operationalPaths` совпадает с `_manifest`; в цикле публикации
  `_operationalPaths[i]` индексируется по `i < _manifest.Count` (:310) → безопасно при равных длинах.

Единственный теоретический зазор — OOM между двумя `AddRange` (строка 189 успела, строка 190 нет):
тогда `_manifest` заполнен, `_operationalPaths` пуст, `_state` остаётся `Created`. Это фатальный
процессный сбой (не контролируемое `IOException`/`UnauthorizedAccessException`), не достижимый через
входные данные и не дающий возможности повторного `Commit` (состояние `Created` → `Commit` бросит
`InvalidOperationException` «Manifest не заполнен»). Не является практическим дефектом; фиксирую как NIT
(при желании можно поменять порядок или объединить в один список кортежей — но это выходит за минимальность).

### 5.2 Канонизация: UNC / `\\?\` / символьные ссылки / регистр / повторяющиеся разделители
ВЫВОД: новых сценариев, меняющих наблюдаемое поведение сверх описанного, не найдено (находка = «нет»,
не «догадка»).

- UNC и `\\?\`-пути: `Path.GetFullPath` возвращает уже-rooted строку без смены корня (для UNC
  сохраняется `\\server\share\…`, для device-path сохраняется префикс `\\?\`). Для таких входов
  исходная строка и frozen-строка указывают на тот же объект; единственное возможное отличие —
  лексическая нормализация разделителей/`.`/`..` (см. ниже).
- Символьные ссылки/reparse: `Path.GetFullPath` их **не** разрешает (только лексическая нормализация).
  Это явно зафиксированная граница «freeze лексический» (SEC-003, фаза D) — не новое поведение.
- Регистр букв на Windows: `Path.GetFullPath` регистр не меняет; сравнение идёт через
  `PathComparer` = `OrdinalIgnoreCase` (Windows) — без изменений. I/O на NTFS регистронезависим.
- Повторяющиеся разделители / смешение `/` и `\`: `Path.GetFullPath` схлопывает их в каноническую
  форму. Это единственное наблюдаемое изменение строки — и оно проявляется **только** в
  `FileNotFoundException.FileName` (строка диагностики), что и предписано F3-Q2. Целевой файл при
  этом тот же (ОС трактует `C:\a\\b` и `C:\a\b` одинаково), поэтому `Exists`/`Move`/`Delete`
  функционально не меняются.
- Относительные `.`/`..` в staged-путях: до фикса резолвились относительно CWD-на-момент-I/O, после —
  относительно CWD-на-момент-валидации. Это и есть суть фикса (F3), а не побочный эффект.

Существующие тесты, сравнивающие журнал операций посимвольно (`StagedVolumeSetTests.cs:104–107`,
`:338–339`, `:431–436`, `:1306–1309`), используют канонические входы
`Path.Combine(Path.GetTempPath(), …)` + суффиксы — прогон 221/0 подтверждает идентичность (риск из
дизайна §8.1 не материализовался).

## 6. Новое, не покрытое диффом и дизайном

Существенных новых проблем не обнаружено. Отмечаю только уже описанные в дизайне/пакете остаточные
ограничения (не дефекты диффа):

1. Повторный `Delete` одного staged-файла в `Dispose` при не-rooted destination: `_operationalPaths`
   содержит абсолютные frozen-пути, а `ProbeStagedVolumes()` возвращает пути из `_stagedBasePath`
   (не frozen); `victims.Contains(path)` использует default-строковое сравнение → один физический
   файл может попасть в `victims` дважды. Для `File.Delete` вторая попытка — no-op; описано в
   дизайне §8.2/§6.4 и пакете §7; comparer на :505 намеренно не менялся (вне scope).
2. Теоретический OOM-зазор между двумя `AddRange` (см. §5.1) — NIT, не практический дефект.
3. Destination-сторона остаётся CWD-зависимой (F3-Q3) — не расширялась, как и предписано.

## 7. Итоговый перечень находок (BLOCKING / MAJOR / MINOR / NIT)

**BLOCKING:** нет.
**MAJOR:** нет.
**MINOR:** нет.

**NIT:**

- N1. Пакет §4.2: ссылка на `normalized = Path.GetFullPath(path)` указана как `:160`; фактически
  в рабочей копии это строка `:162` (off-by-2 после правок A3). Существо утверждения верно.
- N2. Пакет §4.1 и A3_SPEC_PACK §6: pin-тесты указаны по нумерации HEAD `042ffeb`
  (`:1387/:1481/:1488/:1504–1517/:1559/:1569`); в рабочей копии (после `using System.Diagnostics;`
  на строке 1) они на +1 (`:1388/:1482/:1489/:1505–1518/:1560/:1570`). Существо верно.
- N3. `A3_FIX_REPORT.md` §2 заявляет «+28 строк, 0 удалений»; фактический дифф — **+24/−4**
  (28 строк итого). Число в пакете (`+24/−4`) корректно; неточность — в отчёте исполнителя.
- N4. Теоретический OOM-зазор между `_manifest.AddRange` и `_operationalPaths.AddRange` (§5.1) —
  не практический дефект; фиксирую для полноты анализа расхождения, не требует правки.
- N5. `Dispose`-dedupe при не-rooted destination может дать двойной `Delete` — уже документированное
  остаточное ограничение (дизайн §8.2, пакет §7), намеренно вне scope; фиксирую как NIT, не дефект.

Ни один NIT не относится к коду диффа и не требует правки перед коммитом.

## 8. Готовность к коммиту: да / нет (что исправить до коммита)

**Да.** Перед коммитом исправлять ничего не требуется: BLOCKING/MAJOR нет, дифф минимален и корректен,
все gate-прогоны зелёные (0 ошибок сборки, 221/0, 1699/0, `git diff --check` чист). NIT — это
line-ссылки в пакете/отчёте исполнителя (процессные артефакты, не код) и теоретический OOM-зазор;
они не блокируют. Рекомендуется (не обязательно до коммита): владельцу явно зафиксировать fail-fast
как принятую форму F3-Q4a (см. §4).

## 9. Выполненные команды

```text
git status --short
git log --oneline -3
git branch --show-current
git rev-parse HEAD
git diff --stat
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs
git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
git diff src/Lzma.Ui/Lzma.Ui.csproj
git diff LzmaSharp.sln
git diff docs/TESTS_PLAN.md docs/plans/CURRENT_WORK_STATE.md docs/plans/F3_PATH_IDENTITY_DESIGN.md
cat tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj tests/Lzma.Ui.CwdProbe/Program.cs
grep -n "GetFullPath|_manifest|_operationalPaths|PathComparer|firstAdditional|finalPath|VolumePath|FileNotFoundException" src/Lzma.Ui/Services/StagedVolumeSet.cs
grep -n "firstManifest|createdManifest|manifestAfterDispose|mutableView|expectedManifest|SetVolumes_RelativePaths|LocateCwdProbe|RunCwdProbe|DetectConfiguration" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
grep -rn "CurrentDirectory|SetCurrentDirectory" tests/Lzma.Ui.Tests/ src/Lzma.Ui/ tests/Lzma.Ui.CwdProbe/
grep -rn "ResolveLinkTarget|ReparsePoint|IsSymbolicLink|GetLinkTarget|IsPathRooted|DirectoryNotFoundException|GetTempFileName" --include=*.cs src/ tests/
grep -rn "ex.Message|\.Message" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
grep -rn "xunit" tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj
strings artifacts/bin/Lzma.Ui.Tests/release/xunit.assert.dll | grep -iE "SkipException|DynamicSkip|Assert.Skip"
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff --check
find "${TEMP}" -maxdepth 1 -type d -name "lzmasharp-f3-cwd-*"
git status --short          # повторно, в конце
```

Ключевые фактические результаты:

```text
dotnet build:  Ошибок: 0, Предупреждений: 0
Lzma.Ui.Tests:  пройдено 221, не пройдено 0, пропущено 0
Lzma.Core.Tests: пройдено 1699, не пройдено 0, пропущено 0
git diff --check: пусто (только LF→CRLF warning), exit=0
git status --short (до) == git status --short (после)  — 7 M + 1 ??
```
