# Отчёт исполнителя — C5b (RES-003, остаток): предел словаря LZMA2 во всех четырёх маршрутах

```text
1. STATUS: DONE
2. TASK: Ограничить размер словаря LZMA2 политикой `MaxCodecBufferBytes` (1 ГиБ) до входа в
   кодек во всех четырёх маршрутах декодирования folder'а 7z. Шаг завершает RES-003 (memSize
   PPMd и словарь LZMA1 уже ограничены в C5a / da4c002).
3. WORK: см. § «Порядок работы» ниже.
4. VERIFICATION: см. § «Проверка».
5. SELF REVIEW: см. § «Самопроверка».
6. NEXT ACTION: документирование следствия (легитимные архивы со словарём > 1 ГиБ теперь
   отклоняются `NotSupported` — публичные опции подъёма предела, шаг C10).
```

Работал в ветке `fix/sec004-codec-limits`, HEAD `da4c002`. Не коммитил, не пушил.

## 1. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs   (+24 / −0)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs   (+158 / −0)
```

`SevenZipMemoryPolicy.cs` не трогал (константа `MaxCodecBufferBytes = 1L << 30` уже существовала,
менять нельзя). Кодеки (`Lzma2Decoder`, `Lzma2IncrementalDecoder`, `Lzma1/LzmaDecoder`,
`LzmaDictionary`) и их тесты не изменены — подтверждено `git status` по `src/Lzma.Core/Lzma2` и
`src/Lzma.Core/Lzma1` (пусто). Публичный API и сигнатуры не менялись.

## 2. Дефект и логика правки

Размер словаря LZMA2 задаётся одним байтом свойств и вычисляется в
`SevenZipLzma2Coder.TryDecodeDictionarySize`: `p=37 → 1610612736` (1,5 ГиБ), `p=38 → 2 ГиБ`,
`p=39 → 3 ГиБ`. Это выше предела политики (1 ГиБ), но ниже `int.MaxValue` (2147483647), поэтому
существующие guard'ы «`> int.MaxValue → NotSupported`» эти значения **не** отлавливали. Словарь
выделяется целиком внутри кодека (`Lzma2IncrementalDecoder` лениво создаёт
`Lzma1.LzmaDecoder(…, _dictionarySize)` → `LzmaDictionary._buffer = new byte[size]`).

Правка — в точке декодирования архива, до входа в кодек (как в C5a): добавлена проверка
`dictionarySize / streamDictSize / properties.DictionarySize > MaxCodecBufferBytes →
NotSupported`. Код отказа — `NotSupported` (согласовано с C4 и C5a): свойства формата корректны,
превышена политика среды выполнения.

Четыре точки вставки (все — **до** вызова кодека):

| № | Маршрут | Место | Отступ | Источник размера |
|---|---------|-------|--------|------------------|
| §4.1 | `DecodeFolderToStream`, быстрый путь (один LZMA2) | внутри `if (TryGetSingleLzma2Coder)`, до `DecodeToStream` | 6 пр. | `TryDecodeDictionarySize(lzma2PropertiesByte)` |
| §4.2 | `DecodeFolderStreamToStream`, потоково из архива | после `Lzma2Properties.TryParse`, до `archive.Position` | 6 пр. | `properties.DictionarySize` |
| §4.3 | `DecodeFolderToArray`, in-memory конвейер | после guard `> int.MaxValue`, до `DecodeToArray` | 4 пр. | `dictionarySize` |
| §4.4 | `TryDecodeBcj2InputStreamsToArrays`, продюсер LZMA2 | после guard `> int.MaxValue`, до `DecodeToArray` | 8 пр. | `dictionarySize` |

Guard'ы «`> int.MaxValue → NotSupported`» (`:1008`, `:1655`) и проверка распознанности свойств
(`TryDecodeDictionarySize вернул false → InvalidData`) сохранены во всех точках.

## 3. Порядок работы (факты)

1. Прочитал `SevenZipFolderDecoder.cs` (§4.1–§4.4), `SevenZipLzma2Coder.cs:25–46`,
   `Lzma2Properties.cs:55–70`, `Lzma2IncrementalDecoder.cs:120–235`, `LzmaDictionary.cs`.
   Все номера строк сверены grep'ом с HEAD `da4c002`.
2. Подтвердил ключевой механический факт: конструктор `Lzma2IncrementalDecoder` **не** выделяет
   словарь (только сохраняет размер); аллокация `new byte[size]` происходит лениво — при первом
   чанке LZMA/Copy (`Lzma2IncrementalDecoder.cs:177/:222`), и только после парсинга заголовка чанка.
   Поэтому для RED-тестов подобран мусор, отваливающийся на парсинге заголовка LZMA2 **без**
   аллокации: первый байт `0x03` лежит в диапазоне `0x03..0x7F` («в LZMA2 не используется» →
   `Lzma2ChunkHeader.TryRead → InvalidData`). Это доказывает RED сменой кода отказа, а не
   наблюдением аллокации (требование раздела 5).
3. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок. Группа
   `SevenZipFolderDecoder\|Lzma2` → **462 passed / 0 skipped**.
4. Написал 6 новых тестов (1 unit + 4 RED + 1 граничный). Снял фактические коды **до** правки.
5. Внёс 4 правки (§4.1–§4.4).
6. Прогнал 6 новых тестов **после** правки — все зелёные.
7. Точечная регрессия, интероп/fixture, полный прогон, UI, `-t:Rebuild` — § «Проверка».

## 4. Проверка

| Проверка | Команда | Результат |
|----------|---------|-----------|
| Сборка тестов (до правки) | `dotnet build tests/Lzma.Core.Tests -c Release` | 0 ошибок |
| 6 новых тестов **до** правки | `--filter FullyQualifiedName~C5B` | 2 passed / 4 failed (RED: `InvalidData`) |
| 6 новых тестов **после** правки | `--filter FullyQualifiedName~C5B` | **6 passed / 0 skipped** |
| Точечная регрессия | `...~SevenZipFolderDecoder\|~Lzma2\|~SevenZipArchiveDecoder\|~Bcj2` | **691 passed** |
| Интероп + fixture | `...~Real7z\|~Interop` | **153 / 0 / 0** |
| Полный прогон | `dotnet test tests/Lzma.Core.Tests -c Release --no-build` | **1837 / 5 / 1842** |
| UI-тесты | `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` | **239 / 0 / 0** |
| Полная пересборка | `dotnet build -c Release -t:Rebuild` | **0 ошибок / 67 предупреждений** |

Число полного прогона (1837 / 5 / 1842) точно соответствует ожидаемому: 1831 → 1837 (+6 новых
тестов), 5 skipped без изменений, всего 1836 → 1842.

### Фактические коды результата для четырёх RED-тестов

| # | Точка | До правки | После правки | Дiskриминирует |
|---|-------|-----------|--------------|----------------|
| 1 | §4.3 in-memory конвейер | `InvalidData` | `NotSupported` | да |
| 2 | §4.1 быстрый потоковый | `InvalidData` | `NotSupported` | да |
| 3 | §4.2 потоковый из архива | `InvalidData` | `NotSupported` | да |
| 4 | §4.4 продюсер BCJ2 (LZMA2) | `InvalidData` | `NotSupported` | да |

Все четыре дискриминируют (смена кода с `InvalidData` на `NotSupported`); ни один не давал
`NotSupported` до правки, поэтому `BLOCKED` по разделу 5 не применяется. Большая аллокация
(1,5 ГиБ) **не** наблюдалась ни в одном из тестов — мусор с первого байта `0x03` отваливается на
парсинге заголовка LZMA2 до ленивого выделения словаря (подтверждено чтением кода в п. 2).

### Unit-тест таблицы размеров (§5.1, фактические значения)

- `36 → 1073741824` (ровно 1 ГиБ — наибольшее допустимое);
- `37 → 1610612736` (1,5 ГиБ — первое отклоняемое политикой);
- `40 → 0xFFFFFFFF`;
- `41 → false`.

### Граничный тест (§5.3)

Байт свойств `36` (ровно 1 ГиБ) через in-memory маршрут: предел строгий `>`, на границе не
срабатывает. Фактический код — `InvalidData` (мусор на заголовке), что `≠ NotSupported` → тест
зелёный. Легитимные архивы со словарём 1 ГиБ не отклоняются.

## 5. Самопроверка

- Production-дифф: ровно 4 проверки + 4 комментария, **0 удалённых строк** (`git diff --numstat`
  `24 0`). Каждая проверка стоит до вызова кодека.
- Удалённых строк в обоих файлах allowlist нет (`158 0` в тестах).
- Кодеки и их тесты не изменены (`git status` по `Lzma2`/`Lzma1` пуст).
- Изменён ровно один production-файл и один тестовый — оба из allowlist.
- Новых `public`/`internal` членов нет: проверки используют уже существующие `public static`
  `SevenZipLzma2Coder.TryDecodeDictionarySize`, `internal static` `SevenZipMemoryPolicy` и
  `Lzma2Properties.DictionarySize`; хелперы в тесте — `private`.
- Существующие тесты и хелперы не менял (дифф только добавление в конец файла).
- Запрещённые формулировки («полотно безопасно», «DoS исключён», «любой размер» и т.п.) не
  используются.

## 6. Известное последствие (будет в.documentation отдельным шагом, C10)

Предел теперь действует и на **настоящие потоковые маршруты** LZMA2. Легитимный архив со
словарем больше 1 ГиБ (байт свойств 37–39) будет отклонён результатом `NotSupported`. Это
сознательное следствие утверждённой политики (предел буфера кодека = 1 ГиБ), а не дефект.
Легитимные архивы со словарём до 1 ГиБ (включая ровно 1 ГиБ, п. 37→…) не отклоняются. Для
подъёма предела нужны публичные опции — шаг C10.

## 7. Следующее действие

Документирование описанного последствия (ограничение потоковых маршрутов LZMA2 1 ГиБ) — отделённым
документационным шагом. Без коммита/пуша, пока владелец не даст отдельной задачи.
