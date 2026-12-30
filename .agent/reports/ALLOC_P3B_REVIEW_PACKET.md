# Review packet: ALLOC-P3B — переиспользование декодера LZMA2 между folder'ами потокового извлечения

> Роль: **независимый кросс-модельный ревьюер** (другая **облачная** модель, назначена владельцем
> 2026-12-31). Чтение кода и поиск разрешены.
> **Правки production-кода и тестов, коммиты, push, смена конфигурации — запрещены.**
>
> **Важно — прогоны запрещены (решение владельца 2026-12-31):** машина загружена локальной моделью
> (CPU ~93%). **Не запускать `dotnet build`, `dotnet test`, бенчмарки и любые замеры.** Тесты и
> back-to-back замер P4 владелец выполнит позже. Ревью — **статическое, по коду**; все измеренные
> факты приведены ниже (§4) и получены тимлидом independently. Если для вывода нужен прогон —
> сформулировать это как вопрос/условие, а не выполнять.
>
> Файл отчёта: `.agent/reports/ALLOC_P3B_CROSS_MODEL_REVIEW.md` (сделать самодостаточным).
> Язык отчёта: русский или английский. Сообщения владельцу в чате — на русском.
>
> Навигация: стандартные инструменты (`read`, `grep`, `glob`). Serena в дочерних сессиях может не
> регистрироваться — не полагаться на неё.

## 1. Scope

```text
Репозиторий: W:\Projects\Windows\LzmaSharp
Ветка:       perf/7z-extract-alloc-churn
База:        a4d7ac1 (main)      HEAD: a6e80d9 (один коммит шага P3B)
Файлы:
  src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs                    (+73)
  src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs         (+70)
  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs      (+12)
  src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs       (+33)
  tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs (новый, 497 строк)
Контракт:    .agent/tasks/ALLOC_P3B_SPEC_PACK.md  (§4 дизайн, §5 тесты, §6 приёмка, §7 allowlist)
План:        .agent/plans/7z-extract-alloc-churn.md  (вердикты P1/P2/P3/P3B)
Исполнитель: .agent/reports/EXTRACT_ALLOC_P3B_REPORT.md  (принят тимлидом с поправками, §5 отчёта
             неточен — см. §4 ниже)
Предыстория: .agent/tasks/ALLOC_P1_SPEC_PACK.md, ALLOC_P2_SPEC_PACK.md, ALLOC_P3_SPEC_PACK.md;
             отчёты EXTRACT_ALLOC_DIAGNOSIS.md, EXTRACT_ALLOC_GATE.md, EXTRACT_ALLOC_P3_REPORT.md
```

`LzmaDictionary.cs`, `Lzma1/Decoder/LzmaDecoder.cs`, `Program.cs`, `ExtractE2EReport.cs` намеренно
**не менялись**. Allowlist на 4 production-файла подтверждён владельцем 2026-12-30.

## 2. Задача и предыстория (зачем такой дизайн)

Потоковое извлечение 7z аллоцировало **516.6 МиБ** на архив из 128 файлов по 512 КиБ (сырьё 64 МиБ,
словарь LZMA2 4 МиБ): на каждый folder создавался новый `Lzma2IncrementalDecoder` → новый
`Lzma1.LzmaDecoder` → `new byte[4 МиБ]` словаря. 128 × 4 МиБ = 512 МиБ ≈ 99.1%, плюс ~512 МиБ
`Array.Clear` (конструктор словаря обнуляет буфер). Следствие — 63 полные (Gen2) сборки на извлечение.

- **P1** установил причину (подтверждено тимлидом по коду).
- **P2** — гейт go/no-go: **GO** (Gen2 63 против 5 у ZIP-контроля; паузы GC 21.85 мс; memset 16.41 мс).
- **P3** — первая правка (переиспользование `_lzma` внутри одного `Lzma2IncrementalDecoder`)
  **НЕ ПРИНЯТА**: корректна, но не влияет на маршрут, т.к. декодер создаётся заново на каждый folder.
  Исполнитель к тому же назвал неверную цепочку вызова.
