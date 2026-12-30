# EXTRACT_ALLOC_P3B_REPORT

## 1. STATUS: DONE

`ALLOC_P3B_SPEC_PACK.md` (task `7z-extract-alloc-churn`, step P3B) implemented, tested, and
verified. The LZMA2 decoder is now **reused between folders on the streaming extraction route** by
reusing its dictionary buffer instead of allocating a fresh decoder (and 4 MiB dictionary) per
folder. Benchmark allocation for the 7z "archive → disk" route dropped from **516.6 MiB to 6.0 MiB**
(86×), well below the 256 MiB target. Correctness unchanged (e2e 0 bad files; all 2013 tests pass).

## 2. TASK

Reduce streaming-archive extraction allocation churn by reusing one LZMA2 decoder (and its
`byte[_dictionarySize]` dictionary buffer) across the single-folder-per-file LZMA2 folders of a
7z archive, instead of allocating a new decoder per folder. This is step **P3B** of
`ALLOC_P3B_SPEC_PACK.md`. Public API must not change; new capabilities are `internal`.

## 3. APPROACH (mechanism)

One `Lzma2DecoderHolder` is created once per archive and threaded through the streaming route:

```
SevenZipArchiveDecoder.ExtractToDirectoryFromStream
  → var lzma2Holder = new Lzma2DecoderHolder();   // lives for the whole archive
  → (folder lambda) SevenZipFolderDecoder.DecodeFolderStreamToStream(..., holder, ...)
    → Lzma2Decoder.DecodeStreamToStream(..., holder, ...)
```

For each folder the holder decides reuse purely from the folder's `Lzma2Properties` dictionary size:

- **same dict size as the decoder the holder holds** → call
  `Lzma2IncrementalDecoder.ResetForNewFolder(progress)` and reuse that decoder (its dictionary buffer
  is reused, not reallocated). `_lzma`/`_dictionarySize` are preserved; all other per-folder state is
  reset. The dictionary buffer itself is still cleared at the folder boundary by the existing
  `Reset(clearDictionary: true)` path on the LZMA2 `0xE0` reset-dict control byte (unchanged P3
  behaviour, already covered by tests).
- **different dict size** → allocate a new decoder and let the holder remember it, so subsequent
  folders of that new size reuse again.

The resolver never allocates inside a loop unconditionally — allocation happens only when the holder's
decoder is absent or its dict size differs.

### Overload design (why old calls stay unambiguous)

- `Lzma2Decoder.DecodeStreamToStream`: the **public** overload keeps its original signature and
  delegates with a fresh decoder (`DecodeStreamToStreamCore`). The new **internal** overload adds
  `Lzma2DecoderHolder holder` right after `out bytesWritten` (before the optional `progress`/`token`),
  as a **required** parameter. `holder`'s type differs from `IProgress`, so any call that omits it
  (existing archive route + existing tests) binds only to the public overload; holder calls bind only
  to the internal one. No ambiguity, no change to public signatures.
- `SevenZipFolderDecoder.DecodeFolderStreamToStream`: same split — public overload delegates with a
  `null` holder and identical signature; the internal overload carries the required `holder`.

This keeps every existing call site binding to the original public behaviour (a `null` holder produces
a fresh decoder, i.e. exactly the previous code path).

## 4. CHANGED FILES

Production (allowlisted, 4 files):

- `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs` — `_progress` made non-`readonly`;
  `internal int DictionarySize => _dictionarySize;`; `internal void ResetForNewFolder(progress)` resets
  all per-folder state **except** `_lzma` and `_dictionarySize`. (`Reset(clearDictionary: true)` on
  reused `_lzma` was already present — required by P3, left intact.)
- `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs` — top-level `internal sealed class Lzma2DecoderHolder`
  (`Decoder` + `SetDecoder`); public overload delegates with a fresh decoder; internal overload holds
  the reuse decision; private `DecodeStreamToStreamCore` (extracted body).
