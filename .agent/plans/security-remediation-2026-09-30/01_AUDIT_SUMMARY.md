# 01. Сводка аудита

> **Актуализация: 2026-10-12.** Все пункты проверены на фактическом HEAD
> `042ffebebe8e7fb6d26a7fe1b493d1691adf698e` (ветка `fix/sec002-multivolume-transaction`)
> чтением кода и реальным прогоном сборки/тестов на машине владельца.
>
> Типы доказательств:
> - **S** — статически подтверждённый механизм (чтение кода на этом HEAD, указан file:line);
> - **R** — подтверждено запуском (сборка/тесты/логи) в этой сессии;
> - **D** — источник-документ;
> - **H** — гипотеза, требует отдельной проверки (не выдавать за дефект).
>
> Severity = возможное последствие при выполнении условий. CVSS не присваивается.
> «Не воспроизведено runtime» помечено явно: ни один пункт ниже не подтверждён
> эксплуатирующим PoC-архивом.

## 1. Проверенное состояние (R, 2026-10-12)

```text
git status --short:    пусто (worktree clean)
branch:                fix/sec002-multivolume-transaction
HEAD:                  042ffebebe8e7fb6d26a7fe1b493d1691adf698e
worktrees:             один (W:/Projects/Windows/LzmaSharp)
remotes:               origin, gitflic (push в этой сессии не выполнялся)

dotnet --version:      10.0.112   (global.json требует 10.0.101 → roll-forward latestPatch)
установленные SDK:     10.0.112, 10.0.401

dotnet build -c Release --no-incremental:
                       0 ошибок / 67 предупреждений  (4.13 s)
dotnet test  -c Release --no-build:
                       Lzma.Core.Tests 1699 passed
                       Lzma.Ui.Tests    220 passed
                       итого 1919 passed, 0 failed, 0 skipped
```

Структура предупреждений (R):

```text
62 × CS1573   (XML-doc: параметр без <param>)
52 × CS1570   (XML-doc: некорректный XML)   } учитываются как 67 уникальных diagnostic-сообщений
 8 × CS1734   (XML-doc: paramref без параметра)
 2 × CA2014   (stackalloc внутри цикла — Ppmd7Model.cs:732)
 2 × AVLN5001 (Avalonia: TextBox.Watermark obsolete)
 8 × xUnit1031 (блокирующие Task-операции в тестах)
```

Прочие факты:

```text
CheckForOverflowUnderflow: НЕ включён (ни в Directory.Build.props, ни в csproj)
TargetFramework: src/Lzma.Core = net8.0; src/Lzma.Ui, tests = net10.0 (CFG-001)
CI: .github/workflows/ci.yml → только ubuntu-latest, restore/build/test; publish-core.yml
Локальный 7-Zip: C:\Program Files\7-Zip\7z.exe присутствует (interop-тесты выполняются
                 только локально; в CI — нет, см. TST-001)
TestResults: пишутся в tests/<proj>/TestResults (вне git, git status после прогона чист)
```

## 2. Находки в активной ветке (SEC-002) — ближайшая работа

| ID | Статус | Sev | Механизм (S) | Локация |
|---|---|---|---|---|
| F3 / AUD-005 | OPEN, NEXT | Medium (conditional) | `SetVolumes` нормализует пути через `Path.GetFullPath` только для валидации, а в `_manifest` сохраняет исходные строки; `Commit`/`Dispose`/`ProbeStagedVolumes` выполняют `Exists`/`Move`/`Delete` по исходным строкам. Смена `Environment.CurrentDirectory` между вызовами меняет целевые объекты → проверенное множество путей ≠ множество, над которым идёт I/O. | `src/Lzma.Ui/Services/StagedVolumeSet.cs:150` (GetFullPath), `:176` (`_manifest.AddRange(stagedVolumePaths)`), `:228–236` (`Exists` по `_manifest` в `Commit`), `:432–439` (`Move` в `RestoreBackups`), `:480–503` (`Delete` в `Dispose`) |
| M7 / SEC-002-R1 | OPEN | High | `RestoreBackups` не имеет per-item catch: первая ошибка `Move` прерывает цикл, остальные независимые backup не получают попытки восстановления. При этом `RollbackPublish` ошибки собирает (`errors.Add`) — семантика двух откатов различается. | `StagedVolumeSet.cs:432–439` (RestoreBackups) vs `:352–382` (RollbackPublish) |
| AUD-007 | OPEN | Medium (perf) | Вложенный цикл `j` внутри `i`: для каждого staged-пути заново вычисляются `VolumeSpanningWriteStream.VolumePath` + `Path.GetFullPath` для всех финальных путей → O(N²) построений пути. | `StagedVolumeSet.cs:161–172` |
| SEC-002 gate | OPEN | High | Не доказаны: no-bypass call graph сервиса, rollback-failure матрица, crash/power-loss (открытое ограничение), platform CI. | `src/Lzma.Ui/Services/LzmaArchiveService.cs:200–283` |
| AUD-004 / F2 | CLOSED | — | `Manifest` → `_manifest.AsReadOnly()` (commit `042ffeb`) | `StagedVolumeSet.cs:99` |
| AUD-006 / F1 | CLOSED | — | disposed-guard раньше null-guard (commit `9a77de7`) | `StagedVolumeSet.cs:115–120` |

