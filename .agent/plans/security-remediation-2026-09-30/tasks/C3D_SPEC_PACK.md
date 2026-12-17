# C3d — автономный контракт микрошага (RES-001, `SevenZipUnpackInfoReader`)

> **Версия 2 (2026-10-27).** Версия 1 предлагала admission-проверки с возвратом `NeedMoreInput`;
> исполнитель обнаружил, что проверка A ломает два существующих теста (на коротком, но заведомо
> повреждённом хвосте исходный код возвращает `InvalidData` раньше, чем кончается вход), и вернул
> `BLOCKED` с откатом — тимлид воспроизвёл падение независимо. Конструкция заменена на «ёмкостное
> ограничение» (`Math.Min` от счётчика и выводимой из входа границы): классификация отказов не
> меняется вовсе. Переписаны §§5–11; §§1–4 (состояние, allowlist, дефект, что не проверять) не изменились
> по сути, но §4 дополнен. Тесты исполнителя из версии 1 сохраняются и остаются валидными.

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила (роль, запреты,
> формат отчёта) — как в `tasks/C3A_SPEC_PACK.md` §§1, 7–10 и `tasks/C3C_SPEC_PACK.md` §§8–9.
> Исполнитель НЕ коммитит и НЕ пушит; отчёт — `.agent/reports/C3D_EXECUTOR_REPORT.md`.
>
> **Соответствие нумерации задания:** это подшаг **C3b** из `tasks/C_SEC004_SEC010_BUDGETS.md`
> (`SevenZipUnpackInfoReader`); в плане фазы C он четвёртый по счёту, поэтому обозначен C3d.
> Шаги C3a (PackInfo, `ac08c03`), C3b (SubStreams, `91eb420`), C3c (FilesInfo, `9fb4473`) закрыты.

## 1. Состояние репозитория

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-resource-budgets     (уже активна, переключаться НЕ нужно)
HEAD:     9fb4473
Worktree: чист до начала работы
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений (полное дерево),
          dotnet build src/Lzma.Core -c Release → 62 предупреждения
          Lzma.Core.Tests → 1799 passed / 5 skipped / 1804
          Lzma.Ui.Tests   → 239 passed / 0 skipped
```

## 2. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Reading/SevenZipUnpackInfoReader.cs
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipUnpackInfoReader.Tests.cs
```

## 3. Дефект (RES-001) и четыре точки

`SevenZipUnpackInfoReader.TryRead(ReadOnlySpan<byte> input, …)` разбирает блок UnpackInfo.
Счётчики читаются из недоверенного заголовка как varint и проверяются только на `> int.MaxValue`,
после чего по ним выделяются массивы — до проверки того, способен ли вход описать столько элементов:

```text
:56   int numFolders = (int)numFoldersU64;              (guard :54 → NotSupported)
:65   SevenZipFolder[] folders = new SevenZipFolder[numFolders];        ← ТОЧКА A (класс ⇒ 8 Б/слот)
:81   int numCoders = (int)numCodersU64;                (guard :79)
:83   SevenZipCoderInfo[] coders = new SevenZipCoderInfo[numCoders];    ← ТОЧКА B (класс ⇒ 8 Б/слот)
:176  int numBindPairs = (int)numBindPairsU64;          (guard :174; numBindPairs = totalOutStreams − 1)
:178  SevenZipBindPair[] bindPairs = new SevenZipBindPair[numBindPairs]; ← ТОЧКА C (record struct
                                                                          из двух ulong ⇒ 16 Б/слот)
:206  int numPackedStreams = (int)numPackedStreamsU64;  (= totalInStreams − numBindPairs, guard :204)
:256  packedStreamIndices = new ulong[numPackedStreams];                ← ТОЧКА D (ветвь ≥ 2; 8 Б/слот)
```

Любая из четырёх точек при `fileCount`-подобном счётчике до `int.MaxValue` даёт выделение
от 2 до 16 ГиБ из заголовка в несколько десятков байт: `totalInStreams`/`totalOutStreams`
накапливаются из объявлений кодеров (`:163`–`:164`), где одно значение `numOutStreams`
кодируется пятью байтами, а задаёт размер массива в гигабайты.

## 4. Что НЕ нужно проверять (вывод тимлида — привести в отчёте своими словами)

Три аллокации в этом файле уже ограничены входом, проверки там **избыточны** и вносить их нельзя
(минимальность шага):

