# Дизайн-ревью: потоковое чтение `EncodedHeader` (сжатого заголовка 7z)

Ревьюер: `deepseek-flash` (независимое кросс-семейное ДИЗАЙН-ревью; реализации ещё нет).
Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `1b66d0d`.
Входной пакет: `.agent/reports/READHEADER_DESIGN_REVIEW_PACKET.md` (прочитан целиком); прочитаны `AGENTS.md`, `docs/SDL.md`, `docs/plans/...` в части ссылок пакета, production-код и тесты-прецеденты.
Файлы репозитория НЕ изменялись (проверено `git status --short` на входе и после всех измерений: пусто). Все scratch-probe лежат вне репозитория: `C:\Users\Артемий\AppData\Local\Temp\readheader_probe` (в MSYS/bash: `/tmp/readheader_probe`).

**ВЕРДИКТ: `SOUND_WITH_CHANGES`.**

Ключевые факты, меняющие оценку пакета:

1. Предложенная аддитивная 4-арная перегрузка `ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)` корректна: `CS0121` не возникает (измерено компиляцией и рантайм-биндом).
2. Главный подводный камень не в `CS0121`, а в том, что **нельзя копировать in-memory guard `packPos > int.MaxValue`** из `SevenZipEncodedHeaderDecoder.TryDecode:67`: потоковый маршрут обязан читать `packPos` как `long`-смещение, иначе архивы > 2 ГиБ со сжатым заголовком не откроются. Измерено: во **всех 19** реальных фикстурах со сжатым заголовком packed-регион заголовка лежит **в конце** packed-области (`packPos + packSize == nextHeaderPos - 32`); у больших архивов `packPos` будет > `int.MaxValue`.
3. Переиспользовать существующий `TryDecode` «как есть» нельзя: он принимает полный `packedStreams` и сам режет его по `PackPos`. Если прочитать в массив только `packSize` байт и передать их с исходным `packPos`, сработает проверка `packPos > packedStreams.Length`; если читать массив `packPos + packSize`, аллокация становится управляемой недоверенным `packPos`. Нужен небольшой аддитивный internal-рефакторинг декодера (второй production-файл), без изменения поведения in-memory `TryDecode`.
4. Фактические фикстуры: пакет говорит «77 реальных `*_mhc*.7z`», измерено **72** файла `*_mhc*.7z`, из них **только 14** действительно `EncodedHeader`; ещё 5 файлов `EncodedHeader` — `aes_lzma2_*_mhe_*` (всего 19 `EncodedHeader` из 80 `.7z` в `TestData`). Наибольший легитимный packed-регион заголовка: **145 байт** среди `*_mhc*.7z` и **192 байта** среди всех 19 (`aes_lzma2_multifile_pwd_mhe_on.7z`).

---

## 0. Что измерено, а что прочитано, но не измерено

### 0.1 Измерено (прогнано, воспроизводимо)

**M1. Состояние репозитория и окружение.**

```text
git status --short      -> (пусто)
git branch --show-current -> main
git log -1 --oneline    -> 1b66d0d Док: статус приведён к факту релиза 1.4.0, ...
dotnet --list-sdks      -> 10.0.112 [C:\Program Files\dotnet\sdk] (плюс 10.0.404/405, 11.0.x)
```

**M2. Фактические фикстуры и текущее поведение потокового маршрута.**

Скрипт:`/tmp/readheader_probe/measure.py` (парсит SignatureHeader/StartHeader и `StreamsInfo` `EncodedHeader` по спецификации 7z, байт `0x17` в начале next-header) и консольный probe `/tmp/readheader_probe/libprobe` (ссылается на уже собранный `artifacts\bin\Lzma.Core\release\Lzma.Core.dll`, репозиторий не собирался и не менялся; вызывает публичные `SevenZipArchiveReader.Read`, `SevenZipArchiveStreamReader.ReadHeader`, `SevenZipArchiveDecoder.ListEntriesFromStream`, `SevenZipArchiveDecoder.TryDetectStreamEncryption`).

Вывод `libprobe` (сводка; для каждого `EncodedHeader`-файла текущий потоковый маршрут даёт `NotSupported`):

```text
files=80 mhc=72 mhcEncoded=14 allEncoded=19
```

Для всех 19 файлов со сжатым заголовком (включая 14 `*_mhc*.7z`, `hello_copy_7zaes_mhe_on_mhc_off.7z` и 4 `aes_lzma2_*_mhe_*`):

```text
aes_lzma2_multifile_pwd_mhe_off.7z        reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
aes_lzma2_multifile_pwd_mhe_on.7z         reader=NotSupported streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
aes_lzma2_singlefile_pwd_mhe_on.7z        reader=NotSupported streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
aes_lzma2_solid_multifile_pwd_mhe_off.7z  reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
aes_lzma2_solid_multifile_pwd_mhe_on.7z   reader=NotSupported streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
bcj2_solid_a_empty_b_lzma_d1m_mhc.7z      reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
bcj2_solid_a_empty_b_lzma2_d1m_mhc.7z     reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
dir_emptyfile_emptydir_lzma2_mhc.7z       reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
dir_emptyfile_emptydir_meta_lzma2_mhc.7z  reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
hello_copy_7zaes_mhe_on_mhc_off.7z        reader=NotSupported streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_bzip2_mhc.7z              reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_deflate_mhc.7z            reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_deflate64_mhc.7z          reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_lzma_d1m_mhc.7z           reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_lzma2_d1m_mhc.7z          reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
solid_a_empty_b_ppmd_mhc.7z               reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
two_folders_a_b_lzma2_d1m_ms1f_mhc.7z     reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
two_folders_bcj2_and_copy_mhc.7z          reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
ultra_a70m_empty_lzma2_d64m_solid_mhc.7z  reader=Ok streamReadHeader=NotSupported list=NotSupported detect=NotSupported encrypted=False
```

Размеры packed-региона заголовка (`packPos`, `packSize` из `PackInfo` внешнего `EncodedHeader`; `packedLen` = `NextHeaderOffset` = `nextHeaderPos - 32`; `nhs` = `NextHeaderSize`) — вывод `measure.py`:

```text
file                                                       size packedLen  nhs  packPos packSize      sum ok
aes_lzma2_multifile_pwd_mhe_off.7z                          397       330   35      144      186      330 True
aes_lzma2_multifile_pwd_mhe_on.7z                           447       352   63      160      192      352 True
aes_lzma2_singlefile_pwd_mhe_on.7z                          288       208   48       64      144      208 True
aes_lzma2_solid_multifile_pwd_mhe_off.7z                    312       246   34       80      166      246 True
aes_lzma2_solid_multifile_pwd_mhe_on.7z                     366       272   62       96      176      272 True
bcj2_solid_a_empty_b_lzma2_d1m_mhc.7z                       313       247   34      107      140      247 True
bcj2_solid_a_empty_b_lzma_d1m_mhc.7z                        301       235   34      101      134      235 True
dir_emptyfile_emptydir_lzma2_mhc.7z                         446       380   34      259      121      380 True
dir_emptyfile_emptydir_meta_lzma2_mhc.7z                    471       404   35      259      145      404 True
hello_copy_7zaes_mhe_on_mhc_off.7z                        16610     16528   50    16384      144    16528 True
solid_a_empty_b_bzip2_mhc.7z                                235       170   33       56      114      170 True
solid_a_empty_b_deflate64_mhc.7z                            224       159   33       52      107      159 True
solid_a_empty_b_deflate_mhc.7z                              204       139   33       30      109      139 True
solid_a_empty_b_lzma2_d1m_mhc.7z                            673       607   34      496      111      607 True
solid_a_empty_b_lzma_d1m_mhc.7z                             671       605   34      489      116      605 True
solid_a_empty_b_ppmd_mhc.7z                                 192       127   33       13      114      127 True
two_folders_a_b_lzma2_d1m_ms1f_mhc.7z                       713       648   33      550       98      648 True
two_folders_bcj2_and_copy_mhc.7z                           6264      6197   35     6068      129     6197 True
ultra_a70m_empty_lzma2_d64m_solid_mhc.7z                  10928     10863   33    10763      100    10863 True
max packSize: 192 at ['aes_lzma2_multifile_pwd_mhe_on.7z']
max packPos+packSize: 16528
max nextHeaderSize: 63 at ['aes_lzma2_multifile_pwd_mhe_on.7z']
```

Дополнительно проверено скриптом по всем `*_mhc*.7z`: `mhc total 72 encoded 14 nonencoded 58` (список 14: `bcj2_solid_a_empty_b_lzma2_d1m_mhc.7z`, `bcj2_solid_a_empty_b_lzma_d1m_mhc.7z`, `dir_emptyfile_emptydir_lzma2_mhc.7z`, `dir_emptyfile_emptydir_meta_lzma2_mhc.7z`, `hello_copy_7zaes_mhe_on_mhc_off.7z`, `solid_a_empty_b_bzip2_mhc.7z`, `solid_a_empty_b_deflate64_mhc.7z`, `solid_a_empty_b_deflate_mhc.7z`, `solid_a_empty_b_lzma2_d1m_mhc.7z`, `solid_a_empty_b_lzma_d1m_mhc.7z`, `solid_a_empty_b_ppmd_mhc.7z`, `two_folders_a_b_lzma2_d1m_ms1f_mhc.7z`, `two_folders_bcj2_and_copy_mhc.7z`, `ultra_a70m_empty_lzma2_d64m_solid_mhc.7z`). **Суффикс `_mhc` в имени не гарантирует `EncodedHeader`**: 58 файлов с `_mhc` имеют обычный `Header`. Это расхождение с пакетом (77) и с M6-ревью (45 из 85) — вероятно, устаревшие/другие счётчики; тесты обязаны опираться на фактический `NextHeaderKind`, а не на имя файла.