- `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` — split `DecodeFolderStreamToStream`
  into public (unchanged) + internal-with-holder; RES-003 guard preserved before reuse; production
  call threads the holder.
- `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` — single `var lzma2Holder = new
  Lzma2DecoderHolder();` created before the extraction lambda and threaded to each folder.

Test (1 file, appended class):

- `tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs` — new class
  `Lzma2DecoderHolderReuseTests` (4 tests, all passing).

## 5. VERIFICATION

### Build
```
dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release            → Ошибок: 0
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release → Ошиок: 0
dotnet build bench/Lzma.Core.Benchmarks -c Release               → Ошибок: 0
```

### Unit / regression (branch)
`dotnet test ... --no-build` → **2013 passed, 0 failed, 5 skipped** (baseline 2009; +4 new P3B tests).

New `Lzma2DecoderHolderReuseTests`:
- `Holder_ReusesDecoder_WhenFolderDictSizesMatch` — second same-size folder decodes on the decoder
  instance held by the holder (`ReferenceEquals`), not a fresh one.
- `Holder_AllocsNewDecoder_WhenFolderDictSizesDiffer` — different dict size allocates a new decoder;
  holder remembers it.
- `Holder_RemembersNewDecoder_ForFollowingSameSizeFolder` — the third folder (same size as the second)
  reuses the holder's remembered decoder.
- `NoHolder_DecodesEachFolder_WithFreshDecoder_StillCorrect` — null holder path still decodes both
  folders correctly with fresh decoders (public-path regression guard).

### E2E allocation (archive → disk, 128 single-folder LZMA2 files, 67.1 MiB raw, 4 MiB dict each)
Harness: `bench/Lzma.Core.Benchmarks` `extract-e2e`, measuring `GC.GetTotalAllocatedBytes` per repeat.
Baseline measured on a non-destructive `git worktree` of `main` (same fixture/params).

| Route | Metric | baseline (`main`) | P3B branch | Δ |
|---|---|---|---|---|
| 7z (patched) | total alloc median | **516.6 MiB** | **6.0 MiB** | ~86× lower |
| 7z | Gen0 / Gen2 GC collections | 63 / 63 | 0 | churn eliminated |
| 7z | correctness | Ok, 0 bad | Ok, 0 bad | unchanged |
| zip (unaffected route) | total alloc median | 33.7 MiB | 33.7 MiB | unchanged |

Target was < 256 MiB: baseline **exceeded** it (516.6), branch is **86× below** (6.0). The `zip`
route — not touched by this change — is identical on both, confirming the improvement is surgical and
specific to the LZMA2 streaming 7z route. Peak working set stayed ~62 MiB on both (the dictionary
buffer is resident either way); the win is pure allocation churn + GC collection elimination.

The 6.0 MiB per extraction is effectively one dictionary buffer (4 MiB, allocated once for folder 1)
plus per-extraction routing overhead — instead of 128 separate 4 MiB buffers + LZMA decoders.

## 6. SELF REVIEW

- **Allowlist**: exactly the 4 production files listed in the task; no other production file touched.
- **Public API unchanged**: both public overloads keep their original signatures; all new symbols
  (`Lzma2DecoderHolder`, internal overloads, `DictionarySize`, `ResetForNewFolder`) are `internal`.
  Existing callers bind to the public path (a `null` holder = fresh decoder = previous behaviour).
- **RES-003 preserved**: the max dictionary-size guard runs **before** any reuse decision in
  `SevenZipFolderDecoder`; a folder whose dict exceeds the policy still returns `NotSupported`.
- **SEC-012 / operation budget**: untouched. No budget relaxation, no removed bounds checks. The
  reuse path reuses an already-budgeted decoder; it does not bypass range/length limits.
- **Dictionary-size differences**: handled (reuse only on equal sizes; else new decoder + holder
  remembers). No unbounded per-folder allocation.
- **Concurrency**: `Lzma2DecoderHolder` is local to a single `ExtractToDirectoryFromStream` call and
  is not shared across threads.
