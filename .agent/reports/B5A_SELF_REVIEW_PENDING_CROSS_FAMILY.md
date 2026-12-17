# B5a — самопроверка архитектора и ОЖИДАЮЩЕЕ кросс-семейное ревью

> **СТАТУС РЕВЬЮ: НЕ ВЫПОЛНЕНО (заблокировано).** Кросс-семейное ревью этого диффа не проведено:
> бюджет субагентов сессии исчерпан (24/24), запрос расширения отклонён платформой
> («4 requested but only 0 of the original configured limit remains grantable»), владелец
> отсутствует и не может подтвердить выдачу нового бюджета.
> **Push задержан**: локальный HEAD `68bbfaf` впереди `origin/fix/sec002-multivolume-transaction`
> (`b675c7e`) на 2 коммита (`9340902` RED-тесты + `68bbfaf` фикс).
> Этот документ — самопроверка тимлида (`qwen3.8-max`, та же семья моделей, что и исполнитель
> `qwen3.7-plus`), поэтому он **НЕ является** кросс-семейным ревью и не заменяет его.
> Пакет для ревью готов: `.agent/reports/B5A_REVIEW_PACKET.md` (285 строк).

## 1. Что проверено тимлидом самостоятельно (факты, не заявления)

### 1.1 Прогоны и сборка

```text
dotnet build LzmaSharp.sln -c Release --no-incremental
  → Сборка успешно завершена; Ошибок: 0; Предупреждений: 67 (baseline сохранён)
dotnet test tests/Lzma.Core.Tests -c Release --no-build
  → 1740 passed / 0 failed / 0 skipped   (до шага: 1738 passed + 2 failed — RED-тесты B5)
dotnet test tests/Lzma.Ui.Tests -c Release --no-build
  → 226 passed / 0 failed / 0 skipped
точечно FullyQualifiedName~SevenZipExtractTransactional → 2 passed (RED-тесты TX-EX-04 зеленеют)
точечно FullyQualifiedName~SevenZip                     → 1222 passed / 0 failed
```

### 1.2 Объём и гигиена диффа

```text
git diff --name-only  → только src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
git diff --numstat    → 61 / 44 (после доводки тимлида; у исполнителя было 51 / 34)
git diff --check      → пусто
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" → пусто (публичный API не изменён)
git status --short    → один изменённый production-файл (до коммита); после коммита clean
```

### 1.3 Структура публикации (требование R1) — подтверждена чтением кода

Фактический порядок в ядре `ExtractHeaderToDirectory` (строки 1186–1225 после правок):

```text
проверка routing:  if (!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch)
                     return InvalidData;
progress/processed += written
}                      ← конец try
finally { foreach (FileStream fs in openStreams) fs.Dispose(); }
публикация folder-а:  foreach ((stagedPath, finalPath) in folderStaged)
                        { journal.Publish(stagedPath, finalPath);
                          journal.RemoveUnpublishedStaged(stagedPath); }
}                      ← конец цикла по folder-ам
публикация пустых:    foreach ((stagedEmpty, finalEmpty) in emptyStaged) { Publish; Remove… }
journal.Commit(); committed = true;
try { journal.CleanupAfterCommit(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
}                      ← конец внутреннего try
finally { if (!committed) journal.Rollback(); }
```

Вывод тимлида: публикация выполняется строго после `Dispose` всех потоков folder-а и после проверок
раскладки/CRC; при `return` внутри `try` (отказ folder-а) код публикации не выполняется, а внешний
`finally` запускает `journal.Rollback()`.

### 1.4 Доводка тимлида: устранение асимметрии обёрток (9 мест)

Исполнитель обернул через `StagedExtractionJournal.ToFileSystemPath` только часть внешних вызовов
(root, `CreateDirsTracked`, поздние проверки `Directory.Exists(fullPath)` / `File.Exists(fullPath)`,
запись staged-файлов). Необёрнутыми остались:

```text
:914   if (File.Exists(root))                                  — ранняя проверка конфликта root
:1020  if (Directory.Exists(fullPath))                         — РАННЯЯ валидация конфликтов
:1024  if (File.Exists(fullPath) && !overwrite)                — РАННЯЯ охрана overwrite:false
:1262  Directory.SetCreationTimeUtc(fullPath, dt)              — метаданные
:1264  File.SetCreationTimeUtc(fullPath, dt)
:1291  Directory.SetLastAccessTimeUtc(fullPath, dt)
:1293  File.SetLastAccessTimeUtc(fullPath, dt)
:1323  Directory.SetLastWriteTimeUtc(fullPath, dt)
:1325  File.SetLastWriteTimeUtc(fullPath, dt)
:1344  File.SetAttributes(fullPath, attrs)
```

Почему это существенно: журнал внутри себя применяет `ToFileSystemPath`, поэтому при длине пути
≥ 259 на Windows без long-path opt-in необёрнутая проверка `File.Exists(fullPath)` возвращает
`false`, тогда как обёрнутый `RegisterTarget`/`Publish` файл видит. Следствия до доводки:
ранняя валидация конфликтов и ранняя охрана `overwrite: false` на длинных путях не срабатывали
(поздняя обёрнутая проверка их дублировала, поэтому потери данных не возникало, но свойство
«отказ до первой мутации» ослаблялось), а метаданные молча не применялись (их вызовы
best-effort и глотают `IOException`). Все 10 мест обёрнуты тимлидом; после доводки поиск
необёрнутых вызовов в диапазоне строк 811–1360 даёт только комментарий.