**M3. CS0121 probe вне репозитория.**

Скратч `C:\Users\Артемий\AppData\Local\Temp\readheader_probe\cs0121\` (`lib` с двумя перегрузками `ReadHeader(Stream, out int, out long)` и `ReadHeader(Stream, Options, out int, out long)`, `app` с формами вызова; `net8.0`, `LangVersion` по умолчанию 12):

```text
cd /tmp/readheader_probe/cs0121/app && dotnet build -c Release -v minimal
...
Сборка успешно завершена.
    Предупреждений: 0
    Ошибок: 0
cd /tmp/readheader_probe/cs0121/app && dotnet run -c Release --no-build
ret=0,0,0,0,0,0,0,0 shared=1,1,2,64
```

Компилируются и биндятся: `R.ReadHeader(s, out int h1, out long b1)`, `(s, out _, out _)`, `(s, out var h3, out var b3)`, именованные `(archive: s, header: out _, packedBaseOffset: out _)`, `(s, new Options(), out _, out _)`, `(s, null!, out _, out _)`, `(s, options: new Options(), out _, out _)`, `(s, default!, out _, out _)`. Рантайм-бинд: старые 3-арные формы попали в старую перегрузку (`h1=1`, `h3=1`), 4-арные — в новую (`h5=2`, `b5=64`). Это ожидаемо: арность отличается (3 против 4), неоднозначности нет ни для `null`, ни для `default`. Прецедент m6 (`string?` vs `options` той же арности) к этому случаю не применим — форма `В1`/4-арная безопасна.

**M4. Прочее измеренное.**

- `git status --short` после измерений пуст; `artifacts/` уже существовал, сборка решения/тестов в репозитории в рамках ревью не запускалась.
- `packedLen` во всех 19 измеренных `EncodedHeader`-фикстурах равен `packPos + packSize` (см. таблицу) — packed-регион заголовка всегда в конце packed-области.
- В `TestData/Real` фактически 80 `.7z`, из них 19 `EncodedHeader` (14 `*_mhc*` + 5 `*_mhe*`/`hello_copy_7zaes_mhe_on_mhc_off`).

### 0.2 Прочитано, НЕ измерено (честно помечено)

- Поведение реализации после правки (её нет): ожидаемые результаты новых тестов не прогонялись.
- Полная сборка/прогон тестов в репозитории в рамках этого ревью не запускались; baseline из пакета (`rebuild 0 ошибок / 67 предупреждений; Core 1974/5/1979; UI 239/0/0`) принят как факт пакета и не переизмерялся.
- Точный размер распакованного заголовка для каждой фикстуры отдельно не измерялся (для оценки лимита он не нужен; политика RES-002 применяется в `DecodeFolderToArray` независимо).
- Исходы потокового `ExtractToDirectoryFromStream` для AES-архивов с `mhe_on` после правки (ожидание: при верном пароле — `Ok`, без пароля — `NotSupported`) — вывод по коду, не прогон.
- Поведение `TryDetectStreamEncryption` после правки на `aes_lzma2_multifile_pwd_mhe_off.7z` (ожидание: `Ok` + `encrypted=true`) — вывод по коду, не прогон.
- Не измерялась точная дельта `GC.GetAllocatedBytesForCurrentThread` для будущих тестов отказа до аллокации; оценка по прецедентам (`SevenZipPackInfoReaderNegative.Tests.cs:150-168` и др.) — порог 1 МиБ разумен, но требует подтверждения исполнителем.

---

## 1. Ответ 1 — форма публичной поверхности и `CS0121`

**Принятая форма:**

```csharp
public static SevenZipArchiveDecodeResult ReadHeader(
    Stream archive,
    SevenZipDecodeOptions options,
    out SevenZipHeader header,
    out long packedBaseOffset)
```

Плюс существующая 3-арная перегрузка остаётся с **точно** прежней сигнатурой в метаданных и делегирует:

```csharp
public static SevenZipArchiveDecodeResult ReadHeader(
    Stream archive,
    out SevenZipHeader header,
    out long packedBaseOffset)
  => ReadHeader(archive, SevenZipDecodeOptions.Default, out header, out packedBaseOffset);
