# A1-R — независимое ревью дизайна F3 (ревьюер: deepseek-v4-pro)

> **Служебная пометка родителя (2026-10-13).** Ревью выполнено субагентом `reviewer`
> с моделью `deepseek/deepseek-v4-pro` (R1/S3, кросс-модельно к исполнителю A1 =
> `qwen3.8-max`), запуск foreground, `timeoutMs 2 700 000`, mission
> `bb847d72-4981-4d91-91d5-4fc0ec50a42a` — completed. Агент-ревьюер в этой конфигурации
> не имеет инструментов `write`/`shell`, поэтому (а) файл отчёта персистирован родителем
> дословно из возвращённого текста и (б) формальные git-проверки выполнены родителем:
>
> ```text
> git status --short        → пусто (worktree clean)
> git branch --show-current → fix/sec002-multivolume-transaction
> git log --oneline -1      → 042ffeb Безопасность: запретить изменение опубликованного Manifest
> dotnet build / dotnet test → НЕ запускались (запрещено заданием шага)
> ```
>
> Ниже — текст ревью без изменений.

## 1. VERDICT: APPROVE_WITH_COMMENTS

Основание: все 4 блокирующих пункта (1, 2, 4, 5) подтверждены на фактическом HEAD `042ffeb`; все 9 пунктов раздела Design-review выполнены по существу; решения владельца F3-Q1…F3-Q8 соблюдены; запрещённых формулировок нет. Найдены только MINOR/NIT — неточные/устаревшие line-ссылки на plan-файлы (§3/§4/§5) и off-by-a-few в `StagedDestination` (§1.2). Существо дизайна (вариант B) корректно и полно.

Процессные ограничения сессии: (а) write-инструмент отсутствует → файл записать инкрементально не удалось, отчёт возвращён целиком; (б) shell-инструмент отсутствует → `git status --short`/`git branch`/`git log` не выполнялись; содержимое HEAD сверено чтением файлов.

## 2. Таблица сверки ссылок (≥10)

