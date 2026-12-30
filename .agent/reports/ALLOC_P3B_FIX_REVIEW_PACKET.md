# Re-review packet: ALLOC-P3B-FIX — закрытие BLOCKING-1 и рекомендованных MINOR

> Роль: **тот же независимый кросс-модельный ревьюер** (другая облачная модель), что писал
> `.agent/reports/ALLOC_P3B_CROSS_MODEL_REVIEW.md` (вердикт REJECT, 1 BLOCKING / 1 MAJOR / MINOR).
> Это **повторное ревью исправления**, не полный повтор первого.
> **Правки кода и тестов, коммиты, push, merge — запрещены.**
>
> **Прогоны:** машина свободна (решение владельца 2026-12-31). `dotnet build` и `dotnet test`
> **разрешены**, если ваш набор инструментов их поддерживает — это усилит проверку.
> Бенчмарки/замеры не требуются: они выполнены тимлидом, числа приведены в §4.
> Если что-то запускаете — приложите точную команду и фактический вывод.
>
> Файл отчёта: `.agent/reports/ALLOC_P3B_FIX_REVIEW.md` (самодостаточный).
> Язык отчёта: русский или английский; сообщения владельцу в чате — на русском.

## 1. Scope

```text
Репозиторий: W:\Projects\Windows\LzmaSharp
Ветка:       perf/7z-extract-alloc-churn
Ревизовано ранее: a6e80d9      Текущий HEAD: 4710f12      База: a4d7ac1 (main)
Коммит исправления: 4710f12 (8 файлов, +814/−27, из них production +33/−27)

Production-дифф a6e80d9..4710f12 (поведенческая правка — ОДНА строка):
  src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs
      + _lzma?.Reset(clearDictionary: false);   в ResetForNewFolder
      + переписан XML-док/remarks (закрытие m1)
  src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs
      - Lzma2DecoderHolder holder  →  + Lzma2DecoderHolder? holder   (internal-перегрузка, m3)
  src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
      - Lzma2DecoderHolder holder  →  + Lzma2DecoderHolder? holder   (internal-перегрузка, m3)

Тесты:
  tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs   (+129)
      + Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder      (0xC0 первым чанком)
      + Holder_SecondFolderFirstChunkCopyNoDictReset_DoesNotLeakPreviousFolder  (copy 0x02 первым)
      + хелперы CopyChunk / LzmaChunkNoDictReset / Folder1FillsDictionary /
        Folder2MatchOnlyNoDictReset / DecodeFolder / Concat
      + усилен Holder_ProgressPerFolder_ReportsToOwnProgress (m5): фиксируется recA.Items.Count
        после folder A и сравнивается после folder B
  tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderHolderPolicyTests.cs  (новый, 94)
      + Holder_LoweredCodecLimit_NotSupported_AndHolderUnchanged   (m6)
      + Holder_DefaultLimit_StillOk_AfterLoweredRefusal            (m6)

Документы: план (блоки P3B-R, P4, правка P5.1), отчёт исполнителя (§8 «Поправки тимлида»),
           ваш предыдущий отчёт добавлен в git без изменений.
```

## 2. Ваше BLOCKING-1 и что сделано

Ваша находка (цитата по смыслу): `ResetForNewFolder` сохранял `_lzma` вместе с `_totalWritten` и
байтами предыдущего folder'а; первый чанк folder'а **не обязан** сбрасывать словарь (валидны
`0xC0` и copy `0x02`); `SetProperties` и `BeginNewChunk(resetDictionary: false)` словарь не трогают;
`TryCopyMatch` проверяет только `_totalWritten < distance` → матчи читают чужие байты.
До правки P3B — `InvalidData`, после — `Finished`: **fail-open**.

**Тимлид пропустил это** (включая добавленный им матчевый тест на реальном энкодере — он всегда
начинает с reset-dict). Находка принята полностью.

**Доказательство (RED), выполнено тимлидом до правки:**
```text
Тест: Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder
  folder 1: copy-чанк 0x01, payload 'A'×64 (наполняет словарь), end marker
  folder 2: чанк 0xC0 (props + reset state, БЕЗ reset dict), payload =
            LzmaTestSimpleMatchEncoder.Encode_MatchOnly_Distance1_MatchLen5_9(props, pos:0, matchLen:5),
            unpackSize = 5, end marker
  без holder (эталон, свежий декодер): InvalidData
  с holder (переиспользование):        Finished      ← протечка подтверждена
Вывод команды: «Не пройден ... Expected: InvalidData  Actual: Finished»
```

