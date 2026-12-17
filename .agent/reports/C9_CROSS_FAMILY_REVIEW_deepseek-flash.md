# C9 — cross-family IMPLEMENTATION review (deepseek/deepseek-flash, agent `oracle`)

Scope: independent review of `fe034ad` (C9a) + `63d06a5` (C9b) on `fix/sec004-codec-limits`, base
`4dbfcaf`, against my own design review (`.agent/reports/C9_DESIGN_REVIEW_deepseek-flash.md`,
SOUND_WITH_CHANGES, rules R1–R8, risks B1–B4, tests T0/T1/T2), the two spec packs and the A/B report.

Method: the repository was **read-only**. I copied `src`, `tests`, `LzmaSharp.sln`,
`Directory.Build.props`, `global.json` to `%TEMP%\c9impl`
(`C:\Users\Артемий\AppData\Local\Temp\c9impl`) and did every build, test run and mutation there.
Everything marked **[RAN]** was executed and the numbers are verbatim output; everything marked
**[READ]** is source/static reading only. `[ASSUMPTION]` marks unverified assumptions.
Environment: Windows, .NET SDK 10.0.112, xunit via `dotnet test`; all runs `-c Release`.

---

## VERDICT: **APPROVE_WITH_COMMENTS**

The implementation is the design I approved, implemented faithfully: one representation per segment,
one ownership rule, one open point, one close point, per-folder disposal before publication, no
`FileStream` construction change, no closure over the loop variable. I verified the central property by
measurement, not by reading: **at every progress report of a 16-substream solid folder the number of
staged files actually held open is 1** (16 before the fix), on both public extraction paths. No
BLOCKING defect; the C9a regressions are real and discriminating (I broke the code again and they
caught it).

Two MAJOR findings are **test-quality/honesty defects, not code defects**: the T2 rollback test is
vacuous (its corruption offset rejects the archive before extraction — proven by mutation and by an
offset sweep), and a comment in the partial-extract tests claims an R4 end-to-end pin that a mutation
refutes. Both are cheap to fix, and both matter because packet §2 records that a vacuous regression is
how this step nearly shipped a real defect.

Defects from packet §2 that the team lead already fixed: **all five verified as fixed and effective**,
including independent proof that the `Dispose`-hiding regression is non-vacuous.

---

## BLOCKING (0)

None. No code path lets the peak grow, no ownership rule is violated, no close is skipped on a path
that reaches `journal.Rollback()` or `journal.Publish()`.

---

## MAJOR (2)

### MAJOR-1 — T2 `CorruptedSolidFolder_RollbackLeavesNoResidue` never reaches the decode: the test is vacuous for its stated purpose

`tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractFromStream.Tests.cs:330-367`
(offset chosen at `:334-336`: `int corruptAt = 256;`), comment at `:337-339`.

Facts:

- The fixture (`BuildSolidFolder(4, 32 * 1024)`, `:332`) produces an archive of **327 bytes**
  (measured).
- Corrupting byte 256 of a 327-byte 7z file lands in the **next-header**, not in the packed region, so
  `SevenZipArchiveStreamReader.ReadHeader` fails and extraction never starts: the folder loop, the
  routing writer, the staged files and `Rollback` are never reached.
- **[RAN]** offset sweep on the exact fixture, pristine HEAD code, using the existing public
  `currentFile` callback as the "did the folder loop start" signal:

```text
archiveLen=327
off=40  result=InvalidData filesReported=1 destExists=False leftover=[]
off=100 result=InvalidData filesReported=1 destExists=False leftover=[]
off=160 result=InvalidData filesReported=1 destExists=False leftover=[]
off=200 result=InvalidData filesReported=0 destExists=False leftover=[]
off=220 result=InvalidData filesReported=0 destExists=False leftover=[]
off=240 result=InvalidData filesReported=0 destExists=False leftover=[]
off=256 result=InvalidData filesReported=0 destExists=False leftover=[]
off=300 result=InvalidData filesReported=0 destExists=False leftover=[]
```

- **[RAN]** decisive mutation: I made the writer never close an owned target
  (`SubstreamRoutingWriter.cs:245-247`, `_currentOwned = false` in the factory branch of
  `EnsureCurrentOpen`), i.e. an open `.tmp` survives into `Rollback()` on Windows. The full suite then
  failed **85** tests (`Не пройдено 85, пройдено 1834`), and
  `CorruptedSolidFolder_RollbackLeavesNoResidue` was **not among them** (grep count 0). With offset
  160 instead of 256 the same mutation leaves residue and would have failed the test
  (`off=160 … leftover=[f0.bin…tmp, f1.bin…tmp, f2.bin…tmp]`, `destExists=True`).
- Consequence: requirement **T2 (close-before-rollback)** from the spec pack §4 is **not actually
  verified by any test**. The "tune the offset so at least one segment is complete and one is being
  written" instruction is also not satisfied: at offset 256 the decode is not even entered.

Reproduction (scratch copy, not the repo):

```bash
cp /w/Projects/Windows/LzmaSharp/src/.../SubstreamRoutingWriter.cs $TMP/c9impl/src/.../   # _currentOwned = true -> false
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release   # 0 errors, 63 warnings
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
#   Не пройдено 85, пройдено 1834, пропущено 5, всего 1924    (T2 not in the list)
```

Minimal fix (test only, no production change):

1. Choose the offset relative to the archive: `int corruptAt = bytes.Length / 2;` (≈163 here, measured
   to reach the folder loop and to leave residue under a leak), replacing the magic `256`; keep the
   existing `>= bytes.Length - 1` fallback.