Код `src/Lzma.Ui/Services/StagedVolumeSet.cs` (SVS), `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (SVST), `src/Lzma.Ui/Services/LzmaArchiveService.cs` (LAS), `StagedDestination.cs` (SD), `StagedVolumeFileOperations.cs` (SVFO).

| Ссылка из отчёта | Факт на HEAD `042ffeb` | Совпало/расхождение | Команда |
|---|---|---|---|
| §0: `GetFullPath` ровно в двух местах `SVS:150` и `SVS:164` | `SVS:150` (`string normalized = Path.GetFullPath(path)`) и `SVS:164` (`string normalizedFinal = Path.GetFullPath(finalPath)`); других вхождений нет | совпало | grep -n "GetFullPath" |
| §0: `_manifest.AddRange` — `:176` | `SVS:176` | совпало | grep -n "_manifest.AddRange" |
| §0: `Commit()` — `:201` | `SVS:201 public void Commit()` | совпало | grep -n "public void Commit" |
| §0: `Dispose()` — `:462` | `SVS:462 public void Dispose()` | совпало | grep -n "public void Dispose" |
| §0: pin `SVST:1387` `Assert.Equal(firstManifest, set.Manifest)` | `SVST:1387` (в `SetVolumes_Twice_ThrowsWithoutFileMutation`) | совпало | grep -n "firstManifest, set.Manifest" |
| §0: pin `SVST:1488` | `SVST:1488 Assert.Equal(createdManifest, setCreated.Manifest)` | совпало | grep -n "createdManifest, setCreated.Manifest" |
| §0: pin `SVST:1517` (читаемость после Dispose) | `SVST:1517 Assert.Equal(manifestAfterDispose, setDisposed.Manifest)` | совпало | grep -n "manifestAfterDispose, setDisposed.Manifest" |
| §0: pin `SVST:1569` + immutability `:1558–:1566` | `SVST:1559 IList<string> mutableView = Assert.IsAssignableFrom<IList<string>>(manifest)`, `:1569 Assert.Equal(expectedManifest, set.Manifest)` | совпало (диапазон ~:1558–:1569) | grep -n "mutableView\|expectedManifest, set.Manifest" |
| §0: `SVST:157` = `File.WriteAllBytes(staged003,…)` внутри `Commit_BackupFailureOnFirstMove_PreservesOriginalSet` | `SVST:157 File.WriteAllBytes(staged003, Encoding.UTF8.GetBytes("new-003"))`, метод `:121` | совпало | grep -n "WriteAllBytes(staged003" |
| §1.4: `_manifest` поле `:55`, свойство `Manifest` `:99`, заполнение `:176` | `SVS:55`, `SVS:99`, `SVS:176` | совпало | grep -n "_manifest\|Manifest =>" |
| §1.4: M6.3B precheck `:228–:236` (`Exists :230`, `FileNotFoundException :232`) | `SVS:228 foreach`, `:230 if (!_fileOperations.Exists(stagedPath))`, `:232 throw new FileNotFoundException` | совпало | grep -n "foreach (string stagedPath\|Exists(stagedPath)\|FileNotFoundException" |
| §1.4: M5.2 `:238–:245` (`firstAdditional :241`, `StagedVolumeConflictException :244`) | `SVS:241 firstAdditional = VolumePath(...)`, `:244 throw new StagedVolumeConflictException` | совпало | grep -n "firstAdditional\|StagedVolumeConflictException(" |
| §1.4: M4B commit point `:315–:317` | `SVS:317 _state = State.Committed` (комментарий `:315`) | совпало | grep -n "State.Committed" |
| §1.4: Dispose victims/dedupe/Delete `:480–:503` | `SVS:480 victims`, `:483 Contains`, `:493 Delete` | совпало | grep -n "victims\|_fileOperations.Delete(path)" |
| §1.4: `BuildStagedBasePath :533–:544`, `.` branch `:536–:540` | `SVS:533`, `:535 GetDirectoryName`, `:543 Path.Combine` | совпало | grep -n "BuildStagedBasePath\|GetDirectoryName" |
| §1.4/§3/§4: «comparer `:43`» | объявление `PathComparer` на `SVS:42–43` | off-by-one (NIT) | grep -n "PathComparer =" |
| §1.2: `StagedDestination` `OpenWrite (:56)`, `Commit (:66)`, `Dispose (:75)` | факт `SD:53 OpenWrite`, `SD:63 Commit`, `SD:73 Dispose` | расхождение ±2–3 (NIT) | grep -n "OpenWrite\|public void Commit\|public void Dispose" |
| §4/§6: pin `SVST:1558–:1569`, `:1504–:1517` | `SVST:1504 manifestAfterDispose = setDisposed.Manifest.ToArray()`, `:1517`, `:1559`, `:1569` | совпало | grep/read offset 1400 |
| §4: `StagedDestinationTests.cs:71–:76` (`:73`, `:75`) | `:71 метод`, `:73 new StagedDestination("archive.7z")`, `:75 Assert.Equal(".", Path.GetDirectoryName(...))` | совпало | grep -n |
| §4: `LAS:218`/`:226` (создание `StagedVolumeSet`, `VolumeSpanningWriteStream`) | `LAS:218`, `LAS:226` | совпало | grep -n "new StagedVolumeSet\|new VolumeSpanningWriteStream" |
| §6: `SVFO:8–:18` (интерфейс), `:24–:31` (реализация) | `SVFO:8 internal interface`, `SVFO:24 internal sealed class` | совпало | read/grep |
| §6: AUD-007 `SVS:161–:172` | вложенный цикл коллизий `:161–:172` | совпало | grep -n "for (int j" |
| §2/§5.3: fake `SVST:1588`, MoveCalls `:1606`, DeleteCalls `:1608`, Exists `:1610` | `SVST:1588 class StagedFileOperationsFake`, `:1606`, `:1608`, `:1610` | совпало | grep -n |

Итог по обязательной сверке: ссылки на **код** из §0, §1.4, §4, §6 достоверны; расхождения только off-by-a-few (§1.2 `StagedDestination`, §1.4 `:43`) — NIT.

## 3. Проверка по 9 пунктам

**П.1 (блокирующий) — ≥10 ссылок сверены самостоятельно.** ВЫПОЛНЕНО. Сверено >40 ссылок (см. §2), включая обязательные §0/§1.4/§4/§6. Отрицательные утверждения отчёта §0/§2 перепроверены grep-ом и подтверждены: `Manifest_Retains|RetainsSuppliedOrder` → 0; `WorkingDirectory`, `Environment.CurrentDirectory`, `SetCurrentDirectory`, `Directory.GetCurrentDirectory`, `DirectoryNotFoundException`, `GetTempFileName` → 0 вхождений в `*.cs`; `class/record/struct VolumeManifest|VolumeEntry` → 0; `IsPathRooted` → 0; `.FileName` → 0 в `tests/Lzma.Ui.Tests` (и вообще во всех `*.cs`); `ex.Message` в `StagedVolumeSetTests.cs` → 0. EVIDENCE: grep по репозиторию. Вывод: ложных ссылок на код в отчёте нет.

**П.2 (блокирующий) — вариант B сохраняет M6.2, M6 lifecycle, M4B commit point, M5.2, M6.3B; pin-тесты существуют.** ВЫПОЛНЕНО. M6.2: `Manifest => _manifest.AsReadOnly()` (`:99`), оригиналы кладутся в `:176` (`_manifest.AddRange(stagedVolumePaths)`), поле `:55`; вариант B не трогает `:55`/`:99`/`:176`, frozen хранится в отдельном поле. M6 lifecycle (`:206–:209` disposed-guard, `:211–:217` state-guard, `:334–:343` one-shot finally, `:462` idempotent Dispose). M4B commit point `:315–:317`. M5.2 `:238–:245`. M6.3B `:223–:236`. Pin-тесты существуют: `SVST:1387`, `:1481` (`Assert.Empty(setCreated.Manifest)`), `:1488`, `:1504–:1517`, `:1559`/`:1569` (immutability F2). EVIDENCE: grep/read `StagedVolumeSet.cs`, `StagedVolumeSetTests.cs`.

**П.3 — отклонение A/C1/C2/C3 обосновано фактами.** ВЫПОЛНЕНО. A отклонён т.к. не закрывает destination-сторону (`SVS:241/:292/:415/:516`) и противоречит sibling-контракту (`StagedDestinationTests.cs:71–76`) и relative-branch `BuildStagedBasePath` (`:536–:540`). C1 — разводит identity валидации/I/O для rooted-неканонических входов (нарушение `REVIEWER_F3.md` п.2). C2 — меняет `:99` → риск F2. C3 — меняет observable `StagedBasePath` (`:96`) и `LAS:226`, вне allowlist A3. Обоснования — факты кода, а не предпочтения.

**П.4 (блокирующий) — границы честности заявлены.** ВЫПОЛНЕНО. §4 «Границы честности»: freeze лексический (`Path.GetFullPath`), не разрешает symlink/reparse, не устраняет TOCTOU; класс не становится CWD-независимым целиком (destination-сторона `:241/:292/:415/:516/:535–:543`, фаза записи томов `LAS:225–247`, `VolumeSpanningWriteStream.cs:129`); атомарность/сохранение архива/обязательная очистка не заявляются. §6.8 дублирует. EVIDENCE: чтение §4, §6.8.

**П.5 (блокирующий) — RED-тест качественный и реализуем в A2 (H2).** ВЫПОЛНЕНО. (а) различает base/future: на base `_manifest` хранит `"staged.001"` → `Exists(:230)`/`Move(:293)` резолвятся относительно CWD=dirB → `dirB\staged.00N` (sentinel) переносится в `dirA\archive.00N` → падают И1/И2/И3; после B frozen-пути absolute → И1–И4 зелёные. (б) глобальный CWD раннера не меняется: CWD меняется только в дочернем процессе пробы (`ProcessStartInfo.WorkingDirectory` + смена внутри пробы); соответствует `03_TEST_QUALITY.md:164–166`, `00_ENVIRONMENT.md:181–182`. (в) байты/состав проверяются родителем по реальной ФС (И1 `dirA\archive.001 == "A1"`, И2 sentinel `dirB` нетронут, И3 staged `dirA` удалён, И4 нет `*.bak`). (г) реализуем в A2: allowlist уже обновлён F3-Q4=H2 (`tests/Lzma.Ui.CwdProbe` + одна строка `InternalsVisibleTo` в csproj; `A2_F3_red.md:14–23`); internal-типы доступны пробе (`StagedVolumeSet.cs:22`, `StagedVolumeFileOperations.cs:8`), `ProjectReference` на `Lzma.Ui` прецедентен (`Lzma.Ui.Tests.csproj:18`). (д) не assert-only и не self-referential: ядро — байтовые проверки ФС родителем, не сообщения production-кода. EVIDENCE: §5.1/§5.2 + сверка allowlist/кода.

**П.6 — exception semantics (§2c) полны.** ВЫПОЛНЕНО. Описаны: `FileNotFoundException.FileName` original→frozen (F3-Q2), текст неизменен; `ArgumentException` `:144/:155/:168` (до manifest, не меняется); `InvalidOperationException` `:213–216`; `ObjectDisposedException` `:117/:208`; `StagedVolumeConflictException.ConflictingPath` `:241/:244` (не меняется); `AggregateException` `:275/:310`; `IsControlledFailure` `:403–404`; новых типов нет (`GetFullPath` уже на `:150`). Неявных смен наблюдаемого поведения нет. EVIDENCE: grep/read `StagedVolumeSet.cs`.

**П.7 — §7 закрыт решениями владельца, новых неучтённых рисков нет.** ВЫПОЛНЕНО. §7.0 содержит F3-Q1…F3-Q8, дословно совпадающие с `REVIEWER_F3.md`. Новых рисков не появилось; единственный побочный эффект B (двойной `Delete` при не-rooted destination, §6.4) в отчёте описан и закрыт рекомендацией (документировать в A3, comparer `:483` не менять).

**П.8 — запрещённых формулировок нет.** ВЫПОЛНЕНО. grep по отчёту: «атомарн» встречается только в отрицаниях (`:325` «никаких гарантий атомарности… не добавляет», `:491` «не заявляются»); `symlink-safe`, «без риска», «любого размера», «SEC-002 закрыт», «mobile supported` — 0. EVIDENCE: grep по `F3_DESIGN_REPORT.md`.

