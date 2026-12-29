# Отчёт: диагностика аллокаций при потоковом извлечении 7z

**Задача:** `7z-extract-alloc-churn` (шаг P1 — P1: DIAGNOSIS, read-only).
**Исполнитель:** executor. **Дата:** 2026-12-29.
**Результат:** причина подтверждена кодом и воспроизведением. Доминантный источник —
**пер-folder аллокация словаря LZMA2 по 4 МиБ** (`new byte[4 МиБ]`), не пулится и уходит в мусор
после каждого folder'а.

---

## 1. Резюме (для чтения)

| Величина | Значение | Откуда |
|---|---|---|
| Вход (сырьё) | 67 108 864 байт (64 МиБ на 128 файлов × 512 КБ) | фикстура |
| Размер 7z-архива | **12 827 095 байт** | воспроизведение (совпадает со спеком) |
| Аллокации за извлечение (7z) | **516,646 МиБ** | воспроизведение (`total_allocated_mib`) |
| Ожидаемо по спеку | 516,61 МиБ | `ALLOC_P1_SPEC_PACK.md` |
| Пиковая ОП (peak WS) | 232,855 МиБ | воспроизведение |

**Главная причина (подтверждена):** 128 folder'ов × 4 МиБ словарь LZMA2 = **512 МиБ**
(≈ 99,1 % суммарных аллокаций). Остальные ≈ 4,6 МиБ (< 1 %) — «прочее».

**Формула:** `Аллокации ≈ ЧислоFolder × DictionarySizeLZMA2 + Прочее = 128 × 4 МиБ + ≈4,6 МиБ`.

---

## 2. Методология

Инструменты (в порядке применения):
1. Статический анализ decoder/writer-пути в `src/Lzma.Core/` (Serena + `grep`/`read`).
2. Репродуцирование фикстуры существующим бенчмарком — без правок кода:
   ```
   dotnet run -c Release --project bench/Lzma.Core.Benchmarks \
     -- extract-e2e bench/results/e2e-diag lzma2 1 64 128
   ```
   Фикстура пишется в `<workDir>/fixture/fixture.7z`, замер — в `<workDir>/results-lzma2.csv`.
3. Проверка арифметики на полученных числах.

Повтор: 1 (по спеку «1 repeat»). Файлы кода не менялись (read-only). Рабочее дерево чистое
(`git status --short` пусто).

> **Расхождение с спеком (факт, не ошибка):** в `ALLOC_P1_SPEC_PACK.md` указан HEAD
> `bb7297a`; фактический HEAD репозитория — `6ec118b`. Содержимое путей декодирования, на которых
> основан анализ, проверено фактически, поэтому диагностика действительна на текущем коммите.
> Путь декодера folder'а в спеке указан как `src/Lzma.Core/SevenZip/Decoder/…`; фактический файл —
> `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` (папка `Decoding`, не `Decoder`).

---

## 3. Главная причина: per-folder словарь LZMA2 по 4 МиБ

### 3.1. Фикстура = 128 folder'ов по одному coder'у

- `bench/Lzma.Core.Benchmarks/ExtractE2EReport.cs:33`:
  `private const int Lzma2DictionarySize = 1 << 22;` (4 МиБ) — задаётся явно; дефолт writer'а
  `SevenZipCompressionOptions.DefaultLzma2DictionarySize = 1 << 16` (64 КБ) здесь **не** используется.
- Фикстура: 128 `SevenZipStreamingEntry`, каждый — непустой файл 512 КБ (строка 240, цикл по
  `fileCount`).
- Writer (`SevenZipArchiveWriter.Compressed.cs`, комментарий к методу):
  **«один folder = один непустой файл = один coder»**. Метод `BuildCompressedEntriesArchive`
  проходит по непустым файлам и для каждого создаёт один packed stream + один folder с одним
  LZMA2-coder'ом (`TryWriteCompressedFoldersUnpackInfo`, «one coder per folder»).
- **Итог: 128 файлов → 128 folder'ов, каждый — одиночный LZMA2-folder, словарь 4 МиБ.**

### 3.2. Размер словаря = 4 МиБ (канонически, из байта свойств)

`Lzma2Properties.ComputeDictionarySize`:
```
shift = dictionaryProp / 2 + 11;
mul   = 2 | (dictionaryProp & 1);
return mul << shift;
```
Для `1 << 22` минимальный канонический `dictionaryProp = 20` (чётный): `2 << (10 + 11) = 2 << 21
= 2^22 = 4 МиБ`. Значение круглое — round-trip сохраняется (`TryGetDictionarySizeInt32` возвращает
`4194304`).

### 3.3. Словарь выделяется целиком один раз на folder и НЕ пулится

Потоковый маршрут извлечения:
`SevenZipArchiveDecoder.ExtractToDirectoryFromStream` → `SevenZipFolderDecoder.DecodeFolderToStream`
(быстрый путь `TryGetSingleLzma2Coder`) → `Lzma2Decoder.DecodeToStream`.

