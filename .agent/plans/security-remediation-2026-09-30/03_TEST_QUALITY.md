# 03. Аудит тестов: что тесты реально ловят, а что нет

> **Дата: 2026-10-12.** Проверено на HEAD `042ffebebe8e7fb6d26a7fe1b493d1691adf698e`
> реальным прогоном (`dotnet test -c Release --no-build`) и чтением тестовых файлов.
>
> Принцип владельца: **тесты должны находить неисправности после внесения изменений.
> Тесты ради тестов недопустимы.** Ниже — факты, ложно-зелёные места, пробелы по каждой
> находке аудита и обязательные правила для новых тестов.

## 1. Факты (R)

```text
Всего тестов:            1919 passed, 0 failed, 0 skipped
                         Lzma.Core.Tests 1699 + Lzma.Ui.Tests 220
[Fact]:                  1546
[Theory]:                  92
Assert.* вызовов:        7256
Файлов без единого Assert/Throws при наличии [Fact]/[Theory]: 0
Время прогона:           ~2 s на проект (тесты не измеряют wall-clock)
Фреймворк:               xUnit 2.9.3 + Microsoft.NET.Test.Sdk 17.14.1, coverlet 6.0.4
Внешний оракул:          SharpZipLib 1.4.2 (только в тестах, round-trip BZip2)
Fixture-архивы:          tests/Lzma.Core.Tests/SevenZip/TestData/Real/*.7z (реальные архивы)
Interop:                 C:\Program Files\7-Zip\7z.exe (hard-coded, Windows-only)
```

Вывод по количеству: suite большой и в основном **осмысленный** — это не coverage-гонка.
Проблема не в числе тестов, а в трёх вещах: ложно-зелёный interop, отсутствие регрессий
на подтверждённые дефекты безопасности и недостаток инъекции отказов для M7.

## 2. Что тесты действительно ловят (сильные места)