### 1.5 Что НЕ менялось (проверено диффом)

- `TryPrepareExistingFileForOverwrite` вызывается как прежде (снятие атрибутов до успеха — шаг B6);
- `HasFileOnPath` / `HasFileOnDirectoryPath` в `SevenZipArchiveDecoder.SafeExtraction.cs` не тронуты
  (общие с ZIP-маршрутом — шаг B5c);
- `SubstreamRoutingWriter.cs`, `StagedExtractionJournal.cs`, ZIP-маршрут, `src/Lzma.Ui/**`,
  enum'ы, публичные сигнатуры, тесты — без изменений;
- порядок сегментов `SubstreamRoutingWriter` сохранён (выбранные — файловые потоки, невыбранные —
  `Stream.Null` в том же порядке): правка касается только того, какой путь передаётся в `FileStream`;
- возвращаемые коды и граница ошибок (`IOException`/`UnauthorizedAccessException` → `InternalError`,
  `ArgumentException`/`NotSupportedException` → `InvalidData`) сохранены;
- `Commit()` остался до применения метаданных, поэтому семантика при битом FILETIME
  (`return InvalidData` после commit, без отката) не изменилась.

## 2. Что ОБЯЗАН проверить кросс-семейный ревьюер (не покрыто самопроверкой)

Самопроверка той же семьи моделей не заменяет независимого ревью. Минимальный список вопросов —
в `.agent/reports/B5A_REVIEW_PACKET.md` §5, ключевые:

1. Отказ **второго** folder-а после успешной публикации первого: действительно ли `Rollback`
   восстанавливает прежние байты опубликованных файлов (проверить по коду `StagedExtractionJournal.Rollback`,
   а не по заявлению); тестом этот сценарий в B5a НЕ покрыт (TX-EX-05 относится к B7).
2. Исключение внутри `Publish` (например, отказ второго переноса): корректно ли журнал возвращает
   прежний файл из `.bak` (ветка `Published == false` с `BackupPath != null`).
3. Расход места: для 7z стадии всех файлов folder-а и `.bak` заменяемых файлов существуют
   одновременно; pre-flight проверки места для 7z в этом шаге НЕТ (появится в B5b) — оценить,
   не является ли это регрессом относительно текущего поведения (раньше запись шла прямо в конечный
   файл, поэтому пик расхода места был ниже).
4. Остатки `.tmp`/`.bak` при аварии процесса — поведение не изменилось по классу, но количество
   временных объектов выросло; оценить документирование.
5. Взаимодействие с частичным извлечением и `folderHasSelected`: не публикуется ли что-либо для
   невыбранных путей; не нарушена ли раскладка при смешанном folder-е (часть подпотоков выбрана).
6. Поведение на Linux/macOS: локально не измерено (Windows-хост), в CI не проверялось
   (push задержан) — после пуша обязательны три job'а success и, при расхождениях, capability-probe.
7. `Stream.Null` для невыбранных подпотоков остаётся в сегментах: убедиться, что `folderStaged`
   не содержит записей для них и что `RemoveUnpublishedStaged` вызывается только для реально
   опубликованных.

## 3. Команды для повторной проверки (после ревью, перед push)

```bash
git log --oneline -3                      # ожидается: 68bbfaf, 9340902, b675c7e
git diff b675c7e..HEAD --name-only        # только SevenZipArchiveDecoder.cs + новый тестовый файл
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build   # 1740/0/0
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build       # 226/0/0
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SevenZipExtractTransactional"                      # 2 passed
git push origin fix/sec002-multivolume-transaction                               # только после ревью
```

## 4. Действия после успешного ревью

1. Push обоих коммитов (`9340902`, `68bbfaf`) → CI на трёх ОС (ubuntu/windows/macos).
2. Doc-tail B5 (по правилу `06_DOC_SYNC_RULE.md`): `docs/SDL.md` (пункт «Транзакционное извлечение
   и откат» — 7z-маршрут больше не является исключением; числа тестов 1966; новый HEAD и run id;
   ограничения: crash/power-loss, остатки при аварии, отсутствие pre-flight для 7z до B5b),
   `README.md` и `src/Lzma.Core/README.md` (снять оговорку «для 7z такое поведение пока не
   реализовано»), `docs/TESTS_PLAN.md` (числа), `docs/plans/CURRENT_WORK_STATE.md` (секция B5a
   + front matter).
3. Запись в канонический план (checkpoint + журнал) и закрытие todo.
4. Следующий шаг — B5b (pre-flight место/длина пути для 7z + аддитивные `InsufficientSpace`
   и `PathTooLong` в `SevenZipArchiveDecodeResult`), затем B5c (обёртка `HasFileOnPath`),
   B6 (атрибуты, TX-EX-06), B7 (много-членная семантика, TX-EX-05).
