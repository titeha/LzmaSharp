# A1-cite — коррекция ссылок (отчёт исполнителя)

Репозиторий: `W:\Projects\Windows\LzmaSharp`
Ветка: `fix/sec002-multivolume-transaction`, HEAD `042ffeb`
Режим: правки только внутри gitignored `.agent/`; сборка и тесты НЕ запускались.
Отчёт пишется инкрементально (после каждого файла).

## 1. Таблица правок

### 1.1. `01_AUDIT_SUMMARY.md` (готово — 5 правок, строки 63, 65, 67, 68, 75)

| Файл | Было | Стало | Доказательство (команда + ключевые строки вывода) |
|---|---|---|---|
| `01_AUDIT_SUMMARY.md:63` (F3 / AUD-005, локация) | `StagedVolumeSet.cs:151` (GetFullPath) | `:150` (GetFullPath) | `grep -n "GetFullPath" src/Lzma.Ui/Services/StagedVolumeSet.cs` → `150:      string normalized = Path.GetFullPath(path);` и `164:        string normalizedFinal = Path.GetFullPath(finalPath);` (строка 151 — пустая) |
| `01_AUDIT_SUMMARY.md:63` | `` `:181` (`_manifest.AddRange(stagedVolumePaths)`) `` | `` `:176` (`_manifest.AddRange(stagedVolumePaths)`) `` | `grep -n "_manifest" …` → `176:    _manifest.AddRange(stagedVolumePaths);` |
| `01_AUDIT_SUMMARY.md:63` | `:231` (без указания) | `:228–236` (`Exists` по `_manifest` в `Commit`) | awk 201–300: `228| foreach (string stagedPath in _manifest)`, `230| if (!_fileOperations.Exists(stagedPath))`, `232| throw new FileNotFoundException(`, `236| }` — pre-mutation existence check в `Commit()` (`:201`) |
| `01_AUDIT_SUMMARY.md:63` | `:437` (без указания) | `:432–439` (`Move` в `RestoreBackups`) | awk 340–470: `432| private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)`, `434| for (int i = backups.Count - 1; i >= 0; i--)`, `437| _fileOperations.Move(backupPath, finalPath, overwrite: false);`, `439| }` — I/O идёт по путям, построенным из `VolumePath(_destinationBasePath, i)` (`:415`), а не по нормализованным строкам |
| `01_AUDIT_SUMMARY.md:63` | `:503` (без указания) | `:480–503` (`Delete` в `Dispose`) | awk 460–565: `462| public void Dispose()`, `480| var victims = new List<string>(_manifest);`, `489| foreach (string path in victims)`, `493| _fileOperations.Delete(path);`, `503| }` |
| `01_AUDIT_SUMMARY.md:65` (AUD-007, локация) | `StagedVolumeSet.cs:161–175` | `StagedVolumeSet.cs:161–172` | awk 108–200: `161| for (int j = 0; j < stagedVolumePaths.Count; j++)`, `163| string finalPath = VolumeSpanningWriteStream.VolumePath(_destinationBasePath, j);`, `164| string normalizedFinal = Path.GetFullPath(finalPath);`, `172| }` — закрытие вложенного цикла `j`; `173| }` — закрытие внешнего `i`, `175|` — комментарий к `AddRange` |
| `01_AUDIT_SUMMARY.md:67` (AUD-004 / F2, локация) | `StagedVolumeSet.cs:104` | `StagedVolumeSet.cs:99` | `grep -n "Manifest" …` → `99:  public IReadOnlyList<string> Manifest => _manifest.AsReadOnly();` |
| `01_AUDIT_SUMMARY.md:68` (AUD-006 / F1, локация) | `StagedVolumeSet.cs:127–133` | `StagedVolumeSet.cs:115–120` | awk 108–200: `115| if (_state == State.Disposed)`, `117| throw new ObjectDisposedException(nameof(StagedVolumeSet));`, `118| }`, `120| ArgumentNullException.ThrowIfNull(stagedVolumePaths);`. Диапазон `127–133` на HEAD покрывает `128| // SEC002-M6.2B: shape validation — reject empty list` и проверку пустого списка `129–132`, к порядку guard-ов отношения не имеет |
| `01_AUDIT_SUMMARY.md:75` (ERR-003a, локация) | `StagedVolumeSet.cs:556–570` | `StagedVolumeSet.cs:555–565` | `wc -l src/Lzma.Ui/Services/StagedVolumeSet.cs` → `565`; awk 546–565: `555| internal sealed class StagedVolumeConflictException : IOException`, `565| }` — прежний конец `570` не существует |
| `01_AUDIT_SUMMARY.md:75` (ERR-003a, локация) | `LzmaArchiveService.cs:265` | `LzmaArchiveService.cs:268–271` | awk 200–285: `265|` — пустая строка; `268| catch (System.IO.IOException)`, `270| return SevenZipArchiveWriteResult.InternalError;`, `271| }` — фактическое место маппинга `StagedVolumeConflictException` (наследник `IOException`) в `InternalError` |