| Область | Файлы-примеры | Почему это полезный тест |
|---|---|---|
| Транзакция многотомной публикации | `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (22 теста) | Проверяет наблюдаемые инварианты: байт-в-байт сохранность старого набора, журнал `MoveCalls`/`DeleteCalls` (порядок и состав), отсутствие мутаций до commit, one-shot `Commit`, `ObjectDisposedException` после `Dispose`, посторонние файлы не затрагиваются |
| Сохранность назначения при создании | `LzmaArchiveServiceCreatePreservationTests.cs`, `LzmaArchiveServiceCreateVolumesPreservationTests.cs`, `StagedDestinationTests.cs` | End-to-end через реальный сервис и реальную ФС: снимок состава каталога до/после, сравнение байтов, проверка отсутствия staged-остатков |
| Безопасность путей извлечения | `SevenZipArchiveDecoderExtractUnsafePath.Tests.cs`, `...WindowsReservedNames...`, `...WindowsInvalidCharacters...`, `...WindowsCaseCollision...`, `...ExtractDuplicateOutputPaths...`, `...ExtractArchiveInternalPathConflicts...`, `ZipExtractor.Tests.cs` | Отклонение `..`/абсолютных/device-имён/коллизий + проверка «ничего не осталось на диске» |
| Конфликты с существующей ФС | `...ExtractExistingFilesystemConflicts...`, `...ExtractExistingPathConflicts...`, `SevenZipReal7zExtractOverwrite*.Tests.cs` | `overwrite=false` → `InvalidData` и прежние байты сохранены; `overwrite=true` → успешная замена (в т.ч. ReadOnly-файл и метаданные) |
| Fault-injection harness | `tests/Lzma.Core.Tests/Helpers/ThrowBeforeCrossingWriteStream.cs` + `…Tests.cs` (25 тестов) | Контракт helper-а закреплён: граница отказа, sticky failure, `leaveOpen`, cancellation, `ObjectDisposedException` после Dispose |
| Negative-парсинг | `SevenZip/Reading/*Negative*.Tests.cs`, `SevenZipFolderDecoder*Validation*.Tests.cs`, `...SizeLimits...` | Битые/несогласованные заголовки → контролируемый результат, а не исключение |
| Кодеки | `Lzma1/**`, `Lzma2/**`, `Deflate/**`, `BZip2/**`, `Ppmd/**` | Round-trip + дифференциальная сверка с SharpZipLib (BZip2) и побайтовые инварианты |
| Крипто | `SevenZip/Crypto/**`, `Crypto/Gost/**` | Официальные тест-векторы (RFC 6986/7801/7836/8891), wrong-password, AES/GOST round-trip |

Эти тесты **не** переписывать. Они являются baseline-регрессиями: любой новый шаг обязан
оставлять их зелёными (см. `00_ENVIRONMENT.md` §4).

## 3. Ложно-зелёные и хрупкие места (нужно чинить)

### TST-001 (High) — interop-тесты молча «проходят», ничего не проверяя

Шаблон во всех 8 файлах:

```csharp
const string sevenZip = @"C:\Program Files\7-Zip\7z.exe";
if (!File.Exists(sevenZip))
  return; // Настоящий 7-Zip недоступен в этом окружении.
```

Ранний `return` из `[Fact]` = **passed**. CI выполняется только на `ubuntu-latest`, где
этого пути нет → 8 тестов в CI не проверяют ничего, но отчитываются как успешные.
Локально на машине владельца 7-Zip установлен, поэтому тесты действительно выполняются —
это и создаёт ложное ощущение покрытия.

Затронутые файлы (по одному interop-тесту в каждом):

```text
tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs:98
tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs:77
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesEncryption.Tests.cs:132
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesStreaming.Tests.cs:71
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2.Tests.cs:117
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2Streaming.Tests.cs:120
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterLzma2.Tests.cs:185
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterPpmd.Tests.cs:91
```

Последствие: утверждение `docs/SDL.md:43–45` «живой интероп … в тестах» не подтверждено
в CI (DOC-002). Требование: явный capability-probe + **падение** в job, где interop объявлен
обязательным (env-флаг), и явная видимая метка «SKIP: причина» в остальных.

### TST-002 (Medium) — блокирующие Task-операции в async-тестах

8 предупреждений `xUnit1031` (`.Result`/`.Wait()`/`GetAwaiter().GetResult()`) в
`tests/Lzma.Ui.Tests`: `LzmaArchiveServiceCreatePreservationTests.cs`,
`LzmaArchiveServiceCreateToFileTests.cs`, `LzmaArchiveServiceCreateZipToFileTests.cs`,
`LzmaArchiveServiceRealFolderTests.cs`, `LzmaArchiveServiceRoundTripTests.cs`,
`LzmaArchiveServiceTests.cs`, `LzmaArchiveServiceZipStreamingTests.cs`,
`MainViewModelExtractSelectedTests.cs`.

Риск: дедлок/подвисание suite при изменении сервисного кода → тест «ломается» не по
сути изменения, а по способу ожидания. Это снижает доверие к зелёному сигналу.

### TST-003 (Medium) — инъекция отказов не поддерживает double fault

`StagedVolumeSetTests.StagedFileOperationsFake` (строки 1588–1641):

```text
один failMoveIndex, один failDeleteIndex, один moveFailure
Exists() не журналируется и не инжектируется
журналируются только MoveCalls (Source, Destination) и DeleteCalls (path)
```

Для M7 (отказ backup-Move **и** отказ restore-Move в одной транзакции) этого недостаточно:
нужен набор индексов отказов с собственным исключением на каждый индекс, журнал `Exists`
и (по решению design) признак «failure before call» vs «failure after success».
Расширять fake нужно **отдельным шагом** и без изменения смысла существующих конструкторов
(старые call sites обязаны продолжить работать).

### TST-004 (Low) — отсутствие capability-probe для платформенно-зависимых сценариев

Сейчас нет ни одного теста на symlink/junction/reparse, locked file, case-sensitivity тома,
read-only каталог, длинный путь (>260), относительные пути/смену CWD. Для SEC-003 и F3/AUD-005
потребуются probe + внятный skip с причиной (не «passed»).

## 4. Пробелы покрытия по находкам аудита (обязательные новые регрессии)

Ни один из перечисленных тестов сегодня не существует. Каждый вводится строго как
RED → минимальный GREEN (см. правила в §5) и привязывается к своему шагу плана.

| Находка | Требуемая блокирующая регрессия (ID) | Наблюдаемый инвариант |
|---|---|---|
| SEC-001 (ZIP stream) | `TX-EX-01` | Существующий файл + `overwrite=true` + неверный пароль/HMAC/CRC → прежние байты и прежние атрибуты сохранены; временных файлов нет |
| SEC-001 (ZIP stream) | `TX-EX-02` | Отказ записи/Flush/Dispose на первом члене → прежний файл не обрезан |
| SEC-001 (ZIP in-memory) | `TX-EX-03` | То же для `ZipExtractor.ExtractToDirectory(entries, …, overwrite: true)` |
| SEC-001 (7z) | `TX-EX-04` | Folder с неверным паролем/CRC + `overwrite=true` → прежние байты всех файлов folder-а сохранены |
| SEC-001 (batch) | `TX-EX-05` | Второй член падает после успешного первого → утверждённый контракт (whole-operation rollback с восстановлением прежних байтов ИЛИ явная диагностика частичной публикации) |
| SEC-001 (attrs) | `TX-EX-06` | ReadOnly/атрибуты прежнего файла восстанавливаются при отказе |
| MET-001 / SEC-010 | `META-01` | ZIP64 extra с `UncompressedSize`/`CompressedSize`/`LocalHeaderOffset` ≥ 2^63 → контролируемый `ZipReadResult.InvalidData`, **никаких** исключений наружу |
| MET-001 | `META-02` | Около-`long.MaxValue` суммы offset+size → контролируемый отказ без `Position = <negative>` |
| RES-001 | `RES-01` | Заголовок 7z с `streams`/`outCount`/`fileCount`, недостижимыми при фактической длине входа → отказ **до** аллокации |
| RES-002/003 | `RES-02` | `expectedUnpackSize`/`dictionarySize`/PPMd `memSize` выше политики, **но ниже существующих wire-границ** (`int.MaxValue`, PPMd `[1<<11 .. 0xFFFFFFFF-36]`) → отказ до `new byte[…]`. Значение выше wire-границ даёт ложный RED (уже отклоняется до фикса) — запрещено. Для packed-региона `SevenZipFolderDecoder.cs:285` сценарий «крошечный архив» невоспроизводим (есть границы `:278`/`:282`) — только defense-in-depth |
| SEC-004 | `RES-03` | Deflate-вывод на 1 байт больше разрешённого → запись останавливается до превышения (счётчик фактических байтов, не сверка постфактум) |
| SEC-004 | `RES-04` | Много entries / много folder-ов → суммарный бюджет операции соблюдается |
| AUD-001 | `FD-01` | Счётчик одновременно открытых выходных файлов при малом N: пик ограничен политикой, а не равен числу файлов folder-а |
| AUD-002 | `CANCEL-01` | Заранее отменённый токен + архив только из каталогов/пустых файлов + отсутствующее назначение → `OperationCanceledException` и **ноль** новых объектов ФС |
| AUD-003 | `PATH-EMPTY-01` | Недопустимое имя/дубликат/конфликт иерархии + отсутствующее вложенное назначение → после `InvalidData` на диске нет созданных операцией уровней; существующий родитель-sentinel не тронут |
| SEC-005 | `KDF-01` | Превышение work/memory политики → отказ до начала раундов и до большой аллокации |
| SEC-005 | `KDF-02` | Отмена между порциями раундов → `OperationCanceledException` с ограниченной задержкой |
| KDF-002 | `KDF-03` | `blockSize * rounds > int.MaxValue` → контролируемый результат (`false`), а не `OverflowException` |
| SEC-006 | `AESZIP-01` | Зашифрованный член больше политики → отказ **до** `new byte[…]` |
| SEC-003 | `PATH-01..04` | Родительский symlink/junction, late-created target при `overwrite=false`, детерминированная подмена между check/open; внешний sentinel не изменён (только при наличии capability) |
| WR-001 | `WR-01` | `ZipStreamWriter.Write`/`ZipWriter.Write` с именем `../x`, `/abs/x`, `CON`, `a\0b` → контролируемый отказ; существующее поведение для валидных имён не изменилось (characterization) |
| ERR-002 | `ERR-01` | Отказ записи в выходной поток (нет места/доступа) при создании ZIP → результат отличим от «некорректные данные источника» |
| F3 / AUD-005 | `CWD-01` | В изолированном процессе: `SetVolumes` при CWD=A, смена CWD на B, `Commit`/`Dispose` → затронута та же path identity, sentinel в B не изменён |
| M7 | `TX-M7-01` | backup0/backup1 успешны, backup2 отказывает, restore одного backup отказывает → остальные независимые backup всё равно получили попытку; уцелевшая единственная копия не уничтожена; primary exception сохранён и идёт первым; повторный `Commit` без файловых операций |
| M7 | `TX-M7-02..05` | Матрица: отказ Delete опубликованного final, отказ staged-cleanup, отказ cleanup-after-commit, не-контролируемое исключение в restore |
| TST-001 | `CI-INTEROP-01` | В job с обязательным interop отсутствие 7-Zip → **падение** job, а не зелёный прогон |

## 5. Правила для новых тестов (обязательны к применению исполнителем и ревьюером)

1. **RED обязан падать по нужной причине.** До фиксации: вывести сообщение падения и доказать,
   что оно про целевой инвариант, а не про compile error, неверный setup или отсутствующий
   fixture. Красный тест не коммитится в `main` отдельно от минимального fix.
2. **Assert на наблюдаемый инвариант, не на «покрытие».** Приоритет: байты файлов, состав
   каталога до/после, журнал операций (кто/куда/в каком порядке), идентичность и порядок
   исключений, отсутствие мутаций. `Assert.Throws` без проверки последствий — недостаточно.
3. **Никаких тестов ради тестов.** Новый тест вводится только вместе с конкретным дефектом
   или закреплением уже утверждённого контракта. Запрещено добавлять тесты «на всякий
   случай», дубликаты существующих, а также тесты, проверяющие реализацию вместо поведения
   (например, приватные поля через reflection).
4. **Без больших аллокаций ради boundary.** Границы `int.MaxValue`, 4 ГиБ, `long.MaxValue`
   проверяются виртуальными потоками с искусственным `Length`, count-only/quota-limited
   sink-ами и small-N моделями. Гигабайты в CI не выделять.
5. **Без wall-clock утверждений.** Производительность — отдельный benchmark-проект, не xUnit.
6. **Без глобального состояния процесса.** `Environment.CurrentDirectory` менять только в
   отдельном дочернем процессе: xUnit запускает тесты параллельно, глобальный CWD ломает
   соседние тесты.
7. **Capability probe вместо тихого skip.** Если сценарий требует привилегий/платформы/внешнего
   инструмента — явный probe, явная причина и (в обязательном job) падение при отсутствии
   capability. `return;` из `[Fact]` запрещён.
8. **Cleanup в `finally`, но assertions до cleanup.** Временные каталоги — под
   `Path.GetTempPath()` с GUID; снимки состояния делать до удаления.
9. **Fixture — внешний, а не самопроверка.** Для формата использовать
   `tests/Lzma.Core.Tests/SevenZip/TestData/Real/*` (созданы настоящим 7-Zip) и независимый
   producer/consumer. Тесты «наш writer кормит наш reader» не считаются доказательством
   совместимости.
10. **Счётчики тестов не выдумывать.** В отчётах и документах — только числа из реального
   TRX/консоли текущего прогона, с указанием HEAD.
11. **Один тест-файл на шаг.** Расширение существующего файла предпочтительнее нового;
   новый файл — только если тематика не совпадает ни с одним существующим.
12. **Базовые регрессии не ломать.** После каждого шага: целевой фильтр → сохранение
   (`*Preservation*`) → весь проект тестов → полный solution.

## 6. Команды проверок (копировать в отчёт исполнителя)

```bash
# baseline до изменения
dotnet build -c Release --no-incremental
dotnet test  -c Release --no-build --logger "trx;LogFileName=baseline.trx"

# целевой тест (пример)
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~<TestClass>.<TestMethod>" --logger trx

# список тестов фильтра (если namespace/имя менялись)
dotnet test <proj> -c Release --no-build --filter "FullyQualifiedName~<pattern>" --list-tests

# сохранность + проект + solution
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build --logger trx
dotnet test -c Release --no-build --logger "trx;LogFileName=full.trx"
```

Нулевой discovered count, skip-only suite и `exit 0` без реально найденного проекта
**нельзя** записывать как verification. `--no-build` допустим только после успешной сборки
того же кода.

## 7. Формат evidence для каждого шага

```text
head, branch, dirty_before, dirty_after, sdk, os,
command, exit_code, found, passed, failed, skipped, trx_files,
primary_invariant (что именно доказано), reviewer_verdict, deferred_scope
```

Закрытие находки возможно только при: linked regression на том же production SHA +
независимый review + обновлённый статус в `02_ROADMAP.md`. Счётчики из старых документов
в новые отчёты не копировать.
