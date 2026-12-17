# Review packet: SEC-012a + SEC-012b — bounded actual output of LZMA2 and BZip2 in the 7z in-memory route (finding MAJOR-1)

> Role: **independent cross-family reviewer** (`deepseek/deepseek-flash`, assigned by the owner on
> 2026-11-19). Reading code, searching, building and running tests is allowed. Editing production code
> or tests, committing, pushing and changing configuration is **forbidden**.
> Report file: `.agent/reports/SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`.
> Report language: English or Russian, both are fine (the team lead reads both). Any message to the
> owner in chat must be in Russian.
>
> Your previous review of this branch: `.agent/reports/BRANCH_REVIEW_phase-C.md` — you found MAJOR-1
> yourself and measured it. This packet covers the fix for that finding, both halves in one run.

## 1. Scope

```text
Repository: W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec004-codec-limits
Base:       a070f5c   (state before the fix)
HEAD:       4a20b15
Commits:    65819e6  SEC-012a  LZMA2
            4a20b15  SEC-012b  BZip2
Commands:   git log --oneline a070f5c..4a20b15
            git diff a070f5c..4a20b15 --stat
            git diff a070f5c..4a20b15 -- src/Lzma.Core
```

Five files, +391/−12: `Lzma2Decoder.cs`, `BZip2Decoder.cs`, `SevenZipFolderDecoder.cs`,
`SevenZipFolderDecoder.Tests.cs`, `SevenZipFolderDecoderBzip2.Tests.cs`.

Contracts (read them, they contain the reasoning and the questions):
`tasks/SEC012A_SPEC_PACK.md` §3–§5 and §7, `tasks/SEC012B_SPEC_PACK.md` §3–§5 and §7, both under
`.agent/plans/security-remediation-2026-09-30/`.
Executor reports: `.agent/reports/SEC012A_EXECUTOR_REPORT.md`, `.agent/reports/SEC012B_EXECUTOR_REPORT.md`.

## 2. What the defect was (your own measurements, for reference)

| Input | Call | Before the fix |
|---|---|---|
| 7z 45 907 B, one LZMA2 folder, declared 16 B, actual 300 MiB of zeros | `DecodeToEntries` / `DecodeToArray` | `InvalidData`, allocation delta 1 389 370 384 B |
| 7z 351 551 B, actual 2.25 GiB | same | **`OutOfMemoryException` escaping the public API** |
| BZip2 folder, packed 242 B, declared 16 B, actual 300 MiB | `DecodeFolderToArray` | `InvalidData`, delta 1 239 829 456 B |

Root cause: RES-002 bounds the **declared** sum only; the length check ran **after** full decoding,
and the codec output buffers grew without an upper bound.

## 3. What was changed (anchors verified at HEAD 4a20b15)

**LZMA2** — `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs`
- `:87` new `internal DecodeToArrayBounded(input, dictionaryProp, maxOutputBytes, out output, out bytesConsumed, progress, token)`.
- `:373` private core gained `long maxOutputBytes = long.MaxValue` **at the end** of the parameter list,
  so the three public `DecodeToArray` overloads compile unchanged (binary compatibility of the
  published package preserved).
- `:377` flag `decoderAskedForMoreOutput`; `:390` refusal `remaining <= 0 && flag` → `NeedMoreOutput`
  with `output = []` (no materialisation).
- `:403` `writer.GetSpan(chunk).Slice(0, chunk)` — the span is **clamped** to the remaining allowance.
- `:416` flag set; the old "decoder made no progress" guard kept with `&& chunk > 0`.

**BZip2** — `src/Lzma.Core/BZip2/BZip2Decoder.cs`
- `:78` new `internal DecodeBounded(input, maxOutputBytes, out output)`; `:92` catches the new private
  `OutputLimitExceededException` (`:116`) **first**, before `NotSupported` / `InvalidData`.
- Public `Decode` unchanged in signature; it now constructs `new Worker(input, long.MaxValue)`.
- `:145`/`:153` `_maxOutputBytes` field, negative normalised to 0.
- `:161`–`:172` `Emit`: refusal before writing a byte, doubling capped by the limit, arithmetic in
  `long`, progress guarantee `next <= _out.Length` → same refusal.