### 1.2. `05_EXTERNAL_AUDIT_VERIFICATION.md` (готово — 4 правки, только колонка «факт» в строках 72–75)

| Файл | Было (колонка «факт») | Стало | Доказательство (команда + ключевые строки вывода) |
|---|---|---|---|
| `:72` AUD-004 | `StagedVolumeSet.cs:104` (`_manifest.AsReadOnly()`) | `StagedVolumeSet.cs:99` (`_manifest.AsReadOnly()`) | `grep -n "Manifest" src/Lzma.Ui/Services/StagedVolumeSet.cs` → `99:  public IReadOnlyList<string> Manifest => _manifest.AsReadOnly();` |
| `:73` AUD-005 | `:151` | `:150` | `grep -n "GetFullPath" …` → `150:string normalized = Path.GetFullPath(path);` (`:151` — пустая строка) |
| `:73` AUD-005 | `:161–175` | `:161–172` | awk 108–200 → `161| for (int j = 0; …)`, `172| }` (закрытие вложенного цикла), `173| }` (внешний цикл), `175|` — комментарий |
| `:73` AUD-005 | `:181` (`_manifest.AddRange(stagedVolumePaths)`) | `:176` (…) | `grep -n "_manifest" …` → `176:    _manifest.AddRange(stagedVolumePaths);` |
| `:73` AUD-005 | `:231`, `:437`, `:503` | `:228–236`, `:432–439`, `:480–503` | те же проверки, что и для `01_AUDIT_SUMMARY.md:63` (см. 1.1): `228 foreach (string stagedPath in _manifest)` + `230 !_fileOperations.Exists(stagedPath)` + `236 }`; `432 RestoreBackups(…)` + `437 _fileOperations.Move(backupPath, finalPath, overwrite: false);` + `439 }`; `480 var victims = new List<string>(_manifest);` + `493 _fileOperations.Delete(path);` + `503 }` |
| `:73` AUD-005 | `BuildStagedBasePath:533–545` | `BuildStagedBasePath:533–544` | awk 460–565 → `533| private static string BuildStagedBasePath(string destinationBasePath)`, `544| }` (конец метода), `545| }` (закрывающая скобка класса `StagedVolumeSet`, в диапазон не входит) |
| `:74` AUD-006 | `:127–133` (disposed-guard) | `:115–118` (disposed-guard) | awk 108–200 → `115| if (_state == State.Disposed)`, `117| throw new ObjectDisposedException(nameof(StagedVolumeSet));`, `118| }` |
| `:74` AUD-006 | `:135` (`ThrowIfNull`) | `:120` (`ThrowIfNull`) | awk 108–200 → `120| ArgumentNullException.ThrowIfNull(stagedVolumePaths);` (`:135| var normalizedPaths = new HashSet<string>(PathComparer);`) |
| `:74` AUD-006 | тест `SetVolumes_NullAfterDispose_ThrowObjectDisposedException` | то же имя + пометка `[не подтверждено на HEAD 042ffeb]` | `grep -rn "SetVolumes_NullAfterDispose_ThrowObjectDisposedException" tests/ src/` → **0 совпадений**; `grep -rn "public void SetVolumes_" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` → `1458: public void SetVolumes_NullAfterDispose_ThrowsObjectDisposedException()` |
| `:75` AUD-007 | `:161–175` | `:161–172` | те же, что для `:73` (вложенный цикл `j`: `161`–`172`) |

Колонка «внешний аудит утверждал» в строках 72–75 (например `StagedVolumeSet.cs:104–110`, `StagedVolumeSet.cs:127–159`,
`BuildStagedBasePath:497–506`) не изменялась — это цитата чужого утверждения.
Проверка: `awk 'NR>=72 && NR<=75'` после правок показывает прежние значения во 2-й колонке.

