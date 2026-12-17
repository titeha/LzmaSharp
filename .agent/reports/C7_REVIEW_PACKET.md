# Review packet: C7 — stop actual ZIP output at the declared element size on both deflate paths

> Role: **independent cross-family reviewer** (`deepseek/deepseek-flash`, assigned by the owner on
> 2026-11-19 for SEC-012 / C7 / C8). Reading code and searching are allowed.
> Editing production code or tests, committing, pushing and changing configuration is **forbidden**.
>
> **Tooling note (owner decision 2026-11-29):** Serena MCP tools fail to register in child sessions,
> so this review runs on an agent whose tool set has no Serena. Use the standard tools
> (`read`, `grep`, `find`, `ls`) for navigation — the owner explicitly confirmed nothing restricts
> you to Serena. **You DO have `bash` in this role**, so unlike the earlier SEC-012 review you MAY
> build and run tests to verify claims (`dotnet build`, `dotnet test`). That is encouraged where it
> settles a question. You must still not modify, create or delete any repository file, and not
> commit/push. If you run anything, report the exact command and its actual output.
>
> Report file: `.agent/reports/C7_CROSS_FAMILY_REVIEW_deepseek-flash.md` (the harness writes your
> final message there, so make it self-contained).
> Report language: English or Russian. Any message to the parent/owner in chat must be in Russian.
>
> Your earlier reviews: `.agent/reports/BRANCH_REVIEW_phase-C.md` (you wrote answer Q4, which set the
> three requirements for this step) and `.agent/reports/SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`.

## 1. Scope

```text
Repository: W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec004-codec-limits
Base:       529e090     HEAD: 2dac51a     (single commit for this step)
Files:      src/Lzma.Core/Zip/ZipStreamExtractor.cs                     (+43 / −5)
            tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs       (+70)
            tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs      (+110)
Contract:   .agent/plans/security-remediation-2026-09-30/tasks/C7_SPEC_PACK.md  (read §3, §4, §7)
Executor:   .agent/reports/C7_EXECUTOR_REPORT.md  (read §6 — an honest deviation you must judge)
```

`ExtractionBudget.cs` and `DeflateDecoder.cs` were deliberately NOT modified.

## 2. What was implemented

- `Crc32WriteStream` (private nested class) gained an `ExtractionBudget` parameter; both `Write`
  overloads call `budget.TryWrite(count)` **before** `inner.Write` and throw a private
  `OutputLimitExceededException` on refusal. `TryWrite` is all-or-nothing (state unchanged on refusal).
- `InflateToFile` creates `new ExtractionBudget(entry.UncompressedSize, 1)`, passes it to the wrapper,
  and catches the exception → `ZipExtractResult.InvalidData`. The existing post-checks
  (`written != entry.UncompressedSize`, CRC) are kept.
- `WriteEncryptedEntry` deflate branch now wraps `file` in the same budgeted wrapper and catches the
  exception. The manual `processed[0] += written; progress?.Report(...)` was **removed** because the
  wrapper now accounts — otherwise bytes would be counted twice.
- Store paths untouched: plain Store is bounded by `CompressedSize == UncompressedSize` plus
  `CompressedSize ≤ archiveLength − dataStart`; encrypted Store by `compressed.Length == UncompressedSize`.
- Verified with Serena `find_referencing_symbols`: exactly two construction sites of `Crc32WriteStream`
  (`WriteEncryptedEntry:197`, `InflateToFile:257`), both pass a budget.

## 3. Facts measured by the team lead (you may re-run them with bash if useful)

```text
dotnet build -c Release -t:Rebuild   → 0 errors / 67 warnings (= baseline)
Lzma.Core.Tests                      → 1897 passed / 5 skipped / 1902  (baseline 1893 + 4 new)
Lzma.Ui.Tests                        → 239 / 0 / 0
targeted ZIP regression              → 131 passed / 0 failed (127 existing + 4 new)
CI run 46292021843 for 2dac51a       → success
Independent RED (production reverted to 529e090, test project rebuilt):
  plain deflate test  → FAILED, maximum reported BytesProcessed = 1 048 576 (declared 16)
  encrypted test      → PASSED pre-fix (see §4 — this is the known observability limit)
After the fix: plain maximum reported = 0; result InvalidData on both paths.
Second experiment by the team lead: with the encrypted budget temporarily set to long.MaxValue
(limit removed) the encrypted test FAILED → the test does guard the budget.
Production file restored byte-for-byte (sha256 2a1ef80c… verified); no EXPERIMENT markers left.
```