Дополнительно в этой зоне (S, новые наблюдения 2026-10-12):

| ID | Sev | Механизм | Локация |
|---|---|---|---|
| ERR-003 | Medium | `CreateArchiveToFileAsync` перехватывает только `IOException`/`UnauthorizedAccessException`. Из `SetVolumes` возможны `ArgumentException`/`InvalidOperationException`, из `Commit` — `FileNotFoundException`, `InvalidOperationException`, `AggregateException` (rollback-failure). Они покидают сервис как faulted Task. В `MainViewModel` вызов обёрнут только `try/finally` (без catch), глобального обработчика `AppDomain.UnhandledException`/`TaskScheduler.UnobservedTaskException` в `src/Lzma.Ui` нет → поведение зависит от внешнего `AsyncRelayCommand` (Ti-Soft.MvvmUtilites, не проверено). | `LzmaArchiveService.cs:218`, `:268–275`; `MainViewModel.cs:1826–1834` |
| ERR-003a | Low | `StagedVolumeConflictException : IOException` намеренно маппится в `InternalError` — диагноз «конфликт назначения» теряется для пользователя (связано с SEC-009). | `StagedVolumeSet.cs:555–565`; `LzmaArchiveService.cs:268–271` |

## 3. Общие риски (вне активной ветки)