**П.9 — compatibility impacts (§6) оценены, не заявлены.** ВЫПОЛНЕНО. §6.3 честно фиксирует главный остаточный риск (лексическая нормализация уже-rooted строк) и пишет «подтвердить можно только прогоном»; §6.4–6.7 оценивают влияние на тесты/API/производительность с конкретными line-ссылками; §6.8 — чего fix не даёт.

## 4. Соответствие решениям владельца F3-Q1…F3-Q8

Все 9 решений отражены в §7.0 отчёта и согласуются с дизайном; противоречий нет:

- **F3-Q1 (Вариант B)** — §4 рекомендует B, §7.0 фиксирует утверждение. Дизайн соответствует.
- **F3-Q2 (FileName = frozen)** — §2c/§6.1 и `A3_F3_fix.md:8/:43–44`. Соответствует.
- **F3-Q3 (destination не расширяется, закрытие ограниченное)** — §4/§6.8/§7.0. Соответствует.
- **F3-Q4 (H2)** — §7.0, allowlist `A2_F3_red.md:15–20` (проект + одна строка `InternalsVisibleTo`). Соответствует.
- **F3-Q4a (проба в sln/CI, capability-skip)** — `A2_F3_red.md:21–22`, `:39–41`. Соответствует.
- **F3-Q5 (in-process seam отложен до TST-003)** — §5.3/§7.0, `A2_F3_red.md:71–72`. Соответствует.
- **F3-Q6 (Medium conditional + оговорка High)** — §2a/§7.0; подтверждено `01_AUDIT_SUMMARY.md:63`. Соответствует.
- **F3-Q7 (коррекция ссылок)** — §0 выполнил A1-cite; `05_EXTERNAL_AUDIT_VERIFICATION.md` §3.5 подтверждает. Соответствует.
- **F3-Q8 (окно записи томов — отдельное ограничение)** — §2b/§7.0/`A3_F3_fix.md:13–15`. Соответствует.