**Исправление (ваш вариант A):** в `ResetForNewFolder` добавлен
`_lzma?.Reset(clearDictionary: false)` — логический сброс сохранённого декодера
(`_totalWritten`/`_pos` = 0, модели/состояние/previousByte/terminal/pending-match сброшены)
**без освобождения и без обнуления буфера**. Для валидного потока с `0xE0` ветка reset-dict
по-прежнему делает `SetProperties` + `Reset(clearDictionary: true)` (обнуление сохранено).

**GREEN:** тест проходит; полный набор **2019 пройдено / 0 падений / 5 пропущено (2024)**.

## 3. Закрытие остальных ваших замечаний

| Замечание | Что сделано |
|---|---|
| **m1** доккомментарий | XML-док `ResetForNewFolder` переписан: убрано неверное «Reset внутри SetProperties» и «сбрасывает всё состояние»; явно сказано про логический сброс `_lzma` и про то, что обнуление — отдельный вызов в ветке reset-dict |
| **m3** nullability | `Lzma2DecoderHolder?` в обеих internal-перегрузках; public-делегаты по-прежнему передают `(Lzma2DecoderHolder)null` (каст нужен для разрешения перегрузки) |
| **m5** тест прогресса | Добавлена фиксация `recA.Items.Count` после folder A и `Assert.Equal` после folder B — утечка отчётов в первый рекордер теперь ловится прямо |
| **m6** RES-003 + holder | Новый файл `SevenZipFolderDecoderHolderPolicyTests.cs`, 2 теста: (1) первый проход Default → Ok и holder наполнен, тот же folder с `MaxCodecBufferBytes = 1 MiB` → `NotSupported`, `Assert.Same` держателя и пустой вывод; (2) отказ на пустом holder → `holder.Decoder == null`, затем Default → Ok |
| **m2** отчёт исполнителя | В `.agent/reports/EXTRACT_ALLOC_P3B_REPORT.md` добавлен §8 «Поправки тимлида» (оригинал не изменён): target ≤ 20 МиБ, пик 45.0/44.1, 2019 тестов, «один декодер на последний размер» вместо «one per distinct size», BLOCKING-1, остаточный memset, время по P4 |
| **m7** план | Устаревший target «≤ ~70 МиБ» в P5.1 заменён на ≤ 20 МиБ (≥25×, минимум ≥10×); статус «ПРИНЯТО» уточнён как приёмка тимлида, затем REJECT внешнего ревью, затем закрытие BLOCKING |
| **m4** неоднозначность при позиционном `null` | **Не менялось** (осознанно): текущих call sites нет (проверено вами), переименование internal-перегрузки ради будущего риска расширило бы дифф. Зафиксировано как documented trap. Оцените, приемлемо ли |
| **MAJOR-1 (M1)** memset | **Решение: обнуление оставлено осознанно.** Остаточная стоимость ~512 МиБ `Array.Clear` на извлечение этой фикстуры зафиксирована в плане; в метриках аллокаций/GC не видна. Переход на `clearDictionary: false` планом запрещён без отдельного ревью — вынесено в отдельное решение владельца, не смешивалось. Время проверено P4 (улучшение ~5–7%), выигрыш не съеден |

## 4. Факты, измеренные тимлидом (машина свободна)

```text
P4 back-to-back (A = main a4d7ac1 в worktree, B = ветка; 3 чередующиеся серии B1,A1,B2,A2,B3,A3
по 5 повторов → N=15 на сторону; одна фикстура 128 файлов / 64 МиБ / словарь 4 МиБ; CPU ~6%):
  7z   alloc медиана      516.61 → 6.03 МиБ   (~86×)
  7z   Gen0/Gen1/Gen2     63 → 0
  7z   паузы GC медиана   21.0 → 0.00 мс
  7z   пик WS медиана     48.9 → 44.1 МиБ     (не вырос)
  7z   время медиана      1207.0 → 1127.8 мс  (−6.6%)
  7z   время минимум      785.8 → 746.6 мс    (−5.0%)
  zip  время медиана      637.1 → 637.1 мс    (контроль идентичен)
  zip  alloc              33.71 → 33.71 МиБ
  корректность            Ok, 0 расхождений SHA-256 на обеих сторонах
Дрейф машины: серия 1 «холодная» (A1 7z ~790 мс), серии 2–3 прогретые (~1210 мс); замедлились
обе стороны и оба маршрута. Парные сравнения: A2/B2 −6.7%, A3/B3 −6.4%; холодный режим −5%.
Тесты ветки: 2019/0/5 (2024 всего). Сборка src/Lzma.Core и bench: 0 ошибок.
После правки BLOCKING-1 (3 повтора): alloc 6.1 МиБ, Gen0/1/2 = 0, паузы GC 0.00 мс,
пик 44.8 МиБ, все Ok, 0 расхождений; время медиана 1129.6 мс в том же прогретом режиме,
что B2/B3 (~1130) → регресса от правки нет. ZIP: 33.7 МиБ, 640 мс.
```

