# SPEC-PACK ALLOC-P3 — переиспользование словаря LZMA2 между folder'ами (правка в ветке)

> Выдан тимлидом локальному исполнителю (модель назначает владелец; по умолчанию
> **Ornith-1.5-35B-A3B**). Файл **самодостаточен**.
> Канонический план — `.agent/plans/7z-extract-alloc-churn.md`, шаг **P3**.
> Предыдущие шаги: `ALLOC_P1_SPEC_PACK.md` (диагностика, H1 подтверждена),
> `ALLOC_P2_SPEC_PACK.md` (гейт, вердикт **GO**). Отчёты: `EXTRACT_ALLOC_DIAGNOSIS.md`,
> `EXTRACT_ALLOC_GATE.md`; вердикты тимлида — в плане.
> Исполнитель **НЕ мержит в main, НЕ пушит, НЕ коммитит** (коммит делает тимлид/владелец после ревью).
> Отчёт исполнителя — `.agent/reports/EXTRACT_ALLOC_P3_REPORT.md`.
> **Обязательное отдельное ревью другой моделью/сессией** — исполнитель не утверждает себя сам.
>
> **Не путать с другими `P3_*` пакетами** — здесь префикс `ALLOC-`, задача `7z-extract-alloc-churn`.

## 1. Роль и рамки

- Роль: исполнитель **минимальной production-правки** + один регресс-тест.
- Один шаг = одна причина: убрать пересоздание словаря на каждый folder.
- **Ветка обязательна:** работать только в `perf/7z-extract-alloc-churn`, созданной от `main`.
  В `main` не коммитить и не мержить.
- Лимит: **≤2 production-файла + 1 тестовый файл**. Ожидаемый минимум — **1 production-файл** (см. §4).
- Публичный API не меняется. Security-меры (RES-003 предел словаря, SEC-012 пределы вывода,
  бюджет операции) **не ослабляются и не обходятся**.
- Запрещено: рефакторинг «заодно», переименования, правки XML-доков вне изменяемого кода,
  изменения существующих зелёных тестов, установка пакетов, `git reset/clean/checkout/stash`,
  коммиты, push, merge.

## 2. Состояние репозитория (проверено тимлидом 2026-12-30)

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     main (создать от неё perf/7z-extract-alloc-churn)
HEAD:      7b180b3 (замер и док: P2 гейт, вердикт GO)
Worktree:  чист
Сборка:    dotnet build bench/Lzma.Core.Benchmarks -c Release → 0 ошибок / 0 предупреждений
Фикстура:  bench/results/e2e-diag/fixture/ (128 файлов × 512 КиБ, словарь 4 МиБ,
           fixture.7z = 12 827 095 байт) — переиспользовать, не пересоздавать
Окружение: i9-13900F, Windows 11 28000.3782, .NET SDK 10.0.112, runtime 10.0.16
```

## 3. Установленные факты (P1 + вердикт тимлида, P2 + вердикт тимлида)

```text
Причина:    на каждый folder создаётся новый LzmaDecoder → новый LzmaDictionary → new byte[4 МиБ].
            128 folder'ов × 4 МиБ = 512 МиБ ≈ 99.1% от 516.62 МиБ суммарных аллокаций.
            Дополнительно конструктор делает Array.Clear на 4 МиБ (≈16.41 мс на 128 раз).
Следствие:  63 полные (Gen2) сборки на одно извлечение против 5 у ZIP-контроля; LOH-давление.
Гейт P2:    GO. Target P4: total allocated ≤ 20 МиБ на той же фикстуре (ожидаемо ~9 МиБ),
            снижение ≥ 25× (жёсткий минимум ≥ 10×), время min/median не хуже шума,
            пик WorkingSet не вырос, тесты зелёные, вывод побайтово идентичен.
Важно:      абсолютные времена P2 сняты под давлением памяти (T≈1186 мс против ≈800 в A/B) —
            не сравнивать с ними; замер P4 делает тимлид отдельно, back-to-back.