| ID | Sev | Механизм (S, подтверждено чтением на HEAD) | Локация |
|---|---|---|---|
| SEC-001 | High (library API) / Low (поставляемое UI) | Извлечение с `overwrite=true` уничтожает прежние байты до проверки результата: файл назначения открывается `FileMode.Create` (обрезание) либо пишется `File.WriteAllBytes`, путь добавляется в журнал отката **до** записи, а откат **удаляет** файл вместо восстановления прежнего содержимого. `TryPrepareExistingFileForOverwrite` снимает атрибуты (в т.ч. ReadOnly) до успеха операции. Для 7z additionally: пустой файл пишется сразу (`File.WriteAllBytes(fullPath, [])`). **Важно для честности:** все вызовы в `Lzma.Ui` передают `overwrite: false` → в поставляемом приложении потеря данных недостижима; риск относится к публичному API NuGet-пакета `Ti-Soft.LzmaSharp`. | `src/Lzma.Core/Zip/ZipExtractor.cs:42`, `:163`, `:172–176`, `:186–192`; `src/Lzma.Core/Zip/ZipStreamExtractor.cs:97`; `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1091`, `:1098`, `:1146–1148`, `:1199–1211`; `SevenZipArchiveDecoder.SafeExtraction.cs:29–47`; вызовы UI: `LzmaArchiveService.cs:45,59,73,93,131,303,488` |
| SEC-003 | High (conditional) | `TryBuildSafePath` — только лексическая защита (запрет `..`, абсолютных путей, `:`/NUL, device-имён, хвостовых пробелов/точек, выход за root по `StartsWith`). Symlink/junction/reparse в родительской цепочке и гонка между `File.Exists` и `FileStream(..., FileMode.Create)` не закрыты; `overwrite=false` обеспечивается проверкой `File.Exists` до открытия. | `SevenZipArchiveDecoder.SafeExtraction.cs:52–152`, `:205–256`; `SevenZipArchiveDecoder.cs:1085–1096` |
| SEC-004 | High | Нет единого бюджета ресурсов. (а) ZIP Deflate: вывод пишется на диск потоково, сверка `written != entry.UncompressedSize` выполняется **после** полного декодирования → исчерпание диска до проверки. (б) 7z: `SubstreamRoutingWriter` ограничивает вывод только **заявленными** размерами из недоверенного заголовка (суммарно до произвольной величины). (в) `SevenZipDecodeOptions` не содержит ни одного лимита (только `Password`). | `ZipStreamExtractor.cs:201–224` (InflateToFile), `:227–264` (Crc32WriteStream без лимита); `SevenZip/Decoding/SubstreamRoutingWriter.cs:54–80`; `SevenZip/Decoding/SevenZipDecodeOptions.cs` (весь файл) |
| RES-001 | High (DoS) | Аллокации по счётчикам из недоверенного заголовка без проверки доступного объёма входа: `new ulong[streams]`, `new ulong[outCount]`, `new string[fileCount]`, `new ulong[numPackStreams]`. Отклоняется только `> int.MaxValue`, поэтому допустим запрос массива до 2^31 элементов (для `ulong[]` ≈ 16 ГиБ) из архива размером в десятки байт → `OutOfMemoryException`. | `SevenZip/Reading/SevenZipSubStreamsInfoReader.cs:197`; `SevenZipUnpackInfoReader.cs:299`; `SevenZipFilesInfoReader.cs:276`; `SevenZipPackInfoReader.cs:82` |
| RES-002 | High (DoS) | `new byte[expectedUnpackSize]` / `new byte[expectedSize]` в декодере folder-а (in-memory маршрут): размер из заголовка, ограничен только `int.MaxValue` → до ~2 ГиБ на folder, суммарно не ограничен. `new byte[(int)regionSize]` — то же для packed-региона [не подтверждено на HEAD 042ffeb: packed-регион дополнительно ограничен `SevenZipFolderDecoder.cs:278` (`regionSize > int.MaxValue`) и `:282` (`fileOffset + regionSize > archive.Length`), поэтому усиление tiny-архивом до ~2 ГиБ для него не подтверждается; для остальных адресатов `:740`, `:762`, `:796`, `:1048`, `:1628` утверждение подтверждено]. | `SevenZipFolderDecoder.cs:285`, `:740`, `:762`, `:796`, `:1048`, `:1628` |
| RES-003 | High (DoS) | PPMd: `memSize` из свойств coder-а принимается в диапазоне `[1<<11 .. 0xFFFFFFFF-36]` и сразу аллоцируется (`_base = new byte[_alignOffset + memSize]`) → ~2+ ГиБ из недоверенного заголовка. LZMA: размер словаря из свойств → `new byte[size]` в `LzmaDictionary`; проверка `dictionarySize > int.MaxValue` есть только для LZMA2-ветки [не подтверждено на HEAD 042ffeb: проверка есть и в LZMA1-ветке — `SevenZipFolderDecoder.cs:1043–1044` в `TryDecodeLzmaCoder` (`:1024`) и `:1625–1626` (LZMA-потребитель в цепочке BCJ2); отсутствие бюджета памяти подтверждено — `Lzma1/LzmaDictionary.cs:61` (`_buffer = new byte[size]`)]. | `Ppmd/Ppmd7Decoder.cs:30–45`; `Ppmd/Ppmd7Model.cs:88`; `Lzma1/LzmaDictionary.cs:59–61`; `SevenZipFolderDecoder.cs:968`, `:1576` |
| SEC-005 | High (untrusted host) | AES KDF: `rounds = 1UL << NumCyclesPower`, `SupportedNumCyclesPowerMax = 24` → до 16.7 млн `AppendData` в одном цикле **без токена отмены и без бюджета**. GOST KDF: `SupportedNumCyclesPowerMax = 20` и один буфер `blockSize * rounds` (см. KDF-002). API-сигнатуры `TryDeriveSha256Key`/`TryDeriveStribogKey` не принимают `CancellationToken`. | `SevenZip/Crypto/SevenZipAesKeyDerivation.cs:99–107`; `SevenZipAesCoder.cs:14`, `:47–51`; `SevenZipGostKeyDerivation.cs:122–135`; `SevenZipGostCoder.cs:36` |
| KDF-002 | Medium | `int messageSize = checked((int)((ulong)blockSize * rounds));` — при `blockSize * rounds > int.MaxValue` (достигается длинным паролем и/или power=20) бросается `OverflowException` из публичного статического метода; ниже — аллокация до ~2 ГиБ. Это не контролируемый результат (`false`/`InvalidData`), а необработанное исключение. | `SevenZipGostKeyDerivation.cs:125–126` |
| SEC-006 | High (resource) | WinZip-AES член целиком материализуется в памяти: `byte[] member = new byte[entry.CompressedSize]` + второй буфер расшифрованных данных. Отказ только при `CompressedSize > int.MaxValue` — это ограничение представимости массива, а не бюджет памяти. | `ZipStreamExtractor.cs:118–138` |
| SEC-007 | High (integrity claim) | GOST v1 — экспериментальный приватный формат без archive authentication tag. README формулирует это честно (проверено), но default-profile/opt-in границы в коде нет: coder выбирается по method ID из архива. | `SevenZip/Crypto/SevenZipGostCoder.cs`; `README.md:30–39` |
| SEC-008 | Medium | `SevenZipPassword` корректно владеет буфером (IDisposable + `CryptographicOperations.ZeroMemory`), но UI-путь оперирует `string? password` (`LzmaArchiveService`, `MainViewModel`), а сервис конвертирует его в `byte[]` (`Encoding.UTF8.GetBytes`) с zeroing в `finally` — карта владения строкой (VM → options → KDF) не составлена; неизменяемые `string` в managed heap не стираются. | `src/Lzma.Core/SevenZip/Crypto/SevenZipPassword.cs`; `LzmaArchiveService.cs:200–281`, `:392–441`, `:467–504`; `MainViewModel.cs` (password flow) |
| SEC-009 | Medium | Граница ошибок смешана: result-enum + исключения; часть реальных отказов I/O маскируется. Конкретный подтверждённый случай — **ERR-002**: `catch (Exception) → ZipWriteResult.InvalidData` вокруг чтения источника и записи, поэтому отказ диска (нет места) при создании ZIP сообщается как «некорректные данные». Аналогично в solid-ветке 7z: `catch (Exception) → InternalError`. | `src/Lzma.Core/Zip/ZipStreamWriter.cs:288–295`, `:398–405`; `SevenZip/Writing/SevenZipArchiveWriter.Solid.cs:339–346` |
| SEC-010 / MET-001 | High (robustness) | ZIP64 extra-field: `uncompSize`/`compSize`/`localOffset` присваиваются как `(long)ReadUInt64...` **без проверки на отрицательность** (в отличие от ZIP64-EOCD, где проверка `totalEntries < 0 \|\| cdSize < 0 \|\| cdOffset < 0` есть). Далее `dataStart = LocalHeaderOffset + 30 + nameLen + extraLen` и `dataStart + entry.CompressedSize > archive.Length` считаются без checked-семантики; при отрицательных/около-`long.MaxValue` значениях проверка проходит, а `archive.Position = dataStart` / `new byte[CompressedSize]` дают `ArgumentOutOfRangeException`/`OverflowException` наружу из публичного API. Плюс `total += entries[i].UncompressedSize` без контроля переполнения. `CheckForOverflowUnderflow` в проекте выключен. | `src/Lzma.Core/Zip/ZipStreamReader.cs:283`, `:290`, `:297` (сравнить `:246`); `ZipStreamExtractor.cs:50`, `:88–97`, `:128` |
| SEC-011 | Medium | CI: единственная матрица — `ubuntu-latest`; нет Windows/macOS job, нет fault/security suite, нет job с установленным 7-Zip (interop), actions не запинены по SHA, SBOM/advisory отсутствуют. Для библиотеки с платформенно-зависимой семантикой ФС (Move/lock/case/reparse) это пробел доказательств. | `.github/workflows/ci.yml:11–29`; `.github/workflows/publish-core.yml` |
| WR-001 | Medium | Писатели ZIP валидируют имя только на `IsNullOrEmpty` и наличие `'\0'`: не отклоняются `..`-сегменты, ведущий `/`, абсолютные пути, Windows device-имена. 7z-writer при этом валидирует имена (`TryValidateWriterEntries`, `IsSpecialEntryPathSegment`, проверка device-имён). Следствия: (1) библиотека может создать ZIP с traversal-именами (опасный артефакт для сторонних распаковщиков); (2) собственный экстрактор такой архив отклонит целиком (`TryBuildSafePath` → `InvalidData`) → writer/reader асимметрия. | `src/Lzma.Core/Zip/ZipStreamWriter.cs:87`; `src/Lzma.Core/Zip/ZipWriter.cs:45`; сравнить `SevenZip/Writing/SevenZipArchiveWriter.cs:625`, `:773–806`, `:1024–1040` |
| AUD-001 | High (resource) | 7z: все выходные `FileStream` одного folder-а открываются до декодирования и закрываются после → число дескрипторов растёт пропорционально числу файлов folder-а (без предела). | `SevenZipArchiveDecoder.cs:1129–1150`, `:1185–1189` |
| AUD-002 | Medium | `token.ThrowIfCancellationRequested()` есть только в цикле folder-ов; каталоги и пустые файлы создаются в предыдущем цикле без проверки токена. При заранее отменённом токене и архиве только из каталогов/пустых файлов (`folderCount == 0`) операция мутирует ФС и возвращает успех. | `SevenZipArchiveDecoder.cs:1056–1105` (без token), `:1123` (token только здесь), `:466` |
| AUD-003 | Low | `Directory.CreateDirectory(root)` выполняется до лексической валидации имён/дубликатов/иерархии и **вне** внутреннего `try/finally` отката: ранний `return InvalidData` из валидационных циклов оставляет созданный root (и его новых предков) на диске. | `SevenZipArchiveDecoder.cs:930–936` (создание) vs `:945–1030` (валидация) vs `:1053`/`:1195–1213` (внутренний rollback scope) |
| HYP-001 | To verify (H) | Для зашифрованных ZIP-членов CRC распакованных данных не сверяется (осознанное решение, зафиксировано комментарием); различие AE-1 (CRC обязателен) / AE-2 (CRC=0) в коде не выражено. HMAC покрывает ciphertext, поэтому потеря целостности неочевидна — требуется fixture-проверка, а не «исправление вслепую». | `ZipStreamExtractor.cs:141–146` |
| HYP-002 | To verify (H) | Stream-маршрут `ExtractToDirectoryFromStream` и span-маршрут могут расходиться по передаче `options`/пароля в декодирование заголовка; полный trace reader-а не выполнялся. | `SevenZipArchiveDecoder.cs:1363–1390` |
| HY-001 | Low (H) | CA2014: `stackalloc byte[6]` внутри `do…while` в модели PPMd. Для константного размера Roslyn/JIT обычно резервирует место один раз, но это **не проверено** на IL/поведении; если `localloc` выполняется на каждой итерации, декодирование большого PPMd-потока растит стек до неотлавливаемого `StackOverflowException`. Требуется проверка, а не предположение. | `src/Lzma.Core/Ppmd/Ppmd7Model.cs:732` |

