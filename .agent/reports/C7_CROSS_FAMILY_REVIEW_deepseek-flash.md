# C7 cross-family review — stop actual ZIP output at the declared element size on both deflate paths

Reviewer: independent cross-family reviewer (`deepseek/deepseek-flash`), role `oracle`, read-only.
Commit under review: `2dac51a` on `fix/sec004-codec-limits`, base `529e090`.
Contract: `.agent/plans/security-remediation-2026-09-30/tasks/C7_SPEC_PACK.md` §3, §4, §7.
Executor report: `.agent/reports/C7_EXECUTOR_REPORT.md` (§6 deviation judged below).
Tooling: `read`/`grep`/`find`/`ls` for navigation plus `bash` for build/test verification in a scratch
copy **outside** the repository (`%TEMP%\c7check`, tree copied with `tar`, production file swapped
between `529e090` and `HEAD` there). The repository itself was never modified
(`git status --short` clean, HEAD unchanged at `2dac51a`).

## VERDICT

**APPROVE_WITH_COMMENTS**

The production change is correct, minimal and does what the card asks: on both deflate paths the
write callback refuses an oversized chunk *before* `inner.Write`, the decoder is interrupted by a
private exception, and the refusal is translated to `InvalidData`. I verified the plain-path RED and
the claimed post-fix numbers myself, and I reproduced the team lead's mutation experiment. The only
material gap is a **test-strength** issue on the encrypted path (MAJOR below): a full revert of the
encrypted branch still passes all four new tests. A one-line, test-only addition closes it; I
verified that the addition discriminates (fails at `529e090`, passes at `2dac51a`).

## BLOCKING

none

## MAJOR

**M1 — test gap: the encrypted-path guard does not discriminate a revert of the encrypted branch.**
`tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs:91-121`
(`C7_RED_EncryptedDeflate_ActualOverDeclared_MaxProgressBounded`) passes with production code at
`529e090`, i.e. with the encrypted deflate branch writing straight to the staged file and never
consulting a budget. Measured, not inferred: with `529e090`'s `ZipStreamExtractor.cs` restored in the
scratch copy and the current test project, `--filter "FullyQualifiedName~C7_"` gives **3 passed /
1 failed**, and the single failure is the *plain*-path test. A regression that reverts only
`WriteEncryptedEntry` (or replaces the budgeted wrapper there with a direct `file` write) is
invisible to the suite.

Reproduction: copy the tree, `git show 529e090:src/Lzma.Core/Zip/ZipStreamExtractor.cs` over
`src/Lzma.Core/Zip/ZipStreamExtractor.cs`, `dotnet build tests/Lzma.Core.Tests -c Release`, then
`dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~C7_"`.

Note also that the executor report's backstop — "a revert to an unwrapped write is additionally a
compile error because the `Crc32WriteStream` constructor now requires a budget" (report §6, and the
same sentence in the test comment at `ZipStreamEncryption.Tests.cs:82-85`) — is **not true**: the
pre-fix branch simply never constructs the wrapper, so it compiles unchanged. I confirmed this by
compiling exactly that file (`529e090` version) against the current test project: `Ошибок: 0`. The
compiler only forces a budget argument at the two sites that keep using the wrapper.

Minimal proposed fix (test-only, one line, no production change, no test seam, no weakening of the
existing assertion) — add to the *legitimate* encrypted-member test
`C7_EncryptedDeflate_ProgressNotDoubleCounted` after `ZipStreamEncryption.Tests.cs:155`:

```csharp
Assert.True(reports.Count >= 2, $"reports={reports.Count} (pre-fix code reported only once)");
```

Why it works: pre-fix, `WriteEncryptedEntry`'s deflate branch reported progress exactly once, after
the whole member was decoded and its size validated; post-fix the wrapper reports per 64 KiB output
chunk. Verified in both directions on the fixture the test already uses
(`"секретная строка для сжатия "` × 4000 → 208 000 bytes): post-fix `reports = 4`
(65 536 / 131 072 / 196 608 / 208 000) → PASS; pre-fix `reports = 1` → FAIL with
`reports=1 (pre-fix code reported only once)`. Keep the existing `maxReported <= 16` assertion in the
failure test too: the pair then covers "the write path goes through the budgeted wrapper at all"
(granularity, genuinely RED) and "the budget value is live" (mutation experiment, reproduced below).

## MINOR