## 5. Новое, не покрытое дизайном

Существенных новых рисков, не покрытых отчётом, не найдено. Единственный близкий случай — расхождение строк в Dispose-dedupe при не-rooted destination (двойной `Delete`) — уже описан в §6.4 и снабжён рекомендацией. Наблюдение (NIT, не дефект дизайна): в RED-тесте §5.1 проба вызывает `SetVolumes(["staged.001", …])` напрямую, поэтому `_stagedBasePath` (из `dirA\archive`) не совпадает с фактическими staged-файлами (`dirA\staged.001`); это допустимо для юнит-теста класса, но отчёт это явно не оговаривает — стоит зафиксировать в A2, чтобы не путать с production-потоком через `VolumeSpanningWriteStream`.

## 6. Итоговый перечень находок

**BLOCKING:** нет.
**MAJOR:** нет.
**MINOR:**
- M1. §3/§4: ссылка `REVIEWER_F3.md:9–11` на требование «одна и та же path identity» — фактически это контекст «Цель фикса» (`:9–10`); само требование — п.2 на `:23–24` (observable-контракт п.1 `:20`, comparer п.7 `:31`, symlink п.4 `:26`). Существо верно, номера неточны.
- M2. §5.1: «Имя … согласно `A2_F3_red.md:47`» — имя теста на `:69`; `:47` — пустая строка.
- M3. §5.1 п.6: ссылка `A2_F3_red.md:52–53` на «RED по нужной причине» — требование на `:63–64`; `:52–53` — шаг сценария про sentinel.
- M4. §3/§4/§5.2: ссылки `A3_F3_fix.md:13` и `:11–13` на allowlist — файл allowlist на `:21`; `:13` — bullet F3-Q8.
- M5. §5.2: ссылка `A2_F3_red.md:22–25` на pre-H2 allowlist («новый тестовый helper-файл») — устарела: текущий `A2_F3_red.md` уже обновлён F3-Q4=H2 (allowlist `:12–23`), формулировка «helper-файл» отсутствует.

