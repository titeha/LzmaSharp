# SEC-012b Executor Report — bounded BZip2 output in the 7z in-memory route

**STATUS: DONE**

**TASK:** SEC-012b — bound the *actual* decoded output of the BZip2 coder in the 7z in-memory
route to the declared unpack size, so a folder whose declared size diverges from its actual output
does not pay for unbounded `_out` growth (MAJOR-1, second family after SEC-012a/LZMA2).

**EXECUTOR:** current session (executor role). Cross-family review by `deepseek/deepseek-flash`
follows acceptance of SEC-012a + SEC-012b.

---

## 1. Summary

The BZip2 decoder grew its output array with unbounded doubling (`Array.Resize(ref _out, _out.Length * 2)`)
and an unbounded starting capacity. `TryDecodeBZip2Coder` called `BZip2Decoder.Decode` with no limit
and only compared the length *after* full decoding. A crafted folder (BZip2, small packed stream,
declared 16 bytes, actual 4 MiB) therefore paid multi-megabyte allocations before returning
`InvalidData`.

The fix threads a `maxOutputBytes` limit into `BZip2Decoder.Worker` and adds an `internal`
`DecodeBounded` entry point. The caller now bounds the output to `expectedUnpackSize`. The public
`Decode` keeps `long.MaxValue` (unlimited), so its behavior is unchanged. The public enum
`BZip2DecodeResult` (`Ok`, `InvalidData`, `NotSupported`) is **not** extended; the limit-exhausted
case maps to `InvalidData`, which is exactly what the caller already classifies as a length
mismatch — so the public result classification is unchanged.

## 2. CHANGED FILES (allowlist, exactly three)

```text
80	6  src/Lzma.Core/BZip2/BZip2Decoder.cs
3	1  src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
117	0  tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderBzip2.Tests.cs
```

Production changes, verbatim against contract §4:

- **§4.1** new private sealed `OutputLimitExceededException : Exception`.
- **§4.2** `Worker`: new `readonly long _maxOutputBytes` field; two-argument constructor
  `Worker(ReadOnlySpan<byte> input, long maxOutputBytes)` (negative clamps to 0); `Emit` now checks
  the limit before doubling, doubles but not past the limit using `long` arithmetic, and guarantees
  progress (`next <= _out.Length` throws). Starting output capacity is clamped to the limit.
- **§4.3** public `Decode` creates `new Worker(input, long.MaxValue)` (behavior unchanged); new
  `internal static BZip2DecodeResult DecodeBounded(ReadOnlySpan<byte> input, long maxOutputBytes,
  out byte[] output)` with the limit-exhaustion catch placed **first**, before the existing
  `NotSupported`/`Invalid` catches.
- **§4.4** `TryDecodeBZip2Coder` now calls `BZip2Decoder.DecodeBounded(input, expectedUnpackSize,
  out byte[] output)`. The `output.Length != expectedUnpackSize` comparison is kept as the second
  line of defense.

Test file: 5 new tests added (see §5). Existing tests and helpers (`EncodeBzip2`,
`DecodeSingleCoderFolderToArray`) are unchanged.

## 3. Pre-change checks (contract §4.5) — recorded as facts

- `grep -rn "BZip2Decoder\.Decode" src/` returns a **single** caller: `SevenZipFolderDecoder.cs:758`
  inside `TryDecodeBZip2Coder`. No other production site calls the public `Decode`, so only that one
  site moves to `DecodeBounded`.
- `expectedUnpackSize` in `TryDecodeBZip2Coder` is an `int` (`SevenZipFolderDecoder.cs:753`).
- RES-002 runs earlier on the stream: the per-folder declared-size sum is validated against
  `SevenZipMemoryPolicy.GetMaxUnpackBytes(...)` at `SevenZipFolderDecoder.cs:420-434`, before codec
  dispatch at `:633` (which reaches `TryDecodeBZip2Coder` at `:633`/`:758`). Therefore the limit
  passed to `DecodeBounded` is always representable and bounded.
- `Worker` construction: verified by compiler — the only constructor callers are the public `Decode`
  (`long.MaxValue`) and the new `DecodeBounded`. Build passed with the two-argument constructor only.

## 4. RED allocation delta — two actual numbers and threshold

The RED scenario (contract §5.1): folder with a single BZip2 coder, packed stream = a real bzip2
stream of **4 MiB of zeros** (SharpZipLib `BZip2OutputStream`), declared unpack size **16 bytes**.
Delta measured around the `DecodeFolderToArray` call via `GC.GetAllocatedBytesForCurrentThread()`
with a `GC.Collect` before/after.

| Phase | Allocation delta | Result code |
|-------|------------------|-------------|
| **Before fix** (unbounded) | **22 244 424 bytes (~21.2 MiB)** | `InvalidData` (via length check) |
| **After fix** (bounded to 16) | **4 550 808 bytes (~4.34 MiB)** | `InvalidData` (via limit) |

Threshold chosen = **8 MiB = 8 388 608 bytes**, derived from the two actual numbers:

- Lower bound (must exceed post-fix by ≥ 30%): `4 550 808 * 1.3 = 5 916 050`.
- Upper bound (must stay below pre-fix): `22 244 424`.
- `8 388 608` lies strictly between them: **84% above the post-fix value** (comfortable margin for
  run-to-run noise) and **~4x below the pre-fix value**.

Why the post-fix delta is ~4.34 MiB regardless of the limit: the format-bound block tables are still
allocated before any output (`_tt` = `(maxBlock + 1) * 4` ≈ 3.6 MiB, `_ll8` = `maxBlock` ≈ 0.86 MiB
for `_blockSize100k = 9`). Only the `_out` growth is now capped. This matches the contract's
~4.5-5 MiB expectation for tables-only.

