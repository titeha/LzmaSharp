# C7b — autonomous contract: close the C7 review findings (test strength + comment spelling)

> Source: cross-family review of C7 by `deepseek/deepseek-flash`
> `.agent/reports/C7_CROSS_FAMILY_REVIEW_deepseek-flash.md` — verdict **APPROVE_WITH_COMMENTS**,
> 0 BLOCKING, 1 MAJOR (M1), 4 MINOR (m1–m4). The reviewer ran real builds and tests in a scratch copy
> **outside** the repository and verified every number quoted below.
>
> This step closes **M1, m1 and m3**. m2 (executor-report inaccuracies) is handled by the team lead as
> an addendum; m4 (doc-tail wording) is already scheduled in the single doc-tail pass. Do not do either.
>
> **Language rule (owner, 2026-11-25, reinforced 2026-11-29):** report FILE in **English**; names and
> comments of new tests in **English** — even though neighbouring tests in these files are Russian;
> messages to the owner in chat in **Russian**; production comments in **Russian**, verbatim below.
> **Read this again immediately before writing any test** — the previous two steps drifted into
> Russian and mangled words, which cost a correction cycle.
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests except the two
> named below, on an unexpected failure revert and return `BLOCKED`, report incrementally with status
> first to `.agent/reports/C7B_EXECUTOR_REPORT.md`.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     2dac51a
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1897 passed / 5 skipped / 1902
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (one production file — comments only — and two test files)

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs          (COMMENT SPELLING ONLY, no code change)
tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs
```

Do not change any executable line in the production file. Do not touch `ExtractionBudget.cs`,
`DeflateDecoder.cs`, `Crc32.cs`, or any other file. No public API change, no new test seam.

## 3. The three findings to close

### 3.1 M1 (MAJOR) — the encrypted guard does not discriminate a full revert

Measured by the reviewer: with `ZipStreamExtractor.cs` restored to `529e090` (encrypted deflate branch
writing straight to the file, no wrapper) and the current tests, `--filter "FullyQualifiedName~C7_"`
gives **3 passed / 1 failed**, and the only failure is the *plain*-path test. So a regression that
reverts only `WriteEncryptedEntry` is invisible to the suite.

The backstop claimed in the executor report and in the test comment — "a revert to an unwrapped write
is a compile error because the constructor now requires a budget" — is **false**: the pre-fix branch
never constructs the wrapper, so it compiles unchanged. The reviewer compiled exactly that file
against the current tests: `Ошибок: 0`. **That sentence must be corrected, not just softened.**

**Fix (one line, test-only).** In `C7_EncryptedDeflate_ProgressNotDoubleCounted`
(`ZipStreamEncryption.Tests.cs`, after the existing final-size assertion, around `:155`) add:

```csharp
      Assert.True(reports.Count >= 2, $"reports={reports.Count} (pre-fix code reported only once)");
```

Why it discriminates: pre-fix the encrypted deflate branch reported progress exactly once, after the
whole member was decoded and validated; post-fix the wrapper reports per 64 KiB output chunk.
Reviewer-verified on the fixture this test already uses (`"секретная строка для сжатия "` × 4000 →
208 000 bytes): post-fix `reports = 4` (65 536 / 131 072 / 196 608 / 208 000) → PASS; pre-fix
`reports = 1` → FAIL. Keep the existing assertions unchanged.

Also correct the comment block of `C7_RED_EncryptedDeflate_ActualOverDeclared_MaxProgressBounded`
(around `:82-88`): remove the false compile-error claim and state the real backstop — the pair of
tests now covers "the write path goes through the budgeted wrapper at all" (report-count assertion,
genuinely pre-fix RED) and "the budget value is live" (the `maxReported <= 16` assertion, which fails
if the budget is neutered). Comment in English.

### 3.2 m1 (MINOR) — cumulative accounting is not covered at integration level

All four C7 tests declare a size smaller than the *first* decoder chunk, so `TryWrite` refuses
everything and the observed maximum progress is 0. The behaviour "accept chunks while they fit,
refuse the first that does not" — i.e. that the budget is **cumulative** (`RemainingBytes`) rather
than a per-call comparison against `MaxBytes` — is untested. A wiring mistake giving each chunk a
fresh allowance of `entry.UncompressedSize` would pass all four tests.

**Fix (new test, plain path, `ZipStreamExtractor.Tests.cs`).** Reuse the existing 1 MiB-zeros fixture
and the existing `PatchDeclaredUncompressedSize` helper, but patch the declared size to **70000**:

```csharp
  // C7b (review m1): the budget must be CUMULATIVE. Declared 70000 with a 1 MiB member: the first
  // 64 KiB chunk fits and is accepted, the second does not fit and is refused, so the maximum
  // reported progress is exactly 65536 — not 0 (per-chunk refusal of everything) and not 1048576
  // (no budget). A wiring mistake that gave every chunk a fresh allowance would report more.
  [Fact]
  public void C7B_Deflate_BudgetIsCumulative_FirstChunkAcceptedThenRefused()