### 1.3. `tasks/A1_F3_design.md` (готово — 1 правка: баннер в начало файла)

| Файл | Было | Стало | Доказательство (команда + ключевые строки вывода) |
|---|---|---|---|
| `tasks/A1_F3_design.md:1` | сразу `# A1. F3 / AUD-005 — design (read-only)` | перед заголовком 5-строчный баннер `> **ПОПРАВКА 2026-10-13 (A1-cite):** …` со ссылкой на `F3_DESIGN_REPORT.md` §0, `05_EXTERNAL_AUDIT_VERIFICATION.md` §3.5 и этот отчёт; тело задания (с `# A1.` и далее) не изменено | проверка: `awk 'NR<=14'` после правки → `1| > **ПОПРАВКА 2026-10-13 (A1-cite):** …`, `6|` пустая строка, `7| # A1. F3 / AUD-005 — design (read-only)`; `wc -l` = 94, баннер занял 6 строк (5 текста + пустая строка-разделитель) → исходный файл был 88 строк; тело задания не изменилось |

Формулировка баннера скорректирована против текста задания: сам файл `A1_F3_design.md` числовых
file:line-ссылок и имён тестов **не содержит** —
`grep -nE '(:[0-9]+|строке|тест [A-Za-z_]+)' .agent/plans/security-remediation-2026-09-30/tasks/A1_F3_design.md`
(до правки) → 0 совпадений. Поэтому баннер указывает, что расхождения относятся к аудиторским
карточкам, передаваемым вместе с заданием, а не к тексту самого задания.

## 2. Подтверждено без изменений

| Место | Что подтверждено | Команда-доказательство |
|---|---|---|
| `01_AUDIT_SUMMARY.md:64` (M7 / SEC-002-R1) | `StagedVolumeSet.cs:432–439` (RestoreBackups) — верно | `awk 'NR==352 \|\| NR==382 \|\| NR==432 \|\| NR==439'` → `432| private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)` … `439| }` |
| `01_AUDIT_SUMMARY.md:64` | `:352–382` (RollbackPublish) — верно | тот же вывод: `352| private void RollbackPublish(` … `382| }` |
| `01_AUDIT_SUMMARY.md:63` | путь `src/Lzma.Ui/Services/StagedVolumeSet.cs` и имена `Commit`/`Dispose`/`ProbeStagedVolumes`/`SetVolumes` существуют | `grep -n "public \|private \|internal "` → `112 SetVolumes`, `201 Commit`, `462 Dispose`, `511 ProbeStagedVolumes`; `wc -l` → 565 |
| `01_AUDIT_SUMMARY.md:74` (ERR-003) | `LzmaArchiveService.cs:218` — верно | awk 200–285 → `218| StagedVolumeSet? stagedVolumes = volumeSize > 0 ? new StagedVolumeSet(destinationPath) : null;` |
| `01_AUDIT_SUMMARY.md:74` (ERR-003) | `MainViewModel.cs:1826–1834` — верно | awk 1822–1838 → `1826| try`, `1828| result = await _archiveService.CreateArchiveToFileAsync(`, `1831| finally`, `1834| }` |
| `05_EXTERNAL_AUDIT_VERIFICATION.md:72` | тест `SetVolumes_ManifestCannotBeMutatedThroughCast` существует | `grep -rn "SetVolumes_ManifestCannotBeMutatedThroughCast" tests/` → `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1536` |
| `05_EXTERNAL_AUDIT_VERIFICATION.md:74, 75` | колонка «внешний аудит утверждал» (`:104–110`, `:127–159`) сохранена без изменений | `awk 'NR>=72 && NR<=75'` после правок |
| `05_EXTERNAL_AUDIT_VERIFICATION.md:133` | `Move(..., overwrite: false)` в `:369` и `:437` — обе строки соответствуют коду (вне allowlist правок, только подтверждение) | awk 340–470 → `369| _fileOperations.Move(backupPath, finalPath, overwrite: false);`, `437| _fileOperations.Move(backupPath, finalPath, overwrite: false);` |
| `05_EXTERNAL_AUDIT_VERIFICATION.md` §3.5 (`:175–214`) и §6 | блок «ОПРОВЕРЖЕНО 2026-10-13» и §6 не тронуты | повторное `awk 'NR>=175 && NR<=202'` — текст идентичен прочитанному до правок; все правки были заменами внутри одной строки (без переносов), `wc -l` файла 311 |
| `tasks/A1_F3_design.md` (тело) | упоминаемые файлы существуют: `StagedVolumeSet.cs`, `StagedDestination.cs`, `StagedVolumeFileOperations.cs` | `ls src/Lzma.Ui/Services/ \| grep -i staged` → 3 файла; `grep -rn "interface IStagedVolumeFileOperations" src/` → `StagedVolumeFileOperations.cs:8` |
| эталонные данные задачи | `StagedVolumeSet.cs` 565 строк; `GetFullPath` только `:150`/`:164`; `_manifest.AddRange` `:176`; `Manifest` `:99`; `SetVolumes` `:112`; `Commit` `:201`; `RollbackPublish` `:352`; `RestoreBackups` `:432`; `BuildBackupPath` `:444`; `Dispose` `:462`; `ProbeStagedVolumes` `:511`; `BuildStagedBasePath` `:533`; класс исключения `:555`; `StagedDestination.cs` 111 строк; `LzmaArchiveService.cs:218/:226/:257`; `MainViewModel.cs:1828` | `wc -l`, `grep -n "GetFullPath"`, `grep -n "_manifest"`, `grep -n "public \|private \|internal "`, `awk` — вывод см. выше |