## 4. Документация (D) — расхождения с фактическим состоянием

| ID | Sev | Утверждение | Факт | Локация |
|---|---|---|---|---|
| DOC-001 | Critical | «**[действует] Атомарность извлечения с откатом**», «Извлечение **атомарно**» | SEC-001 не закрыт: прежние байты при `overwrite=true` не сохраняются; несколько `File.Move`/`Delete` не атомарны на уровне ОС. Запрещённая формулировка по `docs/plans/04_DOCUMENTATION_AUDIT.md` §4/§7 и `AGENTS.md` §9. | `docs/SDL.md:29–31`; `docs/STAGE4_UI_STATUS.md:102` |
| DOC-002 | High | «**[действует] Эталонная сверка** … живой интероп (`7z t`/`e`, в т.ч. с паролем для AES) в тестах» | 8 interop-тестов молча возвращаются (`return;`) при отсутствии `C:\Program Files\7-Zip\7z.exe` и в CI (ubuntu) не выполняются никогда, оставаясь «passed» (TST-001). | `docs/SDL.md:43–45` |
| DOC-003 | High | «**[действует] Защита от переполнений размеров**» | MET-001: ZIP64 extra не проверяется на отрицательность; checked-арифметика и `CheckForOverflowUnderflow` отсутствуют. | `docs/SDL.md:34–36` |
| DOC-004 | Medium | «**[частично] Лимиты против „архивных бомб“**» | Формулировка осторожная и в целом корректная, но требует явного перечисления RES-001/002/003 и SEC-004/006 как открытых. | `docs/SDL.md:37–39` |
| DOC-005..DOC-020 | High/Medium | Реестр прочих расхождений уже ведётся проектом | Не дублировать: брать из `docs/plans/04_DOCUMENTATION_AUDIT.md` §2 | `docs/plans/04_DOCUMENTATION_AUDIT.md` |

