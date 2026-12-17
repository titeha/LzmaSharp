# Отчёт исполнителя — Шаг C5a (RES-003)

> Отчёт инкрементальный. Контракт: `.agent/plans/security-remediation-2026-09-30/tasks/C5A_SPEC_PACK.md`.
> **Не коммитить, не пушить.**

**Проект:** LzmaSharp · **Ветка:** `fix/sec004-codec-limits` · **HEAD:** `f342fde`
**Значение предела (утвердено владельцем 2026-10-27):** 1 ГиБ на одну аллокацию кодека.

---

## 0. Итоговый статус

**STATUS: DONE**

Все шаги §6 выполнены. Предел `MaxCodecBufferBytes = 1L << 30` (1 ГиБ) стоит во всех трёх точках
(§4.2 PPMd, §4.3 LZMA1 конвейер, §4.4 продюсер BCJ2). Wire-валидация PPMd и существующие guard'ы
`> int.MaxValue` сохранены. Кодеки и их тесты не изменены.

---

## 1. STATUS: DONE (сводка)

## 2. TASK
C5a — применить политику предела размера буфера кодека (словарь LZMA/LZMA2 + память PPMd) до
аллокации в точке декодирования folder'а 7z.

## 3. CHANGED FILES (ровно три, allowlist; 0 удалённых строк — только добавления)

| Файл | +/− | Содержание |
|---|---|---|
| `src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs` | +8 / 0 | одна константа `MaxCodecBufferBytes` (§4.1) |
| `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` | +16 / 0 | три проверки (§4.2, §4.3, §4.4) |
| `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs` | +206 / 0 | 6 новых тестов + 2 хелпера |

Кодеки (`Ppmd7Model`, `Ppmd7Decoder`, `LzmaDictionary`, `LzmaDecoder`) и их тесты **не тронуты**.

## 4. VERIFICATION