**m1 — test gap: partial acceptance / cumulative accounting is not covered.**
All four new tests declare a size smaller than the *first* decoder chunk, so in every over-declared
case `TryWrite` refuses everything and the observed maximum progress is 0. The "accept chunks while
they fit, refuse the first one that does not" behaviour — and with it the fact that the budget is
*cumulative* (`RemainingBytes`, `ExtractionBudget.cs:46,66`) rather than compared against `MaxBytes`
per call — is untested at integration level. A wiring mistake that gave each chunk a fresh allowance
of `entry.UncompressedSize` would pass all four new tests (every chunk ≤ declared ⇒ accepted ⇒ again
unbounded output).
Proposed cheap test (plain path, ~12 lines in `ZipStreamExtractor.Tests.cs`): the same 1 MiB-zeros
fixture, declared size patched to **70000**, extract, assert `InvalidData` and `maxReported == 65536`.
Verified numbers: pre-fix `max = 1 048 576` (so it is also a genuine RED, stronger than the existing
one), post-fix `reports = 1, max = 65 536` exactly. `ExtractionBudget` already has cumulative unit
tests (`tests/Lzma.Core.Tests/ExtractionBudget.Tests.cs:50-51`), which is why this is MINOR.

**m2 — documentation inaccuracy (executor report).** Four concrete mismatches between
`.agent/reports/C7_EXECUTOR_REPORT.md` and the committed code:
- §3/§4/§7 name the new tests in Russian (`Извлечение_Дефлейт_...`, `Извлечь_ЗашифрованныйДефлейт_...`);
  the committed names are English `C7_*` (`ZipStreamExtractor.Tests.cs:291,323`,
  `ZipStreamEncryption.Tests.cs:91,128`). The code follows the contract's language rule; the report
  does not.
- §3 says `ZipStreamEncryption.Tests.cs` is `+103 / 0`; `git diff --numstat 529e090 2dac51a` says
  `110 0`.
- §4 describes the boundary test as "(100 bytes, actual == declared)"; the payload is
  `string.Concat(Enumerable.Repeat("boundary line ", 100))` = **1400 bytes**
  (`ZipStreamExtractor.Tests.cs:325`).
- §8(c) answers "does the unused CRC cost anything measurable? **No**". Accurate at the 256 KiB
  fixture, but `Crc32.Update` is a byte-at-a-time table loop (`src/Lzma.Core/Checksums/Crc32.cs:43-52`),
  so the encrypted path now pays a full CRC32 over the *decompressed* output that is never read.
  Correct phrasing: "not measurable at fixture sizes; proportional to output size for large members,
  a fraction of the inflate cost". No code change recommended — reusing the existing wrapper is the
  simpler choice and the contract prescribed it.
Minimal fix: correct those four statements in the report (documentation only).

**m3 — comment spelling deviates from the contract's verbatim Russian text.** The contract §4.1-§4.3
gives the production comments verbatim with "заявленный"; the committed comments write "заяченный"
in five places: `src/Lzma.Core/Zip/ZipStreamExtractor.cs:256,271,281,304,305`.
Reproduction: `grep -n "заяченн" src/Lzma.Core/Zip/ZipStreamExtractor.cs` → 5 hits,
`grep -c "заявленн" src/Lzma.Core/Zip/ZipStreamExtractor.cs` → 0. Minimal fix: correct the
misspelling in those five comment lines (comment-only, no behaviour change).

