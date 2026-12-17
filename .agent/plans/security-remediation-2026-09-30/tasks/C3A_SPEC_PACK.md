# C3a — автономный контракт микрошага (RES-001, `SevenZipPackInfoReader`)

> Этот файл самодостаточен: его можно передать исполнителю в отдельной сессии/окне без другого
> контекста.
>
> **Соответствие нумерации задания (отклонение зафиксировано, не тихое):** в
> `tasks/C_SEC004_SEC010_BUDGETS.md` этот файл входит в подшаг **C3c** (пара
> `SevenZipFilesInfoReader` + `SevenZipPackInfoReader`). По итогам C0 он вынесен ВПЕРЁД и
> сужен до одного `SevenZipPackInfoReader`, потому что здесь ровно одна незащищённая аллокация
> (`:82`), а CRC-ветви уже ограничены — это наименьший и наиболее проверяемый шаг для
> квалифицирования локальной модели. Оставшаяся часть C3c (`SevenZipFilesInfoReader`) и
> подшаги C3a/C3b задания идут следующими. Исполнитель НЕ коммитит и НЕ пушит — изменения остаются в worktree, приёмку и коммит
> делает тимлид. Отчёт исполнителя — в `.agent/reports/C3A_EXECUTOR_REPORT.md`.

## 1. Роль и рамки

- Роль: исполнитель одного микрошага security-фикса. Шаг механический, контракт точный.
- Один шаг = одна причина изменения = один предел = одна аллокационная точка.
- Отклонение от allowlist или от целевого поведения ⇒ остановиться и вернуть `BLOCKED` с причиной.
- Коммиты, push, смена ветки, удаление файлов, установка пакетов — **запрещены**.

## 2. Состояние репозитория (проверено тимлидом 2026-10-26)

```text
Путь:            W:\Projects\Windows\LzmaSharp  (вbash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:           fix/sec004-resource-budgets   (уже создана, переключаться НЕ нужно)
HEAD:            cd89113
Worktree:        чист до начала работы
Проект:          LzmaSharp — 100% managed (без unsafe и P/Invoke) библиотека 7z/LZMA/ZIP для .NET
Сборка:          dotnet build -c Release (0 ошибок / 67 предупреждений на полном дереве = baseline)
Тесты:           dotnet test tests/Lzma.Core.Tests -c Release  → 1785 passed / 5 skipped / 1790 (baseline)
```

## 3. Allowlist (ровно два файла, другие трогать нельзя)

```text
src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipPackInfoReaderNegative.Tests.cs
```

## 4. Дефект (RES-001) и его граница

`SevenZipPackInfoReader.TryRead` разбирает блок PackInfo заголовка 7z из `ReadOnlySpan<byte>`.
Число упакованных потоков `numPackStreams` читается из недоверенного заголовка и проверяется только
на `> int.MaxValue`. После этого по заявленному счётчику выделяется массив — **до** проверки того,
что вход вообще содержит столько элементов:

```text
:53   if (numPackStreamsU64 > int.MaxValue)
:54     return SevenZipPackInfoReadResult.NotSupported;
:55   int numPackStreams = (int)numPackStreamsU64;
...
:77   if (nid == SevenZipNid.Size)
:78   {
:79     if (haveSizes) // Повторный блок Size не ожидаем.
:80       return SevenZipPackInfoReadResult.InvalidData;
:81
:82     sizes = new ulong[numPackStreams];          ← аллокация без проверки доступного входа
:83     for (int i = 0; i < numPackStreams; i++)
:84     {
:85       rr = SevenZipEncodedUInt64.TryRead(input[cursor..], out ulong size, out br);
```

Последствие: заголовок из нескольких байт, заявляющий `numPackStreams` порядка 2^31−1, приводит к
попытке выделить `ulong[]` объёмом до ~16 ГиБ ⇒ `OutOfMemoryException` наружу из публичного API
или исчерпание памяти процесса. Это отказ доступности, а не повреждение данных.

**Важно (проверено тимлидом, не менять):** остальные аллокации этого файла уже ограничены —
`:123`/`:124` (CRC при `AllAreDefined == 1`) защищены проверкой `:119`–`:122`,
`:156`/`:157` (CRC при `AllAreDefined == 0`) защищены `:138`–`:139` и `:152`–`:153`; все они
возвращают `NeedMoreInput` **до** выделения. Поэтому шаг касается только строки `:82`.