## 3. Расхождения / не подтверждено

1. **Имя теста в `05_EXTERNAL_AUDIT_VERIFICATION.md:74` не подтверждено.**
   `SetVolumes_NullAfterDispose_ThrowObjectDisposedException` не существует
   (`grep -rn … tests/ src/` → 0 совпадений). Фактическое имя и место:
   `SetVolumes_NullAfterDispose_ThrowsObjectDisposedException` —
   `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1458`
   (`grep -rn "public void SetVolumes_" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`).
   По правилу шага (разрешено править только номера строк/диапазоны) идентификатор **не переписан** —
   к нему добавлена пометка `[не подтверждено на HEAD 042ffeb]`. Существо находки (disposed-guard
   раньше null-guard) подтверждено: `:115–118` до `:120`, и тест `:1458` реально проверяет
   `Assert.Throws<ObjectDisposedException>(() => setDisposed.SetVolumes(null!))` (`:1508`).
2. **`tasks/A1_F3_design.md` не содержит числовых file:line-ссылок и имён тестов.**
   `grep -nE '(:[0-9]+|строке|тест [A-Za-z_]+)'` (до правки) → 0 совпадений. Поэтому баннер
   сформулирован как предупреждение о ссылках из аудиторских карточек, передаваемых с заданием,
   а не о ссылках внутри самого файла задания; иных правок в нём нет.
3. **Вне allowlist (обнаружено, НЕ исправлялось):** `01_AUDIT_SUMMARY.md:74` (ERR-003) ссылается на
   `LzmaArchiveService.cs:265–272`. Фактически `:265` — пустая строка, блоки перехвата:
   `268 catch (System.IO.IOException)` → `271 }` и `272 catch (System.UnauthorizedAccessException)` → `275 }`,
   то есть корректный диапазон `:268–275`. Строка 74 не входит в allowlist шага
   (перечислены строки 63, 65, 67, 68, 75) — правка требует отдельного решения владельца.
4. **Вне allowlist (обнаружено, НЕ исправлялось):** `01_AUDIT_SUMMARY.md:66` (SEC-002 gate) —
   `LzmaArchiveService.cs:200–281`; фактически метод `CreateArchiveToFileAsync` занимает `:200–283`
   (`281| }` — закрытие `finally`, `282| }, token);`, `283| }` — закрытие метода). Ссылка внутри границ
   файла (619 строк), но конец неточен.
5. **Вне allowlist и не проверялось:** остальные строки `01_AUDIT_SUMMARY.md` (§3 и далее —
   SEC-001, SEC-003, SEC-004, RES-001, RES-002 и др.) и ссылки в §2/§4/§5 файла
   `05_EXTERNAL_AUDIT_VERIFICATION.md`, кроме строк 72–75. Их корректность на HEAD `042ffeb`
   в этом шаге не проверялась.
6. **Commit-хэши не перепроверялись:** `9a77de7` (AUD-006 / F1) и `042ffeb` (AUD-004 / F2) остались
   как в исходных строках; `git log`/`git show` не входят в разрешённый набор команд шага.
   `042ffeb` подтверждён только как текущий HEAD (`git rev-parse --short HEAD` → `042ffeb`;
   дополнительная read-only команда вне списка — выполнена до правок, состояние репозитория не меняла).
