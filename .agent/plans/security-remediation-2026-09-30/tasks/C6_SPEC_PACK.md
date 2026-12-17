# C6 — автономный контракт: модель бюджета операции извлечения (pure internal-тип + тесты)

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C5A_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/C6_EXECUTOR_REPORT.md`.
>
> **Специфика шага:** production-поведение НЕ меняется. Новый тип никуда не подключается —
> подключение делают следующие шаги (C7 для ZIP, C8 для 7z). Поэтому RED здесь невозможен
> и не требуется: шаг добавляет новый код и новые тесты, которые зелёные сразу.
> Это требование приёмки `ACCEPTANCE_C.md` §C6: «Тип **не** подключён к production-маршрутам
> в этом шаге».

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (активна, переключаться не нужно)
HEAD:     ca36637
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1837 passed / 5 skipped / 1842
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (ровно два НОВЫХ файла)

```text
src/Lzma.Core/ExtractionBudget.cs                       (новый)
tests/Lzma.Core.Tests/ExtractionBudget.Tests.cs         (новый)
```

Существующие файлы не менять вовсе: ни production, ни тесты, ни csproj. `InternalsVisibleTo`
для `Lzma.Core.Tests` уже задан в `src/Lzma.Core/Lzma.Core.csproj` (`:36`), поэтому internal-тип
виден тестам без правок проекта.

Соглашения проекта (соблюдать): корневые типы ядра лежат в `src/Lzma.Core/*.cs` с `namespace
Lzma.Core;` (образец — `StagedExtractionJournal.cs`), их тесты — в
`tests/Lzma.Core.Tests/*.Tests.cs` с `namespace Lzma.Core.Tests;` и `using Xunit;`
(образец — `StagedExtractionJournalRollback.Tests.cs`). Отступ 2 пробела, XML-доки и комментарии
на русском.

## 3. Зачем тип нужен (контекст для комментариев, не для решений)

Сегодня фактический объём выданных при извлечении данных с заявленным не сверяется во время
выдачи:

- ZIP: `ZipStreamExtractor` сравнивает `written != entry.UncompressedSize` **после** полного
  декодирования (`:180`, `:240`), то есть диск уже записан; промежуточный поток
  `Crc32WriteStream` (`:247`, запись в `:260`) лимита не имеет;
- 7z: `SubstreamRoutingWriter` ограничивает выдачу только размером **текущего сегмента**
  (`_remaining`, `:31`/`:47`/`:82`), суммарного учёта по операции нет.

Пределы бюджета будут выводиться из **заявленных** значений архива (сумма заявленных
распакованных размеров извлекаемых элементов и число элементов), поэтому легитимный архив бюджет
не отклоняет, а расхождение заявленного и фактического останавливает выдачу. Произвольных
констант шаг не вводит и новых решений владельца не требует.

## 4. Код типа (внести дословно, файл `src/Lzma.Core/ExtractionBudget.cs`)

```csharp
namespace Lzma.Core;

/// <summary>
/// Бюджет операции извлечения (SEC-004): учёт фактически выданных байтов и числа элементов
/// против пределов, заданных при создании.
/// </summary>
/// <remarks>
/// <para>Пределы выводятся вызывающим кодом из ЗАЯВЛЕННЫХ в архиве значений (сумма заявленных
/// распакованных размеров извлекаемых элементов и их число), поэтому легитимный архив бюджетом не
/// отклоняется, а расхождение заявленного и фактического останавливает выдачу до превышения.</para>
/// <para>Тип не работает с файловой системой и потоками — только счётчики, поэтому проверяется
/// изолированными тестами без фиксации на диске. Lifetime — одна операция извлечения; тип не
/// потокобезопасен (как <see cref="StagedExtractionJournal"/>).</para>
/// <para>Все величины неотрицательны: отрицательный предел при создании приводит к нулю
/// (fail-closed — ничего выдать нельзя), остаток никогда не уходит ниже нуля, а учёт байтов
/// выполняется по принципу «всё или ничего», поэтому переполнение <see cref="long"/> исключено.</para>
/// </remarks>
internal sealed class ExtractionBudget
{
  private readonly long _maxBytes;
  private readonly long _maxEntries;
  private long _writtenBytes;
  private long _entriesBegun;

  /// <param name="maxBytes">Предел суммарного числа выданных байтов; отрицательный → 0.</param>
  /// <param name="maxEntries">Предел числа элементов; отрицательный → 0.</param>
  public ExtractionBudget(long maxBytes, long maxEntries)
  {
    _maxBytes = maxBytes < 0 ? 0 : maxBytes;
    _maxEntries = maxEntries < 0 ? 0 : maxEntries;
  }

  /// <summary>Предел суммарного числа выданных байтов (неотрицателен).</summary>
  public long MaxBytes => _maxBytes;

  /// <summary>Предел числа элементов (неотрицателен).</summary>
  public long MaxEntries => _maxEntries;

  /// <summary>Сколько байтов фактически учтено; не превышает <see cref="MaxBytes"/>.</summary>
  public long WrittenBytes => _writtenBytes;

  /// <summary>Сколько элементов начато; не превышает <see cref="MaxEntries"/>.</summary>
  public long EntriesBegun => _entriesBegun;

  /// <summary>Сколько байт ещё можно выдать; никогда не отрицательно.</summary>
  public long RemainingBytes => _maxBytes - _writtenBytes;

  /// <summary>
  /// Отмечает начало очередного элемента. Возвращает <see langword="false"/>, если предел числа
  /// элементов исчерпан; при отказе счётчик не увеличивается.
  /// </summary>
  public bool TryBeginEntry()
  {
    if (_entriesBegun >= _maxEntries)
      return false;

    _entriesBegun++;
    return true;
  }

  /// <summary>
  /// Учитывает <paramref name="count"/> выданных байт. Возвращает <see langword="false"/>, если
  /// <paramref name="count"/> отрицателен либо превысил бы <see cref="RemainingBytes"/>; при отказе
  /// состояние не меняется (учёт «всё или ничего», частичного списания нет).
  /// </summary>
  public bool TryWrite(long count)
  {
    if (count < 0 || count > RemainingBytes)
      return false;

    _writtenBytes += count;
    return true;
  }
}
```

Менять в этом коде можно только опечатки; additions (свойства, методы, параметры, исключения)
запрещены — если кажется, что чего-то не хватает для C7/C8, вернуть `BLOCKED` с описанием,
а не расширять тип самостоятельно.

## 4.1 Проверка контракта тимлидом (до выдачи)

Код из §4 и все восемь тестов из §5 были временно созданы тимлидом и прогнаны на HEAD `ca36637`:
сборка 0 ошибок, предупреждений 67 (= baseline, новых нет, в том числе CS1570 по XML-докам),
все 8 тестов зелёные. Затем оба временных файла удалены, worktree возвращён в чистое состояние
(`git status --short` пуст), контрольный полный прогон — 1837 passed / 5 skipped / 1842.
То есть спецификация проверена исполнением, а не только чтением.

## 5. Тесты (новый файл `tests/Lzma.Core.Tests/ExtractionBudget.Tests.cs`)

Тесты pure-инварианты: без файловой системы, без потоков, без fixture, без wall-clock, без больших
аллокаций. Имена — на русском в стиле проекта либо англоязычные в стиле соседних файлов; стиль
оформления (`[Fact]`, `Assert.*`) — как в `StagedExtractionJournalRollback.Tests.cs`.

Обязательный набор (восемь тестов):

1. **Отказ ровно на превышении (байты).** `new ExtractionBudget(10, 1)`: `TryWrite(10)` → true,
   `WrittenBytes == 10`, `RemainingBytes == 0`; затем `TryWrite(1)` → false и `WrittenBytes`
   по-прежнему 10.
2. **Отказ при превышении на один байт.** `new ExtractionBudget(long.MaxValue - 1, 1)`:
   `TryWrite(long.MaxValue)` → false, `WrittenBytes == 0`, `RemainingBytes == long.MaxValue - 1`
   (проверка отсутствия переполнения при сравнении).
3. **Атомарность отказа (всё или ничего).** `new ExtractionBudget(10, 5)`: `TryWrite(6)` → true,
   затем `TryWrite(5)` → false и `WrittenBytes == 6`, `RemainingBytes == 4` — частичного списания нет.
4. **Отрицательный count отклоняется и не меняет состояние.** `new ExtractionBudget(10, 1)`:
   `TryWrite(-1)` → false, `TryWrite(long.MinValue)` → false, `WrittenBytes == 0`.
5. **Аккумулирование статей расхода.** `new ExtractionBudget(10, 3)`: три успешных `TryWrite`
   (3, 4, 3) → `WrittenBytes == 10`, `RemainingBytes == 0`; четвёртый `TryWrite(1)` → false.
6. **Отсутствие отрицательных остатков на пределе типа.** `new ExtractionBudget(long.MaxValue, 1)`:
   `TryWrite(long.MaxValue)` → true, `RemainingBytes == 0`, `WrittenBytes == long.MaxValue`,
   дальнейший `TryWrite(1)` → false; ни на одном шаге `RemainingBytes` не отрицателен.
7. **Предел числа элементов.** `new ExtractionBudget(1000, 2)`: `TryBeginEntry()` → true, true,
   затем false; `EntriesBegun == 2`; байтовый бюджет при этом не исчерпан
   (`RemainingBytes == 1000`) — счётчики независимы.
8. **Fail-closed на отрицательных пределах.** `new ExtractionBudget(-1, -1)`: `MaxBytes == 0`,
   `MaxEntries == 0`, `RemainingBytes == 0` (не отрицателен), `TryWrite(1)` → false,
   `TryBeginEntry()` → false; при этом `TryWrite(0)` → true (нулевая выдача лимит не нарушает).

Дополнительно в отчёте указать: тесты не подключают тип к production-маршрутам, поэтому поведение
библиотеки не изменилось и существующие прогоны обязаны дать прежние числа плюс восемь новых тестов.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `src/Lzma.Core/StagedExtractionJournal.cs` (первые 40 строк — стиль XML-доков и
   замечание про lifetime/потокобезопасность) и
   `tests/Lzma.Core.Tests/StagedExtractionJournalRollback.Tests.cs` (первые 40 строк — стиль тестов),
   а также `src/Lzma.Core/Lzma.Core.csproj:35`–`:39` (убедиться, что `InternalsVisibleTo` на месте).
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (именно тестовый проект — ловушка
   `--no-build` описана в `tasks/C3D_SPEC_PACK.md` §7).
3. Создать `src/Lzma.Core/ExtractionBudget.cs` дословно по §4 → `dotnet build src/Lzma.Core
   -c Release` → 0 ошибок, предупреждений не больше 62.
4. Создать тестовый файл с восемью тестами §5 → прогон
   `dotnet test tests/Lzma.Core.Tests -c Release --filter "FullyQualifiedName~ExtractionBudget"`
   → 8 / 0 / 0.
5. Проверить, что production-поведение не изменилось: `git status --short` показывает только два
   НОВЫХ файла (в выводе — `??`), изменённых существующих файлов нет вовсе.
6. Точечная регрессия (убедиться, что новый файл не сломал сборку и анализаторы):
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~ZipStreamExtractor|FullyQualifiedName~StagedExtractionJournal"`
7. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать
   1845 passed / 5 skipped / 1850 (1837 + 8 новых).
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 ошибок, предупреждений не больше 67 (новый файл не
   должен добавить предупреждений; если анализатор на что-то ругается — не глушить warning,
   а вернуть `BLOCKED` с текстом предупреждения).
10. `git status --short`, `git diff --numstat` → два новых файла, изменённых существующих нет.
11. Отчёт `.agent/reports/C6_EXECUTOR_REPORT.md`. НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида

- Ровно два новых файла из allowlist; `git status` не показывает изменений существующих файлов.
- Код типа совпадает с §4 дословно (тимлид сверит посимвольно); новых членов сверх §4 нет;
  тип `internal sealed`, публичный API не затронут (`grep -rn "public" src/Lzma.Core/ExtractionBudget.cs`
  даёт только `public` внутри internal-типа, что допустимо, и не меняет поверхность сборки).
- Восемь тестов покрывают все четыре требования `ACCEPTANCE_C.md` §C6: отказ ровно на превышении,
  отказ при превышении на один байт, аккумулирование статей расхода, отсутствие отрицательных
  остатков — плюс атомарность отказа, независимость счётчиков и fail-closed на отрицательных
  пределах.
- Тип не подключён к production-маршрутам: `grep -rn "ExtractionBudget" src/Lzma.Core` находит
  только сам новый файл (тимлид проверит).
- Полный прогон 1845 / 5 / 1850; UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- Тесты не используют ФС, потоки, fixture-файлы, wall-clock и большие аллокации.

## 8. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «бюджет учитывает фактически выданные байты против заявленных», «предел выводится из
заявленных значений, поэтому легитимный архив не отклоняется», «тип пока не подключён к маршрутам
извлечения». Комментарии, XML-доки, имена тестов и отчёт — на русском.

## 9. Что будет дальше (исполнителю для понимания контекста, в этом шаге НЕ делать)

- **C7 (ZIP):** счётчик бюджета подключается к `Crc32WriteStream` (`ZipStreamExtractor.cs:247`,
  `:260`), чтобы выдача останавливалась до превышения, а не сверялась постфактум (`:180`, `:240`).
  Перед C7 придётся закрыть накопление `total` в `ZipStreamExtractor.cs:47`–`:50` (контроль
  переполнения — карточка C2), иначе предел операции может быть вычислен неверно.
- **C8 (7z):** суммарный заявленный unpack-объём и число элементов проверяются до фазы записи,
  фактический вывод учитывается в `SubstreamRoutingWriter`.
- Оба шага меняют поведение, поэтому по решению владельца проходят обязательное кросс-семейное ревью.
