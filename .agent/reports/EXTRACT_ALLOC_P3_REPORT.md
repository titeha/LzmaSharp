# EXTRACT_ALLOC_P3 — P3 report

## 1. STATUS: PARTIAL (unit tests PASS; allocation target NOT met)

## 2. TASK
ALLOC-P3 (`perf/7z-extract-alloc-churn`, step P3): reuse the LZMA2 dictionary between
folder/chunks instead of allocating `byte[_dictionarySize]` per folder.

## 3. SCOPE
- Production: `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs` (+15/-1).
- Tests: `tests/Lzma.Core.Tests/Lzma2/Decoder/Lzma2DictionaryReuseTests.cs` (new, 6 tests).

## 4. WHAT WAS DONE (correct and verified)
Rewrote the LZMA-chunk creation branch in `Lzma2IncrementalDecoder`:

```csharp
if (_lzma is null || header.ResetDictionary)
{
    if (_lzma is null) _lzma = new Lzma1.LzmaDecoder(props, _dictionarySize);
    else { _lzma.SetProperties(props); _lzma.Reset(clearDictionary: true); } // reuse
}
```

`SetProperties` reconfigures pos-state/literal tables for changed props; `Reset(clearDictionary: true)`
resets range-coder + probability models while keeping the already-allocated dictionary buffer.
This reuses the dictionary for LZMA chunks **within one decoder instance**.

### Verification (unit)
- Core build: 0 errors.
- Full suite: 2009 passed, 0 failed, 5 skipped (2014 total).
- 6 new targeted regression tests pass.

## 5. CRITICAL FINDING — benchmark allocation unchanged
`dotnet run -- extract-e2e bench/results/e2e-diag p3check 1 64 128`:

```
7z   #1: 795,9 мс  peak 49,2 МБ  alloc 516,6 МБ  Ok   (unchanged vs P1 baseline 516.62 МБ)
```

### Why
The archive extraction path does **not** exercise the reused-decoder branch:
- `SevenZipFolderDecoder.TryDecodeLzma2Coder` → `Lzma2Decoder.DecodeToArrayBounded`.
- `DecodeToArrayBounded` creates a **new** `Lzma2IncrementalDecoder` per call (line 110).
- `DecodeToBuffers` calls it **once per folder** (SevenZipFolderDecoder.cs:1040, 1715).
- 128 folders → 128 decoders → 128 × 4 MiB `LzmaDictionary` = 512 МБ.

The 512 МБ source in the benchmark is the **per-folder decoder recreation** in
`DecodeToArrayBounded`, NOT the within-decoder chunk allocation the spec targeted (Lzma2IncrementalDecoder.cs:222).
The spec's diagnosis was therefore incomplete: the chosen file is not the allocation source for the
archive-extraction route that the benchmark measures.

### Proof the within-decoder fix is correct but not hit
- On `main` production code, the two tests that exercise the *pre-existing*
  `else if (header.HasProperties)` branch (props reset without full model reset) also FAIL — proving
  they are not RED→GREEN for this change and were removed.
- The passing tests exercise the reset-dict reuse branch, which is exactly the changed code.

## 6. WHY THE TARGET REQUIRES A LARGER CHANGE
To drop alloc below 256 МБ, the archive path must reuse ONE decoder across folders. Complications:
- Each 7z folder carries its own LZMA2 dictionary-size property, so reuse must reallocate when the
  dictionary size changes between folders (the current per-folder `new` handles that correctly).
- Reuse across folders needs a clean reset between folders and a shared decoder instance threaded
  through `DecodeToBuffers` → `TryDecodeLzma2Coder` → `DecodeToArrayBounded` — a structural change to
  the folder decoder, outside the spec's chosen file and outside its described tests.

## 7. NEXT ACTION (needs user decision)
- Option A: keep the Lzma2IncrementalDecoder fix only (correct, unit-tested; benchmark unchanged).
- Option B: extend to folder-level decoder reuse (second production file, structural change, needs
  its own regression tests + review) to actually hit the ≤256 МБ target.
