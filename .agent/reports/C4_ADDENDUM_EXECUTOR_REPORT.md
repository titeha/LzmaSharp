# C4-аддендум — отчёт исполнитель (закрытие находок M1–M6)

> Шаг поверх принятого C4 (коммит `4e4cf4d`). Ревью:
> `.agent/reports/C4_CROSS_FAMILY_REVIEW_deepseek-flash.md` (`APPROVE_WITH_COMMENTS`,
> 0 BLOCKING / 0 MAJOR / 9 MINOR). Закрыты 6 находок: M1/M2 — формулировки, M3/M4/M5/M6 —
> тестовые пробела. M7/M8/M9 не трогали.

---

## 1. STATUS: DONE

Все шесть находок закрыты. Production-дифф — только комментарии (ни одной строки кода, ни одной
сигнатуры). 4 новых теста зелёные и проверены на дискриминирующую силу фактически. Существующие
тесты не меняли, новые fixture-файлы не создавали. Не коммитили, не пушили.

## 2. TASK

1. M1/M2 — уточнить формулировки в документации (XML-док типа + комментарии обоих блоков RES-002).
2. M3/M4/M5/M6 — 4 новых теста, покрывающих арифметика суммы, вторую точку входа, ветвь усиления
   и поведение на больших размерах.

## 3. CHANGED FILES (ровно три, allowlist)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs        (+10 / -5, только XML-док)
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs       (+6 / -2, только комментарии)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs  (+187 / -0, только добавления)
```

- `SevenZipFolderDecoder.cs`: заменена первая строка комментария в ОБАИХ блоках RES-002
  (`:406`, `:1385`) на 3-строочный текст из §3.2; дальше в блоках ничего не меняло.
- `SevenZipMemoryPolicy.cs`: XML-док типа заменён дословно по §3.1.
- Тестовый файл: добавлены 4 теста (`C4_M3*`, `C4_M4*`, `C4_M5*`, `C4_M6*`) и 3 хелпера
  (`CreateMinimalFolderStreamsInfo` с расширенной сигнатурой, `CreateTwoCoderChainStreamsInfo`,
  `CreateBcj2StreamsInfo`). Сигнатуры production-методов и 5 приватных помощников не менялись.
- `grep -rn "SevenZipMemoryPolicy" src/` → только `Decoding/` (файл политики + два вызова в
  `SevenZipFolderDecoder.cs`). В публичном API не виден.

## 4. VERIFICATION (факты)

### 4.1 Baseline
- `dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок / 62 предупреждения.
- `--filter "FullyQualifiedName~SevenZipFolderDecoder"` → **205 passed / 0 skipped**.

### 4.2 Production-дифф — только комментарии (сверено построчно)
- `SevenZipFolderDecoder.cs`: добавлено 6, удалено 2 — **все строки комментарии** (`// …`), 0
  строк кода.
- `SevenZipMemoryPolicy.cs`: добавлено 10, удалено 5 — **все строки XML-док** (`///` и `<…>`),
  0 строк кода.
- Контрольный sha256 production-файла после всех дискриминационных правок восстановлен и
  совпадает (`657b968d…`); следов модификации кода нет.

### 4.3 M1/M2 (комментарии)
- Сборка после правок: 0 ошибок / 62 предупреждения.
- `SevenZipFolderDecoder*` → **205 passed / 0 skipped** (число не изменилось).

### 4.4 Четыре новых теста — зелёные
- `--filter "FullyQualifiedName~SevenZipFolderDecoder"` → **209 passed / 0 skipped** (205 + 4).

| Тест | Что проверяет | Фактический результат |
|---|---|---|
| `C4_M4_TryDecodeBcj2InputStreamsToArrays_SumOverLimit_ReturnsNotSupported` | 2-я точка входа, сумма `> предела` | `NotSupported` |
| `C4_M6_FolderUnpackSizeOverIntMaxValue_ReturnsNotSupportedWithoutException` | `folderUnpackSizes=[ulong.MaxValue,ulong.MaxValue]` | `NotSupported`, без исключения |
| `C4_M3_SumOfTwo200MiBStreams_ExceedsLimit_ReturnsNotSupported` | сумма 2×200 МиБ = 400 МиБ > пола | `NotSupported` |
| `C4_M5_AmplificationBranch_AtLimit_NotRejected_And_OverLimit_Rejected` | packed = `Cap/Ampl−1`; сумма = предел / предел+1 | `≠NotSupported` / `NotSupported` |

### 4.5 Дискриминирующая сила (сломать → собрать → прогнать → восстановить, sha256 подтверждён)