## 5. Что НЕ является уязвимостью (не «чинить вслепую»)

- Лексическая валидация путей реализована качественно (запрет `..`, абсолютных путей,
  NUL/`:`, device-имён включая `COM¹`, хвостовых пробелов/точек, коллизий регистра,
  конфликтов «файл vs каталог», дубликатов после нормализации). Утверждение «traversal-защиты
  нет вообще» — неверно; речь только о SEC-003 (ссылки/reparse/TOCTOU).
- `Manifest` через `AsReadOnly()` закрыт от обычной мутации; reflection/unsafe/thread-safety —
  вне scope.
- Смешение enum + исключений само по себе не дефект: нужна конкретная потеря информации
  (подтверждённый случай — ERR-002/ERR-003).
- Отсутствие проверки CRC у зашифрованных ZIP-членов — задокументированное проектное решение;
  менять только после fixture-проверки AE-1/AE-2 (HYP-001).
- Нельзя заявлять: атомарность набора томов, crash/power-loss recovery, symlink-safety после
  одной проверки атрибутов, bounded memory всех декодеров, «любой размер», «> 2 ГиБ» без scope.

## 6. Приоритеты (предложение этого аудита)

1. **A** — закрыть SEC-002 (F3 → M7 → global gate → doc sync → merge). Ветка уже содержит
   большую работу; бросать нельзя.