**NIT:**
- N1. §5.3: `02_ROADMAP.md:250` на TST-003 — фактически TST-003 на `:71`/`:237`; `:250` — пустая строка.
- N2. §1.2: `StagedDestination` `OpenWrite (:56)`, `Commit (:66)`, `Dispose (:75)` — факт `:53`/`:63`/`:73` (off by 2–3).
- N3. §1.4/§3/§4: «comparer `:43`» — объявление на `:42–43`.

Рекомендация по M1–M5/N1: перед выдачей A2/A3 поправить cross-doc line-ссылки в §3/§4/§5 отчёта (тем же grep-способом), чтобы устаревшие номера не утекли в задания исполнителя (это тот же класс дефекта, что отмечен в `05_EXTERNAL_AUDIT_VERIFICATION.md` §3.5 — «строковая ссылка требует grep-проверки»).

## 7. Выполненные команды

Без shell-инструмента; фактически выполнены операции чтения и grep (эквиваленты):
- `read` полных файлов: `StagedVolumeSet.cs` (565 строк), `StagedDestination.cs` (111), `StagedVolumeFileOperations.cs` (31), `LzmaArchiveService.cs` (фрагменты `:150–:283`, `:428–:440`), `AvaloniaSaveFilePicker.cs`, `Program.cs`, `Lzma.Ui.csproj`, `StagedVolumeSetTests.cs` (фрагменты `:1100–:1641`), `Lzma.Ui.Tests.csproj`, `VolumeSpanningWriteStream.cs` (по grep), `REVIEWER_F3.md`, `F3_DESIGN_REPORT.md` (полностью), `A2_F3_red.md`, `A3_F3_fix.md`, `05_EXTERNAL_AUDIT_VERIFICATION.md`.
- `grep -n` по ключевым маркерам `StagedVolumeSet.cs` (GetFullPath, _manifest, Manifest, Commit, Dispose, Exists/Move/Delete, exception-типы, State.Committed/Failed, firstAdditional, ProbeStagedVolumes, BuildStagedBasePath/BuildBackupPath).
- `grep -n` по `StagedVolumeSetTests.cs` (pin-asserts `:1387/:1481/:1488/:1504–1517/:1559/:1569`, fake `:1588/:1606/:1608/:1610`, `File.WriteAllBytes(staged003)` `:157`).
- `grep` по `LzmaArchiveService.cs`/`MainViewModel.cs`/`IArchiveService.cs`/`StagedDestinationTests.cs`/`LzmaArchiveServiceRealFolderTests.cs`/`Lzma.Ui.Tests.csproj`.
- Отрицательные проверки: `Manifest_Retains|RetainsSuppliedOrder`, `WorkingDirectory`, `Environment.CurrentDirectory|SetCurrentDirectory|Directory.GetCurrentDirectory`, `DirectoryNotFoundException`, `GetTempFileName`, `class|record|struct VolumeManifest|VolumeEntry`, `IsPathRooted`, `\.FileName`, `ex.Message` — все 0 в ожидаемых scope (кроме `ex.Message` в `tests/Lzma.Core.Tests`, вне `Lzma.Ui.Tests`).
- Проверка запрещённых формулировок в `F3_DESIGN_REPORT.md`.
- НЕ выполнялись (запрещено шагом / нет инструмента): `dotnet build`, `dotnet test`, любые git-команды.

---

Итог: дизайн варианта B корректен, блокирующих замечаний нет; вердикт `APPROVE_WITH_COMMENTS` с единственной рекомендацией — выправить cross-doc line-ссылки (§3/§4/§5) до выдачи A2/A3.
