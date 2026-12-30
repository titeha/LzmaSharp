# SPEC-PACK ALLOC-P3B — переиспользование декодера LZMA2 между folder'ами (потоковый маршрут)

> Выдан тимлидом локальному исполнителю (модель назначает владелец). Файл **самодостаточен**.
> Канонический план — `.agent/plans/7z-extract-alloc-churn.md`, шаг **P3B** (перепроектирование P3).
> Предыдущее: `ALLOC_P3_SPEC_PACK.md` исполнен и **НЕ ПРИНЯТ** (вердикт тимлида в плане, коммит `57be949`).
> Решение владельца 2026-12-30 — **вариант B**: перепроектировать против правильного пути.
> Исполнитель **НЕ коммитит, НЕ пушит, НЕ мержит**. Отчёт — `.agent/reports/EXTRACT_ALLOC_P3B_REPORT.md`.
> **Обязательное отдельное ревью другой моделью/сессией.**
>
> **ALLOWLIST ПОДТВЕРЖДЁН владельцем 2026-12-30: ровно 4 production-файла** (§4, §7).
> Расхождение с первоначальной оценкой тимлида (было названо 3) зафиксировано и закрыто подтверждением.
> Пятый production-файл или изменение публичной сигнатуры по-прежнему ⇒ `BLOCKED`.

## 1. Роль и рамки

- Роль: исполнитель структурной правки в **потоковом маршруте извлечения** + регресс-тесты.
- Ветка: работать в уже существующей `perf/7z-extract-alloc-churn` (от `main`). В `main` не мержить.
- **Правка P3 сохраняется** (она уже в рабочем дереве, +15/−1 в `Lzma2IncrementalDecoder.cs`):
  она **необходима** для P3B — без неё переиспользование декодера между folder'ами всё равно
  выделяло бы новый словарь на каждом первом чанке `0xE0`. Не откатывать.
- Публичный API **не меняется**: новые возможности — только `internal` перегрузки/члены;
  существующие public-сигнатуры сохраняются и делегируют.
- Security-меры не ослабляются: RES-003 (предел словаря), SEC-012 (пределы вывода), бюджет операции,
  проверки путей — остаются на своих местах и срабатывают **до** переиспользования.
- Запрещено: рефакторинг «заодно», правки существующих зелёных тестов, коммиты, push, merge,
  `git reset/clean/checkout/stash`, установка пакетов.

## 2. Состояние репозитория (проверено тимлидом 2026-12-30)

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     perf/7z-extract-alloc-churn (HEAD 57be949)
Worktree:  M src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs   (правка P3, сохранить)
           ?? tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs  (6 тестов P3, сохранить)
Тесты:     2009 пройдено / 0 падений / 5 пропущено (проверено тимлидом)
Замер:     alloc 516.6 МиБ, Gen2 = 63 — БЕЗ изменений после P3 (проверено тимлидом)
Фикстура:  bench/results/e2e-diag/fixture/ (128 файлов × 512 КиБ, словарь 4 МиБ,
           fixture.7z = 12 827 095 байт) — переиспользовать, не пересоздавать
```

## 3. Проверенная цепочка (именно она, а не та, что в отчёте P3)

```text
SevenZipArchiveDecoder.ExtractToDirectoryFromStream
  → ExtractHeaderToDirectory(..., лямбда на folder, ...)      // цикл по folder'ам скрыт за делегатом
      лямбда (SevenZipArchiveDecoder.cs:1557–1563):
        SevenZipFolderDecoder.DecodeFolderStreamToStream(streamsInfo, archive, packedBaseOffset,
            folder, options, routing, out w, folderProgress, tok)
  → SevenZipFolderDecoder.DecodeFolderStreamToStream (:181)
      быстрый путь: TryGetSingleLzma2CoderLocation (:200)  // folder = ровно один LZMA2-coder
      проверка RES-003: properties.DictionarySize > ResolveMaxCodecBufferBytes(options) → NotSupported
  → Lzma2Decoder.DecodeStreamToStream (:225)
      :242  var decoder = new Lzma2IncrementalDecoder(progress, dictionarySize);   ← ИСТОЧНИК 512 МиБ
      приватная перегрузка с готовым декодером уже есть (:368)
