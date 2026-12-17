# 05. Проверка результатов аудита другой модели

> **Дата проверки: 2026-10-12.** Проверяющая сторона: текущая сессия (Pi).
> Метод: чтение фактического кода на HEAD `042ffebebe8e7fb6d26a7fe1b493d1691adf698e`,
> реальный прогон `dotnet build` / `dotnet test`, сверка каждой ссылки file:line и каждого
> статусного утверждения. Все NOT_RUN/UNKNOWN статусы проверяемого аудита перепроверены
> заново; его собственные пометки доказательств (S/D/H) сохранены в цитатах.

## 0. Что именно проверялось

Проверены **два** независимых артефакта других моделей:

| # | Артефакт | Автор/дата | Объём |
|---|---|---|---|
| 1 | `D:\!SURVIVE!\20260916\Temp\LzmaSharp\LzmaSharp_Audit_2026-09-23\` — внешний аудит-пакет (11 отчётов, evidence-реестр, 8 промптов, `tools/collect_baseline.py`, `originals/` из 19 файлов) | другая модель, 2026-09-23; сам пакет помечен `HEAD: UNKNOWN`, все .NET-проверки `NOT_RUN` | ~5870 строк |
| 2 | `.agent/plans/security-remediation-2026-09-30/` — пакет плана фазы A (`tasks/A1…A11`, `review/REVIEWER_F3/M7/SEC002_GLOBAL`, а также исходные версии `README`, `00`, `01`, `02`, `REVIEWER_GUIDE`, `B_G_phases`) | другая сессия, фактически записана **сегодня 22:46–22:48** (не 2026-09-30, как указано в самих файлах) | ~1220 строк |

### Важное процессное замечание (честность состояния)

Каталог `.agent/plans/security-remediation-2026-09-30/` создан/перезаписан другой сессией
сегодня в 22:46–22:48, то есть **параллельно** с началом моей работы (22:45–22:50 — сбор
baseline). Шесть общих файлов (`README.md`, `00_ENVIRONMENT.md`, `01_AUDIT_SUMMARY.md`,
`02_ROADMAP.md`, `review/REVIEWER_GUIDE.md`, `tasks/B_G_phases.md`) я перезаписал в 23:11–23:42,
**предварительно прочитав каждый полностью**; их содержание сохранено и расширено, а не
отброшено. Файлы `tasks/A1…A11*.md` и `review/REVIEWER_F3.md`, `REVIEWER_M7.md`,
`REVIEWER_SEC002_GLOBAL.md` другой модели **не изменялись**. Резервная копия её версий
шести перезаписанных файлов не создавалась — это потеря части её формулировок, которую
нужно зафиксировать как инцидент процесса (см. §5, рекомендация Р-6).

Git-дерево репозитория при этом не затронуто: `.agent/` исключён через `.git/info/exclude`,
`git status --short` пуст до и после.

## 1. Итоговый вердикт

```text
Внешний аудит (D:, 2026-09-23):   ПРИГОДЕН КАК ОСНОВА, НЕ ПРИГОДЕН КАК ТЕКУЩЕЕ СОСТОЯНИЕ
  Методология и честность маркировки:  сильные (S/D/H, NOT_RUN, явные ограничения выводов)
  Подтвердилось на фактическом HEAD:   17 из 21 карточки полностью или по механизму
  Устарело/уже закрыто:                AUD-004 (F2), AUD-006 (F1)
  Подтверждено частично:               AUD-008, SEC-010 (неточные line-ссылки)
  Снято проверкой:                     HYP-002 (расхождения stream/span по паролю нет)
  Подтверждено как осознанное решение: HYP-001 (CRC AE-1 не сверяется — by design)
  Пропущено внешним аудитом:           13 новых находок (см. §4)

Пакет плана фазы A (другая сессия, сегодня):  ПРИГОДЕН, фактических ошибок не найдено
  Задания A1/A2/A3/A5…A11 корректны по file:line и по контрактам M4B/M5/M6
  Требуют дополнения: A6 (нужно расширение test-fake — TST-003), даты/SHA в шапках