- **P3B** — перепроектирование против **правильного** пути. Правка P3 сохранена как необходимый
  компонент: без неё переиспользование декодера между folder'ами всё равно выделяло бы новый словарь
  на каждом первом чанке `0xE0`.

**Реальная цепочка (проверена тимлидом):**
```text
SevenZipArchiveDecoder.ExtractToDirectoryFromStream
  → ExtractHeaderToDirectory(..., лямбда на folder ...)      // цикл скрыт за делегатом (:1557–1563)
  → SevenZipFolderDecoder.DecodeFolderStreamToStream (:181)
      быстрый путь TryGetSingleLzma2CoderLocation (:200)     // folder = один LZMA2-coder
      RES-003: properties.DictionarySize > ResolveMaxCodecBufferBytes(options) → NotSupported
  → Lzma2Decoder.DecodeStreamToStream (:225 public / internal с holder)
      новый декодер создавался на :242 (до правки)
```
Ин-мемори маршрут `TryDecodeLzma2Coder` / `DecodeToArrayBounded` (:1040, :1715) для этой формы
**не используется** — его правка была бы бесполезна (ошибка P3).

## 3. Что реализовано

1. **`Lzma2DecoderHolder`** (`Lzma2Decoder.cs`, top-level `internal sealed class`): хранит
   `Lzma2IncrementalDecoder? Decoder` и `SetDecoder`. Создаётся **один раз на архив** в
   `ExtractToDirectoryFromStream` до лямбды и захватывается в замыкание.
2. **`Lzma2IncrementalDecoder.ResetForNewFolder(IProgress<LzmaProgress>? progress)`** (`internal`):
   сбрасывает всё, что сбрасывает `Reset()` (headerFilled/headerExpected, copyRemaining,
   lzmaPack/UnpackRemaining, lastLzmaProps/hasLastLzmaProps, state, isTerminal/terminalResult,
   totalRead/totalWritten, lastProgress), **но сохраняет `_lzma` и `_dictionarySize`**, и
   **обновляет `_progress`** (поле стало не-`readonly`). Плюс `internal int DictionarySize`.
   Причина обновления прогресса: `_progress` захватывается в конструкторе, а у каждого folder'а
   свой `folderProgress` — иначе прогресс ушёл бы в объект первого folder'а (изменение поведения).
3. **`Lzma2Decoder.DecodeStreamToStream`**: public-сигнатура сохранена и делегирует в
   `DecodeStreamToStreamCore` со свежим декодером; новая **internal**-перегрузка принимает
   `Lzma2DecoderHolder holder` **обязательным** параметром сразу после `out bytesWritten`
   (до optional `progress`/`token`). Решение: если `holder.Decoder` есть и его `DictionarySize`
   совпадает с разобранным из properties — `ResetForNewFolder(progress)` и переиспользование;
   иначе новый декодер + `holder.SetDecoder`.
4. **`SevenZipFolderDecoder.DecodeFolderStreamToStream`**: тот же приём — public-сигнатура сохранена,
   делегирует с `(Lzma2DecoderHolder)null`; internal-перегрузка несёт обязательный holder.
   **Проверка RES-003 остаётся до переиспользования.**
5. **`SevenZipArchiveDecoder.ExtractToDirectoryFromStream`**: один holder на архив, проводится в лямбду.
   `ExtractHeaderToDirectory` и ин-мемори маршрут `ExtractToDirectory` не менялись.
6. Ветка P3 в `Lzma2IncrementalDecoder` (:271–288): при `_lzma != null` и `header.ResetDictionary`
   вместо `new LzmaDecoder` — `SetProperties(props)` + `Reset(clearDictionary: true)`.

## 4. Факты, измеренные тимлидом (перепроверять прогонами НЕ нужно)