- `:199`–`:204` starting capacity capped by the limit.
- Public `enum BZip2DecodeResult` **not extended** (still `Ok` / `InvalidData` / `NotSupported`):
  limit exhaustion maps to `InvalidData` with empty output, which is what the caller already returned
  for a length mismatch.

**Callers** — `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs`
- `:760` BZip2 → `DecodeBounded(input, expectedUnpackSize, …)`.
- `:1034` LZMA2 in-memory pipeline → `DecodeToArrayBounded(…, maxOutputBytes: expectedUnpackSize, …)`;
  `:1055` explicit `NeedMoreOutput → InvalidData`.
- `:1697` BCJ2 producer → same bounded call with `expectedSize`; `:1710` explicit
  `NeedMoreOutput → InvalidData`.
- The declared sizes used as limits are themselves bounded by RES-002 (`:434`, `:1448`); the
  `decoded.Length != expected…` checks were kept as a second line of defence.

## 4. Facts already verified by the team lead (you may re-check, not required)

```text
dotnet build -c Release -t:Rebuild        → 0 errors / 67 warnings (= baseline)
Lzma.Core.Tests                           → 1878 passed / 5 skipped / 1883
Lzma.Ui.Tests                             → 239 / 0 / 0
targeted BZip2|Bzip2|FolderDecoder|Real7z|Interop → 411 / 0 / 0 (incl. external 7-Zip interop)
targeted FolderDecoder|Lzma2|Real7z|Interop|ArchiveDecoder → 772 / 0 / 0
CI: 45631833413 (65819e6) and 46060329810 (4a20b15) — success on ubuntu, windows, macos
Independent RED, taken by reverting production files to the base and rebuilding the test project:
  LZMA2: delta 6 251 672 B (executor measured 6 251 560 B; 112 B of run-to-run noise)
  BZip2: "RED/GREEN delta=22244424 threshold=8388608" — byte-for-byte equal to the executor's number
After the fix: LZMA2 delta < 1 MiB; BZip2 delta 4 550 808 B (~4.34 MiB = format tables only:
  _tt ≈ 3.6 MiB, _ll8 ≈ 0.86 MiB at _blockSize100k = 9), threshold 8 MiB justified by both numbers.
Result codes did NOT change (InvalidData before and after) — RED is carried by the delta assertion.
No new dependencies: the test csproj was not touched; SharpZipLib 1.4.2 was already a test-only
reference used by the existing EncodeBzip2 helper.
```

## 5. Questions the review must answer (each with a verdict and `file:line` evidence)

1. **LZMA2 span clamping.** Is `writer.GetSpan(chunk).Slice(0, chunk)` correct with respect to the
   `ArrayBufferWriter<byte>` contract, and is `writer.Advance(written)` still valid for every
   `written ≤ chunk`? Can `GetSpan(0)` throw or return an unusable span?
2. **LZMA2 termination.** With `chunk == 0` (limit exhausted but the decoder has not yet asked for
   more output), can the loop spin forever or allocate? Trace the flag logic at `:377`, `:390`, `:416`
   and the `chunk > 0` guard. Is there an input for which the decoder keeps returning
   `NeedMoreOutput` with `consumed == 0 && written == 0` while `chunk == 0`?
3. **LZMA2 zero declared size.** For a stream consisting only of the end marker and
   `maxOutputBytes = 0`, is `Finished` with empty output guaranteed (test
   `SEC012A_Bounded_ZeroDeclared_EndMarkerOnly_…`)? And is the explicit `NeedMoreOutput → InvalidData`
   branch at `:1055` / `:1710` really necessary — i.e. without it, would an empty `decoded` pass the
   length check for a declared size of 0 and be accepted as a valid folder?
4. **`bytesConsumed` semantics after refusal.** On the limit path the core sets
   `bytesConsumed = inputOffset` and `output = []`. Do any callers rely on `bytesConsumed` after a
   non-`Finished` result (BCJ2 producer, `SevenZipFolderDecoder`, stream fallback)? Is the value
   meaningful or misleading there?