В `Lzma2Decoder.DecodeToStream` (файл `Lzma2/Decoder/Lzma2Decoder.cs`) на **каждый folder** создаётся
**один** `new Lzma2IncrementalDecoder(...)`. Внутри него словарь ленив и выделяется при первом
LZMA-чанке:

```
// src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs
private readonly int _dictionarySize;              // = 4 МиБ (1<<22)
...
_lzma ??= new Lzma1.LzmaDecoder(new Lzma1.LzmaProperties(3, 0, 2), _dictionarySize);   // коп.чанк, лениво
_lzma = new Lzma1.LzmaDecoder(props, _dictionarySize);                              // LZMA-чанк
```

`Lzma1.LzmaDecoder` → `new LzmaDictionary(dictionarySize)` → `new byte[size]`
(`src/Lzma.Core/Lzma1/LzmaDictionary.cs`). Это **обычная аллокация массива 4 МиБ**, не через
`ArrayPool`. `_lzma` занолится один раз на folder (`??=`), поэтому на один LZMA2-поток файла
выделяется **один** словарь 4 МиБ (повторные чанки его переиспользуют, пока не
`ResetDictionary`; для 512 КБ-файлов это один чанк).

После завершения folder'а `Lzma2IncrementalDecoder` + `LzmaDecoder` + `LzmaDictionary._buffer`
становятся недостижимы и уходят в мусор. **Следующий folder выделяет новый 4 МиБ.**

### 3.4. Подтверждение измерением (а не только кодом)

- Суммарные аллокации = **516,646 МиБ**; модели 128 × 4 = **512 МиБ** соответствует с остатком
  ≈ 4,6 МиБ.
- Если бы словарь выделялся дважды на folder, суммарное объём был бы ≈ 1024 МиБ. Фактических
  **516,6 МиБ** достаточно, чтобы отсечь «множество словарей на folder».
- `peak_working_set_mib = 232,855` «раз» ≈ 58 словарей против 516,6 МиБ суммарно. Пиковая ОП
  существенно меньше суммы аллокаций ровно потому, что словари **транзитны** и GC собирает их
  между folder'ами, а не держит в памяти. Это отдельное независимое подтверждение доминантной
  роли 4 МиБ-словаря как мусора.

---

## 4. Арифметика

| Компонент | Кол-во | На folder | Сумма | Доля |
|---|---|---|---|---|
| Словарь LZMA2 (`new byte[4 МиБ]`) | 128 (по одному на folder) | 4 МиБ | **512 МиБ** | ≈ 99,1 % |
| Прочее | — | — | ≈ 4,6 МиБ | ≈ 0,9 % |
| **Итого** | | | **≈ 516,6 МиБ** | 100 % |

Расхождение с измерением: `516,646 − 512 = 4,646 МиБ` («прочее», < 1 %). В пределах допустимой
неопределённости спека («сумма не обязательно сходится до байта»).

---

## 5. Проверенные и отброшенные альтернативы

**Альтернатива 1: 128 буферов вывода по 512 КБ (итого 64 МиБ), накапливаемых в памяти.**
Отброшена. В потоковом маршруте `DecodeFolderToStream`/`DecodeToStream` выход **не** накапливается
целиком: используется `ArrayPool<byte>.Shared.Rent(64 КБ)` (`_defaultOutputChunkSize`) — чанками по
64 КБ, запись в поток/диск сразу, буфер возвращается в `finally`. Ветка `DecodeFolderToArray`
(ин-мемори fallback) держит в памяти только текущий folder, а не весь архив. Суммарное удержание
вывода ≈ 64 КБ (пулится), а не 64 МиБ.

**Альтернатива 2: кэш/переиспользование словаря между folder'ами (словарь бы держался в ОП).**
Отброшена. Словарь **не** через `ArrayPool` — это `new byte[size]` внутри `LzmaDictionary`,
привязанного к локальному `LzmaDecoder` конкретного folder'а. Повторное использование возможно
внутри одного LZMA2-потока (пока `_lzma` жив), но **не** между folder'ами (каждый folder — новый
`Lzma2IncrementalDecoder`). Подтверждено кодом (`_lzma ??=`, новый декодер на folder) и измерением
(`peakWS ≈ 58 словарей «раз», а не все 128`).

**Альтернатива 3: `ArrayPool`-буферы (`chunkBuffer` 128 КБ + `outBuffer` 64 КБ) как источник churn.**
Отброшена. Оба буфера — `ArrayPool<byte>.Shared.Rent(...)` с `Return` в `finally`. Первый `Rent`
каждого размера аллоцирует, далее кэш пула возвращает тот же массив; folder'ы идут последовательно
в одном потоке, поэтому аллоцируются **один раз** (~192 КБ суммно), а не ×128. Это не «утечка»
размера и не 24 МиБ.

**Альтернатива 4: сжатие целиком в память (`DecodeToArray`) вместо потокового пути.**
Не применимо: для данной задачи используется именно потоковый маршрут (`DecodeToStream` /
`DecodeFolderToStream`), поэтому «весь архив в `byte[]`» здесь не аллоцируется. (Если бы использовался
`DecodeToArray`, 512 КБ × 128 = 64 МиБ вывода добавились бы дополнительно, но это другой маршрут.)