RED status before the fix is guaranteed by the **delta assertion**, not the result code (the code is
`InvalidData` both before and after, by design). Pre-fix `22 244 424 > 8 388 608` ⇒ the test fails
(RED); post-fix `4 550 808 < 8 388 608` ⇒ passes (GREEN).

## 5. Tests added (`SevenZipFolderDecoderBzip2.Tests.cs`)

Existing tests/helpers untouched. Five new tests:

- `DecodeFolderToArray_Bzip2_ФактическийВыводБольшеОжидаемого_НеПлатитПамятью` (§5.1 RED): 4 MiB
  zeros, declared 16. Asserts `InvalidData`, empty output, and `deltaAllocated < 8 MiB`.
- `DecodeFolderToArray_Bzip2_ОжидаемыйНоль_ВозвращаетInvalidData` (§5.2 extreme, declared 0 with a
  real multi-hundred-byte stream). Asserts `InvalidData`, empty output. **Regression guard, not RED**
  (before the fix it also passed, because the length check rejected the mismatch).
- `DecodeBounded_ФактическийВыводБольшеПредела_ВозвращаетInvalidDataПустымОфом` (§5.3a): real
  `BZip2Encoder.Encode` stream, limit 16 < actual 100 000 → `InvalidData`, empty output.
- `DecodeBounded_ПределРовноФактическийВывод_ВозвращаетOkСТемиБайтами` (§5.3b): limit == exact real
  output length → `Ok`, `output.Length == limit`, bytes identical to the full decode (boundary does
  not chop the last legitimate byte).
- `DecodeBounded_ПределНольНаПотокеПустогоВхода_ВозвращаетOkПустымОфом` (§5.3c): `BZip2Encoder.Encode`
  of empty input (14-byte stream), limit 0 → `Ok`, empty output. **Covered** — `Encode([])` works
  and yields an empty decode.

Direct `DecodeBounded` access works via the existing `InternalsVisibleTo` (`Lzma.Core.csproj:36`).

## 6. Verification (all run)

| Check | Result |
|-------|--------|
| `dotnet build tests/Lzma.Core.Tests -c Release` (fresh, no `--no-build` trap) | 0 errors / 0 warnings (test project) |
| Targeted regression — `BZip2\|Bzip2\|SevenZipFolderDecoder\|Real7z\|Interop` | **411 passed / 0 failed / 0 skipped** |
| Full `Lzma.Core.Tests` | **1878 passed / 5 skipped / 1883** (matches expected 1878 / 5 / 1883) |
| `Lzma.Ui.Tests` full | **239 passed / 0 / 0** |
| `dotnet build -c Release -t:Rebuild` | **0 errors / 67 warnings** (≤ 67) |
| `git diff --numstat` | exactly 3 allowlist files |
| Public `BZip2DecodeResult` enum | **unchanged** (still `Ok`/`InvalidData`/`NotSupported`) |
| `CheckForOverflowUnderflow` | not enabled |

## 7. Code read — reviewer questions (contract §7)

- **(а) No `Emit` bypass.** `grep` confirms `_out[_outLen++] = b` (line ~180) is the only write to
  `_out`; the only other `_out =` assignments are capacity allocations in `Worker.Decode()`. Every
  byte goes through `Emit`, which enforces the limit.
- **(б) The limit exception is not swallowed as corrupted data.** `OutputLimitExceededException` is
  thrown **only** in `Emit` (`:162`, `:172`) and is caught **only** in `DecodeBounded` (`:92`),
  placed first — before `NotSupported`/`Invalid`. `Worker.Decode()` (`:180`) has no `try`/`catch`, so
  the exception propagates cleanly up to `DecodeBounded`. The existing `InvalidBZip2Exception` catch
  cannot match it (distinct type).
- **(в) Limit exhausted on the last byte stays `Ok`.** Covered by the §5.3b test (limit == exact
  real output → `Ok`, bytes identical). The check fires only when a *new* doubling is needed
  (`_outLen == _out.Length`), so a final byte that fits is never chopped.
- **(г) `_tt`/`_ll8` are not limit-bounded, but they are format-constant-bounded.** `_tt` ≤
  `(900001) * 4` ≈ 3.6 MiB, `_ll8` ≤ `900000` bytes ≈ 0.86 MiB (both bounded by `_blockSize100k ≤ 9`).
  They are not the defect and are out of scope; only `_out` is limited.

## 8. What was NOT verified

- The RED-before-fix number (22 244 424) was captured with a temporary standalone measurement test
  (deleted afterward); the same scenario + threshold is mathematically RED post-hoc
  (`22 244 424 > 8 388 608`), so the permanent RED test is guaranteed red pre-fix without a live
  revert. No live pre-fix revert of the production caller was performed.
- The `long` overflow reasoning is verified by reading (contract §4.2), not by a dedicated overflow
  test (`CheckForOverflowUnderflow` is off).

## 9. Self-review

- Only the three allowlist files changed; no other files touched.
- No existing test or helper modified (0 deletions in the test file per `--numstat`).
- Public API unchanged: one `internal` method and one private exception added; enum unchanged.
- No forbidden wording used ("fully safe", "DoS excluded", "any size", etc.). Wording: "actual output
  is bounded to the declared size", "refusal returns without materializing output", "public `Decode`
  behavior unchanged".
- Did **not** commit or push.

## 10. NEXT ACTION

Hand off to the cross-family review (`deepseek/deepseek-flash`) after SEC-012a + SEC-012b acceptance.
No commit, no push.