```

Обязательно в 4-арной: `ArgumentNullException.ThrowIfNull(archive); ArgumentNullException.ThrowIfNull(options);` (именно в таком порядке, чтобы старая форма `ReadHeader(null, out _, out _)` по-прежнему бросала `ArgumentException` с `ParamName == "archive"`). Порядок `archive, options, out header, out packedBaseOffset` — как в предложении пакета и как в m6 `В1` («существующий метод + вставленный options перед out»); сохраняет конвенцию `TryDecode(..., options, out ...)`, `DecodeFolderToArray(..., options, output)`.

**Почему нет `CS0121`:** арность 4 против 3; перегрузка с 4 параметрами не может участвовать в разрешении вызова с 3 аргументами, и наоборот. `null`/`default` в позиции `options` возможны только в 4-арном вызове, где конкурентов нет. Измерено M3. Бинарная совместимость: метаданные существующего 3-арного метода не меняются (добавление перегрузки метаданные не трогает; для m6-прецедента I6 это уже было измерено отдельно; здесь тот же механизм — аддитивный метод).

**Нужны ли перегрузки `ListEntriesFromStream` и `TryDetectStreamEncryption`?**

- `ListEntriesFromStream(Stream, SevenZipDecodeOptions, out SevenZipListedEntry[])` — **да, добавить** (отдельным шагом): это основной API инспекции потокового архива; без него архив со сжатым заголовком, у которого срабатывает предел (например, словарь сжатия заголовка > 1 ГиБ, как в m6-фикстуре), нельзя даже перечислить — ровно тот пробел, который m6 закрыл для `TryDescribeMethods`. Арность 2 против 3 — `CS0121` невозможен; существующая 2-арная форма делегирует с `Default` и сохраняет метаданные. Минимальность: добавляется только один аддитивный overload с уже существующим публичным типом `SevenZipDecodeOptions`.
- `TryDetectStreamEncryption(Stream, out bool)` — **оставить на `Default`** в этом исправлении. Причина минимальности: функция вызывается UI до запроса пароля (`MainViewModel.cs:1569-1572`), а для зашифрованного `EncodedHeader` (`mhe_on`) пароля у неё нет; перегрузка с options не закрывает этот сценарий (без `Password` декодер всё равно вернёт `NotSupported`), а для незашифрованных сжатых заголовков действующей политики достаточно на всех измеренных фикстурах (max `packSize` 192 байта). Добавлять options ради гипотетического сценария «вызывающий уже имеет пароль и хочет отдельно определить шифрование» — расширение публичной поверхности без закрытия реального маршрута. Если владелец захочет парольную детекцию зашифрованного сжатого заголовка, это отдельное решение/шаг. Поведение после правки: `TryDetectStreamEncryption` на незашифрованном `EncodedHeader` (`aes_lzma2_multifile_pwd_mhe_off.7z`) начнёт возвращать `Ok` и корректно детектировать AES в folder'ах данных; на зашифрованном заголовке без пароля — `NotSupported`, как и раньше. Это надо честно записать в SDL.

---

## 2. Ответ 2 — главный вопрос: проверки ДО аллокации и предел

### 2.1 Что именно читает потоковый маршрут

`SevenZipArchiveStreamReader` уже прочитал `SignatureHeader` (32 байта) и `nextHeader` (размер `NextHeaderSize`, с проверкой CRC). Для `EncodedHeader` (`nextHeader[0] == 0x17`) его `StreamsInfo` описывает **один packed-поток самого заголовка** в координатах packed-области архива (начало = `packedBaseOffset` = 32, как и у in-memory `PackedStreams`; это подтверждено `SevenZipNextHeaderReader.cs:54-57,138-140` и таблицей фикстур). Потоковый маршрут обязан сам прочитать этот регион из `Stream` и выделить под него `byte[]`. Это и есть новый вектор аллокации по недоверенному `packSize` (в in-memory маршруте `PackedStreams` уже лежит в памяти).

### 2.2 Обязательные проверки и их порядок (строго)

После того как `nextHeader` прочитан, CRC проверен и `kind == EncodedHeader` (строки `SevenZipArchiveStreamReader.cs:43-73`), ДО любого `new byte[...]` под packed-регион заголовка:

0. Уже сделаны и сохраняются: `CanSeek && CanRead` (иначе `NotSupported`, `:29`); `NextHeaderSize > int.MaxValue` → `NotSupported` (`:43-44`); `nextHeaderPos` и `nextHeaderPos + nextHeaderSize` против `archive.Length` (`:50-51`); CRC next-header; корректность вида (`:62-70`). `NextHeaderSize` guard сохраняется без изменений (ответ на вопрос 2(г) — да).
1. **Разбор `EncodedHeader` без чтения packed-данных**: `nextHeaderBytes[0] != EncodedHeader` → `InvalidData`; `SevenZipStreamsInfoReader.TryRead(nextHeader[1..])` (ошибки маппятся как в `TryDecode:29-44`: `NeedMoreInput` → `NeedMoreData` для консистентности с существующей ветвью обычного `Header` в `ReadHeader:80`, `NotSupported` → `NotSupported`, прочее → `InvalidData`); `PackInfo is null || UnpackInfo is null` → `InvalidData`; `PackSizes.Length == 0` → `InvalidData`; `PackSizes.Length != 1` → `NotSupported`. Всё это — логика `TryDecode:21-56`; она не должна дублироваться (см. вопрос 3).
2. **Вычислить границу packed-области и проверить вхождение (containment) вычитанием:**
   ```csharp
   long packedLength = nextHeaderPos - SevenZipSignatureHeader.Size; // >= 0, т.к. nextHeaderPos >= 32 проверено на :50
   ulong packedLen = (ulong)packedLength;
   if (packPos > packedLen)
     return SevenZipArchiveDecodeResult.InvalidData;
   if (packSize > packedLen - packPos)
     return SevenZipArchiveDecodeResult.InvalidData;
   ```
   **Почему против `packedLength`, а не `archive.Length - 32`:** in-memory `TryDecode:61-65` сверяет `packPos`/`packSize` именно с длиной `PackedStreams` (байты между сигнатурой и next-header), а не со всем файлом. Если проверять против `archive.Length`, недоверенный заголовок сможет указать `packPos` в область next-header (или за неё) — потоковый маршрут прочитает байты, которые in-memory маршрут отверг бы; нарушается паритет результатов одного и того же архива на двух маршрутах. `packedLength` — точный эквивалент `PackedStreams.Length`. Вычитание (а не `packPos + packSize`) исключает переполнение `ulong`/`long` (прецедент B4c-2 в SDL).
3. **Представимость `int` для размера аллокации:** `if (packSize > int.MaxValue) return NotSupported;`. **`packPos` НЕ ограничивать `int.MaxValue`** — это отличие от in-memory `TryDecode:67`. Потоковый маршрут читает регион по `long`-смещению `packedBaseOffset + (long)packPos`, а в декодер передаёт уже вырезанный регион с синтетическим `PackPos = 0` (как `DecodeNonLzma2FolderFromStream`, `SevenZipFolderDecoder.cs:304`), поэтому `packPos` может быть > 2 ГиБ. Это критично: во всех 19 измеренных `EncodedHeader`-фикстурах packed-поток заголовка лежит **в конце** packed-области (`packPos + packSize == packedLen`), значит у легитимного архива > 2 ГиБ с сжатым заголовком `packPos` почти наверняка > `int.MaxValue`; копирование in-memory guard'а `packPos > int.MaxValue` оставило бы дефект для тех самых больших архивов, ради которых существует потоковый маршрут. При этом `long regionOffset = packedBaseOffset + (long)packPos` безопасен: `packPos <= packedLength = nextHeaderPos - 32`, значит `32 + packPos <= nextHeaderPos <= long.MaxValue`.
4. **Предел памяти на packed-регион заголовка (политика, а не произвольное число):**
   ```csharp
   if ((long)packSize > SevenZipMemoryPolicy.ResolveMaxUnpackBytes((long)packSize, options))
     return SevenZipArchiveDecodeResult.NotSupported;
   ```
   (строгое `>`, как в RES-002/RES-003; `packSize <= int.MaxValue` уже гарантирует приведение к `long` без потерь). Обоснование числа и выбора политики — ниже 2.3.
5. **Проверка формы заголовка до аллокации** (та же логика `TryDecode:70-75`): `unpackInfo.Folders.Length != 1 || unpackInfo.FolderUnpackSizes.Length != 1` → `NotSupported`; `folderUnpackSizes is null || folderUnpackSizes.Length == 0` → `InvalidData`. Это дешёвые O(1) проверки только по `nextHeader`; выполняются до аллокации, чтобы не выделять память под заведомо неподдерживаемую форму.
6. **Только теперь аллокация и чтение:**
   ```csharp
   byte[] packedRegion = new byte[(int)packSize];
   archive.Position = packedBaseOffset + (long)packPos;
   if (!TryReadFully(archive, packedRegion))
     return SevenZipArchiveDecodeResult.NeedMoreData;
   ```
   (если `packSize == 0`, допустимо `new byte[0]` и вызов декодера — поведение совпадает с in-memory, специального отказа нет).
7. **Декодирование с `options`** через общий с декодером helper (см. вопрос 3): `SevenZipFolderDecoder.DecodeFolderToArray` внутри применит RES-002 к распакованному заголовку (по длине переданного региона `packSize`), RES-003 и opt-in C10 к словарю; затем `SevenZipHeaderReader.TryRead` и проверка полного потребления; маппинг `SevenZipArchiveReadResult` → `SevenZipArchiveDecodeResult` (`Ok→Ok`, `NotSupported→NotSupported`, `NeedMoreInput→NeedMoreData`, `InvalidData→InvalidData`).
8. `packedBaseOffset` на успехе остаётся `SevenZipSignatureHeader.Size` (32) для обоих видов заголовка: `PackPos` декодированного внутреннего заголовка тоже отсчитывается от начала packed-области (подтверждено in-memory `SevenZipArchiveReader:147` + `DecodeFolderToArray` с полным `PackedStreams`, и тестом `SevenZipArchiveReaderEncodedHeader.Tests.cs:173` с ненулевым `PackPos`).

### 2.3 Обоснование предела (не произвольное число)

Выбранный предел — **политика RES-002 через `ResolveMaxUnpackBytes(packSize, options)`**, а не отдельная новая константа:

- `SevenZipMemoryPolicy.CapBytes = 1L << 30` (1 ГиБ) — верхняя планка, утверждённая владельцем 2026-10-27 (`SevenZipMemoryPolicy.cs:21-22`, SDL); `GetMaxUnpackBytes(packSize)` = `min(1 ГиБ, max(256 МиБ, 1024 × packSize))` (`:45-60`).
- При `options.MaxInMemoryFolderUnpackBytes == null` проверка `packSize > ResolveMaxUnpackBytes(packSize, options)` при `packSize <= 1 ГиБ` всегда пропускает (`GetMaxUnpackBytes(packSize) >= packSize`, т.к. floor 256 МиБ и усиление 1024×), а при `packSize > 1 ГиБ` отклоняет (`GetMaxUnpackBytes` не превышает `CapBytes`). То есть **эффективный потолок по умолчанию ровно 1 ГиБ** — существующее утверждённое число, а не выдуманное для заголовка.
- Это та же политика памяти, по которой через шаг `DecodeFolderToArray` ограничивается распакованный заголовок как in-memory folder; логично ограничивать той же политикой и его packed-вход: суммарный in-memory бюджет folder'а не должен обходиться через packed-регион заголовка. Отдельная новая константа `MaxEncodedHeaderPackedBytes` была бы (а) ещё одним числом без владельческого утверждения, (б) без публичного opt-in (нарушала бы подход C10), (в) третьим production-файлом в шаге.
- `MaxCodecBufferBytes` (1 ГиБ) как предел именно этого региона отклоняю: его XML-док и SDL определяют его как предел **буфера кодека** (словарь LZMA/LZMA2, модель PPMd), а не входного packed-буфера; смешивать семантику хуже. (Число совпадает, но смысл другой; при выборе `ResolveMaxUnpackBytes` опция `MaxInMemoryFolderUnpackBytes` уже естественно называется «предел in-memory распаковки folder'а».)
- Opt-in: `SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes` (уже публичный, валидация `> 0`, `long.MaxValue` фактически снимает суммарный предел — явный выбор вызывающего по документации опции). При поднятом пределе `packSize` всё равно ограничен `int.MaxValue` guard'ом (массивы индексируются `int`), что согласуется с остальными опциями.
- Честная граница: этот предел ограничивает **одну аллокацию packed-региона заголовка**, а не пик памяти операции; словарь кодека ограничивается отдельно `MaxCodecBufferBytes`, распакованный заголовок — RES-002, `ArrayBufferWriter` внутри декодера имеет транзиентный рост (SDL уже описывает эту оговорку). Не заявлять «полностью»/«гарантированно».
- Документ: XML-док `SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes` в doc-шаге дополнить честной фразой, что на потоковом маршруте это значение также ограничивает размер packed-региона сжатого заголовка до его декодирования.

**Измеренное обоснование запаса:** наибольший легитимный `packSize` = **192 байта** (`aes_lzma2_multifile_pwd_mhe_on.7z`); среди `*_mhc*.7z` — **145 байт** (`dir_emptyfile_emptydir_meta_lzma2_mhc.7z`); наибольший `packPos + packSize` = 16528 байт; наибольший `NextHeaderSize` = 63 байта. Запас до 1 ГиБ — более чем 5,5 млн раз; 192 байта проходят `GetMaxUnpackBytes(192) = 256 МиБ`. При этом `packSize = 1 ГиБ + 1` даёт `GetMaxUnpackBytes = 1 ГиБ` и отклоняется (`InvalidData`/`NotSupported` по порядку проверок: сначала containment, потом int, потом предел). Проверка `packSize > предел` стоит **после** containment и int-проверки, чтобы:
- сохранить паритет с in-memory: `packSize` за пределами packed-области даёт `InvalidData` (как `TryDecode:64`), а не `NotSupported`;
- отказ по пределу наступал до аллокации и до чтения из потока (наблюдаемо тестом с fake Stream и счётчиком прочитанных байт / дельтой GC).

---

## 3. Ответ 3 — переиспользование `SevenZipEncodedHeaderDecoder.TryDecode`

**Существующий `TryDecode` «как есть» переиспользовать нельзя.** Он:
- принимает полный `packedStreams` и передаёт его в `DecodeFolderToArray` с исходным `streamsInfo.PackInfo.PackPos` (`:77-82`);
- сам сверяет `packPos`/`packSize` с `packedStreams.Length` (`:61-65`) и применяет `int`-guard `packPos + packSize > int.MaxValue` (`:67-68`).

Три наивных варианта и почему они не годятся:

| Вариант | Проблема |
|---|---|
| прочитать в массив `packPos + packSize` и вызвать `TryDecode(nextHeader, buffer, ...)` | аллокация управляется недоверенным `packPos` (может быть ~2^63 при маленьком `packSize`); двойной парсинг заголовка; `packPos > int.MaxValue` отклонит большие архивы |
| прочитать только `packSize` и вызвать `TryDecode(nextHeader, region, ...)` | `TryDecode:61` увидит `packPos > region.Length` (для `packPos > 0`, а в измеренных фикстурах `packPos` всегда > 0, кроме, возможно, пустых) → ложный `InvalidData`; `DecodeFolderToArray` тоже срежет не тот offset |
| скопировать логику `TryDecode` в `StreamReader` | дублирование ~50 строк политики (форма folder'а, `DecodeFolderToArray`, разбор декодированного заголовка, проверка полного потребления) — будущий дрейф; именно то, чего проект избегает |

**Рекомендуемая правка `SevenZipEncodedHeaderDecoder.cs` (второй production-файл), аддитивная и без изменения поведения существующего `TryDecode`:**

1. Выделить приватный/`internal` helper разбора `EncodedHeader` до packed-данных:
   ```csharp
   internal static SevenZipArchiveReadResult TryParseLayout(
       ReadOnlySpan<byte> nextHeaderBytes,
       out SevenZipStreamsInfo streamsInfo,
       out ulong packPos,
       out ulong packSize)
   ```
   Содержит ровно шаги 1 из §2.2: пустой/NID, `SevenZipStreamsInfoReader.TryRead`, `PackInfo/UnpackInfo` non-null, `PackSizes.Length == 0` / `!= 1`, возвращает `packPos`/`packSize`. Не делает containment/int/folder-shape/`DecodeFolderToArray`.
2. Выделить `internal static SevenZipArchiveReadResult ValidateFolderShape(SevenZipStreamsInfo streamsInfo)` — ровно `TryDecode:70-75` (`Folders.Length == 1 && FolderUnpackSizes.Length == 1`, `folderUnpackSizes` non-null/non-empty). Возвращает `Ok`/`NotSupported`/`InvalidData`.
3. Выделить `internal static SevenZipArchiveReadResult FinishDecode(SevenZipStreamsInfo streamsInfo, ReadOnlySpan<byte> packedStreams, SevenZipDecodeOptions options, out byte[] decodedHeaderBytes, out SevenZipHeader decodedHeader)` — ровно `TryDecode:77-107`: `DecodeFolderToArray(streamsInfo, packedStreams, folderIndex: 0, options, out decodedHeaderBytes)`, сброс `decodedHeaderBytes = []` при ошибке, `SevenZipHeaderReader.TryRead`, проверка `headerBytesConsumed == decodedHeaderBytes.Length`.
4. Добавить `internal static SevenZipArchiveReadResult TryDecodePackedRegion(SevenZipStreamsInfo streamsInfo, ReadOnlySpan<byte> packedRegion, SevenZipDecodeOptions options, out byte[] decodedHeaderBytes, out SevenZipHeader decodedHeader)`:
   - precondition: `ValidateFolderShape(streamsInfo)` уже выполнен вызывающим (комментарий в коде; либо повторный вызов — но лучше без него, см. ниже);
   - строит синтетический `SevenZipStreamsInfo` с `new SevenZipPackInfo(0, streamsInfo.PackInfo!.Value.PackSizes, streamsInfo.PackInfo.Value.CrcDefined, streamsInfo.PackInfo.Value.Crc)` (или без CRC, как `DecodeNonLzma2FolderFromStream:304` — CRC packed в декодере не используется; лучше сохранить, конструктор проверит длины), теми же `UnpackInfo`/`SubStreamsInfo`;
   - вызывает `FinishDecode(synthStreams, packedRegion, options, ...)`.
5. Существующий `TryDecode` переписать как композицию: `TryParseLayout` → прежние проверки `packPos/packSize` против `packedStreams.Length` и `int` (`:61-68`) → `ValidateFolderShape` → `FinishDecode(streamsInfo, packedStreams, options, ...)`. **Порядок проверок и все результаты существующих негативных тестов сохраняются байт-в-байт**; in-memory путь по-прежнему передаёт полный `PackedStreams` в `DecodeFolderToArray` (поведение RES-002 для in-memory не меняется).

**Двойной проверки не будет:**
- потоковый маршрут вызывает `TryParseLayout` один раз, делает свои containment/int/предел/форму, затем `TryDecodePackedRegion` → `FinishDecode`; `TryDecode` не вызывается;
- `packPos/packSize` проверяются один раз на каждом маршруте (in-memory — против `packedStreams.Length`, потоковый — против `packedLength`);
- `DecodeFolderToArray` дополнительно применяет RES-002 к **распакованному** заголовку (`declaredUnpackTotal > ResolveMaxUnpackBytes(packedStreams.Length = packSize, options)`) — это не дубль проверки размера packed-региона, а отдельная граница выхода; `ResolveMaxUnpackBytes` вызывается дважды для разных величин (вход vs выход), это нормально и соответствует RES-002.

**Можно ли обойтись без правки декодера?** Формально да — `SevenZipStreamsInfoReader`, `SevenZipFolderDecoder.DecodeFolderToArray` и `SevenZipHeaderReader` публичны, и `StreamReader` мог бы сам собрать синтетический `SevenZipStreamsInfo` и повторить `ValidateFolderShape`/`FinishDecode`. Но это дублирование политики (и она уже дважды разъезжалась бы при будущих изменениях), поэтому **правка декодера рекомендуется и входит в первый шаг**. Публичная поверхность при этом не меняется (класс `internal`; `TryDecode` — прежняя сигнатура).

---

## 4. Ответ 4 — честные формулировки XML-дока и SDL

Нельзя оставлять «НЕ загружая packed-данные в память» без уточнения: для `EncodedHeader` в память материализуется **packed-регион самого заголовка** (`packSize` байт) и **распакованный заголовок** (временный `decodedHeaderBytes` + разобранный `SevenZipHeader`), а не packed-данные файлов. Без «полностью», «гарантированно», «любой размер».

**Предлагаемый XML-док класса `SevenZipArchiveStreamReader`:**

```text
/// <summary>
/// Читает СТРУКТУРУ 7z-архива (сигнатуру + next-header) из seekable <see cref="Stream"/>,
/// НЕ загружая packed-данные ФАЙЛОВ в память: метаданные — next-header, а для EncodedHeader
/// также packed-регион самого заголовка и распакованный заголовок — материализуются в памяти
/// в пределах действующей политики; packed-данные файлов декодируются отдельно, потоково
/// (по offset/размеру из <see cref="SevenZipHeader"/>). Это позволяет открывать архивы
/// больше 2 ГиБ, пока метаданные укладываются в действующий предел памяти.
/// </summary>
```

**XML-док 4-арного метода:**

```text
/// <summary>
/// Читает сигнатуру и next-header из <paramref name="archive"/> с настройками
/// <paramref name="options"/>. Packed-данные файлов начинаются со смещения
/// <paramref name="packedBaseOffset"/> (сразу после сигнатуры). Поддерживаются обычный Header
/// и EncodedHeader (mhe). Для EncodedHeader packed-регион заголовка читается из потока в память
/// (размер берётся из недоверенного PackInfo, но ограничивается до аллокации: регион должен
/// лежать внутри packed-области до next-header, размер представим в int и не превышает
/// действующую политику in-memory распаковки folder'а, по умолчанию — до 1 ГиБ; предел
/// поднимается <see cref="SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes"/>), после чего
/// заголовок декодируется с учётом <paramref name="options"/> (включая пароль для
/// зашифрованного EncodedHeader). Отказ по пределу — NotSupported до выделения памяти.
/// </summary>
/// <exception cref="ArgumentNullException"><paramref name="archive"/> или
/// <paramref name="options"/> равны null.</exception>
```

**XML-док 3-арного метода:** «То же с `SevenZipDecodeOptions.Default`; см. 4-арную перегрузку. Поддерживаются Header и EncodedHeader.» (убрать строку «EncodedHeader (mhe) пока — NotSupported», `:17`).

**XML-док `SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes`:** добавить в remarks: «На потоковом маршруте `SevenZipArchiveStreamReader` это значение также ограничивает размер packed-региона сжатого заголовка (`EncodedHeader`), который материализуется в памяти до его декодирования; отказ — `NotSupported` до аллокации. Значение `long.MaxValue` снимает и это ограничение (остаётся guard представимости `int` для размера массива).»

**SDL (`docs/SDL.md`)** — правки в трёх местах (строки ~229-230, ~268-284, ~340-345): в пункте про RES-001/остаток и в разделе потокового пути добавить честный пункт:

```text
- **[действует] Потоковое чтение структуры 7z и сжатого заголовка (EncodedHeader).**
  Публичная 4-арная перегрузка SevenZipArchiveStreamReader.ReadHeader(Stream, SevenZipDecodeOptions,
  out SevenZipHeader, out long) (и существующая 3-арная с SevenZipDecodeOptions.Default) читает и
  обычный Header, и EncodedHeader. Для EncodedHeader потоковый маршрут материализует в памяти
  packed-регион самого заголовка (packSize байт по недоверенным PackPos/PackSize из PackInfo) и
  распакованный заголовок; packed-данные ФАЙЛОВ по-прежнему не загружаются в память. До аллокации
  проверяются: вхождение packPos/packSize в packed-область (nextHeaderPos - 32) вычитанием;
  packSize <= int.MaxValue (packPos не ограничивается int, смещение читается как long — архивы
  > 2 ГиБ со сжатым заголовком в конце packed-области открываются); предел
  SevenZipMemoryPolicy.ResolveMaxUnpackBytes(packSize, options) — действующая политика RES-002 с
  эффективным потолком 1 ГиБ по умолчанию, поднимается MaxInMemoryFolderUnpackBytes. Отказ по
  пределу — NotSupported до аллокации. Измерено на 19 реальных фикстурах с EncodedHeader: наибольший
  packSize = 192 байта (aes_lzma2_multifile_pwd_mhe_on.7z), среди *_mhc*.7z — 145 байт.
  Границы: предел ограничивает одну аллокацию packed-региона заголовка, а не пик памяти операции
  (словарь кодека ограничен отдельно MaxCodecBufferBytes, распакованный заголовок — RES-002);
  зашифрованный EncodedHeader требует пароль в options; TryDetectStreamEncryption остаётся на
  Default и для зашифрованного EncodedHeader без пароля возвращает NotSupported.