## 4. The deviation you must judge (executor found a defect in the team lead's contract)

Contract §5.4 expected the encrypted path to report ~256 KiB before the fix. **That was wrong.**
Pre-fix, `WriteEncryptedEntry` reported progress only on the success path; on a size mismatch it
returned `InvalidData` *before* the single `progress.Report(...)`. So pre-fix there are no reports at
all on that failure path, and the assertion `maxReported <= 16` passes both before and after.

The executor verified this empirically, documented it in report §6, kept the full-strength assertion,
and did not fake a RED or weaken the test. The team lead confirmed it independently and additionally
proved the test guards the budget (experiment above). A revert to an unwrapped write is also a compile
error, because the wrapper constructor now requires a budget.

**Your judgement is required:** is this acceptable as a post-fix guard with a documented observability
limit, or must a genuinely pre-fix-discriminating test for the encrypted path be added before the
release? If the latter, propose the cheapest observable channel (note: the staged file is deleted by
journal rollback, so its length cannot be asserted; the extraction API opens its own `FileStream`).

## 5. Questions the review must answer (verdict + `file:line` evidence for each)

1. **All-or-nothing per chunk.** `TryWrite` refuses a whole chunk that exceeds the remaining
   allowance. Can a *legitimate* stream ever be refused because of chunking (i.e. total ≤ declared
   but some chunk > remaining)? Trace `DeflateDecoder.Decode`'s write chunking to answer.
2. **Exception swallowing / stream position.** Can `DeflateDecoder.Decode` catch the private
   exception internally, or leave the archive `Stream` at a wrong position after the abort? What
   does that mean for the next entry and for `StagedExtractionJournal` rollback? Check the catch
   blocks in `DeflateDecoder` and the rollback path in `ZipStreamExtractor.ExtractToDirectory`.
3. **Exception escape.** Confirm the private exception cannot escape the public API: every throw site
   is inside a method that catches it. Check both `Write` overloads and both callers.
4. **Encrypted path correctness.** The wrapper computes CRC that the encrypted path deliberately
   ignores (HMAC guarantees integrity; AE-2 stores CRC=0). Is computing it harmless, and is removing
   the manual progress accounting correct (no double count, no lost bytes)? Judge the intentional
   granularity change (per-chunk reports instead of one at the end) for UI consumers.
5. **Per-element vs operation budget.** Is `new ExtractionBudget(entry.UncompressedSize, 1)` per
   element sufficient for the card's goal, given there is no absolute operation ceiling? What remains
   unprotected, and is the doc-tail wording plan ("the model only catches actual > declared; against a
   huge declared total only the best-effort free-space pre-flight remains; public limits are C10")
   accurate?
6. **Store paths.** Verify the claim that both Store paths are already bounded and need no budget.
   If you find a path where Store can write more than declared, that is a finding.
7. **Test quality.** Any vacuous test among the four new ones? Is the boundary test
   (`C7_Boundary_ActualExactlyDeclared_Ok`) really exercising the inclusive boundary? Is the
   no-double-accounting test strong enough (would it catch a reintroduced manual `processed[0] +=`)?
8. **Progress semantics.** `Crc32WriteStream.Report` increments `processed[0]` and publishes
   `SevenZipProgress(processed[0], total)`. With the budget refusing mid-element, can the published
   progress exceed `total` or go backwards across entries? Check the monotonicity test that exists.
9. **Anything the diff missed** in `ZipStreamExtractor.cs` that still writes unbounded output
   (e.g. other writers, the `deflate64` flag, `CopyStore` buffer handling).

## 6. Out of scope

C8 (7z output budget), C9 (open file handles), C10 (public limit options), C12 (cheap MINORs),
C13 (UI messages), architecture separation, P/Invoke/`unsafe` (forbidden), test seams (rejected by the
owner), changing the approved policy numbers (256 MiB / 1024 / 1 GiB) or the Deflate bound 1032
without a concrete legitimate scenario they break.

## 7. Report format

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: count and list (or "none")
MAJOR:    count and list
MINOR:    count and list
JUDGEMENT ON §4 (encrypted-path observability): explicit verdict
ANSWERS TO QUESTIONS 1–9: one section each with file:line evidence
WHAT I DID NOT VERIFY: honest list (state which commands you actually ran, if any)
```

Every finding: `file:line`, reproduction scenario, BLOCKING/MAJOR/MINOR qualification, minimal fix.
Mark assumptions explicitly. Separate code defect / test gap / documentation inaccuracy.
Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated", "works
everywhere". Do not claim an absolute operation ceiling exists.