2. Add a non-vacuity guard, because "assert InvalidData" is also satisfied by a header rejection: pass
   `currentFile:` to `ExtractToDirectoryFromStream` and
   `Assert.True(filesReported >= 1, "the fixture must reach the folder decode")` — the packet's own
   `C8B_…` test at `:191` already uses exactly this idiom.

### MAJOR-2 — the partial-extract test claims to pin R4 end-to-end, and it does not

`tests/Lzma.Core.Tests/SevenZip/SevenZipArchiveDecoderPartialExtract.Tests.cs:179-184` —
"…This pins R4 (Stream.Null segments keep CRC validation) end-to-end: the whole folder is decoded,
unselected substreams go to Stream.Null and still get CRC-checked."

**[RAN]** mutation: in `SubstreamRoutingWriter.cs:220` I disabled CRC validation for fixed targets
(`if (seg.HasCrc && seg.Open is not null && Crc32.Finalize(_crcState) != seg.ExpectedCrc)`), which is
precisely the "B3 misreading" that rule R4 exists to prevent. Result:

```text
Не пройден …SubstreamRoutingWriterTests.T0_StreamNull_CrcStillValidated_R4
Не пройден …SubstreamRoutingWriterTests.НесовпадениеCrc_Помечается
Пройден!  …Solid_MixedSelection_StreamPath_SelectedByteEqual_UnselectedAbsent   (no failure)
```