```

`TryDecodeLzma2Coder` / `DecodeToArrayBounded` (:1040, :1715) — **ин-мемори маршрут для прочих форм**,
для нашей фикстуры не используется. Править его бесполезно.

**Ключевое ограничение:** `Lzma2IncrementalDecoder.Reset()` (:93) делает **`_lzma = null`**,
то есть выбрасывает декодер вместе со словарём. Для переиспользования между folder'ами нужен
сброс, **сохраняющий `_lzma`**.

## 4. Дизайн (4 production-файла) и обязательные инварианты

**Файл 1 — `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs`** (уже изменён P3):
- добавить `internal void ResetForNewFolder(IProgress<LzmaProgress>? progress)`: сбрасывает всё,
  что сбрасывает `Reset()` (headerFilled/headerExpected, copyRemaining, lzmaPack/UnpackRemaining,
  lastLzmaProps/hasLastLzmaProps, state, isTerminal/terminalResult, totalRead/totalWritten,
  lastProgress), **но сохраняет `_lzma` и `_dictionarySize`**, и обновляет `_progress`.
- добавить `internal int DictionarySize => _dictionarySize;` (для проверки совпадения размера).
- Почему нужен progress-параметр: `_progress` захватывается в конструкторе, а у каждого folder'а
  свой `folderProgress`. Без обновления прогресс ушёл бы в объект первого folder'а — **изменение
  поведения**. Это обязательная часть дизайна, не опция.

**Файл 2 — `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs`**:
- внутренняя перегрузка `DecodeStreamToStream`, принимающая готовый `Lzma2IncrementalDecoder?`;
  если передан и его `DictionarySize` совпадает с разобранным из properties — вызвать
  `ResetForNewFolder(progress)` и использовать; иначе создать новый (как сейчас).
- публичная сигнатура (:225) не меняется, делегирует с `null`.
- существующая приватная перегрузка (:368) — переиспользовать, не дублировать логику чтения чанков.

**Файл 3 — `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs`**:
- `internal` перегрузка `DecodeFolderStreamToStream` с дополнительным параметром-держателем
  (например `Lzma2DecoderHolder?` — простой внутренний класс/record с декодером; либо сам
  `Lzma2IncrementalDecoder?` + правило замены при несовпадении размера).
- публичная (:181) делегирует с `null`; **проверка RES-003 остаётся до переиспользования**.
- переиспользовать **только при совпадении `properties.DictionarySize`** с размером держателя;
  при несовпадении — создать новый декодер (и заменить держатель, чтобы следующие folder'ы
  с тем же новым размером тоже переиспользовались).

**Файл 4 — `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`**:
- в `ExtractToDirectoryFromStream` создать держатель **один раз** до лямбды (:1557) и захватить
  его в замыкание; передавать в новую internal-перегрузку.
- `ExtractHeaderToDirectory` и ин-мемори маршрут `ExtractToDirectory` **не менять** (вне scope).

**Инварианты, которые исполнитель обязан проверить и подтвердить в отчёте:**
1. Первый чанк каждого folder'а — `0xE0` (reset dict + state + props) → попадает в ветку P3
   `SetProperties + Reset(clearDictionary: true)` → буфер словаря переиспользуется, **обнуление
   сохраняется**. `clearDictionary: false` не использовать.
2. `ResetForNewFolder` не оставляет состояния прошлого folder'а: терминальный latch, pending-match,
   счётчики, заголовочный буфер, props-кэш.
3. Прогресс и отмена: `folderProgress` обновляется на каждый folder; `token` проверяется в цикле
   чтения чанков (как сейчас), поведение отмены не меняется.
4. RES-003 / SEC-012 / бюджет / проверки путей срабатывают до и независимо от переиспользования.
5. Разные размеры словаря между folder'ами корректно обрабатываются (новый декодер, без протечки).
6. Потоки с несколькими `0xE0` внутри одного folder'а по-прежнему работают (ветка P3).

## 5. Обязательные тесты

Сохранить 6 тестов P3. Добавить (в тот же файл или один новый — **один тестовый файл суммарно
сверх существующих**):

1. **Протечка словаря между folder'ами — с МАТЧАМИ.** Использовать `LzmaTestSimpleMatchEncoder`
   (есть в `tests/Lzma.Core.Tests/Helpers/`), а не только литералы: второй folder должен ссылаться
   матчами на данные, и при протечке/неполном сбросе вывод обязан отличаться. Литерал-only тест
   протечку не обнаруживает — это доказанный недостаток тестов P3.
2. **Разные размеры словаря между folder'ами** — переиспользование не применяется, вывод верный.
3. **Смена props между folder'ами** (Pb и Lc/Lp) на потоковом маршруте.
4. **Прогресс**: каждый folder репортит в свой `IProgress`, а не в первый.
5. **End-to-end на фикстуре**: извлечение 128-folder архива даёт побайтово идентичный результат
   (SHA-256 всех файлов) — через `extract-e2e`.

Существующие тесты не менять; тесты пределов RES-003/SEC-012 обязаны остаться зелёными без правок.

## 6. Проверка (выполнить и приложить вывод)

```text
dotnet build src/Lzma.Core -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
dotnet build bench/Lzma.Core.Benchmarks -c Release
dotnet run -c Release --project bench/Lzma.Core.Benchmarks --no-build -- extract-e2e bench/results/e2e-diag p3b 3 64 128
git status --short
git diff --stat
git diff --check
```

Приёмка (критерии плана P4/P5):
- сборка 0 ошибок; новых предупреждений в изменённых файлах нет;
- полный набор зелёный (числа приложить);
- **total allocated 7z ≤ 20 МиБ** на фикстуре (ожидаемо ~9 МиБ; жёсткий минимум ≥ 10× снижения);
- все повторы `Ok`, **0 расхождений SHA-256**;
- пик WorkingSet не вырос относительно ~48 МиБ;
- время min/median не хуже шума (замеры только на свободной машине; финальный back-to-back
  до/после делает тимлид в P4);
- `git diff --name-only` — только 4 production-файла + тестовые файлы из allowlist;
- публичные сигнатуры не изменились (проверить `git diff` по public-членам).

## 7. Allowlist

```text
PRODUCTION (ровно 4, ПОДТВЕРЖДЕНО владельцем 2026-12-30):
  src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs
  src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs
  src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