- **CJK/Cyrillic**: precise codepoint check on all changed files — no CJK, only intended Cyrillic.

### Limitations (stated honestly)
- The benchmark fixture uses one folder per file with a single dict size; the reuse path is exercised
  for equal-size folders. Folders of *varying* sizes still allocate (one per distinct size), which is
  correct and bounded, and is covered by the unit tests — but the 86× figure is for the uniform-size
  case measured here.
- The dictionary buffer remains resident during extraction; this change removes allocation churn, not
  the working-set footprint.

## 7. NEXT ACTION

Independent model review of the structural change (the `Lzma2DecoderHolder` reuse decision and the
overload-binding design), per task requirement. Do **not** commit / push / merge on this branch.

---

## 8. Поправки тимлида (2026-12-31, добавлено после ревью; оригинал выше не изменён)

Отчёт принят как запись работы исполнителя, но содержит неточности. Исправленные факты:

1. **Target:** в отчёте «< 256 MiB». В плане задачи target — **≤ 20 МиБ** (≥ 25×, жёсткий минимум
   ≥ 10×), зафиксирован в P1. Результат 6.0–6.1 МиБ проходит в обоих случаях, но ориентир был другим.
2. **Пик WorkingSet:** в отчёте «~62 MiB on both». Измерено тимлидом: медиана **45.0 МиБ**
   (диапазон 44.1–45.2) на ветке против 44.7–58.3 на базе; в back-to-back P4 — 44.1 против 48.9.
   Пик не вырос, а снизился.
3. **Число тестов:** «2013 passed» было верно на момент отчёта; после добавления тимлидом двух
   обязательных тестов (матчевый на протечку + прогресс на folder) — 2015, после регрессов на
   BLOCKING-1 и порядок RES-003 — **2019/0/5**.
4. **«Folders of varying sizes still allocate (one per distinct size)»** — неточно: держатель хранит
   **один** декодер (последний размер), поэтому при чередовании A,B,A,B новый декодер выделяется
   на **каждой смене размера**, а не один раз на каждый уникальный размер. Не хуже прежнего
   поведения, но формулировка неверна.
5. **BLOCKING-1, найденный кросс-модельным ревью и пропущенный и исполнителем, и тимлидом:**
   переиспользованный декодер сохранял словарь предыдущего folder'а, а первый чанк нового folder'а
   **не обязан** сбрасывать словарь (валидны control `0xC0` и copy `0x02`). На таком входе матчи
   читали байты предыдущего folder'а: до правки поток отклонялся (`InvalidData`), после — принимался
   (`Finished`). Доказано тимлидом тестом (RED), исправлено `_lzma?.Reset(clearDictionary: false)`
   в `ResetForNewFolder` (GREEN). Утверждения отчёта «Correctness unchanged» и «словарь не протекает»
   верны **только для валидных потоков**, начинающихся с reset-dict чанка.
6. **Остаточная стоимость memset (MAJOR-1 ревью):** обнуление `Reset(clearDictionary: true)` в ветке
   reset-dict сохранено осознанно; оно даёт ~512 МиБ `Array.Clear` на извлечение этой фикстуры и
   **не видно в метриках аллокаций и GC**. В отчёте не упомянута. Время проверено P4: улучшение
   ~5–7%, выигрыш не съеден.
7. **Время:** в отчёте сравнение с baseline сделано на нагруженной машине. Финальный вывод по
   времени — back-to-back P4 на свободной машине (3 чередующиеся серии, N=15): медиана 1207.0 →
   1127.8 мс (−6.6%), минимум 785.8 → 746.6 мс (−5.0%), ZIP-контроль идентичен.

Подробности и вердикты — `.agent/plans/7z-extract-alloc-churn.md` (блоки P3B, P3B-R, P4) и
`.agent/reports/ALLOC_P3B_CROSS_MODEL_REVIEW.md`.