- **Сборка (baseline, §6.2):** `dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок / 62 пред.
  Целевой фильтр `SevenZipFolderDecoder|Ppmd` → 257 passed / 0.
- **Rebuild (итог, §6.12):** `dotnet build -c Release -t:Rebuild` → **0 ошибок / 67 предупреждений**
  (67 — исходный уровень сборки; предупреждений из-за моих файлов нет).
- **Полный прогон Core.Tests (§6.11):** **1831 passed / 5 skipped / 1836** (бейзлайн 1830 + 6 новых
  тестов = 1836; все зелёные).
- **UI.Tests (§6.11):** **239 passed / 0 / 0**.
- **Регрессия (§6.9):** `SevenZipFolderDecoder|Ppmd|Lzma|SevenZipArchiveDecoder` → 1831 passed / 5
  skipped / 1836, всё зелёное.
- **Интероп/fixture (§6.10):** `Real7z|Interop` → 153 passed / 0.
- **Новые C5A-тесты:** 6 / 6 passed.
- **Diff-контроль:** `git diff --numstat` — ровно 3 файла allowlist; production-дифф = одна константа
  + три проверки; **0 удалённых строк** во всех файлах (существующие тесты и код не менялись).

## 5. SELF REVIEW

- Текст всех трёх проверок и константы — дословно по §4. Комментарии §4.3 и §4.4 идентичны.
- Существующие guard'ы `dictU32 > int.MaxValue → NotSupported` и `dictU32 == 0 → InvalidData` оставлены;
  новый предел (1 ГиБ < int.MaxValue) срабатывает раньше и возвращает тот же `NotSupported`.
- Wire-валидация PPMd (`[1<<11 .. 0xFFFFFFFF−36]`) в кодеке `Ppmd7Decoder` не менялась — это защита
  для других вызывающих; предел политики строже и стоит раньше, в декодере folder'а.
- Граничные тесты (memSize/dictionarySize ровно 1 ГиБ) утверждают `!= NotSupported` — предел «не
  больше», на границе срабатывания нет. Среда штатно выделила ровно 1 ГиБ, замена на `1 ГиБ−1` не
  требовалась.
- Габариты шага соблюдены: 2 production-файла (норма ≤2), 1 тестовый файл, 1 константа + 3 проверки.

## 6. NEXT ACTION
Шаг C5b — словарь LZMA2 в трёх маршрутах (не начинал; только по отдельной команде).

---

## 7. Ход выполнения по шагам (§6)

1. **Чтение файлов (сделано).** worktree чист, ветка `fix/sec004-codec-limits`, HEAD `f342fde`.
   Прочитаны: `SevenZipMemoryPolicy.cs` целиком, секции `SevenZipFolderDecoder.cs` (PPMd ~772,
   LZMA1 конвейер ~1073–1080, продюсер BCJ2 ~1693), `Ppmd7Decoder.cs:25–50`, `LzmaDictionary.cs:55–65`
   (`_buffer = new byte[size]` + `Reset(clearBuffer:true)` — аллокации остаются в кодеках). Сверил
   хелперы тестов: `CreateSingleCoderStreamsInfo`, `CreateLzma1CoderForRed`, `DecodeSingleCoderFolderToArray`.
   Установил: RES-002 (лиmite unpack folder'а, строка 420) не отсечёт поток при малом не отсечёт поток при малом
   `expectedUnpackSize` (<256 МиБ → предел = Floor 256 МиБ), поэтому поток доходит до кодека.
2. **Baseline (§6.2):** build 0/62; целевой фильтр 257 passed.
3. **§6.3 — константа §4.1 + unit-тест §5.1:** `MaxCodecBufferBytes = 1L << 30`, тест
   `C5A_Unit_MaxCodecBufferBytes_IsOneGiB`. GREEN.
4. **§6.4 — RED PPMd до правки:** `C5A_RED_Ppmd_MemSizeOverOneGiB` (memSize 1073741825).
   **RED: `InvalidData`, дельта аллокаций 1 073 774 336 байт ≈ 1,0 ГиБ**, `OutOfMemoryException` не
   возник — модель PPMd выделена до чтения данных.
5. **§6.5 — §4.2 (PPMd):** проверка между чтением `memSize` и вызовом `Ppmd7Decoder.Decode`. RED
   PPMd → GREEN (NotSupported, дельта < 1 МиБ).
6. **§6.6 — RED LZMA1 до правки + §4.3:** `C5A_RED_Lzma1_DictionaryOverOneGiB`
   (dictionarySize 1073741825). **RED: `InvalidData`, дельта 1 073 763 200 байт ≈ 1,0 ГиБ**. Внёс
   §4.3 (сразу после guard'а `> int.MaxValue`). GREEN.
7. **§6.7 — §4.4 (продюсер BCJ2) + тест:** проверил, что проверка стоит до `new LzmaDecoder`.
   Написал `C5A_Bcj2_LzmaProducer_DictionaryOverOneGiB_ReturnsNotSupportedWithoutAllocating`
   (папка BCJ2 со сборкой вручную в файле из allowlist). **Съём RED до правки (для строгости):
   `InvalidData`, дельта 1 073 762 912 байт ≈ 1,0 ГиБ**. Внёс §4.4, восстановил → GREEN.
8. **§6.8 — граничные §5.4:** `C5A_Boundary_Ppmd` (memSize = 1GiB) и `C5A_Boundary_Lzma1`
   (dictionarySize = 1GiB). Оба GREEN (`result != NotSupported`), по одному фильтром, `OutOfMemory`
   не возник.
9. **§6.9–6.11:** регрессия 1831/5/1836; интероп/fixture 153/0; полный 1831/5/1836; UI 239/0/0.
10. **§6.12–6.13:** rebuild 0/67; `git status`/`--numstat` — 3 файла allowlist, production-дифф =
    1 константа + 3 проверки, 0 удалённых строк.

---

## 8. Фактические результаты тестов (перечень 6 новых)

| Тест | Тип | Результат |
|---|---|---|
| `C5A_Unit_MaxCodecBufferBytes_IsOneGiB` | unit (§5.1) | passed |
| `C5A_RED_Ppmd_MemSizeOverOneGiB_ReturnsNotSupportedWithoutAllocating` | RED (§5.2№1) | passed (до правки RED) |
| `C5A_RED_Lzma1_DictionaryOverOneGiB_ReturnsNotSupportedWithoutAllocating` | RED (§5.2№2) | passed (до правки RED) |
| `C5A_Bcj2_LzmaProducer_DictionaryOverOneGiB_ReturnsNotSupportedWithoutAllocating` | RED-покрытие §4.4 | passed (до правки RED) |
| `C5A_Boundary_Ppmd_MemSizeExactlyOneGiB_IsNotRejectedByLimit` | граничный (§5.4) | passed |
| `C5A_Boundary_Lzma1_DictionaryExactlyOneGiB_IsNotRejectedByLimit` | граничный (§5.4) | passed |

---

## 9. Честные формулировки (без запрещённых)

- Размер буфера кодека (словарь LZMA/LZMA2 и память PPMd) ограничен политикой до 1 ГиБ на одну
  аллокацию; значения выше предела отклоняются контролируемым результатом `NotSupported` **до**
  выделения памяти.
- Предел применяется в точке декодирования folder'а 7z, а не в кодеках; кодеки и их тесты без
  изменений.
- Легитимные архивы со словарём до 1 ГиБ (в проекте — максимум 2^26 = 64 МиБ в fixture, PPMd ~16
  МиБ) проходят без отказов (запас >15 раз). Повышение публичного предела — отдельный шаг C10.
- Полная неуязвимость / «DoS исключён» не утверждается: предел — политика среды выполнения, а не
  единственная защита.
