# Отчёт исполнителя — C3b (RES-001, `SevenZipSubStreamsInfoReader`)

1. STATUS: DONE
2. TASK: C3b — RES-001, admission-проверка перед `new ulong[streams]` в блоке `kSize` класса
   `SevenZipSubStreamsInfoReader` (фаза C, подшаг для `SevenZipSubStreamsInfoReader`; первым по C
   уже закрыт `SevenZipPackInfoReader` в коммите `ac08c03`).
3. CHANGED FILES: (git diff --numstat дословно)
   ```
   14	0	src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs
   82	0	tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipSubStreamsInfoReader.Tests.cs
   ```
   Изменён ровно два файлы allowlist. В production-файле +14 / −0 (одна проверка + комментарий),
   в тестовом +82 / −0 (три новые `[Fact]`, правок в существующие нет).

4. VERIFICATION:

   - RED теста 1 до фикса (запускать до изменения production-кода):
     - Имя: `SevenZipSubStreamsInfoReaderTests.TryRead_Читает_БольшоеЧислоПотоков_НоНеваткаВхода_НеАллоцирует`
       (в файле `SevenZipSubStreamsInfoReader.Tests.cs`).
     - Текст падения (дословно):
       ```
       Сообщение об ошибке:
        Аллокация 64000120 байт превышает допустимый предел 1 048 576
           at Lzma.Core.Tests.SevenZip.SevenZipSubStreamsInfoReaderTests.
               TryRead_Читает_БольшоеЧислоПотоков_НоНеваткаВхода_НеАллоцирует()
       ```
     - Дельта аллокаций: **64 000 120 байт** (≈ 64 МиБ: `8_000_000 × 8` + небольшой оверхат
       хелпера кодирования). При этом результат уже был `NeedMoreInput` (размеры не нашлись), но
       аллокация `new ulong[8_000_000]` происходила ДО этого — поэтому падение именно по дельте.
     - Значение 8 000 000 подтверждено как безопасное для машины (64 МиБ, не гигабайты).

   - GREEN после_fixa:
     - Тест 1 отдельно: `пройдено 1, не пройдено 0`.
     - Фильтр по всему классу `FullyQualifiedName~SevenZipSubStreamsInfoReader`:
       `пройдено 25, не пройдено 0, пропущено 0` (22 существующих + 3 новых).
     - Регрессия по контракту (§6.6):
       `FullyQualifiedName~SevenZipSubStreamsInfoReader|...SevenZipArchiveReader|...SevenZipStreamsInfoReader`:
       `пройдено 96, не пройдено 0, пропущено 0`.
     - Полный прогон `Lzma.Core.Tests`: **1790 passed / 5 skipped / 0 failed**
       (baseline 1787 + 3 новых, skipped = 5 как в baseline).
     - `Lzma.Ui.Tests`: **239 / 0 / 0**.

   - Предупреждения сборки:
     - `dotnet build src/Lzma.Core -c Release` (src-only, до правок): 0 ошибок / 62 предупреждения.
     - `dotnet build -c Release -t:Rebuild` (полный): 0 ошибок. Полное счётчик предупреждений
     (grep `warning CS|warning CA`) = **124** как с правками, так и без них (проверено через
     `git stash`): правка добавляет **0** новых предупреждений. Итоговая строка сводки
     «Предупреждений: 72» для последнего проекта не изменилась относительно baseline.

   - `git status --short` (только два файла allowlist):
     ```
      M src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs
      M tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipSubStreamsInfoReader.Tests.cs
     ```

5. SELF REVIEW:

   - Что НЕ тронутo:
     - guard `if (n > int.MaxValue) → NotSupported` в ветви `kNumUnPackStream` (`:145`) и в начале
       ветви `kSize` (`:181`) — оставлены, они не защищают от нехватки входа, а только от
       превышения `int.MaxValue`; их задача не меняется.
     - остальные аллокации файла (`:46`, `:84`, `:169`, `:291`) идут по `folderCount` / уже
       разобранным `unpackInfo.Folders` — по контракту их не трогать, не тронул.
     - CRC-ветвь (`kCrc`) — не менял, она уже возвращает `NeedMoreInput` до аллокации.
     - Публичный API, сигнатуры `TryRead`, порядок полей и семантика существующих ветвей — без
       изменений. Существующие тесты и их ожидаемые значения — не изменены.
   - Почему выбран `NeedMoreInput`, а не `InvalidData`: reader работает и в потоковом маршруте
     (`SevenZipStreamsInfoReader.cs` пробрасывает `NeedMoreInput` наверх), где `src` может быть
     частичным буфером. `InvalidData` отверг бы легитимный архив, у которого размеры ещё не
     дочитаны; `NeedMoreInput` на конце потока штатно становится терминальным отказом.
   - Почему тест 2 (`int.MaxValue`) не воспроизводился как RED до фикса: код попытался бы выделить
     `ulong[int.MaxValue]` ≈ 16 ГиБ. До внесения фикса его запускать запрещено. Доказательство
     дефекта даёт тест 1 — тот же путь кода (та же ветвь `kSize`, та же аллокация перед проверкой)
     в безопасном масштабе (64 МиБ). После фикса тест 2 успешно возвращает `NeedMoreInput` без
     исключений и без крупной аллокации.
   - Механика предела: проверка `streams >= 2 && (ulong)(streams - 1) > (ulong)(src.Length - offset)`
     стоит ПОСЛЕ `int streams = (int)n;` и ДО `var sizes = new ulong[streams];`. Каждая папка с
     `streams ≥ 2` читает `streams − 1` размеров, каждый минимум один байт, поэтому при нехватке
     байт во входе их пока нет. Сравнение приведено к `ulong` — без риска переполнения. На конце
     потока `src.Length - offset == 0`, а `streams - 1 ≥ 1`, поэтому предел срабатывает штатно.
   - Позитивный контроль (тест 3): при полном входе `streams - 1 == 2 == src.Length - offset`,
     условие `2 > 2` ложно — легитимный разбор (`Ok`, `[2,3,5]`) не нарушен.

6. NEXT ACTION: передать приёмку тимлиду. Критерии приёмки (для сведения): дифф = один guard +
   комментарий и три новых теста; RED теста 1 показан текстом падения по аллокации (64 000 120
   байт); `NeedMoreInput` (не `InvalidData`); полный прогон `Lzma.Core.Tests` зелёный,
   skipped = 5; предупреждений не больше baseline; легитимные архивы в `kSize` не отклоняются.
   Коммит и пуш — по отдельной команде владельца.