```text
Сборка src/Lzma.Core и bench (Release):      0 ошибок / 0 предупреждений
Полный набор Lzma.Core.Tests:                2015 пройдено / 0 падений / 5 пропущено (2020)
  (исполнитель дал 2013/0/5; тимлид добавил 2 обязательных теста → 2015)
Свой прогон extract-e2e (3 повтора, та же фикстура 128 файлов / 64 МиБ / словарь 4 МиБ):
  7z:   alloc 6.1 МиБ (было 516.6)   Gen0/Gen1/Gen2 = 0/0/0   паузы GC 0.00 мс
        пик WorkingSet 44.1–45.2 МиБ (медиана 45.0); база 44.7–58.3 → пик НЕ вырос
        все Ok, 0 расхождений SHA-256
  zip:  alloc 33.7 МиБ — контроль без изменений (маршрут не затронут)
Target плана: ≤ 20 МиБ → выполнен (6.1 МиБ, ~85×)
Время: НЕ сравнимо — прогон шёл при CPU ~93%; ZIP-контроль тоже замедлился (858 мс против ~425
        на свободной машине) → состояние машины, не правка. Вывод по времени отложен до P4.
Public API: не изменён. Новые public-члены (Decoder/SetDecoder) принадлежат internal-классу
        Lzma2DecoderHolder и в публичную поверхность не входят.
Worktree baseline исполнителем убран (git worktree list — только основное дерево).
```

**Поправки тимлида к отчёту исполнителя:** target в отчёте назван «< 256 MiB» (в плане ≤ 20 МиБ);
пик назван «~62 MiB on both» (измерено 45.0). Результат проходит, формулировки неточны.
Не хватало обязательных тестов спека §5 (матчевый на протечку + прогресс на folder) — тимлид добавил:
`Holder_ReusedAcrossFolders_WithMatches_OutputExact`, `Holder_ProgressPerFolder_ReportsToOwnProgress`.
4 дефекта комментариев («ПЕРЕСЫВАЕТ», «со словарьём», «ПUBЛИЧНОЙ», «независимый декод») исправлены.

**Мутационная проверка тимлида (мутации откачены, набор снова зелёный):**
- Удаление `_isTerminal = false` из `ResetForNewFolder` → **упали 4 теста**, включая оба новых.
  Тесты охраняют протечку состояния между folder'ами.
- Удаление `_lzma.Reset(clearDictionary: true)` в ветке P3 → **тесты НЕ упали**: сброс состояния
  уже обеспечивается `BeginNewChunk(resetState, resetDictionary)` (`LzmaDecoder.cs:752–778`)
  + `Step.RangeInit` (`:292–311`, вызывает `LzmaProbability.Reset` для всех моделей).
  Самостоятельный вклад явного `Reset` — **обнуление буфера** (`clearBuffer: true` против `false`).

## 5. Вопросы, на которые нужен ответ (с severity)

Классификация: **BLOCKING** (нельзя мержить), **MAJOR** (нужно исправить до merge),
**MINOR** (можно отложить), **INFO**.

1. **Протечка состояния между folder'ами.** Полон ли `ResetForNewFolder`? Сравнить построчно с
   `Reset()` (`Lzma2IncrementalDecoder.cs:93–116`) и с тем, что сбрасывают `BeginNewChunk` /
   `Step.RangeInit`. Есть ли поле, которое `Reset()` сбрасывает, а `ResetForNewFolder` — нет
   (кроме намеренных `_lzma`/`_dictionarySize`)? Особенно проверить `_lastLzmaProps`/`_hasLastLzmaProps`,
   `_copyRemaining`, `_headerExpected`, `_lastProgress`.
2. **Обнуление словаря и недоверенные данные.** Сохраняется ли `clearDictionary: true` на границе
   folder'а? Может ли переиспользованный буфер отдать байты предыдущего folder'а в вывод?
   Учесть, что `BeginNewChunk` сбрасывает словарь с `clearBuffer: false` — достаточно ли этого
   для корректности и для гигиены памяти? Является ли сохранение обнуления обязательным?