```

Assertions: result `InvalidData`; `reports.Count == 1`; `maxReported == 65536`.
Reviewer-verified numbers: pre-fix `max = 1 048 576` (so this is also a genuine RED, stronger than the
existing one); post-fix `reports = 1, max = 65 536` exactly.

Use the same progress collector (`SyncProgress`) and the same temp-dir cleanup pattern as the
existing `C7_RED_Deflate_ActualOverDeclared_MaxProgressBounded`. Do not modify that existing test.

### 3.3 m3 (MINOR) — production comment spelling

The contract gave the comments verbatim with «заявленный», but the committed text writes
«заяченный» in five places: `ZipStreamExtractor.cs:256, 271, 281, 304, 305`.
Verify with `grep -n "заяченн" src/Lzma.Core/Zip/ZipStreamExtractor.cs` → 5 hits.

**Fix:** replace «заяченный» → «заявленный» in those five comment lines (and any other occurrence of
that misspelling in the same file). **Comments only — do not touch a single executable line.**
After the fix `grep -c "заяченн"` must be 0 and `git diff -- src/` must contain only comment lines.

## 4. Prohibitions

No production code change (comments only). No new test seam. Do not weaken or delete any existing
assertion. Do not modify existing tests other than adding the one assertion and correcting the one
comment block named in §3.1. No hundreds of MiB (the fixture stays 1 MiB). No disk/UNC/wall-clock
assertions beyond the existing temp-dir pattern. No files outside the allowlist.

## 5. Order of work (each item is a fact for the report)

1. Read the review report sections MAJOR/M1 and MINOR/m1, m3. Read the two test files' existing C7
   tests and helpers. **Re-read the language rule at the top of this contract before writing tests.**
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (the `--no-build` trap: building only
   `src/Lzma.Core` leaves a stale test DLL — always build the TEST project first), run
   `--filter "FullyQualifiedName~C7_"` and record 4 passed.
3. Add the §3.2 test and the §3.1 assertion. Take **RED** by temporarily restoring the production file
   to the base and rebuilding the test project:
   `git checkout 529e090 -- src/Lzma.Core/Zip/ZipStreamExtractor.cs` → build → run `C7_` filter.
   Expected: the new cumulative test FAILS (max 1 048 576) and the encrypted report-count assertion
   FAILS (reports=1). Record the actual numbers.
   Then restore the file exactly: `git checkout HEAD -- src/Lzma.Core/Zip/ZipStreamExtractor.cs` and
   verify with `git status --short` (must be clean for that file) and `sha256sum` against a copy you
   saved before the experiment. This revert-and-restore is allowed **only** for taking RED; the
   committed production file must be byte-identical to HEAD apart from the §3.3 comment fixes.
4. Apply §3.3 (comment spelling) and the §3.1 comment correction. Rebuild, run `C7_` filter → all
   green (now 5 tests).
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~ZipStreamExtractor|FullyQualifiedName~ZipStreamEncryption|FullyQualifiedName~ZipExtract|FullyQualifiedName~ZipStreamReader|FullyQualifiedName~WinZipAes|FullyQualifiedName~ZipAes7ZipInterop"`
6. Full run `dotnet test tests/Lzma.Core.Tests -c Release` → expect **1898 / 5 / 1903** (one new test).
7. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
8. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
9. `git status --short`, `git diff --numstat` → exactly three allowlist files;
   `git diff -- src/` contains **only comment lines**; `grep -c "заяченн" src/...` → 0.
10. Report `.agent/reports/C7B_EXECUTOR_REPORT.md` **in English**, status first, with the actual RED
    numbers and the sha256 restore proof. Do NOT commit, do NOT push.

## 6. Acceptance criteria (team lead)

- `git diff -- src/` is comment-only; the five misspellings are gone; no executable line changed.
- The encrypted report-count assertion is present and the false compile-error claim is removed.
- The new cumulative test asserts `InvalidData`, `reports.Count == 1`, `maxReported == 65536`.
- RED recorded with actual numbers for both new assertions, and the production file restored
  byte-for-byte (sha256 evidence).
- Existing tests unchanged and green; full run 1898 / 5 / 1903; UI 239 / 0 / 0; rebuild 0 / ≤ 67.
- New test names and comments in English; report file in English.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
an absolute operation ceiling. Do not repeat the false compile-error backstop.