## 5. Целевое поведение (точно, без расширительных трактовок)

Перед `sizes = new ulong[numPackStreams];` добавить проверку, что заявленное число потоков в
принципе может быть описано доступным входом: в блоке `kSize` каждый размер кодируется
`SevenZipEncodedUInt64` и занимает **минимум один байт**, следовательно при
`numPackStreams > (input.Length - cursor)` нужных байт во входе ещё нет.

- Результат в этом случае — **`SevenZipPackInfoReadResult.NeedMoreInput`**, а не `InvalidData`.
  Обоснование (обязательно сохранить): reader используется и в потоковом маршруте
  (`SevenZipStreamsInfoReader.cs:50` пробрасывает `NeedMoreInput` наверх), где вход может быть
  частичным буфером. `InvalidData` здесь отверг бы легитимный архив, у которого размеры ещё не
  дочитаны. `NeedMoreInput` на конце потока штатно становится терминальным отказом
  (покрыто `SevenZipArchiveReaderNeedMoreInputTerminal.Tests.cs`), а большой аллокации не
  происходит вовсе.
- `bytesConsumed` остаётся `0` (метод и сейчас не двигает его при отказе — поведение не менять).
- Проверка должна стоять ПОСЛЕ чтения `nid == SevenZipNid.Size` (то есть `cursor` уже указывает на
  первый байт размеров) и ДО аллокации.
- Сравнение выполнять без риска переполнения: приводить к `ulong`/`long` явно, например
  `(ulong)numPackStreams > (ulong)(input.Length - cursor)`.
- `numPackStreams` не может быть отрицательным (guard `:53`), отдельная проверка не нужна.

Требуемый комментарий — короткий, на русском, в стиле файла; обязательно указать причину
(минимум один байт на размер) и что отказ — `NeedMoreInput` ради потокового маршрута.
Пример допустимой формулировки (можно дословно):

```csharp
        // RES-001: каждый размер в блоке Size кодируется минимум одним байтом, поэтому заявленное
        // число потоков не может превышать число доступных байт. Проверка стоит до аллокации, чтобы
        // недоверенный заголовок не привёл к new ulong[~2^31] (~16 ГиБ). Отказ — NeedMoreInput,
        // а не InvalidData: в потоковом маршруте вход может быть частичным буфером.
        if ((ulong)numPackStreams > (ulong)(input.Length - cursor))
          return SevenZipPackInfoReadResult.NeedMoreInput;
```

## 6. Тесты (добавить в `SevenZipPackInfoReaderNegative.Tests.cs`)

В файле уже есть хелперы — использовать их, новых не создавать:
`Concat(params byte[][])` и `EncodeUInt64LongForm(ulong)` (9-байтовая длинная форма varint).
Стиль: xUnit v3, `[Fact]`, имена тестов на русском в принятой в файле манере, 2 пробела,
`namespace Lzma.Core.Tests.SevenZip;`.

### Тест 1 — RED-доказательство (безопасно запускать ДО фикса)

- Вход: `SevenZipNid.PackInfo`, `packPos = 0x00`, `numPackStreams = 8_000_000`
  (через `EncodeUInt64LongForm`), затем `SevenZipNid.Size` и **ни одного** байта размеров.
  Итого ~11 байт входа против заявления о 8 000 000 потоков.
- Измерить выделение: `long before = GC.GetAllocatedBytesForCurrentThread();` до вызова и дельта после.
- Утверждения: результат `NeedMoreInput`; `bytesConsumed == 0`; дельта аллокаций `< 1_048_576` байт
  (сообщение утверждения должно печатать фактическую дельту).
- **Ожидаемый RED:** до фикса код результата уже `NeedMoreInput` (размеры не найдутся), поэтому
  тест падает ИМЕННО по аллокации: `8_000_000 * 8 = 64 000 000` байт ≫ 1 МиБ. Текст падения
  обязательно привести в отчёте — это и есть доказательство дефекта. После фикса дельта ≈ 0.
- Значение 8 000 000 выбрано намеренно: 64 МиБ доказывают дефект, но не роняют машину исполнителя.

### Тест 2 — масштабный счётчик (запускать ТОЛЬКО ПОСЛЕ фикса)

- Вход: те же байты, но `numPackStreams = int.MaxValue` (`EncodeUInt64LongForm((ulong)int.MaxValue)`),
  затем `SevenZipNid.Size` без байтов размеров.