7. **Наблюдение: у `04_MODEL_ROUTING.md` обновился mtime (не действием исполнителя).**
   `ls -la --time-style=full-iso` → `2026-10-13 21:25:17 +0700`, размер 48030 байт (тот же, что
   в листинге начала шага, где mtime был `Oct 13 01:43`). Этот файл не входит в allowlist, я его
   **не открывал на запись** (инструменты записи применялись только к `01_AUDIT_SUMMARY.md`,
   `05_EXTERNAL_AUDIT_VERIFICATION.md`, `tasks/A1_F3_design.md`, `.agent/reports/A1_CITE_FIXES.md`),
   и до 21:30 я выполнял только чтение (`sed`/`grep`/`awk`/`wc`/`ls`/`find`/`git status`).
   Вероятная причина — действие родительской сессии или внешнего процесса (редактор/синхронизация).
   Для приёмки шага это означает: контроль «изменены только 3 файла allowlist» подтверждается моими
   действиями, но не может быть восстановлен из git (`.agent/` вне индекса, см. §5.1).

## 4. Выполненные команды (фактически)

```bash
# контекст и безопасность (до правок)
git status --short
git branch --show-current
git rev-parse --short HEAD          # вне разрешённого списка, read-only, см. §3.6
ls -la .agent/plans/security-remediation-2026-09-30/ [.agent/…/tasks/ .agent/reports/]

# эталонные блоки (не правились)
sed -n '1,120p' .agent/plans/security-remediation-2026-09-30/tasks/F3_DESIGN_REPORT.md
grep -n "ОПРОВЕРЖЕНО 2026-10-13" -A 80 .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md

# локализация правок в целевых файлах
grep -n "F3 / AUD-005\|M7 / SEC-002-R1\|AUD-007\|SEC-002 gate\|AUD-004 / F2\|AUD-006 / F1\|ERR-003a\|ERR-003 " .agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md
awk 'NR>=50 && NR<=85' .agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md
awk 'NR>=68 && NR<=78 {printf "%d: %.100s\n", NR, $0}' .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md
awk 'NR>=72 && NR<=75' .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md

# факты в коде (каждая подставленная строка)
wc -l src/Lzma.Ui/Services/StagedVolumeSet.cs            # 565
grep -n "GetFullPath" src/Lzma.Ui/Services/StagedVolumeSet.cs     # 150, 164
grep -n "_manifest" src/Lzma.Ui/Services/StagedVolumeSet.cs       # 55, 99, 176, 214, 228, 241, 290, 293, 378, 413, 480
grep -n "Manifest" src/Lzma.Ui/Services/StagedVolumeSet.cs        # 99 (свойство), 98/54 (комментарии)
grep -n "public \|private \|internal \|protected " src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=108 && NR<=200 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=201 && NR<=300 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=340 && NR<=470 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=460 && NR<=565 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=546 && NR<=565 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/StagedVolumeSet.cs
awk 'NR>=200 && NR<=285 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/LzmaArchiveService.cs
awk 'NR>=266 && NR<=276 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/Services/LzmaArchiveService.cs
awk 'NR>=1822 && NR<=1838 {printf "%4d| %s\n", NR, $0}' src/Lzma.Ui/ViewModels/MainViewModel.cs
wc -l src/Lzma.Ui/Services/StagedDestination.cs src/Lzma.Ui/Services/LzmaArchiveService.cs src/Lzma.Ui/ViewModels/MainViewModel.cs  # 111 / 619 / 2431

# тесты (имена и номера строк)
grep -rn "SetVolumes_ManifestCannotBeMutatedThroughCast" tests/ src/
grep -rn "SetVolumes_NullAfterDispose_ThrowObjectDisposedException" tests/ src/    # 0 совпадений
grep -rn "public void SetVolumes_" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
grep -rn "ObjectDisposed" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
wc -l tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs                                   # 1641

# файлы, упоминаемые в задании A1
ls src/Lzma.Ui/Services/ | grep -i staged
grep -rn "interface IStagedVolumeFileOperations" src/

# после правок (перепроверка результата)
awk 'NR>=62 && NR<=76' .agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md
awk 'NR>=72 && NR<=75' .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md
awk 'NR>=175 && NR<=202' .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md   # §3.5 не тронут
grep -n "StagedVolumeSet.cs:151\|:181\|:231\|:437\|:503\|cs:104\|:127–133\|:161–175\|556–570" .agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md   # пусто
awk 'NR<=8 {printf "%d| %s\n", NR, $0}' .agent/plans/security-remediation-2026-09-30/tasks/A1_F3_design.md
wc -l .agent/plans/security-remediation-2026-09-30/01_AUDIT_SUMMARY.md .agent/plans/security-remediation-2026-09-30/05_EXTERNAL_AUDIT_VERIFICATION.md .agent/plans/security-remediation-2026-09-30/tasks/A1_F3_design.md   # 156 / 311 / 94
git status --short ; git branch --show-current ; git diff HEAD --stat
```