```

## 2. Сверка карточек внешнего аудита с фактическим кодом

Вердикты: `CONFIRMED` — механизм и актуальность подтверждены; `CONFIRMED+CORR` — механизм
подтверждён, но ссылка/формулировка требует поправки; `FIXED` — уже закрыт на HEAD;
`PARTIAL` — подтверждён частично; `RESOLVED` — гипотеза снята проверкой.

| ID внешнего аудита | Их ссылка | Фактическая ссылка на HEAD `042ffeb` | Вердикт | Комментарий проверяющего |
|---|---|---|---|---|
| SEC-001 | `ZipExtractor.cs:148–185`; `ZipStreamExtractor.cs:89–153`; `SevenZipArchiveDecoder.cs:990–1104` | `ZipExtractor.cs:42`, `:163`, `:172–176`, `:186–192`; `ZipStreamExtractor.cs:97`; `SevenZipArchiveDecoder.cs:1091`, `:1098`, `:1146–1148`, `:1199–1211` | **CONFIRMED+CORR** | Механизм подтверждён полностью: конечный путь добавляется в журнал отката **до** записи, а откат выполняет `File.Delete`, а не восстановление. Их оговорка «UI использовал overwrite=false» верна: все 7 вызовов сервиса — `overwrite:false` (`LzmaArchiveService.cs:45,59,73,93,131,303,488`) → в поставляемом UI путь недоступен, риск относится к публичному API NuGet |
| SEC-002 | `StagedVolumeSet.cs:186–321, 383–409`; `RestoreBackups:403–409` | `Commit():201–343`; `RestoreBackups():432–439`; `RollbackPublish():352–382` | **CONFIRMED+CORR** | Fail-fast `RestoreBackups` подтверждён: per-item catch отсутствует, тогда как `RollbackPublish` собирает `errors`. Их сомнение «одиночные create entry points сверить» **снято**: staging одиночных путей реализован (`StagedDestination`, вызовы `LzmaArchiveService.cs:171`, `:216`, `:405`) |
| SEC-003 | `SafeExtraction.cs:50–142, 208–256`; `ZipStreamExtractor.cs:89`; `SevenZipArchiveDecoder.cs:1046` | `SafeExtraction.cs:52–152`, `:205–256`; `ZipStreamExtractor.cs:97`; `SevenZipArchiveDecoder.cs:1085–1096` | **CONFIRMED+CORR** | Их балансировка верна: лексическая защита есть и качественная (включая `COM¹/COM²/COM³`, NUL, `:`, хвостовые пробел/точку, коллизии регистра, конфликты «файл vs каталог»); не закрыты только ссылки/reparse и гонка check→open |
| SEC-004 | `ZipStreamExtractor.cs:181–203`, `Crc32WriteStream:206–240`; `SevenZipDecodeOptions` | `ZipStreamExtractor.cs:206–227`, `:229–265`; `SevenZipDecodeOptions.cs` (лимитов нет); `SubstreamRoutingWriter.cs:54–80` | **CONFIRMED+CORR** | Подтверждено: сверка размера после декодирования; write-wrapper без лимита; опции декодирования не содержат ни одного предела. Дополнение: в 7z вывод ограничен **заявленными** размерами из недоверенного заголовка |
| SEC-005 | `TryDeriveSha256Key`; `SupportedNumCyclesPowerMax`; `TryDeriveStribogKey` | `SevenZipAesKeyDerivation.cs:99–107` (2^24, без токена); `SevenZipAesCoder.cs:14` (=24); `SevenZipGostKeyDerivation.cs:122–135`; `SevenZipGostCoder.cs:36` (=20) | **CONFIRMED** | Их расчёт 168 байт × 2^20 ≈ 168 МиB арифметически верен. **Дополнение проверяющего:** они не заметили `checked((int)((ulong)blockSize * rounds))` на `:125` → при произведении > `int.MaxValue` наружу уходит `OverflowException` (новая карточка KDF-002) |
| SEC-006 | `ZipStreamExtractor.cs:105–152, WriteEntry` | `ZipStreamExtractor.cs:118–133` (`new byte[entry.CompressedSize]`), `:124` (`> int.MaxValue` → InvalidData) | **CONFIRMED** | Их формулировка точна: ограничение представимости массива ≠ бюджет памяти; второй буфер (`compressed`) удваивает пик |
| SEC-007 | `SevenZipGostCoder.CurrentPropertiesVersion`; README | `SevenZipGostCoder.cs:25`, `:36`, `:41–45`; `README.md:30–39`; dispatch `SevenZipFolderDecoder.cs:538` | **CONFIRMED** | README честен (experimental, без тега аутентификации). Дополнение: в коде **нет** opt-in/policy-границы — coder выбирается по method ID из архива |
| SEC-008 | «точные текущие call sites не восстановлены» | `SevenZipPassword.cs` (IDisposable + ZeroMemory); `MainViewModel.cs:48–49`, `:1246–1249`, обнуления `:1144/1191/1221/2319`; `LzmaArchiveService.cs:402–403`, `:470–471` (+`ZeroMemory` в `finally`) | **PARTIAL → уточнено** | Их статус UNKNOWN снят: карта составлена. Фактическое состояние лучше исторической формулировки — буферы обнуляются, ссылки обнуляются при закрытии, логирования пароля нет (`grep` по StatusMessage/Debug/Console/Trace пуст). Остаётся неустранимое: immutable `string` в managed heap |
| SEC-009 | `StagedVolumeSet.Commit`; `ZipExtractor.ExtractCore`; service mapping | `ZipStreamWriter.cs:288–295`, `:398–405`; `SevenZipArchiveWriter.Solid.cs:339–346`; `LzmaArchiveService.cs:265–272`; `MainViewModel.cs:1826–1834` | **CONFIRMED+CORR** | Их осторожность («само смешение enum+исключений не всегда дефект») correta; проверяющий нашёл конкретные потери информации: отказ диска → `InvalidData` (ERR-002), немарппированные исключения транзакции томов (ERR-003), конфликт назначения → `InternalError` (ERR-003a) |
| SEC-010 | `ZipStreamExtractor.cs:42–45, 67–85`; `SevenZipArchiveDecoder.cs:1008–1016` | механизм: `ZipStreamExtractor.cs:50`, `:88–92`; **главный дефект:** `ZipStreamReader.cs:283/290/297` (ZIP64 extra без проверки знака) при наличии такой проверки для EOCD на `:246` | **PARTIAL** | Их общий тезис верен (`CheckForOverflowUnderflow` выключен, суммы до сравнения), но конкретный эксплуатируемый маршрут они не нашли: отрицательные `compSize/uncompSize/localOffset` из ZIP64 extra → `ArgumentOutOfRangeException`/`OverflowException` наружу из публичного API (карточка MET-001) |
| SEC-011 | `ci.yml:11–28` | `ci.yml:11–29` (`runs-on: ubuntu-latest` на `:13`), `publish-core.yml` | **CONFIRMED** | Дополнение проверяющего: actions запинены по тегам (`@v4`), не по SHA; `permissions:` в `ci.yml` отсутствует; `dependabot.yml` нет; SBOM при этом **уже** генерируется в `publish-core.yml` (их пакет этого не отметил) |
| AUD-001 | `SevenZipArchiveDecoder.cs:1030–1083` | `:1129–1150` (`openStreams`), `:1185–1189` (Dispose в finally) | **CONFIRMED+CORR** | O(N) дескрипторов на folder подтверждён; утечки при отказе нет (finally), речь только о пределе |
| AUD-002 | `:964–1004, 1023–1025, 1086` | `:1056–1105` (цикл без токена), `:1123` (токен только в цикле folder), `:466` | **CONFIRMED+CORR** | Подтверждён полностью, включая их вывод: при `folderCount == 0` операция мутирует ФС и возвращает успех с заранее отменённым токеном |
| AUD-003 | `:852–855, 868–896`; «rollback try около 960» | создание root `:930–936`; валидация `:945–1030`; внутренний rollback-scope `:1053`…`:1195–1213` | **CONFIRMED+CORR** | Механизм подтверждён: ранние `return` из валидационных циклов находятся **вне** внутреннего finally → созданный root остаётся. Их номер «try около 960» устарел |
| AUD-004 | `StagedVolumeSet.cs:51–52, 91–92, 162–164, 212–219, 447–459` | `StagedVolumeSet.cs:99` (`_manifest.AsReadOnly()`), тест `SetVolumes_ManifestCannotBeMutatedThroughCast` | **FIXED** | Закрыт commit `042ffeb` (F2). Внешний аудит читал pre-fix снимок; в его пакете это не обновлено |
| AUD-005 | `StagedVolumeSet.cs:81–83, 139, 151–153, 163`; `BuildStagedBasePath:497–506` | `:150` (`Path.GetFullPath`), `:161–172` (вложенный цикл коллизий), `:176` (`_manifest.AddRange(stagedVolumePaths)`), `:228–236`, `:432–439`, `:480–503`; `BuildStagedBasePath:533–544` | **CONFIRMED+CORR** | Validate/use inconsistency подтверждён: в `_manifest` идут исходные строки, I/O выполняется по ним |
| AUD-006 | `StagedVolumeSet.cs:104–110` | `:115–118` (disposed-guard), `:120` (`ThrowIfNull`), тест `SetVolumes_NullAfterDispose_ThrowsObjectDisposedException` (`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1458`) | **FIXED** | Закрыт commit `9a77de7` (F1) |
| AUD-007 | `StagedVolumeSet.cs:127–159` | `:161–172` | **CONFIRMED+CORR** | O(N²) подтверждён; усиление проверяющего: внутри вложенного цикла на каждой итерации вызываются и `VolumeSpanningWriteStream.VolumePath`, и `Path.GetFullPath` → N² построений пути, а не только сравнений |
| AUD-008 | `CURRENT_WORK_STATE.md:5–10, 45–59, 107–175, 278–295` | front matter `:5–11` (`last_verified_date: 2026-09-24`, `active_work_commit: a6bc98a`, `next_task: SEC002-M7`); `:243` (F2/AUD-004 числится открытым) | **PARTIAL** | Их сильная форма («взаимоисключающие статусы M4B/M5») на текущем документе **не подтверждается**: §5 явно помечает пункты закрытыми. Подтверждается узкая форма: front-matter SHA отстал от HEAD (`a6bc98a` vs `042ffeb`), F2 в §4 не отражён и в `:243` всё ещё listed как открытый hardening item |
| HYP-001 | `WriteEntry` encrypted branch «около 129–151» | `ZipStreamExtractor.cs:141–146` + комментарий разработчика | **CONFIRMED как design-решение** | CRC распакованных данных зашифрованных членов действительно не сверяется; это зафиксировано комментарием (HMAC покрывает ciphertext; AE-2 хранит CRC=0). Различие AE-1/AE-2 в коде не выражено → нужна fixture-проверка, а не «фикс вслепую» |
| HYP-002 | `ExtractToDirectoryFromStream` «около 1245–1275», «options не передаются в ReadHeader» | `SevenZipArchiveDecoder.cs:1363–1394`; `SevenZipArchiveStreamReader.ReadHeader:19–23` (сигнатура **без** options) | **RESOLVED — дефекта нет** | Stream-маршрут не поддерживает `EncodedHeader` (mhe) по дизайну и возвращает `NotSupported` (это documented в XML-комментарии reader-а). Следовательно, «потеря пароля между API» невозможна; речь о capability-ограничении, которое должно попасть в capability matrix (DOC-020/DOC-008) |

**Итог сверки:** из 21 карточки 15 подтверждены (в т.ч. 9 с уточнёнными ссылками),
2 уже закрыты на HEAD, 2 подтверждены частично, 1 гипотеза снята, 1 подтверждена как
осознанное проектное решение. **Ни одна карточка не оказалась выдуманной.** Основная
систематическая поправка: все line-ссылки внешнего аудита устарели (его снимок
`StagedVolumeSet.cs` — 526 строк, текущий файл — 565), поэтому исполнителю нельзя выдавать
их как есть — в заданиях фаз A–G ссылки пересчитаны на HEAD `042ffeb`.

## 3. Проверка прочих разделов внешнего аудита

### 3.1 `04_M6_REVIEW.md` — матрица требований и «9 тестовых целей»

Их утверждение: оригинальный M6-pack задаёт девять тестовых целей, и это **не** число
запущенных тестов. Проверено по фактическому `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`
(22 теста на HEAD):

| Цель M6 pack | Фактический тест на HEAD | Статус |
|---|---|---|
| Повторный Commit после успеха | `Commit_Twice_SecondCallThrowsWithoutFileMutation` (`:840`) | есть |
| Повторный Commit после controlled failure | `Commit_AfterControlledFailure_SecondCallThrowsWithoutFileMutation` (`:893`) | есть |
| Операции после Dispose | `Operations_AfterDispose_ThrowObjectDisposedException` (`:950`), `SetVolumes_NullAfterDispose_…` (`:1458`) | есть |
| Empty manifest | `SetVolumes_Empty_ThrowsArgumentException` (`:1019`) | есть |
| null/whitespace элемент | `SetVolumes_NullOrWhitespacePath_ThrowsArgumentException` (`:1056`) | есть |
| Дубликаты, включая лексический эквивалент | `SetVolumes_DuplicatePaths_ThrowsArgumentException` (`:1106`); покрыт и вариант `dir/./staged.001` | есть |
| Коллизия staged с final | `SetVolumes_PathCollidesWithFinal_ThrowsArgumentException` (`:1151`) | есть |
| Missing staged до первой мутации; backup не создаются | `Commit_MissingStagedFile_RejectsBeforeMutation` (`:1196`): `FileNotFoundException`, `MoveCalls`/`DeleteCalls` пусты, старые finals байт-в-байт, `*.bak` нет | есть |
| Dispose очищает только staged | в том же тесте: после `Dispose` staged удалён, finals и байты прежние, `*.bak` нет | есть |
| Non-controlled exception на втором backup | `Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry` (`:1266`) | есть |

Вывод: их раздел 4 корректен, все девять целей фактически покрыты; дополнительно на HEAD есть
M4B/M5-тесты (`Commit_Success_DeletesAllOperationBackups`, `Commit_BackupCleanupDeleteFailure_…`,
`Commit_AdditionalNumberedFileWithoutOwnershipProof_…`, `Commit_ExtraVolumeAfterGap_…`) и F2-тест.
Их предостережение «не считать это числом запущенных тестов» методологически верно.

Их раздел 5 (non-controlled failure намеренно оставляет final отсутствующим, а backup —
сохранённым) подтверждён тестом `:1266` и кодом `:265–277`: это **граница обещаний**, а не
забытый rollback. Запрет расширять catch до `Exception` сохранён в заданиях A7 (`02_ROADMAP.md`).

### 3.2 `05_M7_RECOVERY_SPEC.md` — предложенный контракт восстановления

- Матрица отказов `M7-B0…B3 / P0…P3 / C0…C1 / L0…L1 / N0` **принята** как вход для шага A5/A8;
  она полнее моей первоначальной формулировки и включена в план без изменений смысла.
- Их «первый конкретный red test»
  `Commit_BackupRestoreFailure_ContinuesRemainingRestoresAndPreservesRecoveryBackup`
  (3 старых final, Move #0/#1 успешны, Move #2 падает, reverse restore Move #3 падает,
  ожидается попытка Move #4) — реалистичен и соответствует фактическому коду
  (`RestoreBackups:432–439` fail-fast). Принят как основа A6.
- Их указание «имена backup брать из фактического журнала Move, а не предсказывать GUID»
  корректно: `BuildBackupPath` использует `Guid.NewGuid()` (`:444–457`).
- Их ограничение «для большинства сценариев достаточно расширить test fake» **подтверждено
  проверяющим**: текущий `StagedFileOperationsFake` (`tests/…StagedVolumeSetTests.cs:1588–1641`)
  поддерживает только один `failMoveIndex` и один `failDeleteIndex` → double fault невыразим
  (карточка TST-003, учтена в задании A6 и в `03_TEST_QUALITY.md`).
- Их запрет «восстанавливать любой ценой через `overwrite:true`» согласуется с кодом
  (`Move(..., overwrite: false)` в `:369`, `:437`) и сохранён в плане.

### 3.3 `06_TEST_PLAN.md` — программа проверок

- Команды пригодны: фильтры `FullyQualifiedName~StagedVolumeSetTests` и
  `FullyQualifiedName~LzmaArchiveServiceCreateVolumesPreservationTests` соответствуют
  реально существующим классам (проверено). Предупреждение «`--no-build` только после успешной
  сборки того же кода» и «нулевой discovered count ≠ PASS» принято в `03_TEST_QUALITY.md` §6.
- Их правило «не суммировать counts пересекающихся targeted/UI/full suites» верно и учтено.
- Разделы 3–7 (fault injection, side-effect assertions, безопасные большие fixtures,
  платформенные сценарии, CWD в отдельном процессе) — сильная часть пакета; перенесены в
  `03_TEST_QUALITY.md` §5 как обязательные правила.
- Раздел 8 (interop matrix) декларирует независимого producer/consumer, но **не замечает**,
  что 8 существующих interop-тестов молча пропускаются при отсутствии 7-Zip (TST-001) —
  это главный пропуск их тестовой программы: в CI (ubuntu) interop не выполняется никогда,
  поэтому их же требование «внешний оракул» фактически не обеспечено.

### 3.4 `01_AUDIT_REPORT.md`, `02_RECOVERY_AND_BASELINE.md`, `07_SECURITY_CONTRACT.md`, `08_REMEDIATION_ROADMAP.md`, `09_DOCUMENTATION_SYNC.md`, `TOOLS.md`

- `01`: их вердикт «BLOCKED — нет согласованного снимка и выполненных проверок» был корректен
  для их сессии (Git недоступен, SDK не обнаружен). Проверяющий снял это ограничение:
  baseline выполнен (build 0/67, 1919 passed).
- `02`: карта SHA полезна. Проверено: `bd0c3f9f…` (их «M5 required ancestor») действительно
  присутствует в истории ветки (`git log` показывает `bd0c3f9` 2026-09-14); `3a55297…` —
  в истории main-линии. Их требование не делать `reset/clean/pull` до сохранения статуса
  принято в `00_ENVIRONMENT.md` §5/§9.
- `07`: профили доверия A/B/C/D и список «что нельзя объявлять доказанным» приняты как основа
  фазы D (D1) и правил формулировок.
- `08`: очередь R0…R11 в целом совпадает с моими фазами A…G; их аргумент «не делать косметику
  prerequisite устранения потери данных» принят (warnings/style вынесены в G6).
- `09`: DOC-реестр подтверждён; конкретные запрещённые формулировки они не локализовали —
  проверяющий нашёл их точно: `docs/SDL.md:29–31` («[действует] Атомарность извлечения
  с откатом»), `docs/STAGE4_UI_STATUS.md:102` («Извлечение **атомарно**»), `docs/SDL.md:34–36`
  («[действует] Защита от переполнений размеров»), `docs/SDL.md:43–45` (interop «в тестах»).
- `TOOLS.md` + `tools/collect_baseline.py`: пригодны для сбора evidence (вне репозитория,
  без destructive-операций, `--run-tests` только явно). Рекомендация Р-5 ниже.

### 3.5 Пакет плана фазы A (другая сессия, сегодня)

Проверены фактические утверждения в `tasks/A1_F3_design.md`, `A2_F3_red.md`, `A3_F3_fix.md`,
`A5…A8`, `A10`, `A11` и в `review/REVIEWER_F3.md`, `REVIEWER_M7.md`, `REVIEWER_SEC002_GLOBAL.md`:

- **ОПРОВЕРЖЕНО 2026-10-13 (после шага A1).** Ниже стояло утверждение «Ссылки на код и
  описания контрактов M6.2/M4B/M5/M6.4B **соответствуют** HEAD `042ffeb`». Оно **неверно**:
  я сверял существо утверждений, но не строковые ссылки, и часть ссылок в файлах фазы A
  (и в моём промпте исполнителю A1) не существует на HEAD `042ffeb`. Исполнитель A1 выявил
  это и зафиксировал в `tasks/F3_DESIGN_REPORT.md` §0; я перепроверил его выводы grep-ом.

  Фактические значения (проверено 2026-10-13, `src/Lzma.Ui/Services/StagedVolumeSet.cs`,
  mtime файла 2026-09-24 22:04, `git diff HEAD` пуст):

  ```text
  Path.GetFullPath        только :150 (дубликаты) и :164 (коллизия с финальным путём);
                          третьего вызова («резервирование :268») в файле НЕТ
  _manifest.AddRange(...) :176          Manifest (свойство)   :99
  Commit()                :201          Dispose()             :462
  SetVolumes()            :112          RollbackPublish       :352
  RestoreBackups          :432          ProbeStagedVolumes    :511
  BuildStagedBasePath     :533          всего строк в файле   565
  StagedDestination.cs    111 строк  → ссылки «:208» и «:284» не существуют
  DirectoryNotFoundException в src/ tests/ docs/  → 0 вхождений (M5.2 — это
                          StagedVolumeConflictException, :238–:245)
  SetCurrentDirectory / Environment.CurrentDirectory в src/ tests/ → 0 (CWD никто не меняет)
  Path.IsPathRooted в src/ → 0
  Тестов SevenZipDecodingOptionsTests, VolumeManifestTests,
  Manifest_RetainsSuppliedOrderAndStrings → НЕ существует
  Pin-проверки контракта Manifest: tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
                          :1387, :1481, :1488, :1504–:1517, :1558–:1569 (файл 1641 строка)
  Production call sites:  LzmaArchiveService.cs:218 / :226 / :257, MainViewModel.cs:1828
  ```

  Существо дефекта F3 (validate/use inconsistency) **подтверждено**, но его квалификация
  уточнена: дефект **латентный** — относительных staged-путей в production не найдено, CWD в
  репозитории никто не меняет; риск возникает для внешних потребителей `IArchiveService`
  (публичный контракт). Это согласуется с внутренней оценкой «Medium (conditional)»
  (`01_AUDIT_SUMMARY.md`) и расходится с «High» внешней карточки AUD-005 (вопрос Q6 отчёта).

  **Обязательно перед выдачей A2/A3:** перепроверить все file:line в `tasks/A1…A4`,
  `01_AUDIT_SUMMARY.md` (карточка F3) и в §2 этого файла; исполнителю передавать только
  перепроверенные ссылки (полный список расхождений — `tasks/F3_DESIGN_REPORT.md` §0).
  Правило на будущее: строковая ссылка считается утверждением и требует grep-проверки
  (тот же класс дефекта, что DOC-016 — «дата/проверено без фактического прогона»).
- Baseline-числа (0 ошибок / 67 предупреждений; 1919 passed) **совпали** с моим независимым
  прогоном — расхождения нет.
- Требование отдельного процесса для CWD-теста корректно (xUnit параллелит тесты).
- Замечание проверяющего: в шапках файлов стоит дата 2026-09-30 при фактической записи
  2026-10-12; даты и «проверено» без фактического прогона в этой сессии — методологический
  дефект (тот же класс, что DOC-016). Рекомендуется при следующем касании исправить дату
  и пометить, каким прогоном подтверждены числа.
- Дополнение к A6: шаг не выполним без предварительного расширения `StagedFileOperationsFake`
  (TST-003) — это надо вынести отдельным подшагом A6.0, иначе слабая модель «починит» тест
  вместо дефекта.

## 4. Что внешний аудит пропустил (найдено проверяющим на HEAD)

| ID | Суть | Почему это существенно |
|---|---|---|
| MET-001 | ZIP64 extra: `uncompSize/compSize/localOffset` без проверки знака (`ZipStreamReader.cs:283/290/297`) при наличии такой проверки для EOCD (`:246`) | Конкретный маршрут неконтролируемого исключения из публичного API; их SEC-010 остался общим |
| RES-001 | Аллокации по счётчикам заголовка: `new ulong[streams]` (`SevenZipSubStreamsInfoReader.cs:197`), `new ulong[outCount]` (`SevenZipUnpackInfoReader.cs:299`), `new string[fileCount]` (`SevenZipFilesInfoReader.cs:276`), `new ulong[numPackStreams]` (`SevenZipPackInfoReader.cs:82`) — предел только `int.MaxValue` | До ~16 ГиБ из архива в десятки байт; их SEC-004 упоминал «entries» абстрактно |
| RES-002 | `new byte[expectedUnpackSize]` в 5 точках `SevenZipFolderDecoder.cs` (`:740`, `:762`, `:796`, `:1048`, `:1628`); отдельно `:285` (`new byte[(int)regionSize]`) | До ~2 ГиБ на folder из недоверенного заголовка. Уточнение тимлида 2026-10-13: для 5 unpack-точек подтверждено; для packed-региона `:285` — НЕ подтверждено (дополнительные границы `:278` и `:282` по длине архива) |
| RES-003 | PPMd `memSize` до `0xFFFFFFFF-36` (`Ppmd7Decoder.cs:30–31`, wire-отказ `:44–45`) → `_base = new byte[…]` (`Ppmd7Model.cs:88`); словарь LZMA `new byte[size]` (`LzmaDictionary.cs:61`) | Их SEC-005 касался только KDF, память кодеков не рассматривалась. Уточнение тимлида 2026-10-13: проверки `dictionarySize > int.MaxValue` есть в ОБЕИХ ветках (`SevenZipFolderDecoder.cs:968`, `:1043–1044`, `:1576`, `:1625–1626`) — формулировка «только LZMA2» опровергнута; отсутствие бюджета памяти подтверждено |
| KDF-002 | `checked((int)((ulong)blockSize * rounds))` (`SevenZipGostKeyDerivation.cs:125`) → `OverflowException` наружу | Они оценили только объём памяти (168 МиB), не представимость |
| ERR-002 | `catch (Exception) → InvalidData` вокруг источника и вывода (`ZipStreamWriter.cs:288–295`, `:398–405`) | Отказ диска сообщается как «битые данные» — конкретная потеря диагноза |
| ERR-003 | Немарппированные исключения транзакции томов в сервисе (`LzmaArchiveService.cs:265–272`), VM без catch (`MainViewModel.cs:1826–1834`), глобального обработчика в `src/Lzma.Ui` нет | Потенциальный необработанный отказ UI; их SEC-009 остался на уровне «смешение enum и исключений» |
| WR-001 | ZIP-writer валидирует имя только на пустоту и NUL (`ZipStreamWriter.cs:87`, `ZipWriter.cs:45`) при полной валидации в 7z-writer (`SevenZipArchiveWriter.cs:773–806`, `:1024–1040`) | Библиотека может создать ZIP, который сама не сможет распаковать; producer-side traversal-артефакт |
| TST-001 | 8 interop-тестов с `if (!File.Exists(@"C:\Program Files\7-Zip\7z.exe")) return;` | Ложно-зелёный CI; подрывает их же требование внешнего оракула |
| TST-002 | 8× `xUnit1031` (блокирующие Task-операции в тестах) | Риск дедлока suite → недоверие к зелёному сигналу |
| CFG-001 | `src/Lzma.Core/Lzma.Core.csproj:4` = `net8.0` при `net10.0` у UI/тестов и в `Directory.Build.props` | Несовпадение TFM пакета и тестов: тесты не доказывают поведение целевой TFM пакета |
| HY-001 | CA2014: `stackalloc byte[6]` внутри `do…while` (`Ppmd7Model.cs:732`) | Требует проверки (IL/поведение), а не предположения; потенциально неотлавливаемый StackOverflow |
| DOC-001…003 | Точные запрещённые формулировки в `docs/SDL.md:29–31/34–36/38–40` и `docs/STAGE4_UI_STATUS.md:102` | Их DOC-реестр не локализовал строки; без локализации doc-sync шаг невыполним для слабой модели |

## 5. Рекомендации по итогам проверки

- **Р-1.** Использовать внешний аудит как источник **инвариантов, матриц и методологии**
  (05_M7_RECOVERY_SPEC, 06_TEST_PLAN, 07_SECURITY_CONTRACT, 08_REMEDIATION_ROADMAP), но не как
  источник текущего состояния: все line-ссылки пересчитаны в `01_AUDIT_SUMMARY.md` и в заданиях
  фаз A–G. Выдавать исполнителю ссылки из внешнего пакета **запрещено**.
- **Р-2.** Карточки AUD-004 и AUD-006 считать закрытыми (commits `042ffeb`, `9a77de7`);
  в отчётах не фигурировать как открытые.
- **Р-3.** HYP-002 закрыть как «не дефект, capability-ограничение»: stream-маршрут не
  поддерживает EncodedHeader (`NotSupported`), что должно попасть в capability matrix (G9/DOC-020).
- **Р-4.** HYP-001 перевести в задачу-проверку (внешние fixture AE-1/AE-2), а не в фикс;
  до проверки CRC-семантику зашифрованных ZIP-членов не менять.
- **Р-5.** Для сбора evidence использовать `tools/collect_baseline.py` из внешнего пакета
  (запуск — только владельцем, каталог вывода вне репозитория, `--run-tests` явно).
  Формат полей evidence уже закреплён в `03_TEST_QUALITY.md` §7.
- **Р-6.** Процесс: запретить двум сессиям писать в один каталог плана одновременно.
  Перед записью проверять mtime существующих файлов; при обнаружении чужой свежей записи —
  остановить шаг и сообщить владельцу (в этой сессии правило нарушено по незнанию: шесть
  файлов другой сессии перезаписаны после прочтения, резервная копия не создавалась).
- **Р-7.** В пакете фазы A исправить даты/SHA в шапках и добавить подшаг A6.0 (расширение
  `StagedFileOperationsFake` до двух независимых отказов + журнал `Exists`) — иначе A6
  невыполним.
- **Р-8.** Внешний аудит не содержал фактических ошибок и не преувеличивал гарантии;
  его главная слабость — отсутствие runtime-проверок и, как следствие, пропуск находок,
  видимых только при чтении полного дерева (RES-001/002/003, MET-001, TST-001, WR-001, CFG-001).

## 6. Трассируемость: внешний аудит → шаги этого плана

Полное соответствие, чтобы ни одна подтверждённая карточка не потерялась. «Статус» —
по итогу сверки §2 (проверено на HEAD `042ffeb`).

| Карточка внешнего аудита | Статус после сверки | Куда внесена в план | Приёмка |
|---|---|---|---|
| SEC-001 (потеря прежних байтов при overwrite) | CONFIRMED+CORR | фаза B: B1–B9 (`tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md`); уровень гарантии утверждён владельцем (Q10 = а) | `ACCEPTANCE_B.md`, `review/REVIEWER_SEC001.md` |
| SEC-002 (создание архивов, recovery) | CONFIRMED+CORR | фаза A: A1–A12 (F3, M7, gate, doc sync, merge) | `ACCEPTANCE_A.md`, `REVIEWER_F3/M7/SEC002_GLOBAL` |
| SEC-003 (ссылки/reparse/TOCTOU) | CONFIRMED+CORR | фаза D: D1–D4 | `ACCEPTANCE_D.md`, `REVIEWER_PATH.md` |
| SEC-004 (нет единого бюджета) | CONFIRMED+CORR | фаза C: C6–C8 (модель бюджета, ZIP, 7z), C10 (опции) | `ACCEPTANCE_C.md`, `REVIEWER_BUDGETS.md` |
| SEC-005 (KDF CPU/memory, отменяемость) | CONFIRMED | фаза E: E1 (политика), E3 (checkpoints), E2 (GOST-аллокация) | `ACCEPTANCE_E.md`, `REVIEWER_KDF_AES.md` |
| SEC-006 (WinZip-AES member в памяти) | CONFIRMED | фаза E: E4 (лимит до аллокации), E5 (bounded-memory design, deferred) | `ACCEPTANCE_E.md` |
| SEC-007 (GOST v1 без auth tag) | CONFIRMED | фаза F: F1 (policy/opt-in) + заморозка развития v1 (Q12) | `ACCEPTANCE_F.md` |
| SEC-008 (время жизни секретов) | PARTIAL → карта составлена | фаза F: F2 (карта владения), F3 (узкие фиксы) | `ACCEPTANCE_F.md` |
| SEC-009 (граница ошибок) | CONFIRMED+CORR | фаза F: F4 (decision table), F5 (ERR-002), F6 (ERR-003) | `ACCEPTANCE_F.md` |
| SEC-010 (переполнения размеров/смещений) | PARTIAL (конкретика — MET-001) | фаза C: C1 (ZIP64 extra), C2 (checked-помощник) | `ACCEPTANCE_C.md` |
| SEC-011 (CI/security gates) | CONFIRMED | фаза G: G1 (OS matrix), G2 (interop truth), G8 (pinning/SBOM/advisory) | `ACCEPTANCE_G.md`, `REVIEWER_CI_TESTS.md` |
| AUD-001 (O(N) дескрипторов на folder) | CONFIRMED+CORR | фаза C: C9 (design + bounded open files) | `ACCEPTANCE_C.md §C9` |
| AUD-002 (отмена на empty-only маршруте) | CONFIRMED+CORR | фаза G: G3 | `ACCEPTANCE_G.md §G3` |
| AUD-003 (root создаётся до валидации) | CONFIRMED+CORR | фаза G: G4 | `ACCEPTANCE_G.md §G4` |
| AUD-004 (mutable Manifest) | FIXED (commit `042ffeb`) | не требует шага; контроль — A10 (no-bypass/global gate) и `ACCEPTANCE_A.md §A3` (не возвращать mutable backing list) | — |
| AUD-005 / F3 (relative paths, CWD) | CONFIRMED+CORR | фаза A: A1–A4 | `ACCEPTANCE_A.md §A1–A4` |
| AUD-006 / F1 (null-guard раньше disposed) | FIXED (commit `9a77de7`) | не требует шага; закреплено тестом `SetVolumes_NullAfterDispose_…` | — |
| AUD-007 (O(N²) collisions) | CONFIRMED+CORR | фаза G: G5 | `ACCEPTANCE_G.md §G5` |
| AUD-008 (единая контрольная точка документа) | PARTIAL | A11 (front matter, статусы, привязка к SHA) + G9 п.8 (финальная сверка) | `ACCEPTANCE_A.md §A11`, `ACCEPTANCE_G.md §G9` |
| HYP-001 (AE-1 CRC) | CONFIRMED как design-решение | G10 п.2 (fixture-проверка AE-1/AE-2, `deferred`); до проверки CRC-семантику не менять (запрет в E4) | `ACCEPTANCE_G.md §G10` |
| HYP-002 (stream vs span, пароль/заголовок) | RESOLVED — не дефект | G9 п.7: зафиксировать capability-ограничение (stream-маршрут не поддерживает EncodedHeader) | `ACCEPTANCE_G.md §G9` |
| DOC-001 (атомарность в SDL/STAGE4) | CONFIRMED | A11 п.1 (STAGE4) + G9 п.1–2 (SDL) | `ACCEPTANCE_A.md §A11`, `ACCEPTANCE_G.md §G9` |
| DOC-002 (interop «в тестах») | CONFIRMED | G2 (правдивость тестов) + G9 п.4 (формулировка SDL) | `ACCEPTANCE_G.md §G2, §G9` |
| DOC-003 (защита от переполнений как `[действует]`) | CONFIRMED | G9 п.3 | `ACCEPTANCE_G.md §G9` |
| DOC-004…DOC-020 (реестр проекта) | реестр ведётся проектом | G9 (сверка по `docs/plans/04_DOCUMENTATION_AUDIT.md` §2), A11 | `ACCEPTANCE_G.md §G9` |
| Временные меры для недоверенных архивов (`07_SECURITY_CONTRACT.md` §5) | рекомендация внешнего аудита | G9 п.9 (документировать профиль как рекомендации, не гарантии) | `ACCEPTANCE_G.md §G9` |
| Требования к fault-injection и side-effect assertions (`06_TEST_PLAN.md` §3–§4) | принято | `03_TEST_QUALITY.md` §5 (правила 1–12), A6.0 (расширение fake: ≥2 отказа, журнал, identity исключений) | `ACCEPTANCE_A.md §A6` |
| Матрица interop (`06_TEST_PLAN.md` §8) | принято как отдельная задача | G10 (`deferred`, старт после G1/G2 и по команде владельца) | `ACCEPTANCE_G.md §G10` |
| Платформенные сценарии и CWD в отдельном процессе (`06_TEST_PLAN.md` §7) | принято | A2 (CWD в дочернем процессе), D4 (fixtures + capability-probe), B9 (Windows/Linux) | `ACCEPTANCE_A/D/B` |
| Очередь R0…R11 (`08_REMEDIATION_ROADMAP.md`) | сопоставлено | R0→baseline (`00_ENVIRONMENT.md` §2), R1→A10, R2→A1–A4, R3→A5–A9, R4→A10/B8, R5→A11/G9, R6→фаза B, R7→фаза C, R8→фаза D, R9→фаза E/F1, R10→F2–F6/G1–G8, R11→вне этого плана (архитектура/mobile после security baseline, `02_ROADMAP.md` §6 DoD baseline) | — |
| `tools/collect_baseline.py` | принято | `00_ENVIRONMENT.md` §7, `.agent/evidence/README.md` | — |

Проверка полноты: в плане нет карточек внешнего аудита без назначенного шага; карточки
AUD-004 и AUD-006 закрыты на HEAD и отдельных шагов не требуют (контроль — через A10 и
существующие блокирующие тесты).
