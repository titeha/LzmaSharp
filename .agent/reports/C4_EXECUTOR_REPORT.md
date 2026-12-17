# C4 — отчёт исполнителя (RES-002, предел in-memory распаковки folder'а)

> Исполнитель: `ornith-1.5-35b-a3b`. Ревью production-диффа — кросс-семейное, `qwen3-coder-next`
> (read-only по пакету тимлида), сам исполнитель себя не ревьюет. Приёмка фактами — тимлид.
> Не коммитить, не пушить.

---

## 1. STATUS: DONE

Микрошаг C4 выполнен полностью. Все проверки из §6 пройдены, критерии приёмки §7 выполнены фактами.

---

## 2. TASK

Ограничить пиковую память in-memory маршрута декодирования folder'а 7z (RES-002): ввести политику
`SevenZipMemoryPolicy` (FLOOR 256 МиБ, CAP 1 ГиБ, K=1024, отказ `NotSupported`) и поставить две
доминирующие проверки суммы заявленных unpack-размеров в точках входа `DecodeFolderToArray` и
`TryDecodeBcj2InputStreamsToArrays`.

## 3. CHANGED FILES (ровно три, allowlist)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs        (НОВЫЙ, internal)
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs        (2 правки, +16 строк ×2)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs (+201 строка, 11 тестов)
```

Сигнатуры пяти приватных помощников (`:740`, `:762`, `:796`, `:1048`, `:1628`) **не менялись**.
`grep -rn "SevenZipMemoryPolicy" src/` → только `Decoding/SevenZipMemoryPolicy.cs` и два вызова
в `Decoding/SevenZipFolderDecoder.cs`. В публичном API не виден.

---

## 4. VERIFICATION (факты)

### 4.1 Branch / worktree
- Ветка: `fix/sec004-resource-budgets` (активна, переключаться не нужно).
- HEAD: `c872152`. Worktree чист до начала работы.

### 4.2 Baseline (до правок)
- `dotnet build tests/Lzma.Core.Tests -c Release` → **0 ошибок / 62 предупреждения**.
- `dotnet test ... --filter "FullyQualifiedName~SevenZipFolderDecoder"` → **194 passed / 0 skipped**.
- Полная rebuild-сборка проекта на baseline: 0 ошибок / **67 предупреждений** (уровень совпадает
  с тем, что заявлен в §1 как baseline).

### 4.3 RED до правки (фактический исход)
Тест `C4_RED_DeclaredUnpack300MiB_SeveralPackedBytes_ReturnsNotSupportedWithoutAllocating`:
folder с одним LZMA-кодером, заянный unpack **300 МиБ**, packed — 5 байт.

- До правки тест **падает**. Факт:
  - результат декода = `InvalidData` (не `NotSupported`) — код дошёл до кодека;
  - дельта `GC.GetAllocatedBytesForCurrentThread()` = **315 642 256 байт** (~300,8 МиБ) — декодер
    выделил `new byte[300 МиБ]` до попытки декода.

### 4.4 Политика
`SevenZipMemoryPolicy.cs` создан дословно по §4 (числа: `FloorBytes = 256L << 20`,
`CapBytes = 1L << 30`, `Amplification = 1024L`, отказ `NotSupported`, насыщение вместо
переполнения).

### 4.5 После правок (Green)

| Проверка | Результат |
|---|---|
| `--filter "FullyQualifiedName~SevenZipFolderDecoder"` | **205 passed / 0 skipped** (194 baseline + 11 новых) |
| `--filter "FullyQualifiedName~SevenZipArchiveDecoder"` | **211 passed / 0 skipped** |
| Регрессия `FolderDecoder\|ArchiveDecoder\|SevenZipReal7z\|Interop` | **569 passed / 0 skipped** |
| Полный прогон `Lzma.Core.Tests` | **1815 passed / 5 skipped** (1804 + 11 новых) |
| `Lzma.Ui.Tests` (полный) | **239 passed / 0 skipped / 0 failed** |
| `dotnet build -c Release -t:Rebuild` | **0 ошибок / 67 предупреждений** (≤ 67) |

Предупреждения из моих файлов (`SevenZipMemoryPolicy.cs`, `Decoding/SevenZipFolderDecoder.cs`) —
**0**.

### 4.4 Новые тесты (11)
- Unit самой политики (6): `ZeroPacked→Floor`, `Negative→Floor`, `Cap/Amplification→Cap`,
  `long.MaxValue→Cap (без переполнения)`, `GetMaxUnpackBytes(1)→Floor`, `Monotonic` на выборке.
- RED (1): 300 МиБ, дельта аллокаций < 1 МиБ + `NotSupported`.
- Граница на пределе (1): ровно `limit` → не `NotSupported` (предел не срабатывает).
- Граница +1 байт (1): `limit + 1` → `NotSupported`.
- Пол (2): 256 МиБ ровно при packed=1 → не `NotSupported`; 256 МиБ + 1 → `NotSupported`.

Boundary/floor-тесты построены на Copy-кодере (`methodId [0x00]`, `input.ToArray()`), поэтому
**не выделяют** больших буферов — гигабайтов в тестах нет.

---

## 5. SELF REVIEW

- Production-дифт хирургичный: два одинаковых блока проверки, вставленных дословно по §4 — в
  `DecodeFolderToArray` сразу после проверки `folderUnpackSizes` и до ветвления на BCJ2, и в
  `TryDecodeBcj2InputStreamsToArrays` сразу после той же проверки. Сигнатуры приватных помощников
  не тронуты.
- Код отказа `NotSupported` (не `InvalidData`): данные формата корректны, превышена политика среды.
- Все 11 новых тестов зелёные; существующие тесты не менялись; новые fixture-файлы не создавались.
- Интероп с настоящим 7-Zip и `TestData/Real/*` зелёные (в составе 569 регрессии) — доказательство
  отсутствие ложных отказов (наибольший легитимный распакованный файл в fixture — 70 МиБ, пол
  256 МиБ его покрывает).
- Числа политики в отчёте и коде совпадают: FLOOR 256 МиБ, K 1024, CAP 1 ГиБ.

### Отклонения от `ACCEPTANCE_C.md` §C4 (перенесены дословно по смыслу §3)
1. **Две доминирующие проверки вместо пяти поточечных.** Приёмка требует проверку во всех точках
   `:740`, `:762`, `:796`, `:1048`, `:1628`. Фактически достаточно двух доминирующих проверок в
   точках входа: каждая из пяти аллокаций не больше заявленного размера соответствующего потока
   folder'а, а сумма заявленных размеров проверяется до входа в конвейер. Проверки в самих
   помощниках потребовали бы менять сигнатуры пять приватных методов ради того же результата.
2. **Действие предела на не-LZMA2 потоковый маршрут.** Вторая часть утверждения приёмки
   («streaming-маршрут этой константой не ограничивается») верна только для одиночного LZMA2: для
   PPMd/LZMA1/Deflate/Deflate64/BCJ2 потоковый маршрут идёт через `DecodeFolderToArray`, значит
   предел на него действует — сознательное решение.

---

## 6. NEXT ACTION

Сдать дифт тимлиду на приёмку (§7). Не коммитить, не пушить (поDirectиву). При необходимости —
ревью production-диффа кросс-семейной моделью `qwen3-coder-next` (read-only по пакету тимлида).