5. **BCJ2 producer coverage.** The second call site (`:1697`) has **no dedicated RED test**: the
   existing helper `CreateBcj2FolderWithLzma2Producer` hardcodes `packSizes [3,2,1,4]` and declared
   sizes `[1,123,4,3]`, and the contract explicitly allowed skipping a new layout helper. Is reading
   the code plus the direct tests of the shared core sufficient, or do you consider this a coverage
   gap that must be closed before the release? If it must be closed, propose the cheapest test.
6. **BZip2 bypass of `Emit`.** Is there any path that writes into `_out` outside `Emit` (direct
   indexing, `Array.Copy`, block-copy routines, the final CRC/run-length stage) and therefore escapes
   the limit? Check the whole `Worker.Decode` body.
7. **BZip2 exception routing.** Can `OutputLimitExceededException` be swallowed by an existing
   `catch` inside the decoder (or by a `catch (Exception)`), turning a limit refusal into
   `InvalidData` for the wrong reason, into `NotSupported`, or into an escaping exception? Verify the
   catch order in `DecodeBounded` (`:92`) and in the public `Decode`.
8. **BZip2 boundary.** When the limit is reached exactly on the last byte of the stream, is the result
   `Ok` with the full output (test `SEC012B_Bounded_LimitExactlyActual_OkWithSameBytes`)? Is the
   starting-capacity clamp (`:199`–`:204`) safe when the limit is 0 and the stream is empty, and when
   `maxBlock > limit`?
9. **Format tables not bounded.** `_tt` and `_ll8` are bounded by format constants, not by the limit.
   Do you agree this is correct, and is ~4.3 MiB per BZip2 folder an acceptable residual cost? Note
   that RES-002 bounds the declared sum per folder, not the number of folders.
10. **Behaviour change and consumers.** Both fixes turn "decode everything, then reject" into "reject
    early". Trace the result codes to the public API and to the UI: any place where the earlier
    refusal changes observable behaviour beyond memory (partial output, progress reports,
    `bytesConsumed`, cancellation semantics, `SevenZipProgress` denominators)? Does anything need to
    be stated in `docs/SDL.md` or in the 1.4.0 compatibility notes?
11. **Test quality.** Any vacuous test among the ten new ones? Is the 8 MiB BZip2 threshold robust on
    CI machines with different GC behaviour (the test calls `GC.Collect()` before/after)? Would you
    make the assertion tighter or looser, and why?

## 6. Out of scope for this review

- Public codec APIs without a limit (`LzmaAloneIncrementalDecoder`, `Lzma2Decoder.DecodeToArray` with
  an explicit `dictionarySize`, `Ppmd7Decoder`) — separate card SEC-016, the owner decided to fix code.
- The aggregate in-memory ZIP bound (SEC-017, already merged as `a070f5c`) and the Deflate
  amplification constant (SEC-014b, `6215abc`) — reviewed separately, not part of these two commits.
- Architecture separation, public limit options (C10), UI messages (C13), P/Invoke and `unsafe`
  (forbidden by the owner), test seams (rejected by the owner).
- Changing the approved policy numbers (256 MiB / 1024 / 1 GiB) or the Deflate format bound 1032 —
  only with a concrete legitimate scenario that they break, with file and sizes.

## 7. Report format

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: count and list (or "none")
MAJOR:    count and list
MINOR:    count and list
ANSWERS TO QUESTIONS 1–11: one section each, with file:line evidence
WHAT I DID NOT VERIFY: honest list (unrun scenarios, unavailable platforms, assumptions)
```

Every finding needs `file:line`, a reproduction scenario (input data or call sequence), a
BLOCKING / MAJOR / MINOR qualification and a minimal proposed fix. Mark clearly when a finding rests
on an assumption rather than on reading code or on a run. Separate "code defect", "test gap" and
"documentation inaccuracy".

Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated",
"works everywhere". Do not present assumptions as verified facts.
