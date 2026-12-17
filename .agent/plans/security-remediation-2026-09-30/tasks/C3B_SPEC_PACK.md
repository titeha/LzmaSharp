# C3b — автономный контракт микрошага (RES-001, `SevenZipSubStreamsInfoReader`)

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила шага
> (роль, запреты, формат отчёта, критерии приёмки) идентичны `tasks/C3A_SPEC_PACK.md` §§1, 7–10 —
> прочитай и их. Исполнитель НЕ коммитит и НЕ пушит; отчёт — `.agent/reports/C3B_EXECUTOR_REPORT.md`.
>
> **Соответствие нумерации задания:** этот шаг = подшаг **C3a** из
> `tasks/C_SEC004_SEC010_BUDGETS.md` (`SevenZipSubStreamsInfoReader`). В плане фазы C он идёт
> вторым (обозначен C3b), потому что первым был выполнен `SevenZipPackInfoReader` — он оказался
> наименьшим (одна незащищённая аллокация) и уже закрыт коммитом `ac08c03`.

## 1. Состояние репозитория

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-resource-budgets     (уже создана и активна, переключаться НЕ нужно)
HEAD:     ac08c03
Worktree: чист до начала работы
Baseline: build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1787 passed / 5 skipped / 1792
```

## 2. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipSubStreamsInfoReader.Tests.cs
```

Если нужный хелпер для сборки входа (`CreateUnpackInfo`) есть только в другом файле тестов
SubStreamsInfo — НЕ менять allowlist: вернуть `BLOCKED` с указанием, где лежит хелпер.

## 3. Дефект (RES-001) и точное место

`SevenZipSubStreamsInfoReader.TryRead(ReadOnlySpan<byte> src, SevenZipUnpackInfo unpackInfo, out …)`
разбирает блок SubStreamsInfo. Число подпотоков на папку читается из недоверенного заголовка
как varint и проверяется только на `> int.MaxValue`:

```text
:145  if (n > int.MaxValue) → NotSupported          (блок kNumUnPackStream)
:181  if (n > int.MaxValue) → NotSupported          (ветвь kSize)
:196  int streams = (int)n;
:197  var sizes = new ulong[streams];                ← аллокация без проверки доступного входа
:199  if (streams == 1) { sizes[0] = folderTotal; … continue; }
:206  for (int i = 0; i < streams - 1; i++)          ← читает streams−1 varint-размеров из src[offset..]
```

Последствие: заголовок из ~13 байт может заявить 8 000 000 подпотоков (а предел — `int.MaxValue`,
то есть до ~16 ГиБ на `ulong[]`) ⇒ выделение до 16 ГиБ и `OutOfMemoryException` наружу вместо
контролируемого отказа. Аллокация происходит ДО чтения размеров, поэтому нехватка входа
обнаруживается уже после выделения.

Остальные аллокации файла (`:46`, `:84`, `:169`, `:291`) идут по `folderCount`, который ограничен
уже разобранным `unpackInfo`, — **их не трогать**.

## 4. Целевое поведение (вывод предела сделан тимлидом, менять нельзя)

В блоке `kSize` для каждой папки при `streams ≥ 2` код читает ровно `streams − 1` размеров, каждый
из которых кодируется `SevenZipEncodedUInt64` и занимает **минимум один байт**. Следовательно
заявленное число подпотоков обязано удовлетворять условию `streams − 1 ≤ src.Length − offset`;
иначе нужных байт во входе ещё нет. При `streams == 1` размеры не читаются вовсе (размер берётся
из `folderTotal`), а аллокация — один элемент, поэтому проверка не нужна.

Требования к правке:

- Ровно одна проверка, поставленная **перед** `var sizes = new ulong[streams];` (после
  `int streams = (int)n;`).
- Результат — **`NeedMoreInput`**, а не `InvalidData`: reader работает и в потоковом маршруте, где
  `src` бывает частичным буфером; на конце потока `NeedMoreInput` штатно становится терминальным
  отказом. `InvalidData` отверг бы легитимный архив, у которого размеры ещё не дочитаны.
- Сравнение без риска переполнения, например
  `if (streams >= 2 && (ulong)(streams - 1) > (ulong)(src.Length - offset))`.
- Стиль отказа — как в этом файле: перед `return` обнулить выходы
  (`subStreamsInfo = null; bytesConsumed = 0;`).
- Короткий комментарий на русском с обоснованием (минимум один байт на размер; проверка до
  аллокации; `NeedMoreInput` ради потокового маршрута).
- Публичный API, сигнатуры, порядок полей и семантику существующих ветвей не менять.

## 5. Тесты (добавить в `SevenZipSubStreamsInfoReader.Tests.cs`)