ТЕСТЫ:
  tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs  (существующий новый P3, дополнить)
  допускается ОДИН дополнительный новый тестовый файл, если матчевый тест не помещается в существующий
ОТЧЁТ:
  .agent/reports/EXTRACT_ALLOC_P3B_REPORT.md
GITIGNORED:
  bench/results/**
ЗАПРЕЩЕНО: всё остальное; публичный API; существующие тесты; Program.cs; ExtractE2EReport.cs;
  csproj/sln/docs; коммиты, push, merge
```

## 8. Формат отчёта

1. Состояние репозитория, ветка, HEAD, `git status` до/после.
2. Allowlist на 4 production-файла подтверждён владельцем 2026-12-30 — зафиксировать это в отчёте.
3. Подтверждение инвариантов §4 по пунктам (пути + строки).
4. Фактический дифф по каждому файлу и почему он минимальный.
5. Тесты: что добавлено, RED→GREEN для матечевого теста (вывод до/после), числа полного набора.
6. Замер: alloc/peak/время по сериям, `Ok`, расхождения хешей.
7. Самопроверка: public API не изменён, пределы не ослаблены, обнуление сохранено, прогресс корректен.
8. Что НЕ проверялось; риски для ревьюера в первую очередь.

## 9. Стоп / эскалация

- Нужен **пятый** production-файл или изменение публичной сигнатуры ⇒ `BLOCKED`
  (allowlist на 4 файла подтверждён владельцем 2026-12-30, расширять молча нельзя).
- Инварианты §4 не подтверждаются (например, нельзя сохранить `_lzma` без побочных эффектов) ⇒
  `BLOCKED` с фактами.
- Тесты красные не по своей правке ⇒ `BLOCKED`, чужие тесты не «чинить».
- Машина нагружена ⇒ замеры не проводить (код и тесты можно делать).

## 10. Что дальше

P4 — чередующийся back-to-back замер до/после на свободной машине (тимлид). P5 — merge в `main`
только при всех критериях плана и явной команде владельца, после отдельного ревью.