## 5. Вопросы повторного ревью

1. **BLOCKING-1 закрыт полностью?** Переберите **все** варианты первого чанка folder'а после
   `ResetForNewFolder`: `0x00` (end), copy `0x01`/`0x02`, LZMA `0x80`/`0xA0`/`0xC0`/`0xE0..0xFF`.
   Есть ли путь, где байты или `_totalWritten` предыдущего folder'а остаются достижимы?
   Учтите `_hasLastLzmaProps = false` и ветку copy-чанка (`ResetDictionaryForCopyChunk`,
   `AppendUncompressed`).
2. **Корректность самого сброса.** Покрывает ли `LzmaDecoder.Reset(clearDictionary: false)` всё,
   что нужно, включая `_previousByte`, pending-match, terminal latch, `_step`? Нет ли состояния,
   которое он НЕ сбрасывает и которое не покрывается последующим `BeginNewChunk` / `RangeInit`?
3. **Двойной сброс.** Для валидного `0xE0` теперь идут `Reset(false)` (в ResetForNewFolder),
   затем `SetProperties` + `Reset(true)`, затем `BeginNewChunk`. Нет ли противоречия/потери
   состояния? Не ломает ли это семантику `0xE0` (сброс словаря/состояния/props)?
4. **Паритет с маршрутом без holder.** Достаточны ли assertions новых тестов
   (`Assert.Equal(baseline.Result, ...)`, `Assert.Equal(baseline.Output, ...)`,
   `Assert.NotEqual(Finished, ...)`)? Второй тест (copy `0x02`) содержит условный
   `if (Finished) DoesNotContain('A')` — не слабее ли это нужного? Что бы вы усилили?
5. **Тесты RES-003 + holder (m6).** Корректны ли они и действительно ли проверяют порядок
   «предел до переиспользования»? Не пропускают ли случай, когда holder уже держит декодер
   с большим словарём, а options понижены?
6. **Цена правки.** `Reset(false)` на каждый folder — дополнительный проход по моделям (для `0xE0`
   модели сбрасываются дважды). Есть ли измеримая/ожидаемая цена? Подтверждаете ли, что замер после
   правки не показывает регресса?
7. **Nullability (m3).** Не меняет ли `Lzma2DecoderHolder?` разрешение перегрузок и поведение
   public-делегатов? Остаётся ли ловушка m4 и приемлемо ли её оставить?
8. **Решение по MAJOR-1.** Приемлемо ли осознанно оставить обнуление с зафиксированной остаточной
   стоимостью ~512 МиБ memset, или вы считаете это блокирующим для merge?
9. **Документы.** Достаточно ли поправок m2/m7? Нет ли в плане/отчётах утверждений, которые
   по-прежнему заявляют больше доказанного (особенно «словарь не протекает» — теперь с оговоркой
   про логический сброс)?
10. **Итог.** Есть ли что-то ещё, блокирующее merge? Если нет — сформулируйте условия, при которых
    merge допустим.

## 6. Формат вердикта

```text
VERDICT: APPROVE | APPROVE_WITH_FINDINGS | REJECT
BLOCKING: <список или «нет»>   (BLOCKING-1 предыдущего ревью: закрыт / не закрыт, с обоснованием)
MAJOR / MINOR / INFO: <списки>
Ответы на §5.1–5.10 по пунктам, с путями и строками
Что проверено чтением, что прогонами (с точными командами и выводом)
Условия допустимости merge
```

Merge выполняет только владелец явной командой; ревьюер не мержит и не коммитит.

## 7. Границы (честно)

- Замеры P4 и после правки выполнены тимлидом; ревьюер может их не перепроверять (бенчмарки
  не требуются). Если перепроверяете тесты — приложите фактический вывод.
- Фикстура с одинаковым размером словаря на все folder'ы; e2e-случай разных размеров не покрыт
  (признанная граница, unit-тесты есть).
- Ин-мемори маршрут извлечения (`DecodeToArrayBounded`) не менялся и не замерялся.
- Остаточный memset (~512 МиБ на извлечение этой фикстуры) сохраняется осознанно; это не регресс
  относительно базы (там он тоже был), но и не устранено.
