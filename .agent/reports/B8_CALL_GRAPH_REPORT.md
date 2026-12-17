# B8 (SEC-001). Интеграция: call graph extract-маршрутов сервиса и отсутствие обходных путей

Дата: 2026-10-19. Автор: тимлид `qwen3.8-max` (шаг выполнен без субагентов — правило экономии 3).
Ветка: `fix/sec002-multivolume-transaction`. База: `1c09fe1` (todo #44) поверх `8571840`.
Допуск исполнителя по плану B8: `WEAK_OK` — шаг свершился как проверка + тесты, production-код
НЕ изменялся (allowlist допускал правку `LzmaArchiveService.cs` «только при необходимости» —
необходимости нет).

## 1. Таблица call graph (метод сервиса → файл:строка → маршрут)

Все строки проверены grep'ом по фактическому состоянию worktree 2026-10-19.

| # | Метод `LzmaArchiveService` | Объявление | Вызов ядра | Точка входа ядра | Staged-ядро (журнал) | `overwrite` |
|---|---|---|---|---|---|---|
| 1 | `ExtractZipAsync` | `LzmaArchiveService.cs:38` | `:45` | `ZipExtractor.ExtractToDirectory` (`ZipExtractor.cs:26`) | `ZipExtractor.ExtractCore` (`ZipExtractor.cs:57`, вызов `:36`) | `false` |
| 2 | `ExtractAllAsync` | `:50` | `:59` | `SevenZipArchiveDecoder.ExtractToDirectory` (`SevenZipArchiveDecoder.cs:751`) | `ExtractHeaderToDirectory` (`:811`, вызов `:789`) | `false` |
| 3 | `ExtractSelectedAsync` | `:63` | `:73` | то же + `shouldExtract` | `ExtractHeaderToDirectory` (`:811`) | `false` |
| 4 | `ExtractSelectedArchiveFileAsync` | `:77` | `:92–93` | `ExtractToDirectoryFromStream` (`:1433`) | `ExtractHeaderToDirectory` (`:811`, вызов `:1457`) | `false` |
| 5 | `ExtractSelectedZipFileAsync` | `:107` | `:131` | `ZipStreamExtractor.ExtractToDirectory` (`ZipStreamExtractor.cs:33`) | `ZipExtractor.ExtractCore` (вызов `ZipStreamExtractor.cs:55`) | `false` |
| 6 | `ExtractArchiveFileAsync` | `:286` | `:302–303` | `ExtractToDirectoryFromStream` (`:1433`) | `ExtractHeaderToDirectory` (`:811`, вызов `:1457`) | `false` |
| 7 | `ExtractZipFileAsync` | `:467` | `:488` | `ZipStreamExtractor.ExtractToDirectory` (`:33`) | `ZipExtractor.ExtractCore` (вызов `:55`) | `false` |

Пробелов в таблице нет: других extract-методов у сервиса нет (проверено по списку
`public Task<…>` в `LzmaArchiveService.cs`).

## 2. Отсутствие обходных маршрутов — факты

1. **Единственные потребители staged-ядер.** `grep -rn "ExtractCore(" src` → только
   `ZipExtractor.cs:36` (собственная обёртка `ExtractToDirectory`) и `ZipStreamExtractor.cs:55`.
   `grep -rn "ExtractHeaderToDirectory(" src` → только `:789` (in-memory `ExtractToDirectory`)
   и `:1457` (`ExtractToDirectoryFromStream`). Третьего маршрута записи извлечения в ядре нет.
2. **Сервис не пишет на диск сам.** В `LzmaArchiveService.cs` нет ни одного
   `File.WriteAllBytes` / `File.Create` / `FileMode.Create` / `Directory.CreateDirectory` /
   `File.Move|Delete|Copy` (grep пуст). Сервис только открывает архив на чтение
   (`OpenArchiveReadStream`) и передаёт поток/байты в ядро.
3. **UI не обходит сервис.** `grep -rn "ZipExtractor\.|ZipStreamExtractor\.|SevenZipArchiveDecoder\."
   src/Lzma.Ui` вне `Services/LzmaArchiveService.cs` → пусто (ViewModel использует из Core только
   типы результатов и writer для создания архивов). Все 9 extract-вызовов `MainViewModel`
   (`:1306, :1321, :1374, :1393, :1415, :1432, :1495, :1530, :1613`) идут через `_archiveService`.
4. **Запись на диск в ядре — только через журнал.** Все `File.WriteAllBytes` / `new FileStream(…Create)`
   / `Directory.CreateDirectory` в extract-коде ядра обёрнуты в
   `StagedExtractionJournal.ToFileSystemPath` и отслеживаются журналом
   (`SevenZipArchiveDecoder.cs:934, :1048, :1137, :1188`; `ZipExtractor.cs:42, :149, :166`;
   `ZipStreamExtractor.cs:98`). Единственное исключение — `VolumeSpanningWriteStream.cs:130`:
   это маршрут СОЗДАНИЯ архива (SEC-002, `StagedVolumeSet`), к извлечению отношения не имеет.
5. **`overwrite: false` во всех UI-вызовах** (строки `45, 59, 73, 93, 131, 303, 488`) — поведение UI
   не изменилось: перезапись существующих файлов из UI по-прежнему невозможна, конфликт даёт
   `InvalidData` до первой записи.

## 3. Интеграционные тесты (новый файл, один — по allowlist)

`tests/Lzma.Ui.Tests/LzmaArchiveServiceExtractTransactionalTests.cs`, 3 теста, все через
`LzmaArchiveService` и реальные файлы на диске (маршруты 6 и 7 из таблицы — потоковые, «из файла»):

| Тест | Маршрут | Отказ | Наблюдается |
|---|---|---|---|
| `ExtractZipFile_ПорчаВторогоЧлена_ПервыйСнятОткатом_ПрежниеБайтыИНетВременныхФайлов` | 7 (`ExtractZipFileAsync`) | порча payload второго члена (Store, CRC) → `InvalidData` | отчёт `currentFile` = `["a.bin","b.bin"]` ⇒ отказ ПОСЛЕ публикации первого; `a.bin` снят откатом; `b.bin` нет; sentinel цел; `*.tmp`/`*.bak` отсутствуют |
| `ExtractZipFile_КонфликтИмени_ПрежнийФайлНеИзменён_ВременныхФайловНет` | 7 | существующий `a.txt` при `overwrite:false` → `InvalidData` | прежние байты `a.txt` не изменены и не уехали в `.bak`; `b.txt` не создан; артефактов нет (исполняемое подтверждение п.2.5) |
| `ExtractArchiveFile_СлишкомДлинноеИмяЭлемента_PathTooLong_ПрежниеБайтыИНетВременныхФайлов` | 6 (`ExtractArchiveFileAsync`) | элемент с именем 300 символов → `PathTooLong` (pre-flight, B5b) | код виден через сервис (раньше был покрыт только на уровне ядра in-memory); в dest остался только sentinel; артефактов нет |

Проверка «нет временных файлов» — рекурсивный обход dest по суффиксам `.tmp`/`.bak`
(формат имён стадии и backup: `StagedExtractionJournal.cs:29`).

## 4. Верификация

```text
dotnet build tests/Lzma.Ui.Tests -c Release        → 0 ошибок, 67 предупреждений (= baseline; из нового файла — 0)
dotnet test  tests/Lzma.Ui.Tests -c Release          → 239 passed / 0 failed / 0 skipped (было 236 после todo #44, +3)
git diff --numstat (production)                      → пусто: production-код не менялся
Core                                                 → не запускался: дифф ядра отсутствует
```

Тесты — characterizeции уже реализованного поведения (B3/B4/B5a/B7/B5b), а не RED-доказательство:
механизм отката и pre-flight существовали до шага. Не-вакуумность первого теста обеспечена
наблюдением порядка отчётов `currentFile` (публикация первого члена до отказа второго).

## 5. Границы и честные ограничения

- Тесты выполнены локально на Windows (хост разработки, `LongPathsEnabled=1`); поведение на
  ubuntu/macos подтверждается только CI (прогоны на трёх ОС) и остаётся долгом capability-probe
  (todo #39).
- Сценарий «частичное извлечение + отказ второго ВЫБРАННОГО члена» для 7z (долг из B7) этими
  тестами НЕ закрыт: в 7z solid-folder декодируется целиком, а индуцировать отказ именно второго
  выбранного члена без seam (SEAM-2) нельзя. Закрыт ZIP-аналог (порча второго члена) на уровне
  сервиса; 7z-вариант остаётся в долге вместе с SEAM-2.
- Таблица call graph — снимок строк на `1c09fe1`; при дальнейших правках сервиса строки поедут.
- Пункт 3 приёмки B8 («все UI-вызовы по-прежнему `overwrite:false`, поведение UI не изменилось»)
  подтверждён grep'ом (п.2.5) и тестом конфликта; отдельного source-scan-теста не добавлял —
  прецедента таких тестов в репозитории нет.

## 6. Приёмка B8 (сверка с планом)

- [x] таблица call graph без пробелов (раздел 1) + доказательства отсутствия обходных маршрутов (раздел 2);
- [x] интеграционный тест через `LzmaArchiveService`: отказ при извлечении из файла → прежние байты
      сохранены, временных файлов нет (раздел 3, 3 теста);
- [x] `Lzma.Ui.Tests` полностью зелёный (239 = 220+ базовых и ранее добавленных, без падений);
- [ ] commit → push → CI → doc-tail (группируется с todo #44 по правилу экономии 5) — ждут команды.
