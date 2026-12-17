# C7b — Executor Report

## STATUS: DONE

Closes review findings **M1** (encrypted-path guard does not discriminate a full revert),
**m1** (cumulative accounting uncovered at integration level) and **m3** (production comment
spelling) of `C7_CROSS_FAMILY_REVIEW_deepseek-flash.md`. No production code changed, no test seam
added, no existing assertion weakened. Nothing committed, nothing pushed.

Scope, per contract allowlist (three files):
- `src/Lzma.Core/Zip/ZipStreamExtractor.cs` — comment spelling only (m3).
- `tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs` — one added assertion (M1) + one comment
  block corrected (M1 backstop).
- `tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs` — one new test (m1).

## 1. What each change closes

### M1 — encrypted-path report-count assertion (test-only, one line)
Added to `C7_EncryptedDeflate_ProgressNotDoubleCounted`, after the existing final-size assertion:

```csharp
Assert.True(reports.Count >= 2, $"reports={reports.Count} (pre-fix code reported only once)");
```

It discriminates a revert of `WriteEncryptedEntry`: the wrapper reports per 64 KiB output chunk
(4 reports on the legit 208 000-byte fixture), the pre-fix branch reported exactly once. The
`maxReported <= 16` assertion on the size-mismatch path did **not** cover the wrapper being absent.

Also corrected the comment block of `C7_RED_EncryptedDeflate_ActualOverDeclared_MaxProgressBounded`:
removed the false claim that "a revert to an unwrapped write is a compile error because the
`Crc32WriteStream` constructor now requires a budget", and stated the real backstop — the pair of
tests now covers "the write path goes through the budgeted wrapper at all" (the report-count
assertion, genuinely RED) and "the budget value is live" (the `maxReported <= 16` assertion, which
fails if the budget is neutered). Comments in English.

### m1 — new cumulative-budget test (plain path, `ZipStreamExtractor.Tests.cs`)
`C7B_Deflate_BudgetIsCumulative_FirstChunkAcceptedThenRefused`: reuses the 1 MiB-zeros fixture and
`PatchDeclaredUncompressedSize`, but patches the declared size to **70000**. Assertions:
`result == InvalidData`, `Assert.Single(reports)` (exactly one report), `maxReported == 65536`.

### m3 — production comment spelling (comment-only)
Replaced «заченный» → «заявленный» in five comment lines of `ZipStreamExtractor.cs`
(256, 271, 281, 304, 305). `grep -c "заченный"` (wrong stem) = 0; `grep` for the correct word = 5.
`git diff -- src/` contains only those five comment lines. No executable line touched.

## 2. Baseline (before changes)
- `dotnet build tests/Lzma.Core.Tests -c Release` → 0 errors.
- `--filter FullyQualifiedName~C7_` → **4 passed / 0 failed** (the `C7_` substring does not match the
  new `C7B_`-prefixed test, which is expected).

## 3. RED (regression-exists-demonstration), taken by temporary production revert
Allowed **only** to take RED. Production file restored to base, test project rebuilt, filter run,
then the file restored byte-identical (see §5).

Reverted: `git checkout 529e090 -- src/Lzma.Core/Zip/ZipStreamExtractor.cs` → rebuild test project → run.

With production at `529e090`, `--filter FullyQualifiedName~C7_` → **2 passed / 2 failed**:
- `C7_RED_Deflate_ActualOverDeclared_MaxProgressBounded` → **FAILED** (pre-fix the plain deflate
  path wrote unbounded; max reported ≈ 1 048 576 against declared 16).
- `C7_EncryptedDeflate_ProgressNotDoubleCounted` → **FAILED**, message
  `reports=1 (pre-fix code reported only once)` — the new M1 assertion fires.

The new m1 test runs under the `C7B_` prefix, so it was measured separately (the `C7_` filter does
not match it):
- `C7B_Deflate_BudgetIsCumulative_FirstChunkAcceptedThenRefused` → **FAILED** pre-fix
  (`Assert.Single(reports)` reported Actual 16 — the unbounded pre-fix path reported once per 64 KiB
  chunk; reviewer-verified `maxReported` was 1 048 576 pre-fix vs the post-fix 65 536).

All three new/changed assertions are therefore genuinely pre-fix-discriminating.

## 4. Post-fix verification (production restored + m3 applied)
- `--filter FullyQualifiedName~C7_` → **4 passed / 0 failed**.
- `--filter FullyQualifiedName~C7B_` → **1 passed / 0 failed**.
- Targeted regression
  (`ZipStreamExtractor|ZipStreamEncryption|ZipExtract|ZipStreamReader|WinZipAes|ZipAes7ZipInterop`)
  → **132 passed / 0 failed**.
- Full `Lzma.Core.Tests` → **1898 passed / 5 skipped / 1903** (one new test, as expected).
- `Lzma.Ui.Tests` → **239 passed / 0 / 0**.
- `dotnet build -c Release -t:Rebuild` → **0 errors / 67 warnings**.

## 5. Production file restore proof (sha256)
A copy of the HEAD production file was saved before the experiment
(`/tmp/zipstream_head_backup.cs`).

- HEAD production sha256 (pre-experiment): `5461458590ba3fc29a555766d5b17e180e3d0ca93648b6dd37556c5df5f8fd72`
- After `git checkout HEAD -- src/Lzma.Core/Zip/ZipStreamExtractor.cs`: `git status --short` clean for
  that file, `diff -q` vs the saved copy → **IDENTICAL** (sha256 matched). The revert-and-restore is
  complete and byte-exact.
- After the m3 comment fixes (current committed state):
  `07b20f31af9c464b901e71abb4238f9fefc12917e165a9dfcbd8dd5cac192a1f`.

The current production file therefore differs from HEAD by exactly the five m3 comment lines and by
nothing else. `git diff -- src/` is comment-only (`git diff --numstat` = `5 5`).

## 6. Final git state
- `git status --short`: exactly the three allowlist files modified.
- `git diff --numstat`:
  - `5 5  src/Lzma.Core/Zip/ZipStreamExtractor.cs` (comment spelling only)
  - `12 4  tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs` (comment + one assertion)
  - `35 0  tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs` (one new test)
- `git diff -- src/` → comment-only, no executable line changed.

## 7. Deviation from the literal contract text (justified, test-only)
The contract §3.2 named the m1 assertion as `reports.Count == 1`. The form
`Assert.Equal(1, reports.Count)` triggers xUnit2013, which pushed the full rebuild to 68 warnings
(exceeding the contract's ≤67 budget in §5/§6). Replaced it with the semantically identical
`Assert.Single(reports)` (asserts exactly one element). RED preserved: pre-fix `reports = 16` (measured
in §3). No other change made to reach the budget.

## 8. Language rule
Report written in English. New test name, new test comment and the corrected comment block are in
English; production comments in Russian, verbatim apart from the corrected word.

## 9. Prohibitions respected
No commit, no push. No production executable line changed. No existing assertion weakened or
removed. No new test seam. No public API change. Fixture stays 1 MiB / 256 KiB. No disk/UNC/wall-clock
assertions beyond the existing temp-dir pattern.

## 10. NEXT ACTION
Team lead: review the diff; this executor step is complete and all acceptance checks pass.