**m4 — pending documentation (team lead action, not yet in the repo).** The limitation wording C7 is
supposed to leave behind ("the budget model only catches actual > declared; against a huge declared
total only the best-effort free-space pre-flight remains; public limits are C10") is **not present
anywhere yet**: `grep -rn "заявленн" docs/plans/SECURITY_REMEDIATION_PLAN.md
docs/plans/CURRENT_WORK_STATE.md README.md` returns only unrelated hits. This is outside the commit's
allowlist, but C7 should not be closed as "documentation honesty satisfied" before that sentence
lands. The wording itself is accurate (see Q5), with the one clause I suggest adding there.

**m5 — observation, no action: `new ExtractionBudget(entry.UncompressedSize, 1)` passes a
`maxEntries` value that this path never exercises.** `TryBeginEntry` (`ExtractionBudget.cs:52`) is not
called on either per-element instance, so the `1` is inert. It matches the contract verbatim, so
leave it; recorded only so a future reader does not believe entry counting happens here.

**m6 — observation, no action: archive-stream position after an abort is unspecified but harmless.**
Measured both pre- and post-fix: the position ends at `dataStart + CompressedSize` (member end),
not mid-member, because `StreamInflater` reads up to 64 KiB of input per refill
(`DeflateDecoder.cs:839`) and the fixtures are 298-1032 bytes compressed. Nothing depends on it:
`WriteEntry` seeks absolutely for every entry (`ZipStreamExtractor.cs:112,152`) and
`ZipExtractor.ExtractCore` returns on the first non-`Ok` result (`ZipExtractor.cs:220`) before
publishing, then rolls back (`:243`). No test needed; document it only if the post-call position ever
becomes contractual.

## JUDGEMENT ON §4 (encrypted-path observability)

**Accepted as a post-fix guard with a documented observability limit — but the cheap, genuinely
pre-fix-discriminating assertion should be added before C7 is closed (M1); that addition does not
block this commit.**

The executor's factual claim is correct and I reproduced it independently: at `529e090`
`WriteEncryptedEntry` reports progress only on the success path, so on a size mismatch it returns
`InvalidData` before the single `progress.Report(...)`; with the declared size patched to 16 the
reports list is empty pre-fix, hence `maxReported <= 16` passes on both sides. Measured pre-fix
fixture (256 KiB encrypted member, declared 16): `result=InvalidData reports=0 max=0`. Documenting
this instead of faking a RED or relaxing the assertion was the right call — a weaker assertion would
have destroyed the guard, and a fabricated RED would have been a lie in the audit trail.

I also reproduced the team lead's mutation: with only the encrypted-path budget changed to
`new ExtractionBudget(long.MaxValue, 1)` in the scratch copy, the encrypted test **fails** with
`maximum reported BytesProcessed 262144 exceeds the declared 16`. So the assertion has teeth against
a neutered budget. What it does not have teeth against is the wrapper being *absent* (M1) — and the
"compile error" argument offered as the backstop for that case is false (I compiled the pre-fix file
against these tests: 0 errors).

On the channels you listed: a file-length assertion is impossible (journal rollback deletes the
staged file; I confirmed no files survive a failed extraction); the extraction API opens its own
`FileStream`, so a caller-supplied stream cannot observe the write; and the archive-stream position
channel is unusable too — I measured it identical pre- and post-fix (1069 = 37 + 1032), because the
decoder buffers the whole small compressed member before emitting its first output chunk. The
cheapest channel that actually discriminates is therefore **progress report granularity on a
legitimate encrypted member** (`reports.Count >= 2`: 1 pre-fix, 4 post-fix, verified both ways).
Second cheapest, for the plain path, is the declared-70000 partial-acceptance case (m1): `max ==
65 536` post-fix vs `1 048 576` pre-fix. Neither needs a test seam, a production change, or a public
API change.

## ANSWERS TO QUESTIONS 1-9

### 1. All-or-nothing per chunk — can a legitimate stream be refused?

**No. Verdict: SAFE (structurally proven + measured).**

Chunking is fully determined inside the decoder: the output buffer is a fixed 64 KiB block
(`DeflateDecoder.cs:486` for `WindowInflater`, `:758` for `StreamInflater`), flushed when full
(`:566-570`, `:865-869`), plus one final partial block written by `Flush` only when `_outBufPos > 0`
(`:552-556`, `:824-828`) — there is never a zero-length or duplicated write. For a legitimate element
actual output == declared size, so the sum of chunk sizes equals the budget; the budget is charged
cumulatively (`ExtractionBudget.cs:46,66`), therefore every chunk size is ≤ the remaining allowance
at the moment of the call and `TryWrite` accepts. The all-or-nothing rule only rejects the first
chunk that would overshoot.

Measured confirmation of both halves (plain path, 1 MiB of zeros, deflate):
- declared 16 → post-fix `reports=0, result=InvalidData` (first 64 KiB chunk refused);
- declared **70000** → post-fix `reports=1, max=65536, result=InvalidData` (first chunk accepted,
  second refused) — partial acceptance inside the declared allowance works;
- declared 1400 with actual 1400 (the boundary fixture) → accepted, extraction `Ok`.

Assumption stated explicitly: "legitimate" means the central-directory uncompressed size is correct,
which is what the whole extraction path already assumes (the post-checks compare `written` and CRC
against the same field, `ZipStreamExtractor.cs:275-278`).

### 2. Exception swallowing / stream position

**Verdict: cannot be swallowed; position is left unspecified but harmless; rollback is unaffected.**

`DeflateDecoder.Decode` has three overloads and each catches only `InvalidDeflateException`
(`DeflateDecoder.cs:112`, `:150`, `:188`). `OutputLimitExceededException`
(`ZipStreamExtractor.cs:285`) derives directly from `Exception` and is caught nowhere inside the
decoder, so it unwinds from `Emit` through `Inflate`/`Flush` and `Decode` to the extraction method.
`ZipExtractor.ExtractCore` catches only `OperationCanceledException` (rethrown), `IOException` and
`UnauthorizedAccessException` (`ZipExtractor.cs:250-258`) — see Q3 for what that implies.

Rollback: `ExtractCore` returns the failed result at `ZipExtractor.cs:220` *before*
`journal.Publish` (`:224`); the `finally` at `:241-243` calls `journal.Rollback()` while the staged
`FileStream` is already closed, because `using var file` is scoped to `WriteEntry`
(`ZipStreamExtractor.cs:157`), which has returned by then. Measured: after a refused extraction the
destination directory contains no files (probe `files=` empty in every failing case). No handle leak,
so C9 (open file handles) is unaffected by this change.

Archive stream position: the decoder stops mid-input in principle, but on these fixtures the whole
compressed member (1032 / 298 bytes) is already inside the 64 KiB input buffer before the first output
chunk is flushed, so the measured position after the failed call is exactly
`dataStart + CompressedSize` (1069 = 37 + 1032) — the same as pre-fix. Either way it cannot affect the
next entry: `WriteEntry` sets `archive.Position` absolutely per member (`ZipStreamExtractor.cs:112`,
`:152`) and `ExtractCore` never proceeds to the next member after a failure. Residual (documentation
only): the public XML doc does not state the post-call position, so a caller that reuses the stream
should not rely on it.

### 3. Exception escape

**Verdict: cannot escape the public API today; the invariant is local (two handlers), not
structural.**

Throw sites: `ZipStreamExtractor.cs:305` and `:318` (both inside `Crc32WriteStream.Write`).
Construction sites of `Crc32WriteStream`: `:198` (`WriteEncryptedEntry`) and `:258` (`InflateToFile`)
— `grep -n "new Crc32WriteStream"` gives exactly those two, both inside
`try { … } catch (OutputLimitExceededException)` (`:200-208`, `:263-273`). The type is
`private sealed` inside a `public static class`, so no external code can name, construct or catch it
by name, and both `Write` overloads are reachable only through the wrapper instance held by those two
methods. No async bypass exists either: the wrapper does not override `WriteAsync`, so `Stream`'s base
implementations route to the overridden sync `Write(byte[])`/`Write(ReadOnlySpan)` (and
`CanRead`/`CanSeek` are `false`, so `CopyTo`/`CopyToAsync` cannot drive it). The decoder writes
synchronously only.

Caveat worth recording: because `ExtractCore` does not catch `Exception`, the guarantee rests on
there being exactly two wrap sites. A third wrap site added later would compile (the compiler forces a
budget argument) but would leak the exception as an unhandled exception out of
`ZipStreamExtractor.ExtractToDirectory`. Adding a redundant handler in `ExtractCore` would be
unrequested robustness under AGENTS.md §1; I recommend only that a reviewer re-runs
`grep -n "new Crc32WriteStream"` when the file is touched again.

### 4. Encrypted path correctness (unused CRC, removed manual accounting, granularity)

**Verdict: correct; harmless CRC; accounting is exactly once; granularity change acceptable.**

- CRC: `Crc32WriteStream.CurrentCrc` (`ZipStreamExtractor.cs:293`) is never read on the encrypted
  path, and that path deliberately does not check CRC (comment at `:176-178`; HMAC covers integrity,
  AE-2 stores CRC 0). Computing it is dead work, not wrong work.
- Accounting: after the change the only code touching `processed[0]` on the encrypted deflate path is
  `Crc32WriteStream.Report` (`:325-329`); the manual `processed[0] += written` and the single
  `progress?.Report(...)` were removed (`git diff` at `ZipStreamExtractor.cs:189-210`). Measured on
  the legit 208 000-byte encrypted fixture: `final = 208 000` exactly with `reports = 4`; 2×
  (416 000) would have failed, so there is no double counting. Bytes are not lost either: the last
  report is the exact total, not the total minus the final partial chunk.
- Granularity: one report per 64 KiB chunk instead of one at the end. Reports remain non-decreasing
  and end at the exact total; UI consumption (`BytesProcessed`/`TotalBytes` percentages) is unaffected.
  The asymmetric case is left as is: the encrypted **Store** branch still reports once, at the end
  (`:184-186`), pre-existing and untouched by this step.
- Cost: see m2 — the extra CRC is proportional to decompressed size; not measurable at fixture sizes,
  not zero for large members.

### 5. Per-element vs operation budget

**Verdict: sufficient for the card's goal. The doc-tail wording is accurate; one clause should be
added.**

A per-element instance is the right and, in this file, the only possible choice: this class creates
**no** operation-wide `ExtractionBudget` at all (`total` computed at `ZipStreamExtractor.cs:53-66` is
used only as the progress denominator), so an element cannot silently borrow another element's
allowance. Requirement 3 of the contract is satisfied literally.

What remains unprotected (state plainly, do not soften):
- a *huge declared* size: the budget permits everything up to the declared total, so the only barrier
  is the best-effort free-space pre-flight (`ZipExtractor.cs:150-167`; `TryGetAvailableFreeSpace`
  returns `false` for UNC paths and unready volumes, i.e. it is skipped) and, ultimately, the volume
  filling up → `IOException` → `IOError` + full rollback;
- nothing limits the number of entries or the sum of declared sizes in this class; public limits are
  C10;
- the encrypted path allocates the whole compressed member in memory (`new byte[entry.CompressedSize]`,
  `:166`, bounded by the 2 GiB check at `:159`) independently of the unpacked-size budget.

The planned wording ("the model only catches actual > declared; against a huge declared total only the
best-effort free-space pre-flight remains; public limits are C10") is **accurate**. Suggested clause
for honesty: "the encrypted path additionally buffers the whole compressed member in memory (≤ 2 GiB),
and a huge declared size still means writing until the volume is full." As of this commit that wording
exists nowhere in the repository (m4).

### 6. Store paths

**Verdict: claim verified; both Store paths are bounded by declared size. No finding.**

- Plain Store: `WriteEntry` rejects `CompressedSize != UncompressedSize` (`ZipStreamExtractor.cs:145-148`)
  and `CompressedSize > archiveLength - dataStart` (`:135-141`); `CopyStore` writes at most
  `CompressedSize` bytes (`:238`) and returns `InvalidData` on a short read (`:232-236`). Output can
  never exceed the declared size, and it is also bounded by the archive length, so the write volume is
  bounded by the file the attacker already had to ship.
- Encrypted Store: the equality check runs *before* the write
  (`compressed.Length != entry.UncompressedSize → InvalidData` at `:180-182`, write at `:184`), and
  `compressed` is the decrypted payload, whose length is itself bounded by `CompressedSize`.
- Public-API abuse (`IReadOnlyList<ZipStreamEntry>` built by hand with forged sizes) opens no hole:
  `WriteEntry` re-validates all three quantities (`:105-108`, `:110-113`, `:135-141`) and every Store
  write is gated on equality.
- Adversarial case I looked for and did not find: a Store member declaring a huge `CompressedSize`.
  `CopyStore` stops at the first short read / archive end, so the write volume is still bounded by the
  archive length.

### 7. Test quality

**Verdict: none of the four tests is vacuous; two are genuinely discriminating, one is a post-fix
guard only (M1), one has a narrower scope than the executor claims. One gap (m1).**

- `C7_RED_Deflate_ActualOverDeclared_MaxProgressBounded` (`ZipStreamExtractor.Tests.cs:291-317`) —
  genuine RED. Fixture verified: method 8, `usize=1048576`, `csize=1032`. Measured pre-fix
  `max = 1 048 576` (test fails), post-fix `reports = 0` (test passes). The RED is carried by the
  progress assertion, not by the result code, exactly as the contract required.
- `C7_Boundary_ActualExactlyDeclared_Ok` (`:323-334`) — **does** exercise the inclusive boundary and
  is not vacuous: the fixture is method 8 with `usize = 1400`, and the payload is exactly 1400 bytes,
  so the single final chunk equals `RemainingBytes`; a `TryWrite` that refused on `>=` would fail this
  test. It asserts `Ok` plus byte equality through `ExtractAndAssert` (`:361-378`). The executor
  report's "100 bytes" is wrong (it is 1400) — m2.
- `C7_RED_EncryptedDeflate_ActualOverDeclared_MaxProgressBounded`
  (`ZipStreamEncryption.Tests.cs:91-121`) — passes pre-fix; post-fix guard only (see §4 judgement and
  M1). Its fixture is sound (method 8, encrypted, `usize=262144`, `csize=298`; the CD-only patch does
  not break the HMAC), so the fixture is not the problem — the observability of the pre-fix failure
  path is.
- `C7_EncryptedDeflate_ProgressNotDoubleCounted` (`:128-160`) — catches a *reintroduced* manual
  `processed[0] +=` while the wrapper stays (final would be 416 000), but **does not** catch a wholesale
  revert to the pre-fix branch (measured: passes at `529e090`). One added assertion closes that (M1).
- Patch helpers are duplicated per test file (`ZipStreamExtractor.Tests.cs:337-353`,
  `ZipStreamEncryption.Tests.cs:162-178`) — acceptable: the contract forbade modifying existing helpers
  and forbade cross-file reuse.

### 8. Progress semantics

**Verdict: post-fix, published progress cannot exceed `TotalBytes` on either deflate path and cannot
go backwards. The fix also removes a real pre-fix overflow.**

- Per-element budget ⇒ accepted bytes ≤ declared ⇒ `processed` ≤ Σ declared = `total` on the deflate
  paths; Store paths are bounded by the equality checks, so the same holds there.
- The pre-fix overflow was real and measurable: on the plain fixture the reports carried
  `BytesProcessed = 1 048 576` against `TotalBytes = 16` (65 536× "100 %"). C7 therefore also removes a
  progress overflow for the UI, not only excess output.
- Monotonicity: `Report` only adds non-negative counts (`ZipStreamExtractor.cs:325-329`), `processed` is
  shared across entries and never decremented, and a refusal aborts the operation (no next entry, so no
  cross-entry regression). The existing test `Извлечение_РепортитПрогресс_МонотонноДоИтога`
  (`ZipStreamExtractor.Tests.cs:140-178`) asserts non-decreasing values, constant `TotalBytes` and the
  exact final value; it does not assert `BytesProcessed <= TotalBytes`, and after the fix that
  invariant cannot be violated on these paths any more (adding such an assertion to the C7 failure
  tests would be vacuous post-fix, because those tests now see zero reports).
- Behavioural note for the UI: a refused element now shows partial progress and then a hard
  `InvalidData` with full rollback — the same shape as pre-existing failures, no new contract.

### 9. Anything the diff missed in `ZipStreamExtractor.cs`

**Verdict: no unbounded writer left in the file. Nothing missed.**

`grep -n "\.Write("` finds exactly four write calls: `:184` (encrypted Store, gated by
`compressed.Length == entry.UncompressedSize`), `:238` (`CopyStore`, bounded by `CompressedSize`
equality plus archive length), `:310` and `:321` (the two budgeted `Crc32WriteStream` overloads). No
other `Stream`/`File` writer exists in the file, and `ZipExtractor.ExtractToDirectory`
(the in-memory ZIP path) uses `File.WriteAllBytes` on already-decompressed `byte[]`, which is a
different API and out of this card.

Observations, not findings:
- `deflate64: false` is hardcoded at both call sites (`:203`, `:268`); real Deflate64 (method 9) is
  rejected one layer earlier by `ZipStreamReader.cs:136` (`NotSupported`), so a Deflate64 member never
  reaches the decoder and this step changes nothing there.
- `CopyStore` allocates a fresh 64 KiB buffer per entry (`:222`) — pre-existing, C12 material, not
  touched by this step.
- The largest remaining allocation in the file not bounded by the budget model is the encrypted member
  buffer (`:166`, ≤ 2 GiB by the check at `:159`).

## WHAT I DID NOT VERIFY

Commands I actually ran (all in a scratch copy at `%TEMP%\c7check`, produced with
`tar -cf - --exclude=.git --exclude=bin --exclude=obj .`, never inside the repository), with the key
output:

1. `git log --oneline -3`, `git status --short` (clean), `git diff --stat 529e090 2dac51a`,
   `git diff --numstat 529e090 2dac51a` → `43 5 src/Lzma.Core/Zip/ZipStreamExtractor.cs`,
   `110 0 ...ZipStreamEncryption.Tests.cs`, `70 0 ...ZipStreamExtractor.Tests.cs`.
2. `dotnet build tests/Lzma.Core.Tests -c Release` (post-fix) → `Ошибок: 0`, `Предупреждений: 63`
   (test-project build only).
3. `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~C7_"` →
   `не пройдено 0, пройдено 4, пропущено 0, всего 4`.
4. `dotnet test tests/Lzma.Core.Tests -c Release --no-build` (full) →
   `не пройдено 0, пройдено 1897, пропущено 5, всего 1902` — matches the claimed baseline + 4.
5. Temporary diagnostic test (scratch copy only, deleted afterwards) at post-fix:
   `plain declared=16 actual=1MiB → result=InvalidData reports=0 max=0`;
   `plain declared=70000 actual=1MiB → result=InvalidData reports=1 max=65536`;
   `encrypted declared=16 actual=256KiB → result=InvalidData reports=0 max=0`;
   `encrypted legit 208000 → result=Ok reports=4 final=208000`.
6. Same diagnostic with `git show 529e090:src/Lzma.Core/Zip/ZipStreamExtractor.cs` restored into the
   copy: `plain declared=16 → result=InvalidData reports=16 max=1048576 final=1048576 total=16`;
   `plain declared=70000 → max=1048576`; `encrypted declared=16 → reports=0 max=0`;
   `encrypted legit → reports=1 final=208000`. `--filter "FullyQualifiedName~C7_"` →
   `не пройдено 1, пройдено 3`, message
   `maximum reported BytesProcessed 1048576 exceeds the declared 16`.
7. Mutation: encrypted-path budget set to `new ExtractionBudget(long.MaxValue, 1)` in the copy →
   C7 filter `не пройдено 1, пройдено 3`, message
   `maximum reported BytesProcessed 262144 exceeds the declared 16` (reproduces the team lead's
   experiment).
8. Proposed M1 assertion (`Assert.True(reports.Count >= 2, …)`) added to
   `C7_EncryptedDeflate_ProgressNotDoubleCounted` in the copy → post-fix `Пройден` (1/1); with
   `529e090` production `Не пройден`, message `reports=1 (pre-fix code reported only once)`.
9. Fixture sanity probe: `[boundary] method=8 usize=1400`, `[zeros1MiB] method=8 usize=1048576
   csize=1032`, `[enc256KiB] method=8 enc=True usize=262144 csize=298`.
10. Final state check in the real repository: `git status --short` → empty, `git log --oneline -1` →
    `2dac51a`, and `grep -rn EXPERIMENT src/` → no hits.

Not verified by me:
- `Lzma.Ui.Tests` (239/0/0) — not re-run; only the Core suite. UI consumption of the changed progress
  granularity is argued from code and from the packet's numbers, not measured.
- Full solution rebuild (`dotnet build -c Release -t:Rebuild` → 67 warnings) — not re-run; I built the
  test project only (63 warnings in the scratch copy).
- CI run 46292021843 for `2dac51a` — not inspected.
- The packet's integrity digest for the production file (`sha256 2a1ef80c…`) — not reproducible with my
  blob to `c2875d3d…` (LF). Those two are mutually consistent and `git status --short` is clean, so I
  can confirm "worktree == HEAD" and "no EXPERIMENT markers", but not the specific digest in the packet.
- Non-Windows behaviour: every run above was Windows / .NET 10 in `%TEMP%`; the packet's POSIX/CI
  claims are taken on trust. The change itself is platform-neutral (no path or share-mode logic).
- Over-decompression with a compressed member larger than the 64 KiB decoder input buffer: my fixtures
  are 298-1032 bytes compressed, so the input is fully buffered before the first output chunk. My
  reasoning says refusal and interruption behave identically (the exception unwinds from `Emit`
  regardless of how much input was consumed), but I did not build such a fixture.
- Any 7z path (C8) and the > 2 GiB encrypted-member behaviour; `ZipExtractor.ExtractToDirectory`
  (`IReadOnlyList<ZipEntry>`) is out of C7 scope.

Forbidden-wording check on this review: I make no claim of "fully safe", "protection guaranteed",
"any size", "DoS eliminated" or "works everywhere", and I do not claim an absolute operation ceiling
exists. What is established: on both ZIP deflate paths actual output is stopped at the declared
element size and the decoder is interrupted; the budget model only catches actual > declared, and the
absolute ceiling remains a documented limitation (C10).