Сборка и тесты (`dotnet build`, `dotnet test`) **не запускались** — запрещено условием шага.

## 5. Самопроверка по DoD

| Пункт DoD | Состояние |
|---|---|
| Каждая правка имеет команду-доказательство | ✅ §1.1 (10 ссылочных правок в 5 строках таблицы), §1.2 (10 ссылочных правок + 1 пометка в 4 строках), §1.3 (1 баннер) — каждая строка таблицы содержит команду и ключевые строки вывода |
| В изменённых файлах в пределах allowlist не осталось несуществующих ссылок | ✅ `grep` по устаревшим токенам (`:151`, `:181`, `:231`, `:437`, `:503`, `cs:104`, `:127–133`, `:161–175`, `556–570`) в `01_AUDIT_SUMMARY.md` → пусто; в `05_…` остались только в колонке «внешний аудит утверждал» (цитата, правка запрещена) и в §3.5/§2 вне allowlist. Имя теста в `05:74` помечен `[не подтверждено на HEAD 042ffeb]` (см. §3.1) |
| Изменены только 3 файла allowlist + отчёт | ✅ `01_AUDIT_SUMMARY.md`, `05_EXTERNAL_AUDIT_VERIFICATION.md`, `tasks/A1_F3_design.md`, `.agent/reports/A1_CITE_FIXES.md`; `src/`, `tests/`, `docs/`, `README.md`, `*.csproj`, `.pi/` не открывались на запись |
| `git status --short` пуст, `git diff HEAD --stat` пуст | ✅ обе таблицы пусты; правки только в gitignored `.agent/` (исключение через `.git/info/exclude`, см. §5.1) |
| Окружающий текст, severity, критерии, структура таблиц не изменены | ✅ все правки — замены подстрок внутри существующих ячеек (номера строк + обязательные уточняющие подписи для `:231`/`:437`/`:503`); число строк в `01_AUDIT_SUMMARY.md` (156) и `05_…` (311) не изменилось, разделители `|---|` и порядок колонок сохранены; в `A1_F3_design.md` добавлен только баннер перед H1, тело не тронуто (94 = 88 + 6) |
| Никаких утверждений о symlink/TOCTOU-защите, атомарности, закрытии рисков | ✅ добавлены только номера строк, короткие подписи что подтверждает диапазон (`Exists` по `_manifest` в `Commit`, `Move` в `RestoreBackups`, `Delete` в `Dispose`) и пометка «не подтверждено»; формулировки находок, severity и статусы (OPEN/CLOSED/CONFIRMED+CORR/FIXED) не менялись |

### 5.1 Итоговые проверки (вывод команд после всех правок)

```text
$ git status --short
(пусто — непроиндексированных и unstaged-изменений нет)
$ git branch --show-current
fix/sec002-multivolume-transaction
$ git diff HEAD --stat
(пусто)
$ git diff --name-only
(пусто)
$ git ls-files .agent
(пусто — каталог .agent/ не отслеживается git)
```

Уточнение механизма: `.agent/` скрыт от git не правилом `.gitignore` (в `.gitignore` строки `agent` нет —
`grep -n "agent" .gitignore` → 0 совпадений), а локальным исключением `.git/info/exclude`
(строки `.agent/`, `.agent/`, `AGENTS.md`). Для DoD это означает: `git status --short` пуст
именно потому, что все правки шага остались вне индекса и вне отслеживаемых файлов;
приведённые выше пустые выводы `git status`/`git diff` — подтверждение, что в `src/`, `tests/`,
`docs/`, `README.md`, `*.csproj`, `.pi/` ничего не записано.