- Утверждения: результат `NeedMoreInput`; `bytesConsumed == 0`; исключений нет.
- **ЗАПРЕЩЕНО запускать этот тест до внесения фикса**: код попытается выделить
  `ulong[int.MaxValue]` ≈ 16 ГиБ (риск `OutOfMemoryException` и загрузки машины). В отчёте честно
  указать, что RED для теста 2 не воспроизводился намеренно, а доказательство дефекта даёт тест 1
  (тот же путь кода, меньший масштаб).

### Запреты по тестам

- Не выделять гигабайты, не создавать файлы-фикстуры, не использовать wall-clock-утверждения
  (`Stopwatch`, `Thread.Sleep`, тайминги).
- Не менять существующие тесты и их ожидаемые значения.
- Не добавлять новые файлы тестов (allowlist).

## 7. Порядок работы (соблюдать; каждый пункт — факт для отчёта)

1. Прочитать `src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs` целиком и
   `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipPackInfoReaderNegative.Tests.cs`.
2. Baseline-сборка: `dotnet build src/Lzma.Core -c Release` — записать число предупреждений.
3. Написать ТОЛЬКО тест 1, собрать тесты и запустить его одним фильтром:
   `dotnet test tests/Lzma.Core.Tests -c Release --filter "FullyQualifiedName~SevenZipPackInfoReaderNegative"`
   Зафиксировать RED: имя теста, текст падения, фактическую дельту аллокаций.
4. Внести guard в `SevenZipPackInfoReader.cs` (раздел 5) — ровно одно изменение.
5. Перезапустить тот же фильтр: тест 1 GREEN. Добавить тест 2, перезапустить: оба GREEN.
6. Точечная регрессия соседних маршрутов:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipPackInfoReader|FullyQualifiedName~SevenZipStreamsInfoReader|FullyQualifiedName~SevenZipArchiveReader"`
7. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` — сравнить с baseline
   (ожидание: passed = 1785 + 2 новых теста, skipped = 5, failed = 0).
8. Сборка всего дерева: `dotnet build -c Release` — 0 ошибок, предупреждений не больше 67.
9. `git status --short` и `git diff --numstat` — убедиться, что изменены ровно два файла allowlist.
10. Написать отчёт `.agent/reports/C3A_EXECUTOR_REPORT.md` (раздел 8). НЕ коммитить, НЕ пушить.

## 8. Формат отчёта исполнителя

```text
1. STATUS: DONE | BLOCKED
2. TASK: C3a — RES-001, admission-проверка перед new ulong[numPackStreams] в SevenZipPackInfoReader
3. CHANGED FILES: (git diff --numstat дословно)
4. VERIFICATION:
   - RED теста 1 до фикса: имя, текст падения, дельта аллокаций в байтах
   - GREEN после фикса: числа по фильтру и полного прогона (passed/failed/skipped)
   - предупреждения сборки до и после
   - вывод git status --short (должны быть только два файла allowlist)
5. SELF REVIEW: что НЕ тронутo (CRC-ветви :119-124 и :138-157, guard :53, публичный API),
   почему выбран NeedMoreInput, почему тест 2 не запускался до фикса
6. NEXT ACTION: передать на приёмку тимлиду
```

Если `BLOCKED` — указать причину и чего не хватает; обходных путей не искать, другие файлы не править.

## 9. Запрещённые формулировки (в комментариях, отчёте и любых записях)

«полностью безопасно», «защита обеспечена», «любой размер», «работает везде», «DoS исключён»,
«атомарно». Допустимо: «устранена аллокация по недоверенному счётчику до проверки доступного
входа», «предел выводится из длины входа», «отказ остаётся контролируемым результатом».
Ответ и комментарии — на русском; код, идентификаторы и сообщения ошибок — как в проекте.

## 10. Критерии приёмки тимлида (для сведения исполнителя)

- Дифф состоит из одного guard'а (+ комментарий) и двух новых тестов; других правок нет.
- RED теста 1 показан текстом падения по аллокации, а не «тест не написал».
- `NeedMoreInput` (не `InvalidData`) — иначе шаг отклоняется: сломается потоковый маршрут.
- Полный прогон `Lzma.Core.Tests` зелёный, skipped = 5 (как в baseline), предупреждений не больше 67.
- Все существующие fixture и interop-тесты с настоящим 7-Zip проходят: предел не должен отклонять
  легитимные архивы (в блоке `kSize` на каждый поток всегда есть хотя бы один байт).