So the end-to-end test stays green under a rule-R4 violation; only the **writer-level** tests pin it.
The comment asserts coverage the test does not have, and design-plan item **T4-2** ("CRC mismatch in an
*unselected* substream still yields `InvalidData`") is absent from the suite.

Minimal fix (pick one):

- **Preferred**: add the T4-2 regression — reuse the `Solid_MixedSelection` fixture, corrupt the
  **declared CRC** (not the payload) of the *unselected* entry's substream in the next-header, then
  assert `InvalidData` and that nothing is published. That is the only way the caller-side R4 wiring
  becomes falsifiable.
- **Cheap**: delete the "pins R4 end-to-end" sentence and state the truth: R4 is pinned at the writer
  level by `T0_StreamNull_CrcStillValidated_R4`; the caller side is not covered.

Severity note: the production `else` branch (`SevenZipArchiveDecoder.cs:1242`) is byte-identical to the
pre-C9 code, so this is a coverage/claim defect, not a behaviour risk.

---

## MINOR (4)

### MINOR-1 — `maxTmp` is accumulated and never asserted in both T1 tests

`…ExtractFromStream.Tests.cs:253` + `:262`, `:291` + `:301`. The variable is written
(`maxTmp = Math.Max(maxTmp, tmp);`) and never read, so the intended "maximum over the whole run"
assertion is missing — and that is the only assertion that would bound reports **outside** the
`0 < BytesProcessed < TotalBytes` window.

Measured headroom **[RAN]** (scratch copy: assertion temporarily tightened to `tmp <= 1`, plus a probe
that prints `maxTmp` through a forced failure message):

```text
Span   path: 63 mid reports, PROBE maxTmp=1
Stream path: 32 mid reports, PROBE maxTmp=1
```

The real peak is **1**, so the `<= 2` threshold carries one unit of unused tolerance: a regression that
keeps exactly two staged files open at every report would still pass.

Minimal fix: `Assert.True(maxTmp <= 2, $"max tmp over all reports={maxTmp}");` after the loop — keeps
the platform tolerance, kills the dead variable, bounds the whole run. Tightening to `<= 1` is
measurably valid on Windows but I would not do it unverified on other OSes.

### MINOR-2 — T2's residue block is unreachable, so "no `*.tmp`/`*.bak` anywhere" is not asserted

`…ExtractFromStream.Tests.cs:353` (`Assert.False(Directory.Exists(dest), …)`) followed by
`:357 if (Directory.Exists(dest)) { … :363 Assert.Empty(residue); }`. `Assert.False` throws when the
condition is true, so the `if` body can never execute: the residue check is dead code and the test-plan
item "no `*.tmp`/`*.bak` residue anywhere" is not implemented.

Minimal fix: assert on the surviving parent instead —
`Assert.Empty(Directory.GetFiles(parent, "*.tmp", SearchOption.AllDirectories));` (same for `*.bak`) —
and drop the `if`. Combine with MAJOR-1's offset fix, otherwise it stays unreachable.

### MINOR-3 — `CountOpenFiles` counts every exception as "open"

`…ExtractFromStream.Tests.cs:383-398`: the bare `catch { open++; }` at `:392` and the unguarded
`Directory.GetFiles` at `:386`. `DirectoryNotFoundException` (an `IOException` subclass),
`UnauthorizedAccessException`, or a transient sharing violation caused by a third party (AV, Windows
Search, backup agent) all increment the counter. `dest` lives under `%TEMP%`, which is the most
AV-scanned location on Windows. With `<= 2` and the measured peak of 1, one spurious hit is tolerated
and two are not, so T1 can flake on a noisy machine or CI agent.

Minimal fix (metric robustness only):

```csharp
private static int CountOpenFiles(string root)
{
  if (!Directory.Exists(root))
    return 0;
  int open = 0;
  foreach (string f in Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories))
  {
    try { using var _ = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None); }
    catch (IOException) { open++; }
    catch (UnauthorizedAccessException) { open++; }
  }
  return open;
}
```

### MINOR-4 — `Segment(Stream, …)` has no null check while `Segment(Func<Stream>, …)` has one

`SubstreamRoutingWriter.cs:65-71` stores `Target` without `ArgumentNullException.ThrowIfNull(target)`,
whereas `:84-87` does `ThrowIfNull(open)`. A `new Segment(null!, …)` yields a segment whose `Target` and
`Open` are both null: `EnsureCurrentOpen` (`:239-253`) assigns `_current = null` with
`_currentOwned = false`, and the first `_current!.Write(chunk)` at `:176` throws
`NullReferenceException` mid-decode instead of failing at construction. Not reachable from production
(the only fixed-target construction is `Stream.Null` at `SevenZipArchiveDecoder.cs:1242`, and
`[ASSUMPTION]` there is no other caller because the type is `internal`), and it is parity with pre-C9
behaviour (`_segments[_index].Target.Write`), so it is a nit. Fix: the one-line null check for symmetry.

Nit in the same area (no action requested): `Dispose(bool disposing)` at `:297-323` skips the close when
`disposing == false` but still clears `_current` (`:319-320`). Unreachable today (sealed type, no
finalizer, `Stream.Dispose()` always passes `true`).

---

## PACKET §2 VERIFICATION (team-lead fixes — verified, not re-reported)

1. **`public void Dispose()` → `protected override void Dispose(bool disposing)`** — **[READ]**
   `SubstreamRoutingWriter.cs:297`; no `public void Dispose()` anywhere in the type. **[RAN]** I
   reintroduced `public void Dispose()` in the scratch copy: the build went 63 → **64** warnings with
   exactly `warning CS0108: "SubstreamRoutingWriter.Dispose()" скрывает наследуемый член
   "Stream.Dispose()"`, and `C9A_DisposeThroughStreamReference_ClosesOwnedTarget` **failed**
   (`Не пройдено 1, пройдено 1` in that filter). So the fix is real and its regression is non-vacuous —
   the length-10/3-byte shape at `…SubstreamRoutingWriter.Tests.cs:474-486` is what makes it bite.
2. **`Write` after `Dispose` → `ObjectDisposedException`** — `:154
   ObjectDisposedException.ThrowIf(_disposed, this)`; `C9A_WriteAfterDispose_ThrowsObjectDisposed`
   passed in the same mutated run, i.e. it does not depend on the base-`Dispose` path.
3. **`CloseCurrent` clears before closing** — `:262-274`: local copies, then `_current = null;
   _currentOwned = false;`, then `if (owned) target.Dispose();`. Pinned by
   `T0_CloseError_PropagatesOnCompletion` and `T0_Dispose_ThrowsOnDisposeRecordsCloseError_AndIdempotent`
   (both green at HEAD, both red under a mutant that keeps `_current` after a throwing close).
4. **T1 metric replacement** — see the dedicated judgement section; I approve it and reproduced both
   its RED and its GREEN side.
5. **Mangled comments repaired** — **[RAN]** `diff` of `W:/bench/lzma-c9b-q6` (the taken variant) against
   HEAD shows exactly the repaired strings and nothing else: `дорабывает` → `дорабатывает`
   (`SevenZipArchiveDecoder.cs:1250`), `откладываем владеемую цель папки` → `закрываем владеемую цель
   folder'а` (`:1290`), `паки fallout-нуло` → `если закрытие цели завершилось ошибкой` (`:1297`),
   `Сnapshot индекса в локаль` → `Snapshot of the index into a local`
   (`…ExtractFromStream.Tests.cs:230`), plus the T1 header comment. `SubstreamRoutingWriter.cs` and the
   other two test files are byte-identical to the bench variant.

Also verified: `git status --short` in the repo is empty before and after the review;
`git diff --check 4dbfcaf..63d06a5` is clean; `git diff --name-only` is exactly the five declared files
(2 production + 3 test) = the union of the two spec-pack allowlists, so no scope creep; no public API
change (`SubstreamRoutingWriter`/`Segment` are `internal`, no `PublicAPI*.txt` baseline exists); no docs
touched, which is correct — R8 is the team lead's own step per `C9B_SPEC_PACK.md` §7, and
`docs/SDL.md:327` still says `[план]` while `docs/plans/CURRENT_WORK_STATE.md:10` still lists C9 in
`next_task`, so nothing is overclaimed.

---

## ANSWERS TO QUESTIONS 1–11

### 1. Ownership and exactly-once (R1/R2) — PASS

**[READ]** Two constructors, no precedence logic: `Segment` at `SubstreamRoutingWriter.cs:43`; fixed
ctor `:65-71` (sets `Open = null`); factory ctor `:84-89` (sets `Target = null` after
`ArgumentNullException.ThrowIfNull(open)`). Ownership is carried by `_currentOwned` (`:105`), not by the
segment, and it is set `true` only on the factory branch of `EnsureCurrentOpen` (`:245-248`).

- **Can a factory be invoked twice?** No. `EnsureCurrentOpen` (`:239-253`) returns early when
  `_current != null`, and `_index` only increases (`:227`, single site). The open point is called from
  exactly two places, `:211` (method head) and `:233` (loop tail), both inside the single
  `AdvanceCompletedSegments` (`:206`), which is itself called only from the constructor and from `Write`
  (`:181`). No folder is ever retried: the overflow path throws or returns
  (`:159-172`), and `SevenZipArchiveDecoder.cs:1264-1267` catches and returns. Pinned by
  `T0_ExactlyOnce_OneAtATime_ThreeFactorySegments` (event order `open,close,open,close,open,close`,
  `FactoriesInvoked == 3`, `MaxOpen == 1`) — **[RAN]** green.
- **Can a fixed target be disposed?** No. `CloseCurrent` (`:260-275`) disposes only `if (owned)`;
  `Dispose(bool)` (`:307`) only when `_currentOwned`; the shared `Stream.Null` singleton
  (`SevenZipArchiveDecoder.cs:1242`) is never closed. Pinned by `T0_FixedTarget_NeverDisposed` —
  **[RAN]** green.
- **Non-obvious property worth recording:** with `FileMode.Create`, a double open would *truncate* a
  half-written file and CRC would not notice (CRC is computed on the bytes passing through `Write`,
  `:177`, never by re-reading the file). The exactly-once discipline is therefore load-bearing on its
  own, which is why the event-order test — not the CRC test — is the critical one.

### 2. Zero-length segments — PASS at writer level, untested end-to-end

**[READ]** `AdvanceCompletedSegments` calls `EnsureCurrentOpen()` **first** (`:211`), then loops
`while (_remaining == 0)` validating CRC (`:220-221`), calling `CloseCurrent()` (`:225`), incrementing
`_index` (`:227`), recomputing `_remaining` (`:229`) and calling `EnsureCurrentOpen()` again (`:233`).
That ordering covers all three positions:

- **leading** (index 0): opened on the constructor path, CRC compared against
  `Crc32.Finalize(InitialState) == 0`, closed immediately, file created exactly once;
- **middle**: opened at `:233` before the next iteration re-tests `_remaining == 0`, so its factory
  fires even though no byte is written to it;
- **trailing**: opened at `:233` with `_index == _segments.Length - 1`, then handled by the next loop
  iteration.

**[RAN]** `T0_LeadingZeroLengthFactory_OpensClosedBeforeWrite` (both the correct-CRC and the
`0xDEADBEEF` variants), `T0_TrailingZeroLengthSegments_FactoryFiresEach` and
`T0_ExactlyOnce_OneAtATime_ThreeFactorySegments` pass. **Is there a path where a zero-length segment's
factory never fires?** Only when the segment never becomes current, i.e. on underrun — and then
`IsComplete` is false and the caller returns `InvalidData` at `SevenZipArchiveDecoder.cs:1279`, before
the publish loop (`:1305`), so a file that was never created is never published. Sound by reading, but
**not** covered by a decoder-level test: no fixture produces a zero-size `DataFile` (the real
`solid_a_empty_b_*` fixtures encode the empty member as `kEmptyStream`), which is design-plan T4-1 and
is still open.

### 3. `Stream.Null` CRC (R4/B3) — PASS in the writer, **NOT pinned end-to-end** (MAJOR-2)

**[READ]** The CRC check at `:220-221` is unconditional on ownership: it runs for fixed targets exactly
as before, so unselected substreams are still CRC-validated inside the folder decode.
`T0_StreamNull_CrcStillValidated_R4` pins the `Stream.Null` identity case (3 bytes written against
`Crc32.Compute([])` → `CrcMismatch == true`) and the pre-existing `НесовпадениеCrc_Помечается` pins a
`MemoryStream` fixed target. Both are non-vacuous — **[RAN]** both fail when the fixed-target branch of
the CRC check is disabled.

**The question's premise does not hold.** `Solid_MixedSelection_StreamPath_SelectedByteEqual_UnselectedAbsent`
does **not** pin R4 end-to-end: it asserts content and absence on a *valid* archive, so removing the CRC
check for `Stream.Null` leaves it green (measured, MAJOR-2). The test does exercise the wiring
(unselected substreams do flow through the writer as fixed targets; a caller-side regression that
dropped them would break `IsComplete`), but "exercises" is not "pins".

### 4. Closure safety (R3/B2) — PASS, and the trap is genuinely catchable

**[READ]** `SevenZipArchiveDecoder.cs:1231-1238`: the lambda captures only `openedPath`, a local
declared inside the loop body; `size`, `hasCrc`, `expectedCrc` are per-iteration snapshots;
`plan[i]`/`fullPaths[i]` appear only outside the lambda. No capture of `i` exists.

**[RAN]** I injected the exact B2 bug in the scratch copy (declared `string openedPath = "";` before the
inner loop and turned `:1231` into an assignment, reproducing the classic "one `for`-variable captured
by all closures" shape):

```text
Не пройден …Solid_MultiSubstream_StreamPath_AllByteEqual            (InternalError)
Не пройден …Solid_MixedSelection_StreamPath_SelectedByteEqual…      (InternalError)
Не пройден …PeakOpenOutputFiles_Bounded_SpanPath / _StreamPath      (InternalError)
broad filter FullyQualifiedName~SevenZip:  Не пройдено 10, пройдено 1327, пропущено 2
```

So the new multi-substream test **does** catch B2 (`Expected: Ok, Actual: InternalError`: the
never-created staged files make `journal.Publish` throw `FileNotFoundException` → `catch (IOException)`
→ `InternalError`, exactly the failure mode predicted in my design review B2).

**Honest correction to my own design review:** I wrote that the suite had no test that could catch B2.
That was too pessimistic — the broad run shows **eight pre-existing tests** also fail under the same
mutation (`Solid_ВыборНесколькихИзСередины`, `ВыборПапки_ИзвлекаетПоддерево`,
`ФильтрВсегдаИстина_ИзвлекаетВсё_КакБезФильтра`,
`SevenZipReal7zAesLzma2SolidMultiFileTests.…`, `SevenZipReal7zAesLzma2SolidMultiFileEncryptedHeaderTests.…`,
`ExtractToDirectory_OverwriteTrue_ПозднийСуществующийФайл_Перезаписывает` and one more AES case). The
new tests remain the cheapest, most direct guard (they fail at the first assertion with an unambiguous
message) and they fill the stream-path hole, but the trap was not as invisible as I claimed. The design
conclusion is unchanged; the evidence base is corrected.

### 5. Disposal placement and `CloseError` (R5/B4) — PASS; the "blocking null-deref" is not reachable

**[READ]** Placement is per folder, in the `finally` belonging to the folder `try`:
`SevenZipArchiveDecoder.cs:1289-1295` (`routing?.Dispose();`), publication at `:1305-1309`, journal
rollback at `:1329-1332`. Disposal therefore precedes both. `routing` is declared at `:1210`, before the
`try`, so a constructor throw leaves `null` and the `finally` is a no-op. `CloseError` is checked at
`:1299-1300`, after the `finally`, before publication — the only place a close/flush failure can still be
reported after the decode body returned normally.

**Can a close failure be swallowed?** Not on the completion path: `CloseCurrent` (`:260-274`) does not
catch, so an `IOException` from a close-at-segment-completion propagates out of `Write` exactly like a
write failure. The decode stack has no swallowing catch — `SevenZipArchiveDecoder.cs` catches only
`SubstreamRoutingOverflowException` (`:1264`); `Lzma2Decoder.cs`, `Lzma2IncrementalDecoder.cs` (single
catch, `ArgumentOutOfRangeException` on decoder construction, `:224`) and `SevenZipFolderDecoder.cs`
have none — and the method-level `catch (IOException)` at `:1456-1459` turns it into
`InternalError` + rollback. Pinned by `T0_CloseError_PropagatesOnCompletion` (**[RAN]** green; asserts
`CloseError == null` and the stream closed).

**Can a close failure mask the original failure?** No — this is the improvement over pre-C9. The old
`finally` re-threw `firstDisposeError` unconditionally (`4dbfcaf:1294-1296`); the new `Dispose` never
throws (`:297-323`, `CloseError ??= ex`), so a pending `OperationCanceledException`, an `InvalidData`
return or a decode exception reaches the caller intact. **[READ]** by construction; there is no test
combining "close fails *and* decode already failed", so this is verified by inspection only.

**Is the `routing is not null` guard needed (the A/B claim of a "blocking null-deref" in Q8)?**
**The team lead is right: that dereference is not reachable today.** Proof from the code: to reach
`:1299` the folder `try` must complete normally, and `routing = new SubstreamRoutingWriter(…)` at
`:1251` is unconditional straight-line code with no `continue`/`goto`/conditional between the segment
loop (`:1213`) and `:1251` (the only `continue`s, `:1219`/`:1221`, belong to the inner `for`). Every
other exit — the `return`s at `:1266/1270/1272/1274/1277`, or any exception — bypasses `:1299`, because
a `return` runs the `finally` and leaves the block, and a throwing `finally` is impossible here
(`Dispose` never throws). Hence `routing != null` holds whenever `:1299` executes, and Q8's unguarded
`routing.CloseError` (`W:/bench/lzma-c9b-q8/…SevenZipArchiveDecoder.cs:1296`) would not throw
`NullReferenceException` on any input. I classify it as **latent robustness, not BLOCKING**: it becomes
live as soon as someone makes the writer creation conditional or adds a `continue`, and the guard costs
one comparison. So the A/B report's "blocking" label is **too strong** (I agree with the team lead), and
the Q6 shape that was taken is the better one.

### 6. Rollback with a half-written segment — PASS by structure, two paths measured

**[READ]** Ordering: owned-target close → folder `finally` (`:1291-1294`) → `CloseError` gate (`:1299`)
→ publish (`:1305`) → method-level `finally` → `journal.Rollback()` (`:1331`). C# guarantees the inner
`finally` completes before the outer one, so no owned handle is open when `Rollback` starts, on every
path: success, the five `return`s, `SubstreamRoutingOverflowException`, any other exception, and
cancellation.

- **C8 overflow abort:** the abort happens in `Write` when `_index >= _segments.Length`
  (`SubstreamRoutingWriter.cs:159-172`), i.e. only after the last segment has been closed, so the abort
  path holds no open target — **[RAN]** `T0_Overflow_StrictMode_LeavesNoOpenTrackingStream` and
  `T0_Overflow_LegacyMode_DoesNotThrow` assert `CurrentOpen == 0` and pass. The caller's
  `catch (SubstreamRoutingOverflowException)` (`:1264`) returns `InvalidData`, the `finally` disposes a
  writer whose `_current == null`, and rollback finds only closed files. The C8b wiring test
  (`C8B_Extraction_OverflowAbortsDecoderEarly_WiringEnabled`, which also asserts `reports.Count >= 1`)
  is green in the full run, so lazy opening did **not** shift its report-count assertion (2 measured,
  threshold 4).
- **Constructor throw:** **[RAN]** scratch-only probe with segments
  `[(factory→file0, len 0), (factory→throw IOException, len 4)]`: `new SubstreamRoutingWriter(…)` throws,
  and afterwards file0 exists, is **exclusively openable** (`FileShare.None` succeeds ⇒ no leaked
  handle), and file1 does not exist. `routing` stays `null`, the `finally` is a no-op,
  `catch (IOException)` → `InternalError`, and rollback deletes the closed, journal-tracked file0.
  This matters because `Rollback` swallows per-file `IOException`/`UnauthorizedAccessException`
  (`src/Lzma.Core/StagedExtractionJournal.cs:266-270`, `:270-274`), so a leaked handle would be silent —
  exactly why a clean close is a precondition for a clean rollback and why a *working* T2 would be
  valuable (MAJOR-1).

### 7. The T1 metric — SOUND (full argument in the judgement section below)

**[RAN]** Both sides reproduced on this machine:

```text
caller reverted to fe034ad (eager openStreams), test project rebuilt:
  PeakOpenOutputFiles_Bounded_SpanPath    FAILED  processed=65536/4194304:  tmpCount=16   (N = 16)
  PeakOpenOutputFiles_Bounded_StreamPath  FAILED  processed=65272/2097152:  tmpCount=8    (N = 8)
HEAD (lazy factories):
  Span   path: PROBE maxTmp=1 across all reports (63 mid reports)
  Stream path: PROBE maxTmp=1 across all reports (32 mid reports)
```

The metric discriminates the exact property the card is about (staged files **held open**), not a proxy.
`<= 2` is *tolerance*, not the invariant: the invariant (R2) is 1 and the measurement is 1. See the
judgement section for portability and false-positive analysis.

### 8. T2 platform honesty — the comment is honest, but the test does not bite anywhere (MAJOR-1)

`…ExtractFromStream.Tests.cs:321-329` states the limitation correctly and does not overclaim ("only
BITES on `windows-latest`… Do not read it as proving close-before-rollback on every platform"). No
complaint about that text. The problem is the other direction: on Windows the test does not bite either,
because its corruption offset rejects the archive during header parsing and the decode never starts
(measured `filesReported=0`, and the test stays green under a mutation that leaves `*.tmp` files open
inside `Rollback`). A test that is honest about not covering Linux/macOS while silently covering nothing
on Windows is worse than a missing test, because it is counted as coverage. After the MAJOR-1 offset
fix the Windows channel is real: with `off=160` the same leak mutation leaves three staged files and
`destExists=True`, which the current assertions would catch.

### 9. Remaining O(N) claims — all four remainders confirmed, none worsened by C9

**[READ]** plus **[RAN]** where noted:

1. **Staged files on disk are still O(N) per folder.** Each selected substream still gets its own
   `CreateStagedPath` (`SevenZipArchiveDecoder.cs:1228`) and eventually its own file; only the *open*
   window shrank. The on-disk count still climbs to N before publication — that is precisely why the
   on-disk metric had to be replaced — and rollback still has to delete N files.
2. **`plan`, `fullPaths`, `folderStaged`, `_unpublishedStaged` are still O(N) in memory.**
   `TrackUnpublishedStaged` appends one string per selected entry (`StagedExtractionJournal.cs:262`
   region; field `:307`), `folderStaged` one tuple (`:1235`), `segments` one `Segment` (`:1236`) — plus,
   new in C9, one delegate + one closure object per selected segment. That is *smaller* than the N
   `FileStream` objects (each with a buffer allocation) that it replaced, so nothing is worsened.
3. **`RemoveUnpublishedStaged` is a linear `List.Remove`.** `StagedExtractionJournal.cs:301-304`
   (`_unpublishedStaged.Remove(stagedPath)`), called once per published file
   (`SevenZipArchiveDecoder.cs:1307`) → O(N²) over an archive with thousands of files. Pre-existing,
   explicitly out of scope, untouched by C9.
4. **A malicious header can still declare up to `int.MaxValue` substreams.**
   `SevenZipArchiveDecoder.ExtractionPlan.cs:277-280` (`totalUnpackStreamsU64 > int.MaxValue →
   NotSupported`) and `:286-289` (per folder). C10 territory; C9 neither fixes nor worsens it.

Nothing in C9 is *newly* O(N): the number of simultaneously open files is the only quantity that
changed, from N to 1 per decoded folder. **[ASSUMPTION]** the per-segment closure allocation is not a
new memory-pressure vector — it is two small objects versus a `FileStream` + buffer per file, which is a
net reduction by inspection, not by profiling.

### 10. Test quality — Q6 has no Q8-style tautology, but three real weaknesses

**[READ]** Q8 (`W:/bench/lzma-c9b-q8`) confirmed as the A/B report describes: `MaxMidTmp <= nSpan`
(`…ExtractFromStream.Tests.cs:306/316`) is a tautology — the on-disk `.tmp` count can never exceed the
number of substreams; `MaxHandleDelta` (`:247`) is declared in the record but never assigned by
`ExtractAndMeasure` (`:276` sets only `Ok`/`FirstMidTmp`/`MaxMidTmp`), so `MaxHandleDelta <= 3`
(`:307/317`) is always `0 <= 3`; and the only non-trivial assertion, `FirstMidTmp <= 2` (`:304/314`),
inspects a single report although the acceptance text says "every mid-decode report".

**Q6 (taken, HEAD) has none of those:** the assertion is per-report over a collected list
(`…ExtractFromStream.Tests.cs:263-264` + `:276-278`, and the identical block at `:302-304`, `:314-316`);
it is measured red at 16/8 and green at 1; and the fixture is a genuine single solid folder (**[RAN]** —
the RED numbers 16 and 8 can only occur if all N substreams live in one folder). So the taken variant
carries **no equivalent tautology**, but it does carry a dead accumulator (`maxTmp`, MINOR-1), a dead
residue block (MINOR-2, in T2) and a false coverage claim (MAJOR-2). No other vacuous assertion among
the new tests: I checked discriminating power by mutation — the `_currentOwned` mutation fails
`T0_ExactlyOnce_…`, `T0_LeadingZeroLength…`, `T0_TrailingZeroLength…`, `T0_Dispose_ThrowsOn…` and
`C9A_DisposeThroughStreamReference…`, and the mutation in §2 item 1 fails exactly the intended test.
Cosmetic nit: `T0_FixedTarget_NeverDisposed` asserts `MaxOpen == 1`, which only reflects the single
`TrackingStream` the test itself constructed and bounds nothing about the writer.
`T0_CloseError_PropagatesOnCompletion` is slightly narrower than the packet's T0-7 wording (it pins the
propagation branch; `CloseError` itself is pinned by `T0_Dispose_ThrowsOnDisposeRecordsCloseError_…`) —
acceptable, not vacuous.

### 11. Anything missed — one coverage hole, no new failure mode

**New failure modes examined and cleared:**

- **File created later than the journal expects.** Directory creation is still up front for every
  selected entry (`SevenZipArchiveDecoder.cs:1136`, `:1147`), so the delayed `new FileStream(openedPath,
  FileMode.Create)` cannot hit `DirectoryNotFoundException` for a path that passed pre-flight;
  `TrackUnpublishedStaged` still runs before anything exists (`:1229`); `Rollback` guards every delete
  with `FileExists` (`StagedExtractionJournal.cs:266`, `:272`) so tracked-but-never-created paths are
  harmless; `Publish` on a never-created path fails closed (`FileNotFoundException` → `IOException` →
  `InternalError` → rollback); and `IsComplete ⇒ every selected segment became current ⇒ every
  `folderStaged` path exists`.
- **Publication ordering.** Publish is outside the folder `try` (`:1305`), after `finally` and after the
  `CloseError` gate, so nothing can be open at `File.Move` time. **[RAN]** the leak mutation breaks
  publication with `InternalError`, which shows the ordering assumption is load-bearing and currently
  satisfied.
- **Partial-extract filtering.** The `else` branch (`:1242`) and the folder-skip guard (`:1197-1198`) are
  unchanged; `Solid_MixedSelection_…` passes with two selected and two unselected substreams in one
  folder.
- **Decoder semantics.** Nothing in the decode stack disposes or wraps the routing writer (grep: no
  `output.Dispose`/`using` on the output stream under `SevenZip/Decoding` or `Lzma2`), so the new
  `ObjectDisposedException` guard cannot fire spuriously; and no extraction path is parallel
  (`Parallel.For` appears only in three writer files), so per-folder disposal cannot be multiplied and
  the peak cannot grow with folder count.
- **`Flush()`** remains a no-op (`:277-279`), i.e. it does not flush the current target. Unchanged from
  pre-C9 (which also no-op'd and left flushing to `Dispose`) — parity, not a regression, out of scope.

**Coverage holes that remain (none introduced by C9):**

1. **T2 is effectively absent** (MAJOR-1) → close-before-rollback is currently unverified.
2. **R4 caller wiring is unverified** (MAJOR-2) → T4-2 from my design review is still missing.
3. **Zero-length `DataFile` segment in the real decoder path is untested** (T4-1) — writer-level only.
4. **T3 (C8 abort residue with ≥2 substreams)** was not implemented; the C8b test asserts `InvalidData`
   + report count but not residue (`…ExtractFromStream.Tests.cs:172-200`).
5. The secondary `Process.HandleCount` channel from T1 was dropped. Acceptable — the open-file channel
   is sufficient on Windows — but the report should say it was dropped rather than claim it exists.
6. Cosmetic, accepted by design R5: the per-folder `progress.Report` at `:1282-1284` fires before the
   `CloseError` gate, so a folder can be reported as done and then fail (documented in the code comment
   at `:1281`).

---

## JUDGEMENT ON THE T1 METRIC REPLACEMENT

**Verdict: the replacement is sound, it is materially better than the contract's original wording, and I
approve it. The `<= 2` threshold is defensible as tolerance but is not the design invariant (which is 1,
and which I measured).**

**Why the original metric was wrong** (confirmed, not just argued): a staged file is created when its
segment becomes current and is only *published* at folder end, so under a correct lazy implementation
the on-disk `*.tmp` count still climbs to N by the last mid-report. Counting on-disk files therefore
measures "how far into the folder we are", not "how many files are open". It would either fail a correct
implementation (which is what happened to the executor's first attempt: `tmp=3`) or force a threshold
that cannot distinguish fixed from broken — exactly the failure class the packet warns about.

**Why the replacement is sound:**

1. *It measures the property directly.* On Windows, `File.Open(…, FileShare.None)` conflicts with **any**
   existing handle on that file regardless of the other handle's access/share mode, so the counter equals
   "staged files currently held by a live handle" — precisely the condition that makes `File.Move` fail
   and makes rollback unable to delete the file. It is a measurement, not a proxy, and it needs no
   production seam (owner requirement).
2. *It is falsifiable in both directions, and I verified both.* RED with the caller reverted to
   `fe034ad`: **16** (span, N=16) and **8** (stream, N=8). GREEN at HEAD: **1** on both paths. A metric
   that moves N → 1 across the fix and back to N across the revert is doing its job.
3. *`<= 2` rather than `<= 1`*: the measured value is 1, so the second unit is pure tolerance. Two
   legitimate reasons, neither a correctness argument: (a) the probe is process-visible, so a third party
   (AV, indexer, backup agent) holding a freshly created `%TEMP%` file can add a spurious hit; (b) share
   semantics outside Windows are weaker than the kernel-enforced behaviour. A one-unit tolerance is
   defensible; what is *not* defensible is that it is undocumented and unstressed — the test would accept
   a genuine regression that keeps exactly two files open at every report. That is MINOR-1 (assert
   `maxTmp <= 2` to bound the whole run, or state explicitly that 2 is tolerance).

**Portability, honestly:**

- *Windows:* kernel-enforced, zero false negatives for any open handle including other processes'.
  Verified here.
- *Linux/macOS:* .NET emulates `FileShare` with advisory `flock` locks, so a .NET-to-.NET conflict is
  normally detected — `[ASSUMPTION, UNVERIFIED]`, no Unix machine in this run. What is certain is the
  other direction: a non-.NET process holding the file is invisible to the probe. The test's own comment
  (`:380-382`) already states the limitation conservatively and does not overclaim, so the honest reading
  is "reliable on `windows-latest`, at worst weaker elsewhere", which is acceptable for a CI matrix that
  includes Windows.
- *False positives* are the real risk and are bounded only by the `<= 2` tolerance (MINOR-3 asks for the
  bare `catch` to be narrowed and the enumeration guarded, so a vanished directory or permission error
  cannot masquerade as "open").
- *False negatives:* one exists by construction and should be written down — the metric counts **files,
  not handles**; two handles on the same staged file count as 1. For this vulnerability (N distinct files
  open) that is the right granularity, so it is not a defect.

---

## WHAT I DID NOT VERIFY

- **No Linux/macOS run.** T1 discrimination, T2 behaviour, `FileShare`/`flock` semantics and the C9a/C9b
  regressions were exercised on Windows only. The Unix behaviour of the `FileShare.None` channel is an
  `[ASSUMPTION]`; the `unlink`-of-open-file behaviour behind T2's limitation is taken from the test
  comment, not measured.
- **The solution-wide warning figure (67).** Not reproducible here: the copy excluded the `bench` project
  the `.sln` references (`error MSB3202: …bench\Lzma.Core.Benchmarks\…csproj не найден`). Verified
  instead: `dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release -t:Rebuild` → **63 warnings / 0
  errors**, with **zero** warnings from `SubstreamRoutingWriter.cs` or `SevenZipArchiveDecoder.cs`, and
  the mutants that add a warning add exactly one (CS0108: 63 → 64), so the warning-count trap works as
  the team lead describes.
- **`Lzma.Ui.Tests`** was not run (239/0/0 is the team lead's number, unverified by me; both changed
  files are in `Lzma.Core`, and `src/Lzma.Ui/Lzma.Ui.csproj` builds with 0 errors in my copy).
- **The Q8 variant was read, not built.** Its `MaxMidTmp`/`MaxHandleDelta` weaknesses and its unguarded
  `routing.CloseError` were confirmed by reading; my null-deref reachability verdict (Q5) is a static
  argument, not a test.
- **A real close/flush `IOException` was never produced.** The "close fails" paths use a throwing test
  double only; whether `FileStream.Dispose` still releases the OS handle when its flush fails (which
  decides whether rollback can then delete the file) is `[ASSUMPTION]`.
- **Non-LZMA2 folders** (BCJ2 / PPMd / AES chains) were not measured. They share the same loop, and the
  full suite's AES/GOST/BCJ2/PPMd extraction tests are green, but the T1 observable is weaker there by
  construction.
- **Multi-folder archives were not measured** (both T1 fixtures are one solid folder; the RED numbers 16
  and 8 prove single-folder-ness). Per-folder disposal is verified by reading the `finally` scope.
- **The exact packed-region boundary of the T2 fixture** was sampled at eight offsets (40/100/160 reach
  the decode, 200/220/240/256/300 do not), not derived from the header layout. `archive.Length / 2` is
  therefore a measured-good suggestion, not a proven bound.
- **`Process.HandleCount`** was not used at all (the open-file channel is sufficient and
  platform-independent on Windows).

### Commands actually run (scratch copy `%TEMP%\c9impl`; repository untouched)

```bash
# copy (repository read-only)
mkdir -p "%TEMP%/c9impl" && cd /w/Projects/Windows/LzmaSharp && \
  tar -cf - --exclude=bin --exclude=obj --exclude=artifacts --exclude=.git --exclude=.agent \
      --exclude=bench --exclude=benchmark --exclude=diag \
      src tests LzmaSharp.sln Directory.Build.props global.json | tar -xf - -C "%TEMP%/c9impl"

cd "%TEMP%/c9impl"
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release      # 63 warnings / 0 errors
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SubstreamRoutingWriterTests|FullyQualifiedName~PeakOpenOutputFiles|FullyQualifiedName~CorruptedSolidFolder_Rollback|FullyQualifiedName~Solid_MultiSubstream|FullyQualifiedName~Solid_MixedSelection|FullyQualifiedName~C8"
#   Пройден! не пройдено 0, пройдено 26, всего 26
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
#   Пройден! не пройдено 0, пройдено 1919, пропущено 5, всего 1924     (matches the team lead exactly)
dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release -t:Rebuild        # 63 warnings / 0 errors / 0 in C9 files

# mutation A (B2 closure bug: hoist openedPath out of the for-loop) -> 4 new tests + 8 existing tests fail
# mutation B (skip CRC for fixed targets)                          -> T0_StreamNull + НесовпадениеCrc fail; Solid_MixedSelection passes
# mutation C (public void Dispose())                               -> CS0108, warnings 63->64, C9A_DisposeThroughStreamReference fails
# mutation D (never close an owned target)                         -> full suite 85 failed / 1834 passed; T2 NOT among them
# RED reproduction (SevenZipArchiveDecoder.cs = fe034ad)           -> span tmpCount=16, stream tmpCount=8
# green probe (assertion tightened to tmp<=1, maxTmp printed)      -> maxTmp=1 (63 mid reports span / 32 stream)
# T2 offset sweep (currentFile callback as "decode started")       -> 40/100/160 reach the decode; >=200 do not
# constructor-throw probe (scratch-only test)                      -> no leaked handle; seg0 openable FileShare.None

cd /w/Projects/Windows/LzmaSharp
git status --short            # empty, before and after the review
git diff --check 4dbfcaf..63d06a5          # clean
git diff --name-only 4dbfcaf..63d06a5      # exactly the 5 declared files
```

All mutation, probe and temporary test sources exist only under `%TEMP%\c9impl`; nothing was written into
`W:\Projects\Windows\LzmaSharp`.