```

## 4. Место правки и проверенные тимлидом инварианты

**Единственный ожидаемый production-файл:**
`src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs`

```text
:177   _lzma ??= new Lzma1.LzmaDecoder(new Lzma1.LzmaProperties(3, 0, 2), _dictionarySize);
:219   if (_lzma is null || header.ResetDictionary)
:222       _lzma = new Lzma1.LzmaDecoder(props, _dictionarySize);   // ← источник 512 МиБ
:229   _lzma.SetProperties(props);        // ветка «props сброшены, словарь не сброшен»
:232   _lzma.BeginNewChunk(resetState: header.ResetState, resetDictionary: header.ResetDictionary);
```

Проверено тимлидом по коду (исполнитель обязан перепроверить и подтвердить в отчёте):

1. **`LzmaDecoder.Reset(bool clearDictionary)` — полный сброс состояния**
   (`src/Lzma.Core/Lzma1/Decoder/LzmaDecoder.cs:181`): range coder, словарь, все вероятностные
   модели (`_isMatch/_isRep/_isRepG0/_isRepG1/_isRepG2/_isRep0Long`), `_lenDecoder`,
   `_repLenDecoder`, `_distanceDecoder`, `_literal`, `_state`, `_previousByte`, rep-дистанции,
   `_step`, литеральный scratch, pending-match, **`_isTerminal`/`_terminalResult`**,
   **`_totalInputBytes`**. То есть эквивалентен свежему объекту при тех же props и размере словаря.
2. **`SetProperties` (`:721`, internal) корректно меняет props без словаря**: при смене `Pb`
   пересоздаёт `_isMatch`/`_isRep0Long` и `_numPosStates`/`_posStateMask`; при смене `Lc`/`Lp`
   пересоздаёт `_literal`; выставляет `_step = Step.RangeInit`.
3. **Размер словаря постоянен** в пределах экземпляра `Lzma2IncrementalDecoder`
   (`_dictionarySize` задаётся в конструкторе) → resize не нужен.
4. **`LzmaProperties` — `readonly record struct`** (`Lzma1/LzmaProperties.cs:35`) → value-equality,
   сравнение через `Equals`/`==` корректно.
5. **`BeginNewChunk` (`:752`) уже сбрасывает словарь без обнуления**
   (`_dictionary.Reset(clearBuffer: false)`, комментарий «Do NOT clear the buffer (can be huge)»),
   range coder, terminal latch, pending-match, литеральный scratch. Вызывается на каждом чанке
   и после переиспользования сработает повторно — это допустимо (идемпотентно).
6. **`LzmaDictionary` использует `_buffer.Length` как размер кольца** (12+ мест: `Size`,
   wrap `_pos == _buffer.Length`, проверки distance и т.д.), поля `_size` нет.
   **Следствие: `ArrayPool<byte>.Shared.Rent` НЕ является drop-in** — для не-степеней двойки
   вернёт буфер больше запрошенного и сломает семантику кольца; плюс `LzmaDictionary`
   не `IDisposable`, возврата в пул нет. **Этот вариант в P3 не делать.**

## 5. Что именно сделать

**Механизм (предписан по фактам §4):** в ветке `Lzma2IncrementalDecoder.cs:219–222` вместо
безусловного `new LzmaDecoder(props, _dictionarySize)` **переиспользовать существующий `_lzma`**,
когда он уже есть, применив полный сброс и установку props:

- если `_lzma is null` → создать как сейчас (первый чанк);
- иначе → `_lzma.SetProperties(props)` + `_lzma.Reset(clearDictionary: true)`.

**Консервативный выбор `clearDictionary: true` обязателен.** Он сохраняет существующее обнуление
буфера (поведение нового объекта) и убирает именно аллокации. Переход на `clearDictionary: false`
(экономия ~16 мс memset) — **отдельное решение с ревью**, в P3 не делать: это изменение гигиены
памяти для недоверенных данных, а не оптимизация аллокаций.

Требования к правке:
- поведение и выходные байты **не меняются**;
- публичный API не меняется (`Reset` уже public, `SetProperties` internal, та же сборка);
- пределы RES-003/SEC-012 и бюджет операции не затрагиваются;
- никаких правок `LzmaDictionary.cs` / `LzmaDecoder.cs` не ожидается; если они понадобились —
  это второй production-файл (допустимо), третий → `BLOCKED`.

## 6. Обязательный регресс-тест (один тестовый файл)

Новый файл в `tests/Lzma.Core.Tests/` (например `Lzma2/Decoder/Lzma2DictionaryReuseTests.cs`).
Тест должен **падать до правки и проходить после** либо быть явно помечен как characterization
с объяснением. Минимальное покрытие:

1. **Отсутствие протечки словаря между folder'ами:** архив из нескольких folder'ов, где второй
   полагается на чистый словарь; при протечке вывод отличался бы. Побайтовое сравнение с ожидаемым.
2. **Смена props между folder'ами** (разные `lc/lp/pb`) — проверка `SetProperties`, включая смену
   `Pb` (пересоздание pos-state таблиц) и `Lc/Lp` (пересоздание literal decoder).
3. **Несжатый (copy) чанк с reset-флагом** рядом с LZMA-чанками — взаимодействие
   `ResetDictionaryForCopyChunk` / `AppendUncompressed` с переиспользованием.
4. **Повторное использование одного экземпляра `Lzma2IncrementalDecoder`** для нескольких
   последовательных архивов/потоков (если сценарий поддерживается API) — сброс между ними.

Существующие тесты **не менять**. Тесты пределов (RES-003 словарь 1 ГиБ, SEC-012 фактический вывод)
должны остаться зелёными без правок — это доказательство, что меры не ослаблены.

## 7. Проверка (выполнить и приложить вывод)

```text
git switch -c perf/7z-extract-alloc-churn        # от main, один раз
dotnet build src/Lzma.Core -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
dotnet build bench/Lzma.Core.Benchmarks -c Release
dotnet run -c Release --project bench/Lzma.Core.Benchmarks --no-build -- extract-e2e bench/results/e2e-diag p3check 1 64 128
git status --short
git diff --stat
git diff --check
```

Приёмка:
- сборка 0 ошибок; новых предупреждений в изменённых файлах нет;
- **полный** набор `Lzma.Core.Tests` зелёный (числа passing/failing/skipped приложить);
- новый тест RED→GREEN (или characterization с объяснением);
- прогон `extract-e2e` на фикстуре: `Ok`, **0 расхождений SHA-256**, и **total allocated ≤ 20 МиБ**
  (ожидаемо ~9 МиБ) — это предварительная проверка target, финальный замер P4 делает тимлид;
- `git diff --name-only` содержит только разрешённые файлы; `git diff --check` чист;
- ветка `perf/7z-extract-alloc-churn`, `main` не затронут.

## 8. Allowlist

```text
PRODUCTION (≤2, ожидается 1):
  src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs
  (второй — только если доказана необходимость, из: Lzma1/Decoder/LzmaDecoder.cs, Lzma1/LzmaDictionary.cs)
