# Review packet: C9 implementation (C9a `fe034ad` + C9b `63d06a5`) — bounded peak of open output files

> Role: **independent cross-family reviewer** (`deepseek/deepseek-flash`, agent `oracle`).
> Standard tools (`read`, `grep`, `find`, `ls`) plus **`bash`**: you MAY build, run tests and make
> scratch copies OUTSIDE the repository. Serena MCP is unavailable in child sessions — do not attempt it.
> The repository itself is **READ-ONLY**: no edits, no commits, no pushes, no configuration changes.
> Report file: `.agent/reports/C9_CROSS_FAMILY_REVIEW_deepseek-flash.md` (the harness writes your final
> message there; make it self-contained). Report language: English or Russian. Chat messages: Russian.
>
> Your own design review is the baseline: `.agent/reports/C9_DESIGN_REVIEW_deepseek-flash.md`
> (verdict SOUND_WITH_CHANGES, rules R1–R8, risks B1–B4, test plan T0/T1/T2). Judge whether the
> implementation actually satisfies it.

## 1. Scope

```text
Repository: W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec004-codec-limits
Base:       4dbfcaf      HEAD: 63d06a5
Commits:    fe034ad  C9a  SubstreamRoutingWriter: owned factory targets, lazy open/close, Dispose(bool)
            63d06a5  C9b  caller: factories instead of eager FileStreams, per-folder disposal, CloseError
Files:      src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs
            src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
            tests/.../SubstreamRoutingWriter.Tests.cs
            tests/.../SevenZipArchiveDecoderExtractFromStream.Tests.cs
            tests/.../SevenZipArchiveDecoderPartialExtract.Tests.cs
Contracts:  tasks/C9A_SPEC_PACK.md, tasks/C9B_SPEC_PACK.md
Executor:   .agent/reports/C9A_EXECUTOR_REPORT.md (if present), W:\bench\lzma-c9b-q6\.agent\reports\C9B_EXECUTOR_REPORT.md
A/B:        W:\bench\C9B-AB-REPORT.md  (owner compared two quants Q6/Q8; Q6 was taken)
```

## 2. Defects already found and fixed by the team lead (verify the fixes, do not re-report as new)

1. **C9a: `public void Dispose()` hid `Stream.Dispose()` (CS0108).** The writer is consumed as a
   `Stream`, so disposing through a `Stream`-typed reference would have run the base method and left
   the owned file open → Windows rollback impossible. Fixed to `protected override void Dispose(bool)`.
   Regression: `C9A_DisposeThroughStreamReference_ClosesOwnedTarget`. Note the first version of that
   regression was vacuous (the segment completed during `Write`, so the stream closed before `Dispose`);
   it was rewritten with a length-10 segment and 3 bytes written.
2. **C9a: `Write` after `Dispose`** would have thrown `NullReferenceException`; now
   `ObjectDisposedException.ThrowIf`. Regression `C9A_WriteAfterDispose_ThrowsObjectDisposed`.
3. **C9a: `CloseCurrent` reset its fields after `Dispose`**, so a throwing close left a stale reference
   and a second close attempt. Now the fields are cleared before closing.
4. **C9b: the contract's T1 metric was wrong.** Counting `*.tmp` on disk grows to N even after a correct
   lazy fix, because closed-but-unpublished staged files remain until the folder is published. The
   executor replaced it with counting genuinely OPEN files via `FileShare.None`; the team lead accepted
   and rewrote the stale comment. **Judge whether this replacement metric is sound and portable.**
5. **C9b: mangled production comments** (including damage to a pre-existing comment) were corrected.

## 3. Facts measured by the team lead (you may re-run them)

```text
dotnet build -c Release -t:Rebuild   → 0 errors / 67 warnings (= baseline, no new warnings)
Lzma.Core.Tests                      → 1919 passed / 5 skipped / 1924
Lzma.Ui.Tests                        → 239 / 0 / 0
C8b + C9a + SubstreamRoutingWriter   → 21 passed / 0 failed, unmodified
Independent RED for C9b (production reverted to fe034ad, test project rebuilt):
  T1 span path   → FAILED, tmpCount = 16 at mid-decode reports (N = 16)
  T1 stream path → FAILED, tmpCount = 8  (N = 8)
  After the fix  → open <= 2 at EVERY mid-decode report on both paths; all files byte-equal.
C9a RED: the Stream-reference dispose regression failed Expected 1 / Actual 0 before the fix.
```

