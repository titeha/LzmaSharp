# C3c — отчёт исполнителя (RES-001, `SevenZipFilesInfoReader`)

> Версия 2 контракта (2026-10-27). Отчёт пишется инкрементально, статус — первым.
> НЕ коммитить, НЕ пушить.

## 1. STATUS

DONE (шаг выполнен с чистого состояния `91eb420`, версия 2 контракта, все критерии приёмки пройдены)

## 2. TASK

C3c — четыре проверки до аллокации по недоверенному `fileCount` в `SevenZipFilesInfoReader`
(`TryParseNames`, `TryParseCrcDigest`, `TryParseTimeProperty`, `TryParseWinAttribProperty`).
Базовый код отказа — `InvalidData`; в MTime/WinAttrib приоритет `NotSupported` для
`External != 0` сохранён условным кодом. 9 новых тестов (6 RED + 3 граничных).

## 3. CHANGED FILES (`git diff --numstat`, HEAD `91eb420`)

```
38	0	src/Lzma.Core/SevenZip/Reading/SevenZipFilesInfoReader.cs
175	0	tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipFilesInfoReaderNegativeMetadata.Tests.cs
```

Ровно два файла allowlist; в тесте только добавления (175/−0), существующие тесты не тронуты.

## 4. VERIFICATION

### 4.0 Baseline (чистый HEAD `91eb420`)

- Ветка `fix/sec004-resource-budgets`, worktree чист.
- `dotnet build src/Lzma.Core -c Release -t:Rebuild` → **0 ошибок / 62 предупреждения**
  (warning CS1570 в Lzma1 — исходные, не мои; полное дерево = 67 по контракту).
- `dotnet test ... --filter "FullyQualifiedName~SevenZipFilesInfoReader"` → **37 passed /
  0 skipped / 0 failed**, включая исходные:
  - `TryRead_MTimeExternalData_ЭтоNotSupported` (вход `[0x01,0x01]`, `fileCount=1` → `NotSupported`)
  - `TryRead_WinAttribExternalData_ЭтоNotSupported` (вход `[0x01,0x01]`, `fileCount=1` → `NotSupported`)
- Номера строк в production-файле совпадают с контрактом: `:276` (names), `:325` (crc),
  `:391/397` (mtime), `:434` (mtime external), `:472/478` (winattrib), `:513` (winattrib external).

### 4.1 Шаг 3–4: тест 7.1 №1 (имена) + проверка §5.1

- Добавлен приватный хелпер `BuildFilesInfoVarCount` (varint через `SevenZipEncodedUInt64.TryWrite`).
- Тест `TryRead_Имена_ОгромныйСчётчик_КороткийХвост_НеАллоцирует`: вход
  `BuildFilesInfoVarCount(8_000_000UL, Property(Name, [0x00,0x41,0x00]))`.
- **RED (до проверки):** `InvalidData`, `consumed=0`, дельта аллокаций **64 000 160 байт**
  (`string[8_000_000]` ≫ 1 МиБ) — текст падения: «Аллокация 64000160 байт превышает допустимый
  предел 1 048 576».
- Внёс проверку §5.1 (`(ulong)fileCount * 2UL > (ulong)nameBytes.Length`) до `new string[fileCount]`
  (`:276`), комментарий дословно как в контракте (текст выровнен с контрактом байт-в-байт).
- **GREEN:** тест №1 пройден. `dotnet test ... --filter "FullyQualifiedName~SevenZipFilesInfoReader"`
  → **38 passed / 0 skipped / 0 failed** (было 37), новых падений нет.
- Ветка MTime/WinAttrib `NotSupported` пока не тронута; проверка §5.1 их не затрагивает.

### 4.2 Шаг 5: тест 7.1 №2 (CRC) + проверка §5.2

- Тест `TryRead_Crc_ОгромныйСчётчик_Неопределённые_НеАллоцирует`: вход
  `BuildFilesInfoVarCount(64_000_000UL, Property(Crc, [0x00]))`, AllAreDefined=0.
- **RED (до проверки):** `InvalidData`, `consumed=0`, дельта аллокаций **64 000 024 байт**
  (`bool[64_000_000]`).
- Внёс проверку §5.2 (`minRequired = 1 + 4*fileCount | 1 + ceil(fileCount/8)`) до
  `new bool[fileCount]` (`:325`), комментарий дословно как в контракте.
- **GREEN:** тест №2 пройден. `SevenZipFilesInfoReader*` → **39 passed / 0 skipped** (было 38).

### 4.3 Шаг 6: тесты 7.1 №3/№4 (MTime) + проверка §5.3

- Тест `TryRead_MTime_ОгромныйСчётчик_Неопределённые_НеАллоцирует` (№3): вход
  `Property(MTime, [0x00,0x00])`, AllAreDefined=0 → ожидается `InvalidData`.
- Тест `TryRead_MTime_ОгромныйСчётчик_ВнешниеДанные_НеАллоцирует_НоНеSupported` (№4): вход
  `Property(MTime, [0x01,0x01])`, AllAreDefined=1, External≠0 → ожидается `NotSupported`
  (обязательная защита приоритета).
- **RED (до проверки):** оба падают по дельте аллокаций **64 000 024 байт** (`bool[64_000_000]`);
  коды результата в исходном коде уже верны — дискриминирующее утверждение — аллокация.
- Внёс проверку §5.3 до `new bool[fileCount]` (`:397`): `minRequired = 2 + 8*fileCount | 2 +
  ceil(fileCount/8)`; возврат условный — `NotSupported`, если `allAreDefined==1 && payload[1]!=0`
  (байт External доступен после проверки `payload.Length < 2` на `:391`), иначе `InvalidData`.