3. **Overload binding и публичный API.** Действительно ли public-сигнатуры не изменились?
   Нет ли неоднозначности вызовов: обязательный `holder` стоит до optional `progress`/`token`;
   вызовы с 9 аргументами (архивный маршрут + тесты) должны связываться с public-перегрузкой.
   Проверить все call sites `DecodeFolderStreamToStream` и `DecodeStreamToStream` (включая тесты).
   Не меняет ли `(Lzma2DecoderHolder)null` в public-делегате поведение по сравнению с прежним кодом?
4. **RES-003 / SEC-012 / бюджет.** Проверка предела словаря остаётся **до** решения о переиспользовании?
   Не обходится ли предел, если holder уже держит декодер с большим словарём? Не ослаблены ли
   пределы вывода и бюджет операции? Не меняется ли поведение для folder'а, чей словарь превышает
   политику (ожидается `NotSupported`)?
5. **Разные размеры словаря.** Корректно ли обрабатывается несовпадение (новый декодер + holder
   запоминает)? Нет ли неограниченного роста числа декодеров? Что если размеры чередуются
   A,B,A,B — держатель хранит только один, аллокации ограничены?
6. **Прогресс и отмена.** Обновление `_progress` в `ResetForNewFolder` действительно предотвращает
   уход прогресса в объект первого folder'а? Не ломается ли семантика `LzmaProgress`
   (кумулятивные BytesRead/BytesWritten на folder)? Поведение отмены не изменилось?
7. **Время жизни и concurrency.** Holder локален для одного вызова `ExtractToDirectoryFromStream`?
   Нет ли разделяемого состояния между потоками/вызовами? Что при параллельном извлечении двух
   архивов? Что при исключении/отмене в середине архива — остаётся ли holder в корректном состоянии?
8. **Избыточность `Reset(clearDictionary: true)`.** Подтвердить или опровергнуть находку тимлида:
   сброс состояния уже покрыт `BeginNewChunk` + `RangeInit`, а самостоятельный вклад — обнуление.
   Если избыточен — является ли это MAJOR (лишний проход по 4 МиБ на folder) или INFO?
   Оценить, не маскирует ли эта избыточность неполноту `ResetForNewFolder`.
9. **Достаточность тестов.** Покрывают ли 10 тестов (6 P3 + 4 holder) + 2 тимлида риски §5.1–5.7?
   Матчевый тест использует повторяющиеся данные и реальный энкодер — достаточно ли этого,
   или нужен тест с явно сконструированным match-only чанком через границу folder'а?
   Есть ли непокрытый сценарий, который стоит добавить до merge?
10. **Честность границ.** Фикстура — один размер словаря на все folder'ы; вывод по времени отложен;
    ин-мемори маршрут не затронут. Не заявлено ли в отчётах/плане больше, чем доказано?

## 6. Формат вердикта

```text
VERDICT: APPROVE | APPROVE_WITH_FINDINGS | REJECT
BLOCKING: <список или «нет»>
MAJOR:    <список или «нет»>
MINOR/INFO: <список>
Ответы на вопросы §5.1–5.10 (по пунктам, с путями и строками)
Что проверено чтением кода; что осталось непроверенным и почему
Условия, при которых merge допустим (если APPROVE_WITH_FINDINGS)
```

Merge в `main` выполняется только владельцем после этого ревью, замера P4 и явной команды.
Ревьюер **не мержит и не коммитит**.

## 7. Ограничения этого ревью (честно)

- Прогоны запрещены (машина загружена) — ревью статическое; измеренные факты §4 получены тимлидом
  и не перепроверяются ревьюером. Если вывод требует прогона — сформулировать как условие.
- Вывод по **времени** ещё не сделан (P4 отложен): утверждать «ускорено» нельзя, доказано только
  снижение аллокаций, GC-сборок и пауз GC.
- Фикстура с одинаковым размером словаря на все folder'ы; случай разных размеров покрыт unit-тестами,
  но не end-to-end.
- Ин-мемори маршрут извлечения (`DecodeToArrayBounded`) не менялся и не замерялся.