ТЕСТЫ (1 файл):
  tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs   (новый)
ОТЧЁТ:
  .agent/reports/EXTRACT_ALLOC_P3_REPORT.md
GITIGNORED:
  bench/results/**
ЗАПРЕЩЕНО: всё остальное, включая Program.cs, ExtractE2EReport.cs, csproj, sln, docs/**,
  другие файлы .agent/**, публичный API, существующие тесты; коммиты, push, merge в main
```

## 9. Формат отчёта

1. Состояние репозитория: ветка, HEAD, `git status` до/после.
2. Подтверждение инвариантов §4 (по пунктам, с путями и строками).
3. Фактический дифф (построчно) и почему он минимальный.
4. Новый тест: что именно проверяет, RED→GREEN (вывод до и после) или characterization.
5. Вывод всех команд §7 с числами (тесты passing/failing/skipped, build, extract-e2e: alloc/peak/Ok/хеши).
6. Самопроверка: поведение не изменено, API не изменён, пределы не ослаблены, `clearDictionary: true`.
7. Что НЕ проверялось и какие остались неизвестные.
8. Риски для ревьюера: на что смотреть в первую очередь (протечка словаря, props, copy-чанки).

## 10. Стоп / эскалация

- Нужен **третий** production-файл или изменение публичного API ⇒ `BLOCKED`.
- Инварианты §4 не подтвердились (например, `Reset` неполон) ⇒ `BLOCKED` с фактами, правку не делать.
- Существующие тесты красные не по своей правке ⇒ `BLOCKED`, не «чинить» чужие тесты.
- Захочется переключиться на `ArrayPool` или `clearDictionary: false` ⇒ **нельзя**, это отдельные решения.
- Сборка/тесты красные после своей правки ⇒ откатить только свою правку, вернуть `BLOCKED` с выводом.
- Машина нагружена ⇒ замеры не проводить, вернуть `BLOCKED` (код и тесты можно делать).

## 11. Что дальше (не часть этого пакета)

P4 — чередующийся замер до/после **на свободной машине** (тимлид), target ≤ 20 МиБ, время не хуже
шума, пик не вырос. P5 — merge в `main` только при всех критериях плана и явной команде владельца.
Обязательное отдельное ревью другой моделью/сессией до merge.