## 4. Questions to answer (verdict + `file:line` each)

1. **Ownership and exactly-once (R1/R2).** Two `Segment` constructors, no precedence logic; the writer
   closes only factory-obtained streams. Can a factory be invoked twice, or a fixed target be disposed?
   Check `EnsureCurrentOpen` / `CloseCurrent` / `AdvanceCompletedSegments` and the constructor path.
2. **Zero-length segments.** Leading, middle and trailing zero-length factory segments: is the file
   created exactly once and closed, with CRC of empty still validated? Any path where a zero-length
   segment's factory never fires?
3. **`Stream.Null` CRC (R4/B3).** Do unselected substreams still get CRC validation end-to-end? The
   partial-extract test should pin it — verify it actually does.
4. **Closure safety (R3/B2).** Does any factory capture the `for` variable or `plan[i]`/`fullPaths[i]`?
   Is the new multi-substream test on the stream path genuinely able to catch that bug (mutate it in a
   scratch copy and confirm the test fails)?
5. **Disposal placement and `CloseError` (R5/B4).** Is disposal per-folder and before publication?
   Is `CloseError` checked before `journal.Publish`? Can a close failure be swallowed, or mask the
   original failure? Is the `routing is not null` guard needed (the A/B report claimed Q8 had a
   blocking null-deref; the team lead found it unreachable — verify independently).
6. **Rollback with a half-written segment.** On Windows an open `.tmp` cannot be deleted. Trace the
   unwinding: does every path close the owned target before `journal.Rollback()`? Include the C8
   overflow abort path and a constructor throw.
7. **The T1 metric.** Is `FileShare.None` re-open counting a sound measure of "currently open"?
   Platform dependence (the test comments admit it bites mainly on Windows)? Can it produce false
   positives/negatives (e.g. antivirus, indexer, or the test's own handle)? Is `<= 2` justified, and
   why 2 rather than 1?
8. **T2 platform honesty.** Does the residue test actually discriminate on Windows, and is its
   Linux/macOS limitation stated correctly?
9. **Remaining O(N) claims.** Confirm the honest remainders: staged files on disk still O(N);
   `plan`/`fullPaths`/`folderStaged`/`_unpublishedStaged` still O(N) in memory;
   `RemoveUnpublishedStaged` is a linear `List.Remove` (O(N²) over thousands of files, pre-existing);
   a malicious header can declare up to `int.MaxValue` substreams (C10 territory). Is any of these
   actually fixed or worsened by C9?
10. **Test quality.** Any vacuous assertion among the new tests? Compare with the rejected Q8 variant
    (`W:\bench\lzma-c9b-q8`): its `MaxMidTmp <= nSpan` is trivial and `MaxHandleDelta` is never assigned
    (always 0) — confirm the taken Q6 variant has no equivalent weakness.
11. **Anything missed** that still lets the peak grow, or any new failure mode introduced by lazy
    opening (e.g. a file created later than the journal expects, publication ordering, partial-extract
    filtering).

## 5. Out of scope

C10 (public limits, operation budget, absolute ceiling), C13 (UI), architecture separation,
P/Invoke/`unsafe`, test seams (owner rejected), changing approved policy numbers, and the pre-existing
O(N²) `RemoveUnpublishedStaged` (a separate card, not C9).

## 6. Report format

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING / MAJOR / MINOR: counts and lists
ANSWERS TO QUESTIONS 1–11: one section each, file:line evidence
JUDGEMENT ON THE T1 METRIC REPLACEMENT: explicit
WHAT I DID NOT VERIFY: honest list; state which commands you actually ran
```

Every finding: `file:line`, reproduction, BLOCKING/MAJOR/MINOR, minimal fix. Mark assumptions.
Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated", "works
everywhere". Do not claim resource exhaustion is eliminated.