- **GREEN:** тесты №3/№4 пройдены (2). `SevenZipFilesInfoReader*` → **41 passed / 0 skipped**
  (было 39). Оба существующих `…ExternalData_ЭтоNotSupported` — **зелёные** (2/2): приоритет
  `NotSupported` для External≠0 сохранён, коды отказов не изменены.

### 4.4 Шаг 8: три граничных теста §7.2 (защита от ложных отказов)

- `TryRead_Имена_РовноНаГранице_НеОтклоняется`: `fileCount=2`, `Name=[0x00,0x00,0x00,0x00,0x00]`
  (2 пустые имена), `nameBytes.Length=4=2*fileCount` ровно → `Ok`, `names=["",""]`.
- `TryRead_Crc_РовноНаГранице_НеОтклоняется`: `fileCount=1`, `Crc=[0x01,0x44,0x33,0x22,0x11]`,
  длина `1+4*1` ровно → `Ok`.
- `TryRead_Имена_НаЭлементБольшеГранице_ЭтоInvalidData`: `fileCount=3`, те же 4 байта
  `nameBytes` → `3*2=6 > 4` → `InvalidData` (доказывает отсутствие лишнего запаса в условии).
- Важно: на `Ok` `consumed` равен длине заголовка (`bytes.Length=10`), а не 0 — утверждение
  `consumed==0` применимо только к отрицательным тестам; в граничных заменено на
  `consumed == bytes.Length`.
- **GREEN:** все 3 пройдены. `SevenZipFilesInfoReader*` → **46 passed / 0 skipped** (было 41,
  +9 новых к базовым 37). Новых падений нет.

### 4.5 Шаг 9–13: полная верификация

- **Шаг 9, точечная регрессия** (`SevenZipFilesInfoReader|SevenZipArchiveReader|SevenZipHeaderReader`):
  **124 passed / 0 skipped / 0 failed**.
- **Шаг 10, полный прогон `Lzma.Core.Tests`:** **1799 passed / 5 skipped / 1804** (базовые 1790 +
  9 новых = 1799; 1795 + 9 = 1804) — в точности как в контракте.
- **Шаг 11, `Lzma.Ui.Tests`:** **239 passed / 0 skipped / 0 failed**.
- **Шаг 12, `dotnet build -c Release -t:Rebuild`:** **0 ошибок / 67 предупреждений** (≤67).
- **Шаг 13, `git status --short` / `git diff --numstat`:** изменены ровно два файла allowlist —
  `src/Lzma.Core/SevenZip/Reading/SevenZipFilesInfoReader.cs` (+38/−0) и
  `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipFilesInfoReaderNegativeMetadata.Tests.cs`
  (+175/−0; только добавления, существующие тесты не тронуты). Ветка `fix/sec004-resource-budgets`,
  HEAD `91eb420`, коммитов и пушей нет.

## 5. SELF REVIEW

- **Дифф = четыре проверки (+комментарии)** в production-файле, каждая дословно по §5.1–§5.4, каждая
  поставлена **до** аллокации (`:276`, `:325`(→331), `:397`(→415), `:478`(→519)); **+ один новый
  приватный хелпер** `BuildFilesInfoVarCount` (`:387`) в тесте. Других правок нет (`git diff`
  выше).
- **Арифметика в `long`** везде, включая `((long)fileCount + 7) / 8` в четырёх проверках; пределы
  CRC/MTime/WinAttrib посчитаны в `long` (`1L/2L`, `4L/8L`).
- **Шесть RED показано текстом падения по дельте аллокаций**, каждый до внесения своей проверки:
  имён `64 000 160` Б, CRC `64 000 024` Б, MTime (both) `64 000 024` Б, WinAttrib (both)
  `64 000 024` Б — все ≫ 1 МиБ; после проверки дельта < 1 МиБ (тесты GREEN). Имена/CRC — по
  отдельности; MTime/WinAttrib — парой (код результата уже верен, дискриминирует аллокация).
- **Приоритет `NotSupported` для External ≠ 0 сохранён:** тесты №4 и №6 зелёны И два существующих
  `…ExternalData_ThisNotSupported` зелёны без изменений (код отказа выбран условным
  `allAreDefined == 1 && payload[1] != 0 ? NotSupported : InvalidData`; `payload[1]` доступен, т.к.
  `payload.Length < 2` проверена на `:391`).
- **Код отказа в остальных случаях — `InvalidData`** (не `NeedMoreInput`): reader не в потоковом
  маршруте, каркас `:81`–`:82` уже гарантирует присутствие payload — обоснование в §4 контракта.
- **Остаточное ограничение (§6) отражено честно:** аллокации ограничены линейно длиной payload,
  но разрежённые массивы значений (`new uint[fileCount]`/`new ulong[fileCount]`, `TryParseEmpty*) — сохраняют коэффициент до 32× (CRC/WinAttrib) и 64× (MTime); сжатый EncodedHeader — зона C4/C8.
- **`int.MaxValue` не запускался** ни в каком тесте (запрет контракта); доказательство — тесты на
  8/64 млн (тот же путь кода).
- Орфография комментариев выровнена с контрактом байт-в-байт («завершается», «Алокация» и т.п.).

## 6. NEXT ACTION

Шаг C3c завершён и прошёл все критерии приёмки. Передать дифф тимлиду на приёмку (коммит/приёмку
делает тимлид, исполнитель не коммитит и не пушит).