```

Также в строке 229 («сжатый заголовок `EncodedHeader` способен увеличить доступный объём данных при малом размере архива — это зона бюджетов вывода») уточнить, что потоковый маршрут ограничивает packed-регион заголовка описанным пределом, а распакованный — RES-002; не утверждать «полностью закрыто» (остаётся C14 — общий бюджет операции).

Никаких формулировок «полностью», «гарантированно», «любой архив любого размера», «no risk» — по AGENTS §9.

---

## 5. Ответ 5 — изменение поведения и версия

- Архивы со сжатым заголовком (`EncodedHeader`), ранее **безусловно** получавшие `NotSupported` на потоковом маршруте, теперь читаются/извлекаются; это снятие ограничения, а не новый отказ. Потребитель, который «полагался на отказ», мог только явно обрабатывать `NotSupported` как «потоково не поддерживается»; теперь такой архив даёт `Ok` и реальные файлы — это аддитивное поведение (новый успех), не ломающее работающий код. Единственный теоретический риск — код, который использует `NotSupported` как признак «заголовок сжат» (такого контракта нет; SDL и XML-док говорят «пока не поддерживается»).
- Публичная поверхность расширяется аддитивно: 4-арная `ReadHeader` (и, отдельным шагом, 3-арная `ListEntriesFromStream`). По правилу владельца (minor при изменении поведения по умолчанию; прецеденты 1.1.0–1.4.0) это **minor** (например, 1.5.0), не patch и не major. В релизных нотах отразить: потоковый `ReadHeader`/`ListEntriesFromStream`/`ExtractToDirectoryFromStream` теперь поддерживают `EncodedHeader`; добавлены opt-in перегрузки; новая аллокация ограничена пределом; зашифрованный сжатый заголовок требует пароль в `SevenZipDecodeOptions`.
- Отдельно проверить UI: `LzmaArchiveService.OpenFromFileAsync` (`:326`) и `IsArchiveEncryptedAsync` (`:552`) начнут получать `Ok`/`true` для ранее отказных архивов (`aes_lzma2_multifile_pwd_mhe_off.7z` — детекция AES станет `Ok(true)`); это желаемое поведение, но UI-тесты (`Lzma.Ui.Tests`) надо прогнать.

---

## 6. Ответ 6 — разбиение на микро-шаги

Правило: ≤2 production-файла на шаг, одна причина, независимая приёмка; XML-док существующих членов и SDL не смешивать с изменением поведения (AGENTS §5: «XML comment updates and behavior changes» нельзя в одном шаге). Шаги аддитивные, без коммитов.

### Шаг 1 (поведение): потоковое чтение `EncodedHeader` + options overload

**Allowlist (2 production + 1 test):**

- `src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs`
- `src/Lzma.Core/SevenZip/Decoding/SevenZipEncodedHeaderDecoder.cs`
- `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderEncodedHeader.Tests.cs` (новый файл; имена тестов на английском, production-комментарии на русском; CRLF; helper fake Stream — внутри этого же файла)

**Целевое поведение:**

- 4-арная `ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)`; `ArgumentNullException.ThrowIfNull(archive)` и `options`; старая 3-арная делегирует с `SevenZipDecodeOptions.Default`, метаданные старого метода не меняются.
- Ветка `EncodedHeader`: проверки и порядок из §2.2 (включая `packedLength = nextHeaderPos - 32`, отказ `packPos > int.MaxValue` **не** вводить, `packSize <= int.MaxValue`, `ResolveMaxUnpackBytes((long)packSize, options)`, форма folder'а, затем `new byte[(int)packSize]` и чтение по `packedBaseOffset + (long)packPos`); `packedBaseOffset` = 32 на `Ok`.
- `SevenZipEncodedHeaderDecoder`: `TryParseLayout`, `ValidateFolderShape`, `FinishDecode`, `TryDecodePackedRegion`; существующий `TryDecode` сохраняет сигнатуру, порядок проверок и результаты (in-memory).
- **XML-доку класса/старых методов в этом шаге не менять** (§5); doc-шаг сразу следующий, коммит между шагами не делать.

**Независимая приёмка (DoD):**

1. `ReadHeader_EncodedHeader_RealFixture_MatchesInMemory`: взять `solid_a_empty_b_lzma2_d1m_mhc.7z` (предварительно проверить, что in-memory `SevenZipArchiveReader` даёт `NextHeaderKind == EncodedHeader`, а не доверять имени); 3-арный `ReadHeader` → `Ok`, `packedBaseOffset == 32`, `FilesInfo` совпадает с in-memory; 4-арный с `SevenZipDecodeOptions.Default` даёт тот же результат.
2. `ExtractToDirectoryFromStream_EncodedHeader_RealFixture_BytesEqualInMemory`: извлечь тот же mhe-fixture потоковым и in-memory маршрутами во временные каталоги, сравнить файлы байт-в-байт (проверяет, что `packedBaseOffset` и декодированный header корректны для последующего потокового декода).
3. `ReadHeader_EncodedHeader_HighPackPosBeyondIntMax_Ok`: синтетический seekable Stream с большим `Length` (например, `packPos = int.MaxValue + 100`), валидной сигнатурой, `EncodedHeader` с Copy-coder'ом (packed = plain header 9 байт в позиции `32 + packPos`) и next-header в конце; `ReadHeader` → `Ok` и корректный header. Без `int`-guard на `packPos` тест зелёный; при копировании in-memory guard'а — красный. Память не аллоцируется по `packPos` (проверить дельту GC).
4. `ReadHeader_EncodedHeader_PackedRegionOverLimit_RefusedBeforeAllocation`: синтетический Stream с `Length` > `32 + packPos + packSize + nhs` (данные региона не обязательны, Stream не должен отдавать их при отказе), `EncodedHeader` с `packSize = 4 МиБ`, `options = new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = 1 << 20 }`; ожидать `NotSupported`, `GC.GetAllocatedBytesForCurrentThread` дельта < 1 МиБ (например, порог 1_048_576, как в RES-001 тестах), и счётчик чтений/позиция не заходили в packed-регион. При снятой проверке тест выделит 4 МиБ и прочитает регион — красный; тест **не** HeavyAlloc даже в RED (4 МиБ, не ~1 ГиБ).
5. `ReadHeader_OptionsOverload_NullOptions_Throws`; `ReadHeader_ExistingThreeArgCallForms_StillCompile` (3-арные вызовы + именованные + 4-арный с `options:`).
6. Существующие `SevenZipArchiveStreamReader.Tests.cs`, `SevenZipFolderDecoderStreamToStream.Tests.cs`, `SevenZipListEntriesFromStream.Tests.cs`, `SevenZipArchiveDecoderExtractFromStream.Tests.cs` зелёные без правок (default-путь Header не изменился).

**Команды проверки шага 1:**

```bash
git status --short
git branch --show-current
git diff --check
git diff --name-only
dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SevenZipArchiveStreamReader|FullyQualifiedName~SevenZipFolderDecoderStreamToStream|FullyQualifiedName~SevenZipArchiveDecoderExtractFromStream|FullyQualifiedName~SevenZipListEntriesFromStream"
```

(полная пересборка решения и полный прогон — в финальной проверке шагов; baseline не должен ухудшиться: 0 ошибок, 67 предупреждений полной пересборки; Core 1974/5/1979 + новые тесты; `CheckForOverflowUnderflow` не включать.)

### Шаг 2 (поведение): проброс `options` в `ExtractToDirectoryFromStream`

**Allowlist (1 production + 1 test):**

- `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` (строка 1500: `SevenZipArchiveStreamReader.ReadHeader(archive, options, out SevenZipHeader header, out long packedBaseOffset)`)
- `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractFromStream.Tests.cs` (или новый test-файл для encoded-header options)

**Причина:** `ExtractToDirectoryFromStream` уже принимает `options` (валидация `:1493-1494`), но до `ReadHeader` не доводит; без этого opt-in (`MaxCodecBufferBytes`/`MaxInMemoryFolderUnpackBytes`/`Password`) не действует на декодирование сжатого заголовка и зашифрованный `EncodedHeader`.

**Приёмка/DoD:** существующие тесты `SevenZipArchiveDecoderExtractFromStream.Tests.cs`, `SevenZipStreamingExtractAes.Tests.cs`, `SevenZipStreamingExtractMixedCodecs.Tests.cs`, `VolumeSpanningReadStream.Tests.cs`, `SevenZipArchiveDecoderPartialExtract.Tests.cs` зелёные. Новый тест: ручная сборка EncodedHeader по прецеденту `SevenZipArchiveInspector.Tests.cs:120-190` (`BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly`: LZMA2, байт свойств 37 = словарь 1.5 ГиБ, packed-поток только маркер конца `0x00`) → `ExtractToDirectoryFromStream` с `Default` даёт `NotSupported` (предел словаря), с `new SevenZipDecodeOptions { MaxCodecBufferBytes = int.MaxValue }` — не `NotSupported` (ожидание `InvalidData` из-за пустого вывода; проверить фактический код и зафиксировать инвариант «не NotSupported»); тест не HeavyAlloc, т.к. маркер конца не создаёт словарь (см. вопрос 7).

### Шаг 3 (поведение/API): `ListEntriesFromStream` с `options`

**Allowlist (1 production + 1 test):**

- `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.ExtractionPlan.cs` — добавить:
  ```csharp
  public static SevenZipArchiveDecodeResult ListEntriesFromStream(
      Stream archive,
      SevenZipDecodeOptions options,
      out SevenZipListedEntry[] entries)
  ```
  с `ArgumentNullException.ThrowIfNull(options)`, вызовом 4-арного `ReadHeader(archive, options, ...)`; существующая 2-арная форма делегирует с `Default`; `TryDetectStreamEncryption` не трогать (остаётся на `Default`).
- тест (например, `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipListEntriesFromStream.Tests.cs` или новый файл).

**Приёмка:** на реальном mhe-fixture (`solid_a_empty_b_lzma2_d1m_mhc.7z`) `ListEntriesFromStream(ms, out entries)` (2-арная) и `ListEntriesFromStream(ms, SevenZipDecodeOptions.Default, out entries)` дают те же записи, что in-memory `DecodeToEntries`/reader; на m6-подобной ручной сборке с `Default`/поднятым `MaxCodecBufferBytes` видно, что options доходит (`Default` → `NotSupported`, поднятый → отказ не по пределу); существующий `SevenZipListEntriesFromStreamTests` зелёный.

### Шаг 4 (документация, без изменения поведения): XML-доки

**Allowlist (2 production-файла, только комментарии/XML):**

- `src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs` (класс + обе перегрузки; формулировки §4)
- `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs` (XML-док `MaxInMemoryFolderUnpackBytes` о дополнительном ограничении packed-региона сжатого заголовка)

Приёмка: `git diff --check`, сборка без новых предупреждений; формулировки проверены по AGENTS §9 (нет «полностью», «гарантированно»).

### Шаг 5 (документация): `docs/SDL.md`

**Allowlist (1 markdown):** `docs/SDL.md` (правки §4; обновить строки ~229, ~268-284, ~340-345; ссылки на файлы/строки проверить, т.к. номера строк после шагов 1–3 могли сдвинуться). Приёмка по AGENTS §8 для doc-only: `git status --short`, `git diff --check`, `git diff --name-only`; при изменении внутренних ссылок — проверить существование целей.

Опциональный follow-up (не блокирующий): `Lzma.Core.csproj` Description (упоминает opt-in `TryDescribeMethods` для сжатого заголовка; можно дополнить потоковым `ReadHeader`) — отдельным решением владельца, не смешивать с кодом.

---

## 7. Ответ 7 — минимальный набор регрессий и HeavyAlloc

Минимум (по пунктам пакета):

(а) **Реальный mhe-fixture, потоковый `ReadHeader` == in-memory.** Использовать `solid_a_empty_b_lzma2_d1m_mhc.7z` или `dir_emptyfile_emptydir_meta_lzma2_mhc.7z`; в тесте сначала подтвердить `NextHeaderKind == EncodedHeader` через `SevenZipArchiveReader` (имя файла не гарантирует сжатый заголовок — см. M2), затем сравнить `FilesInfo`/`ListEntriesFromStream` с in-memory. Покрывает `packPos != 0` (496/259).

(б) **`ExtractToDirectoryFromStream` mhe-архив байт-в-байт.** `solid_a_empty_b_lzma2_d1m_mhc.7z` (solid LZMA2, пустой файл + два файла); сравнить с in-memory `ExtractToDirectory` во временном каталоге. Покрывает связку `packedBaseOffset = 32` → `DecodeFolderStreamToStream` после декодированного header.

(в) **Отказ по пределу до аллокации.** Fake seekable Stream + `EncodedHeader` с `packSize = 4 МиБ`, `Length` больше, `Process`/`Read` не вызывается на регионе; `options = new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = 1 << 20 }` (или другой маленький явный предел). Ожидать `NotSupported`; канал — `GC.GetAllocatedBytesForCurrentThread` дельта (< 1 МиБ) и/или флаг «read touched packed region» + отсутствие исключения. **В HeavyAlloc не упирается:** при корректной реализации packed-регион не аллоцируется вовсе; даже в RED-состоянии без проверки аллокация 4 МиБ, а не ~1 ГиБ. Дополнительно можно вторым тестом проверить дефолтный потолок 1 ГиБ (`packSize = SevenZipMemoryPolicy.CapBytes + 1`, fake Stream с `Length` больше): при корректной реализации аллокации 0 байт и тест быстрый; но при регрессе он попытается выделить >1 ГиБ — поэтому основной блокирующий тест лучше делать с маленьким явным `MaxInMemoryFolderUnpackBytes` (4 МиБ), а дефолтный потолок 1 ГиБ проверять по коду/аккуратно, не помечая корректный тест HeavyAlloc.

(г) **Opt-in поднимает предел на этом маршруте.** Два уровня:
1. `MaxCodecBufferBytes = int.MaxValue` на ручной сборке `EncodedHeader` с LZMA2 properties byte 37 (1.5 ГиБ словарь) и packed-потоком **только из маркера конца LZMA2 (`0x00`)** — прецедент `SevenZipArchiveInspector.Tests.cs:76-110` (`BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly`): `Default` → `NotSupported`, raised → `InvalidData`/иной отказ, но не `NotSupported`. Словарь не создаётся, тест **не HeavyAlloc** (в комментарии теста явно предупредить: замена маркера на Copy/LZMA-чанк создаст `_lzma` и аллоцирует 1.5 ГиБ — `Lzma2IncrementalDecoder.cs:177`, `LzmaDictionary.cs:61-64`).
2. Проверка, что пониженный `MaxInMemoryFolderUnpackBytes` (например, `1024`) отклоняет реальный mhe-fixture с `packSize = 145` (`NotSupported`), а `int.MaxValue`/`long.MaxValue` — снова `Ok`: изолирует именно region-предел без HeavyAlloc (145 байт). Для честности: на этом fixture оба предела (region и RES-002 распакованного заголовка) дают `NotSupported`, поэтому первый тест с fake Stream (в) остаётся главным доказательством «до аллокации».

(д) **Default-путь для обычных Header не изменился.** Существующие `SevenZipArchiveStreamReader.Tests.cs` (3 теста), `SevenZipFolderDecoderStreamToStream.Tests.cs` (2), `SevenZipListEntriesFromStream.Tests.cs`, `SevenZipArchiveDecoderExtractFromStream.Tests.cs`, `SevenZipStreamingExtractMixedCodecs.Tests.cs`, `VolumeSpanningReadStream.Tests.cs` — без правок зелёные; плюс явный тест, что 3-арный и 4-арный `ReadHeader(stream, SevenZipDecodeOptions.Default, ...)` на обычном writer-архиве дают одинаковый результат и `packedBaseOffset == 32`.

**Дополнительно обязательно (из смежных рисков):**

- `ReadHeader_EncodedHeader_HighPackPosBeyondIntMax_Ok` — см. §6 шаг 1, п.3; это регрессия на главную находку ревью (нельзя копировать `packPos > int.MaxValue`). Требует fake Stream, память O(1); не HeavyAlloc.
- Прогон всех `tests/Lzma.Core.Tests/SevenZip/Crypto/*` и `SevenZipReal7zAes*` (in-memory не должен сломаться из-за рефакторинга `TryDecode`); при желании/возможности — новый тест потокового `ExtractToDirectoryFromStream` на `aes_lzma2_singlefile_pwd_mhe_on.7z` с паролем `LzmaSharp-AES-Stage15` (сверить с ожидаемым файлом `aes-mhe-on-real.txt` из `SevenZipReal7zAesEncryptedHeader.Tests.cs`); без пароля — `NotSupported` (как раньше).
- Прогон `VolumeSpanningReadStream.Tests.cs`; дополнительно можно добавить тест: разбить `solid_a_empty_b_lzma2_d1m_mhc.7z` (673 байта) через `VolumeSpanningWriteStream` на тома по ~100 байт (чтобы packed-регион заголовка `[32+496, 32+607)` пересекал границы томов), затем `ListEntriesFromStream`/`ExtractToDirectoryFromStream` через `VolumeSpanningReadStream` — проверит `Position`/`Read` через `VolumeSpanningReadStream.Read` для нового чтения региона.
- `SevenZipStreamingExtractAes.Tests.cs` — writer не пишет `EncodedHeader`, поэтому существующие тесты не затронуты, но прогнать обязательно.
- `Lzma.Ui.Tests` (особенно `LzmaArchiveService` тесты) — компиляционный/поведенческий guard для UI, который вызывает `ListEntriesFromStream`/`TryDetectStreamEncryption` (`LzmaArchiveService.cs:326,552`).

**Ловушка HeavyAlloc:** да, тест с дефолтным пределом 1 ГиБ и `packSize = 1 ГиБ + 1` в **корректной** реализации не аллоцирует ничего (отказ до аллокации), поэтому сам по себе не HeavyAlloc; но при регрессе он выделит ~1 ГиБ. Для страховки CI основной дискриминирующий тест (в) делать с явным маленьким `MaxInMemoryFolderUnpackBytes` и `packSize = 4 МиБ` (RED-аллокация 4 МиБ). Тест (г) с m6-прецедентом (маркер конца LZMA2) тоже не HeavyAlloc — в комментарии зафиксировать, что Copy/LZMA-чанк превратит его в HeavyAlloc.

---

## 8. Ответ 8 — смежные риски (файлы/строки и что прогнать)

1. **Multi-volume (`VolumeSpanningReadStream`).** `src/Lzma.Core/SevenZip/Decoding/VolumeSpanningReadStream.cs:10-12` явно обещает работу с `SevenZipArchiveStreamReader` без изменений; `CanSeek=true`, `Position`/`Read` поддерживают произвольный seek и чтение через границу томов (`:110+`). Новое чтение региона (`Position = 32 + packPos`, `TryReadFully`) использует тот же контракт; риска нет, но нужно прогнать `tests/Lzma.Core.Tests/SevenZip/Decoding/VolumeSpanningReadStream.Tests.cs` и желательно добавить encoded-volume тест (см. §7). `VolumeSpanningReadStream.Read` читает из текущего тома и переходит к следующему в цикле — `packSize` мал, но пересечение границ возможно; тест с маленьким размером тома это проверит.
2. **Non-seekable поток.** Отказ на `SevenZipArchiveStreamReader.cs:29-30` (`NotSupported`) сохраняется и стоит до любых новых проверок; тест `SevenZipArchiveStreamReader.Tests.cs:68-73` остаётся зелёным. Не менять порядок: `CanSeek/CanRead` до чтения сигнатуры.
3. **AES-заголовок (`mhe_on`).** Без пароля `SevenZipEncodedHeaderDecoder.TryDecode` → `DecodeFolderToArray` AES вернёт `NotSupported` (как сейчас); `ReadHeader` без `Password` останется `NotSupported`. С паролем в `SevenZipDecodeOptions` (шаг 2) `ExtractToDirectoryFromStream` теперь сможет декодировать такой заголовок и извлечь файлы; in-memory тесты `SevenZipReal7zAesEncryptedHeader*` (`aes_lzma2_singlefile_pwd_mhe_on.7z`, `hello_copy_7zaes_mhe_on_mhc_off.7z`) и `SevenZipArchiveReaderAesEncryptedHeader.Tests.cs` обязательны к прогону после рефакторинга декодера (изменение `TryDecode` не должно затронуть их). Не заявлять в документации «зашифрованный заголовок поддержан без пароля» — только с паролем.
4. **`TryDetectStreamEncryption`.** Остаётся 2-арным на `Default`; на `aes_lzma2_multifile_pwd_mhe_off.7z` (заголовок encoded, но не зашифрован) после правки `ReadHeader` вернёт `Ok`, и `TryDetectStreamEncryption` вернёт `Ok` + `encrypted=true` (AES в folder'ах данных) — это изменение поведения в хорошую сторону, зафиксировать тестом/SDL. На `aes_lzma2_multifile_pwd_mhe_on.7z` / `hello_copy_7zaes_mhe_on_mhc_off.7z` (заголовок зашифрован) без пароля останется `NotSupported` — как и раньше (измерено M2: `detect=NotSupported`). UI `LzmaArchiveService.IsArchiveEncryptedAsync` (`:545-558`) вернёт `false` при `NotSupported` — для `mhe_on` без пароля это известное ограничение, не ухудшение; при `mhe_off` UI начнёт спрашивать пароль — правильно.
5. **`ListEntriesFromStream`.** После шага 1 существующая 2-арная форма начнёт работать на незашифрованных mhe-fixture (Default policy). UI `OpenFromFileAsync` (`LzmaArchiveService.cs:317-332`) получит `Ok` и список вместо `NotSupported`; `ArchiveListOutcome` обработка уже есть. Прогнать `Lzma.Ui.Tests`.
6. **Порченый/нестандартный заголовок.** Сохранить маппинг `NeedMoreInput` → `NeedMoreData` как в существующей ветви `ReadHeader:80`; существующие `SevenZipArchiveReaderEncodedHeaderNegative.Tests.cs` проверяют in-memory `TryDecode` — после рефакторинга они обязательны к прогону (порядок проверок и коды не должны измениться).
7. **Переполнение в существующей проверке `:50`.** `nextHeaderPos + nextHeaderSize` в `ReadHeader:50` — сложение; при экстремальных `NextHeaderOffset` около `long.MaxValue` возможно переполнение (предсуществующий дефект, не наш). В новом коде использовать только вычитание (`packedLength`, `packedLen - packPos`); не расширять scope правкой `:50` без отдельного решения, но отметить в рисках. Для теста с `packPos = int.MaxValue + 100` переполнения нет.

**Обязательно прогнать (полный список команд финальной проверки):**

```bash
git status --short
git branch --show-current
git diff --check
git diff --name-only
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "Category!=HeavyAlloc"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

Плюс целевые фильтры по `SevenZipArchiveStreamReader|SevenZipListEntriesFromStream|SevenZipFolderDecoderStreamToStream|SevenZipArchiveDecoderExtractFromStream|VolumeSpanningReadStream|SevenZipStreamingExtractAes|SevenZipReal7zAes|SevenZipArchiveReaderEncodedHeader` (см. шаги). Ожидание: полная пересборка 0 ошибок / 67 предупреждений (число предупреждений не должно вырасти; project-only даёт другое число — не путать), Core = baseline 1974 passed / 5 skipped / 1979 + новые тесты, UI 239/0/0 (baseline из пакета; не переизмерено в этом ревью).

---

## 9. Ответ 9 — вердикт, обязательные правки, форма первого микро-шага

**ВЕРДИКТ: `SOUND_WITH_CHANGES`.**

Направление пакета (4-арная аддитивная перегрузка + реализация чтения `EncodedHeader` + bounded аллокация + переиспользование декодера) верное. Обязательные правки до реализации:

1. **Не копировать `packPos > int.MaxValue` из `TryDecode:67`** в потоковый маршрут: `packPos` читать как `long`-смещение; ограничивать только `packSize <= int.MaxValue`. Иначе >2 ГиБ архивы со сжатым заголовком в конце packed-области (все 19 измеренных фикстур) останутся неоткрываемыми.
2. **Containment проверять против `packedLength = nextHeaderPos - 32`** (эквивалент in-memory `PackedStreams.Length`) вычитанием, до int/предела/аллокации; не против `archive.Length`.
3. **Порядок проверок до аллокации:** разбор layout (`TryParseLayout`) → containment (`packPos`, `packSize` против `packedLen`) → `packSize <= int.MaxValue` → `ResolveMaxUnpackBytes((long)packSize, options)` → проверка формы folder'а → `new byte[(int)packSize]` → чтение по `32 + packPos` → `TryDecodePackedRegion` с `options`. `NextHeaderSize > int.MaxValue` (`:43-44`) сохраняется.
4. **Предел:** `SevenZipMemoryPolicy.ResolveMaxUnpackBytes((long)packSize, options)`; обоснование — действующая политика RES-002 (`CapBytes = 1 GiB`, утверждено владельцем 2026-10-27), эффективный потолок по умолчанию 1 ГиБ, opt-in `MaxInMemoryFolderUnpackBytes`; измеренный максимум легитимного `packSize` 192 байта (145 у `*_mhc*.7z`) — запас > 5,5 млн раз. Не вводить новую произвольную константу и не использовать `MaxCodecBufferBytes` как семантически чужой предел (число совпадает, смысл — буфер кодека).
5. **Правка `SevenZipEncodedHeaderDecoder.cs`** (второй production-файл): выделить `TryParseLayout`, `ValidateFolderShape`, `FinishDecode`, `TryDecodePackedRegion`; существующий `TryDecode` сохраняет сигнатуру/порядок/результаты; без двойной проверки `packPos/packSize`.
6. **Проброс `options` в `SevenZipArchiveDecoder.cs:1500`** и аддитивная перегрузка `ListEntriesFromStream(Stream, SevenZipDecodeOptions, out ...)`; `TryDetectStreamEncryption` оставить на `Default`; честно задокументировать ограничение зашифрованного сжатого заголовка.
7. **Тесты:** обязательные (а)–(д) + тест `packPos > int.MaxValue` + тест отказа до аллокации с маленьким явным пределом и fake Stream (не HeavyAlloc); m6-прецедент маркера конца LZMA2 для opt-in; прогон существующих Crypto/AES/VolumeSpanning/UI.
8. **Документация:** XML-доки класса/перегрузок и `SevenZipDecodeOptions` + `docs/SDL.md` — отдельными doc-шагами, честные формулировки §4, без «полностью»/«гарантированно».

### Точная форма первого микро-шага

```text
STATUS target: DONE (после реализации и проверки)

TASK: Потоковое чтение EncodedHeader в SevenZipArchiveStreamReader с аддитивной
4-арной перегрузкой options и bounded аллокацией packed-региона заголовка.

ALLOWLIST:
- src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
- src/Lzma.Core/SevenZip/Decoding/SevenZipEncodedHeaderDecoder.cs
- tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderEncodedHeader.Tests.cs (new)
(Nothing else. XML-доки существующих членов и docs/SDL.md НЕ менять в этом шаге — §5;
 doc-шаг сразу следующим.)

TARGET BEHAVIOR:
1. public static SevenZipArchiveDecodeResult ReadHeader(
       Stream archive, SevenZipDecodeOptions options,
       out SevenZipHeader header, out long packedBaseOffset);
   - ArgumentNullException.ThrowIfNull(archive); ArgumentNullException.ThrowIfNull(options);
   - existing 3-arity method keeps exact metadata signature and delegates with
     SevenZipDecodeOptions.Default.
2. EncodedHeader branch:
   - parse layout via internal SevenZipEncodedHeaderDecoder.TryParseLayout (same
     validation/codes as TryDecode:21-56);
   - long packedLength = nextHeaderPos - SevenZipSignatureHeader.Size;
     ulong packedLen = (ulong)packedLength;
     if (packPos > packedLen) return InvalidData;
     if (packSize > packedLen - packPos) return InvalidData;
   - if (packSize > int.MaxValue) return NotSupported;  // DO NOT check packPos > int.MaxValue
   - if ((long)packSize > SevenZipMemoryPolicy.ResolveMaxUnpackBytes((long)packSize, options))
       return NotSupported;
   - validate one-folder/one-FolderUnpackSizes shape (TryDecode:70-75) before allocation;
   - byte[] packedRegion = new byte[(int)packSize];
     archive.Position = packedBaseOffset + (long)packPos;
     if (!TryReadFully(archive, packedRegion)) return NeedMoreData;
   - decode via internal TryDecodePackedRegion(streamsInfo, packedRegion, options,
     out decodedHeaderBytes, out header) -> FinishDecode;
   - map SevenZipArchiveReadResult: Ok->Ok, NotSupported->NotSupported,
     NeedMoreInput->NeedMoreData, InvalidData->InvalidData;
   - packedBaseOffset = SevenZipSignatureHeader.Size (32) on Ok.
3. SevenZipEncodedHeaderDecoder:
   - extract TryParseLayout, ValidateFolderShape, FinishDecode;
   - add TryDecodePackedRegion (synthetic SevenZipPackInfo(PackPos: 0, same PackSizes/CRC)
     + same UnpackInfo/SubStreamsInfo -> FinishDecode);
   - existing TryDecode unchanged in signature/order/results (in-memory).
4. No XML doc edits to existing members in this step; no other files.

ACCEPTANCE / DoD:
- new tests pass:
  * ReadHeader_EncodedHeader_RealFixture_MatchesInMemory (fixture must be confirmed
    EncodedHeader via in-memory reader; e.g. solid_a_empty_b_lzma2_d1m_mhc.7z; assert Ok,
    packedBaseOffset==32, header equal to in-memory; 3-arity and 4-arity(Default) equal)
  * ExtractToDirectoryFromStream_EncodedHeader_RealFixture_BytesEqualInMemory
  * ReadHeader_EncodedHeader_HighPackPosBeyondIntMax_Ok (synthetic Stream, packPos =
    int.MaxValue + 100, Copy-coder 9-byte inner header; Ok; no allocation by packPos)
  * ReadHeader_EncodedHeader_PackedRegionOverLimit_RefusedBeforeAllocation (fake seekable
    Stream, packSize=4 MiB, options MaxInMemoryFolderUnpackBytes=1<<20; NotSupported;
    GC allocated delta < 1 MiB; packed region not read)
  * ReadHeader_OptionsOverload_NullOptions_Throws
  * ReadHeader_ExistingThreeArgCallForms_StillCompile (old calls + named args + 4-arity)
- existing tests stay green without edits:
  SevenZipArchiveStreamReader.Tests.cs, SevenZipFolderDecoderStreamToStream.Tests.cs,
  SevenZipListEntriesFromStream.Tests.cs, SevenZipArchiveDecoderExtractFromStream.Tests.cs,
  SevenZipArchiveReaderEncodedHeader*.Tests.cs (in-memory TryDecode unchanged).
- build/test commands:
  git status --short
  git branch --show-current
  git diff --check
  git diff --name-only
  dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release
  dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
    --filter "FullyQualifiedName~SevenZipArchiveStreamReader|FullyQualifiedName~SevenZipFolderDecoderStreamToStream|FullyQualifiedName~SevenZipArchiveDecoderExtractFromStream|FullyQualifiedName~SevenZipListEntriesFromStream|FullyQualifiedName~SevenZipArchiveReaderEncodedHeader"
- final full verification (after all steps): dotnet build LzmaSharp.sln -c Release
  (0 errors / 67 warnings), Core --filter "Category!=HeavyAlloc" (baseline 1974/5/1979 +
  new tests), UI 239/0/0; CheckForOverflowUnderflow off; CRLF; no CJK/kana/hangul.
```

---

## 10. Краткая выжимка (для родителя)

**Вердикт: `SOUND_WITH_CHANGES`.**

- **Перегрузка:** `public static SevenZipArchiveDecodeResult ReadHeader(Stream archive, SevenZipDecodeOptions options, out SevenZipHeader header, out long packedBaseOffset)`; существующая 3-арная сохраняет сигнатуру и делегирует с `Default`. `CS0121` не грозит (арность 4 vs 3; измерено компиляцией/рантайм-биндом). Дополнительно (отдельным шагом) — 3-арная `ListEntriesFromStream(Stream, SevenZipDecodeOptions, out SevenZipListedEntry[])`; `TryDetectStreamEncryption` оставить на `Default`.
- **Обязательный предел:** `packSize` против `SevenZipMemoryPolicy.ResolveMaxUnpackBytes((long)packSize, options)` (политика RES-002; по умолчанию эффективный потолок 1 ГиБ — утверждено владельцем 2026-10-27; поднимается `MaxInMemoryFolderUnpackBytes`). Порядок до аллокации: layout → containment `packPos/packSize` против `packedLength = nextHeaderPos - 32` вычитанием → `packSize <= int.MaxValue` (но **не** `packPos <= int.MaxValue`!) → предел → форма folder'а → `new byte[(int)packSize]`. Измерено: наибольший `packSize` = 192 байта (`aes_lzma2_multifile_pwd_mhe_on.7z`), среди `*_mhc*.7z` — 145 байт; все 19 `EncodedHeader`-фикстур кладут packed-заголовок в конец packed-области (`packPos` > 2 ГиБ у больших архивов). В реальности `*_mhc*.7z` — 72 файла, из них 14 `EncodedHeader` (плюс 5 не-`mhc`), а не 77/45, как в пакете/M6.
- **Разбиение:** (1) `SevenZipArchiveStreamReader.cs` + `SevenZipEncodedHeaderDecoder.cs` + новый тест-файл (поведение + bounded EncodedHeader); (2) `SevenZipArchiveDecoder.cs:1500` — проброс `options` + тест; (3) `SevenZipArchiveDecoder.ExtractionPlan.cs` — `ListEntriesFromStream` overload + тест; (4) XML-доки `SevenZipArchiveStreamReader.cs` + `SevenZipDecodeOptions.cs` (doc-only); (5) `docs/SDL.md` (doc-only). Каждый шаг ≤2 production-файла, своя приёмка.
- **Топ-3 риска:** (1) копирование in-memory guard'а `packPos > int.MaxValue` — потоковый маршрут перестанет открывать архивы > 2 ГиБ со сжатым заголовком (а он всегда в конце packed-области по измерению); (2) containment против `archive.Length` вместо `nextHeaderPos - 32` или проверка предела после аллокации — паритет с in-memory нарушен / новая аллокация по недоверенному размеру; (3) наивное переиспользование `TryDecode` с полным буфером `packPos+packSize` (аллокация по недоверенному `packPos`) либо с регионом без синтетического `PackPos = 0` (ложный `InvalidData`), а также тест отказа до аллокации, упёршийся в ~1 ГиБ вместо маленького явного `MaxInMemoryFolderUnpackBytes` (4 МиБ) / м6-маркера конца LZMA2.