```text
:220  bool[] isBoundIn = new bool[totalIn]     — ветвь numPackedStreams == 1, значит
      totalInStreams − numBindPairs == 1, то есть totalIn == bindPairs.Length + 1; массив
      bindPairs к этому моменту уже выделен и заполнен из входа (≥ 2 байта на пару),
      поэтому totalIn ограничен длиной входа автоматически.
:291  new ulong[numFolders][]                  — выполняется ПОСЛЕ цикла по папкам: каждая папка
      уже разобрана и потребила минимум 3 байта, значит numFolders ≤ input.Length.
:299  new ulong[outCount] (outCount = NumOutStreams папки) — чтобы дойти сюда, вход обязан
      содержать numBindPairs = outCount − 1 пар, каждая ≥ 2 байта, значит outCount ≤ input.Length/2 + 1
      и массив ≤ ~4×input.Length. Дополнительно: сразу за аллокацией идёт цикл чтения outCount
      varint-размеров (≥ 1 байт каждый), который при нехватке сам вернёт NeedMoreInput.
```

## 5. Четыре правки (версия 2 — «ёмкостное ограничение» вместо «отклонения»)

**Почему конструкция изменена (дефект версии 1, найден исполнителем и подтверждён тимлидом).**
Версия 1 ставила перед каждой аллокацией проверку, возвращающую `NeedMoreInput`, когда заявленный
счётчик не может быть описан оставшимся входом. Но такая проверка стоит ДО разбора элементов и
перехватывает более точную классификацию: на коротком, но заведомо повреждённом хвосте исходный код
успевает вернуть `InvalidData` (например `numCoders == 0` или `codecIdSize == 0` при `numFolders = 1`),
а новая проверка возвращала `NeedMoreInput`. Факт: с проверкой A падали два существующих теста
`TryRead_NumCodersIsZero_ReturnsInvalidData_AndConsumesNothing` и
`TryRead_MethodIdSizeIsZero_ReturnsInvalidData_AndConsumesNothing`
(`Expected: InvalidData / Actual: NeedMoreInput`) — воспроизведено тимлидом независимо.

Версия 2 классификацию не меняет вовсе: вместо отказа ограничивается **ёмкость** массива той
величиной, которую вход способен описать. Разбор идёт прежним путём и возвращает прежние коды;
просто гигантский массив по недоверенному счётчику больше не выделяется.

Каждая правка — одна строка, арифметика целочисленная, `Math.Min` от двух `int`:

### 5.A `:65`

```csharp
    SevenZipFolder[] folders = new SevenZipFolder[Math.Min(numFolders, (input.Length - cursor) / 3)];
```

Основание: каждая папка, разбор которой не завершился ранним возвратом, потребляет минимум 3 байта —
varint `numCoders` (≥ 1), `mainByte` (1), `MethodID` (`codecIdSize ≥ 1`, ноль отклоняется в `:99`).

### 5.B `:83`

```csharp
      SevenZipCoderInfo[] coders = new SevenZipCoderInfo[Math.Min(numCoders, (input.Length - cursor) / 2)];
```

Основание: каждый кодер потребляет минимум 2 байта — `mainByte` и один байт `MethodID`.

### 5.C `:178`

```csharp
      SevenZipBindPair[] bindPairs = new SevenZipBindPair[Math.Min(numBindPairs, (input.Length - cursor) / 2)];
```

Основание: каждая bind pair — два varint, минимум 2 байта. `SevenZipBindPair` — `readonly record
struct` из двух `ulong`, то есть 16 байт на слот (до ~32 ГиБ при счётчике близком к `int.MaxValue`).

### 5.D `:256`

```csharp
        packedStreamIndices = new ulong[Math.Min(numPackedStreams, input.Length - cursor)];
```

Основание: каждый индекс packed-потока — один varint, минимум 1 байт.

## 6. Инвариант безопасности (обязательно привести в отчёте своими словами)

Ёмкостное ограничение безопасно, только если массив не может оказаться меньше числа фактически
записанных элементов. Инвариант: **запись в элемент с индексом `k` происходит лишь после того, как
разбор потребил минимум `(k+1) × N` байт** (N = 3 для папок, 2 для кодеров и bind pair, 1 для
индексов), а ёмкость вычислена как `остаток / N` в момент аллокации. Следовательно:

- если разбор дошёл до записи индекса `k`, то `k + 1 ≤ остаток / N ≤ ёмкость` — выхода за границы нет;
- если цикл по счётчику завершён полностью, то `счётчик ≤ остаток / N`, значит `Math.Min` вернул
  сам счётчик и длина массива равна заявленной — весь последующий код
  (`folders[f].NumOutStreams`, `bindPairs.Length`, `SevenZipFolder(Coders: coders, …)`) видит
  массив прежней длины;
- если вход короче, цикл возвращает свой прежний код (`NeedMoreInput`/`InvalidData`) до записи
  в несуществующий элемент.

Отдельно: классификация отказов не изменилась ни на одном пути, поэтому §6 версии 1
(про узкую подмену кодов) больше не действует и в отчёт не переносится.

**Правило исполнителя прежнее:** если после правки падает существующий тест — НЕ менять тест,
откатить production-файл (`git checkout -- <файл>`) и вернуть `BLOCKED` с фактами.

## 7. Проверка, уже выполненная тимлидом (с честной сборкой)