Стиль файла: xUnit v3, `[Fact]`, вход собирается литералом `byte[]`, `unpackInfo` — существующим
хелпером `CreateUnpackInfo(folderUnpackSize: …)`. Имена тестов — на русском, в манере файла.

### Тест 1 — RED-доказательство (безопасно запускать ДО фикса)

- Вход: `SevenZipNid.SubStreamsInfo`, `SevenZipNid.NumUnpackStream`, varint `8_000_000`
  (длинная форма: `0xFF` + 8 байт little-endian — при необходимости добавить приватный хелпер
  кодирования в этот же тестовый файл), `SevenZipNid.Size`, и **ни одного** байта размеров,
  без `End`. `unpackInfo` — одна папка с ненулевым `folderUnpackSize`.
- Измерить выделение: `GC.GetAllocatedBytesForCurrentThread()` до и после вызова `TryRead`.
- Утверждения: результат `SevenZipSubStreamsInfoReadResult.NeedMoreInput`; `bytesConsumed == 0`;
  `subStreamsInfo` равен `null`; дельта аллокаций `< 1_048_576` байт (сообщение утверждения должно
  печатать фактическую дельту).
- **Ожидаемый RED:** до фикса код результата уже `NeedMoreInput` (размеры не найдутся), поэтому
  тест падает ИМЕННО по дельте аллокаций: `8_000_000 × 8 = 64 000 000` байт ≫ 1 МиБ. Текст падения
  обязательно привести в отчёте. После фикса дельта ≈ 0.
- Значение 8 000 000 выбрано намеренно: 64 МиБ доказывают дефект, но не роняют машину.

### Тест 2 — предельный счётчик (запускать ТОЛЬКО ПОСЛЕ фикса)

- Тот же вход, но varint = `int.MaxValue`. Утверждения: `NeedMoreInput`, `bytesConsumed == 0`,
  `subStreamsInfo == null`, исключений нет.
- **ЗАПРЕЩЕНО запускать до внесения фикса**: код попытается выделить `ulong[int.MaxValue]` ≈ 16 ГиБ.
  В отчёте честно указать, что RED для теста 2 не воспроизводился намеренно, а доказательство даёт
  тест 1 (тот же путь кода).

### Тест 3 — позитивный контроль (что предел не ломает легитимный разбор)

- Взять существующий сценарий файла с `NumUnpackStream = 3` и двумя размерами
  (`TryRead_Читает_NumUnpackStream_И_Size_И_Вычисляет_ПоследнийРазмер`) и добавить его вариант,
  собранный байт-в-байт так же, но с **полным** набором байтов: утвердить `Ok`, ожидаемое число
  подпотоков и суммы размеров. Цель — доказать, что проверка не срабатывает, когда вход полный.
- Существующие тесты не изменять.

### Запреты по тестам

Не выделять гигабайты, не создавать fixture-файлы, не использовать wall-clock-утверждения
(`Stopwatch`, `Thread.Sleep`), не менять ожидаемые значения существующих тестов.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipSubStreamsInfoReader.cs` (ветвь `kSize`, строки ~160–215) и тестовый файл.
2. Baseline: `dotnet build src/Lzma.Core -c Release` — записать число предупреждений.
3. Написать ТОЛЬКО тест 1; проверить, что фильтр выбирает ровно его:
   `dotnet test tests/Lzma.Core.Tests -c Release --filter "FullyQualifiedName~<имя теста 1>" --list-tests`
   затем запустить без `--list-tests` и зафиксировать RED (имя, текст падения, дельта аллокаций).
4. Внести одну проверку (раздел 4).
5. Перезапустить тест 1 → GREEN. Добавить тесты 2 и 3 → все три GREEN.
6. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipSubStreamsInfoReader|FullyQualifiedName~SevenZipArchiveReader|FullyQualifiedName~SevenZipStreamsInfoReader"`
7. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` — ожидать
   1790 passed / 5 skipped / 0 failed (1787 baseline + 3 новых).
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` — ожидать 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` — 0 ошибок, предупреждений не больше 67.
10. `git status --short`, `git diff --numstat` — изменены ровно два файла allowlist.
11. Отчёт `.agent/reports/C3B_EXECUTOR_REPORT.md` по форме `C3A_SPEC_PACK.md` §8 (статус первым,
    писать инкрементально). НЕ коммитить, НЕ пушить.

## 7. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «устранена аллокация по недоверенному счётчику до проверки доступного входа»,
«предел выводится из длины входа», «отказ остаётся контролируемым результатом».
Ответ, комментарии и имена тестов — на русском; код и идентификаторы — как в проекте.