2. **B (SEC-001)** — единственная находка с потерей пользовательских данных. В UI недоступна
   (`overwrite:false`), но доступна потребителям NuGet-пакета → чинить до релиза/публикации
   пакета, не после.
3. **C (MET-001 + RES-001/002/003 + SEC-004)** — недоверенный ввод: неконтролируемые
   исключения и неограниченные аллокации. Малые шаги, высокий эффект.
4. **E4/E2 (SEC-006, KDF-002)** — узкие лимиты до аллокации/исключения.
5. **D (SEC-003)** — только после design сильной модели.
6. **G (SEC-011, TST-001, AUD-001/002/003/007)** — доказательства и гигиена; G2 (правдивость
   interop-тестов) рекомендуется сделать **рано**, потому что от него зависит доверие ко всем
   остальным gate.
7. **F** — policy/ошибки/секреты/WR-001.

Массовый warnings/style cleanup не является prerequisite устранения потери данных;
XML-doc предупреждения (CS1573/CS1570/CS1734 = 122 из 134 сообщений) вынесены в G6.

## 7. Источники

- Собственное чтение кода и прогон сборки/тестов на HEAD `042ffeb…` (2026-10-12) — основа
  всех пометок S/R выше.
- Аудит-пакет: `D:\!SURVIVE!\20260916\Temp\LzmaSharp\LzmaSharp_Audit_2026-09-23\`
  (`01_AUDIT_REPORT.md`, `03_FINDINGS.md`, `06_TEST_PLAN.md`, `07_SECURITY_CONTRACT.md`,
  `08_REMEDIATION_ROADMAP.md`, `10_COVERAGE_AND_OPEN_QUESTIONS.md`).
- Handoff: `W:\Projects\_prompts\LzmaSharp\LzmaSharp_HANDOFF_2026-09-24_after_F2.md`.
- Планы проекта: `docs/plans/SECURITY_REMEDIATION_PLAN.md`, `docs/plans/04_DOCUMENTATION_AUDIT.md`,
  `docs/plans/SEC-002_CHARACTERIZATION.md`, `docs/plans/CURRENT_WORK_STATE.md`, `docs/SDL.md`.