Тимлид внёс ровно эти четыре правки, собрал **тестовый проект** (`dotnet build
tests/Lzma.Core.Tests -c Release`, чтобы свежая `Lzma.Core.dll` скопировалась в выход тестов)
и прогнал на HEAD `9fb4473` с тестами исполнителя в worktree:

```text
два ранее падавших теста (NumCodersIsZero, MethodIdSizeIsZero) → 2 passed
все тесты SevenZipUnpackInfoReaderTests (15 существующих + 5 новых) → 20 passed / 0 failed
полный Lzma.Core.Tests → 1804 passed / 5 skipped / 1809
Lzma.Ui.Tests          → 239 passed / 0 skipped
dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений (= baseline)
```

После чего production-файл откачен к HEAD (`git diff --quiet HEAD` — чисто), тесты исполнителя
(+161 строка) сохранены в worktree.

**Важно для исполнителя (ловушка верификации, в которую попал тимлид):** прогон с `--no-build`
после сборки ТОЛЬКО `src/Lzma.Core` использует устаревшую копию `Lzma.Core.dll` из выхода тестов
(`artifacts/bin/Lzma.Core.Tests/release/`) и даёт ложно-зелёный результат. Перед любым прогоном
с `--no-build` собирать именно тестовый проект либо запускать `dotnet test` без `--no-build`.

## 8. Тесты

Тесты исполнителя из версии 1 контракта **оставляются без изменений** — они уже в worktree
(+161 строка, 4 RED + 1 граничный, только добавления) и различают ровно ту же аллокацию:
с ёмкостным ограничением дельта `GC.GetAllocatedBytesForCurrentThread()` падает ниже 1 МиБ,
а коды результата (`NeedMoreInput`) не меняются.

Что осталось сделать по тестам: ничего нового не добавлять. Если при повторном прогоне какой-то
из четырёх RED-тестов окажется зелёным ДО правки — это значит, что правка уже применена или
сборка нечестная: остановить работу и вернуть `BLOCKED` с фактами.

## 9. Порядок работы (каждый пункт — факт для отчёта)

1. Убедиться, что production-файл чист: `git diff --quiet HEAD -- src/Lzma.Core/SevenZip/Reading/SevenZipUnpackInfoReader.cs`
   (echo-код 0), а тестовый файл содержит пять новых тестов исполнителя.
2. Повторно зафиксировать RED: прогнать четыре RED-теста ДО правки, **собрав тестовый проект**
   (`dotnet build tests/Lzma.Core.Tests -c Release`), и привести в отчёте тексты падений с дельтами
   аллокаций (ожидаемо ~64 МиБ на каждый).
3. Внести правку §5.A → прогнать четыре RED-теста и два теста
   `TryRead_NumCodersIsZero…` / `TryRead_MethodIdSizeIsZero…` → все зелёные.
4. Внести §5.B, §5.C, §5.D по одной, после каждой — прогон
   `--filter "FullyQualifiedName~SevenZipUnpackInfoReader"`.
5. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipUnpackInfoReader|FullyQualifiedName~SevenZipArchiveReader|FullyQualifiedName~SevenZipStreamsInfoReader|FullyQualifiedName~SevenZipHeaderReader|FullyQualifiedName~SevenZipFilesInfoReader|FullyQualifiedName~SevenZipSubStreamsInfoReader|FullyQualifiedName~SevenZipPackInfoReader"`
6. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать 1804 / 5 / 1809.
7. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → ожидать 239 / 0 / 0.
8. `dotnet build -c Release -t:Rebuild` → 0 ошибок, предупреждений не больше 67.
9. `git status --short`, `git diff --numstat` → ровно два файла allowlist; в production-файле
   четыре изменённые строки и ни одной добавленной/удалённой строки сверх них.
10. Отчёт `.agent/reports/C3D_EXECUTOR_REPORT.md` обновить (версия 2), статус первым.
    НЕ коммитить, НЕ пушить.

## 10. Критерии приёмки тимлида

- В production-диффе ровно четыре строки с `Math.Min(...)`, других правок нет; точки `:220`, `:291`,
  `:299` не тронуты (обоснование — в §4).
- Четыре RED показаны текстом падения по дельте аллокаций, снятым **до** правки и на честно
  собранном тестовом проекте.
- Два существующих теста `…NumCodersIsZero…` и `…MethodIdSizeIsZero…` зелёные без изменений в них.
- Инвариант из §6 пересказан в отчёте своими словами (приёмка проверяет понимание, а не копию).
- Полный прогон: 1804 / 5 / 1809; UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- Публичный API не изменён; новых `public`/`internal` членов в production-диффе нет.

## 11. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «аллокация по недоверенному счётчику ограничена объёмом, который вход способен описать»,
«классификация отказов не изменена», «предел выводится из формата». Ответ, комментарии и имена
тестов — на русском; код и идентификаторы — как в проекте.