---

## 6. Прочие аллокации (≈4,6 МиБ, < 1 %)

Точный посчёт «прочего» вне задачи P1 (спек прямо разрешает «необязательная сходимость до байта»);
характеризую качественно. В сумме на 128 файлов это ≈ 36 КБ/файл и включает:
- буферы декодирования из `ArrayPool` (`chunkBuffer` 128 КБ, `outBuffer` 64 КБ) — аллокация по
  разу на размер, переиспользуются;
- структуры парсинга заголовка (`SevenZipArchiveReader`, `SevenZipStreamsInfo`/`UnpackInfo` и т. п.);
- накладные расходы маршрута извлечения на файл: `SubstreamRoutingWriter`, создание файловых
  потоков, строки имён, объекты `SevenZipDecodedFile`, вычисление CRC32.

Ни один из этих пунктов не масштабируется в МиБ на 128 файлов, поэтому они и есть «хвост» в
≈4,6 МиБ.

---

## 7. Ограничения диагностики

- Измерение дано для **1 повтора** (по спеку) и одного размера словаря (4 МиБ). При другом
  `DictionarySize` вклад словаря линейно меняется (например, 128 × 1 МиБ = 128 МиБ).
- «Прочее» не разложен до байта — намеренно, в рамках разрешённого спеком.
- Диагносирован конкретный маршрут (`ExtractToDirectoryFromStream`, поток в диск). Другие маршруты
  (`DecodeToArray`) имеют иную картину (накопление вывода), но они вне текущей задачи.
- Фикстура воспроизведена на текущем коммите `6ec118b` (не `bb7297a`, как в спеке); пути декодирования
  проверены фактически.

---

## 8. Выводы и направление для P2

**Вывод:** 516,6 МиБ аллокаций — это почти целиком **мусор из per-folder словарей LZMA2**
(512 МиБ, 128 × 4 МиБ), который GC вынужден выделять и собирать заново на каждом из 128 folder'ов.
Это не утечка и не удержание ОП: пиковая ОП (232,9 МиБ) значительно меньше суммы аллокаций,
поскольку словари транзитны.

**Направление для P2 (ALLOC-P2: mitigate):** переиспользование буфера словаря LZMA2 между
folder'ами (пул `LzmaDictionary`/`byte[]` 4 МиБ или перенос окна match finder'а), чтобы
`new byte[4 МиБ]` не аллоцировался 128 раз. Оценка эффекта: −≈512 МиБ аллокаций на фикстуре
(переход к ≈ «прочее»). Точный выигрыш верифицируется в P2 заново (см. `ALLOC_P2_SPEC_PACK.md`).

**Не является задачей P1:** изменение публичного API, разделение архитектуры, мобильные головы —
всё это вне allowlist шага P1.

---

## 9. Источники (файлы, проверенные фактически)

- `bench/Lzma.Core.Benchmarks/ExtractE2EReport.cs` — фикстура (128 файлов, словарь `1 << 22`),
  замер аллокаций.
- `bench/results/e2e-diag/results-lzma2.csv` — воспроизведение: `total_allocated_mib = 516.646`,
  `peak_working_set_mib = 232.855`, размер 7z = 12 827 095 байт.
- `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs` — `_dictionarySize`, `_lzma ??=`,
  `_lzma = new Lzma1.LzmaDecoder(...)` (аллокация словаря на folder).
- `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs` — `DecodeToStream`/`DecodeStreamToStream`:
  один `Lzma2IncrementalDecoder` на folder; `ArrayPool`-буферы вывода (пулятся).
- `src/Lzma.Core/Lzma1/LzmaDecoder.cs` / `src/Lzma.Core/Lzma1/LzmaDictionary.cs` —
  `new LzmaDictionary(size)` → `new byte[size]` (реальная аллокация 4 МиБ).
- `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` — потоковый маршрут
  `DecodeFolderToStream`/`DecodeFolderStreamToStream`, быстрый путь для одиночного LZMA2-folder.
- `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` — маршрут `ExtractToDirectory…`.
- `src/Lzma.Core/SevenZip/Writing/SevenZipArchiveWriter.Compressed.cs` — «один folder = один
  файл = один coder» (128 файлов → 128 folder'ов).
- `src/Lzma.Core/SevenZip/Writing/SevenZipArchiveWriter.Lzma2.cs` — энкодер, размер словаря.
- `src/Lzma.Core/Lzma2/Lzma2Properties.cs` — `ComputeDictionarySize` (prop 20 → 4 МиБ).
- `src/Lzma.Core/SevenZip/Writing/SevenZipCompressionOptions.cs` — `DefaultLzma2DictionarySize = 1 << 16`
  (не используется в фикстуре).
- `.agent/tasks/ALLOC_P1_SPEC_PACK.md`, `.agent/plans/7z-extract-alloc-churn.md`,
  `.agent/reports/BENCH_E2E_GUARD_COST_20261229.md`, `bench/BASELINE.md`.