| Тест | Изменение кода | Было (живой код) | После ломки | Вывод |
|---|---|---|---|---|
| M4 | удалить блок проверки `:1385`–`:1398` | `NotSupported` | `InvalidData` (из `TryGetFolderPackedStreamRanges`: сумма `packSizes [3,2,1,4]=10` > 5-byte packed) | **падает** ✓ |
| M3 | замена суммы на максимум (`max(200,200)=200 МиБ < 256 МиБ`) | `NotSupported` | `InvalidData` (линейный конвейер доходит до Copy-кодера) | **падает** ✓ |
| M5 | замена в декодере `>` на `>=` | `≠NotSupported` (на пределе) | `NotSupported` (равенство пределу отклонено) | **падает** ✓ |
| M6 | удалить сравнение RES-002 **и** защиту `> int.MaxValue` (линия 685) | `NotSupported` | `InvalidData` (конвейер идёт с `(int)ulong.MaxValue = -1`) | **падает** ✓ |

### 4.6 Тотальпрогон
- Точечная регрессия (`FolderDecoder|ArchiveDecoder|SevenZipReal7z|Interop`) → **573 passed / 0 skipped** (569 + 4).
- `dotnet test tests/Lzma.Core.Tests -c Release` → **1819 passed / 5 skipped / 1824**.
- `dotnet test tests/Lzma.Ui.Tests -c Release` → **239 passed / 0 skipped / 0 failed**.
- `dotnet build -c Release -t:Rebuild` → **0 ошибок / 67 предупреждений** (≤ 67).
- `git status --short` / `git diff --numstat` → ровно три файла allowlist.

---

## 5. SELF REVIEW

- **Production-дифт чист:** timlid может сверить построчно — ни одной изменённой строки кода/сигнатуры.
- **M7/M8/M9 не затрагивались.**
- **Существующие тесты и их ожидания не меняли** (тестовый файл: +187 / −0); новые fixture-файлы отсутствуют.
- **Ловушка `--no-build` пройдена:** после дискриминационных правок (модификация → `cp`-восстановление)
  был выполнен пересбор перед `--no-build`. Первоначальный прогон без переборки дал 9 ложных
  падений (старый бинрь с отключёными защитами) — выявлено, пересобрали, 209/0.
- **Переработка M3/M6.** Изначальный вариант §4.1 (один Copy-кодер, `folderUnpackSizes` из двух
  элементов) оказался недискриминирующим: после обхода проверки суммы срабатывает топологическая
  проверка `folderUnpackSizes.Length != coderCount` (`:622`) → `NotSupported`, что замаскировало
  различие. M3/M6 переделаны на валидную 2-кодерную цепочку
  (`CreateTwoCoderChainStreamsInfo`: 2 Copy-кодера, `BindPairs=[(1,0)]`, `NumInStreams=NumOutStreams=2`,
  `folderUnpackSizes.Length == coderCount == 2`) — после обхода проверки суммы конвейер доходит до
  Copy-кодера и возвращает `InvalidData`, а не `NotSupported`.
- **Числа политики совпадают** с утверждёнными (FLOOR 256 МиБ, K 1024, CAP 1 ГиБ) и с C4.

### Честные находки (перес с тем, что в спецификации не совсем так)

1. **M6 (насыщение).** Утверждение спецификации «удаление насыщения ломает M6» в этом кодеbase не
   выполняется. Причина: для размеров `> int.MaxValue` `NotSupported` дают ДВЕ независимые защиты —
   насыщающая сумма RES-002 (`:413`) и защита `> int.MaxValue` в конвейере (`:685`); удаление любой
   одной не меняет результат. Чистый цикл насыщения вообще наблюдательно недостижим: переполнение
   `long` (сумма > 9,2e18) требует >4,29 млрд элементов по `int.MaxValue`, чего не даёт валидная
   топология. Поэтому M6 сформулирован как проверка свойства «огромный заянный объём →
   `NotSupported` без `OverflowException`» (прямое требование §4.6), а его дискриминирующим
   изменением фактически является одновременное удаление обеих защит (проверено: → `InvalidData`).
   Чистый цикл насыщения (`:413`) оставлен как защитный код; отдельно его «сломать и увидеть падение»
   в этом unchecked-сборке нельзя.
2. **M5 (дискриминация).** В спецификации (§6) указано «замена `>=` на `>` в политике». Фактически
   функция политики непрерывна на границе (`packedLength = Cap/Amplification`), поэтому замена в
   политике ничего не меняет. Реально тест ломает замена сравнения в декодере `>` на `>=`
   (проверено фактически: заявление «на пределе ≠ NotSupported» падает).

## 6. NEXT ACTION

Сдать дифт и отчёт тимлиду на приёмку (§6). Не коммитить, не пушить (по директиве). При желании —
отдельная проверка формулировок M1/M2 визуально против §3.1/§3.2.
