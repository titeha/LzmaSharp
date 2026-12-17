# C9 — cross-family DESIGN review (deepseek/deepseek-flash, agent `oracle`, HEAD `4dbfcaf`)

Scope: read-only review of `.agent/reports/C9_DESIGN_PROPOSAL.md` against the actual code. I built and ran experiments only in a scratch copy outside the repository (`%TEMP%\c9design`, tar of `src`, `tests`, `LzmaSharp.sln`, `Directory.Build.props`, `global.json`). The repository tree was not modified.

Separation of concerns used below: **[DESIGN FLAW]** (the proposal as written would produce a wrong/unsafe result or is underspecified enough that a plausible reading is unsafe), **[TEST GAP]**, **[DOC ISSUE]**. Assumptions are marked **[ASSUMPTION]**.

---

## VERDICT ON DESIGN: **SOUND_WITH_CHANGES**

The core idea (segment carries a factory; the routing writer opens exactly one target when the segment becomes current, closes it when the segment completes, and owns disposal) is correct, is the smallest change that actually bounds the peak, and fits the existing invariants. I found **no design flaw that makes the approach itself unsound**. I found **one blocking-level underspecification** (target representation/ownership, §2.1), **one blocking-level coding trap the proposal does not mention** (closure over the `for` loop variable at `SevenZipArchiveDecoder.cs:1208`), **one missing invariant that a plausible implementation would silently break** (CRC validation of `Stream.Null` segments), and **one required decision the proposal leaves open** (who surfaces close errors and where `Dispose` lives). All four are cheap to close in the implementation contract.

Empirical bottom line (measured at HEAD, details in the appendix): with a solid LZMA2 folder of N substreams, **all N staged `*.tmp` files exist and are held open at the first decode progress report** (`tmp=16`, `exclusivelyOpenable=0`, `ΔHandleCount=+9` for N=8), which gives a deterministic, seam-free RED test that only the lazy design can turn green.

---

## BLOCKING design flaws

### B1 — §2.1 target representation is ambiguous, and the ambiguity can silently restore the O(N) peak or close foreign streams **[DESIGN FLAW]**

Proposal text: *"`Segment` gains a `Func<Stream>` target factory (or keeps `Stream Target` for the `Stream.Null` case and adds an optional factory)"*.

Two representations (`Stream Target` **and** `Func<Stream>? Open`) leave three questions unanswered, and every answer changes behaviour:

1. Precedence when both are set.
2. Whether the writer closes a `Segment(Stream, …)` target. If it does: `SevenZipArchiveDecoder.cs:1228` passes the **shared singleton** `Stream.Null` for *every* unselected segment — the writer would dispose the same `Stream.Null` N times (survivable, `Stream.Null.Dispose` is a no-op) but the same rule applied to any other shared/factory-external stream closes a caller-owned stream mid-folder. If it does not: nothing forces the factory form to be used at the call site, and a future caller that keeps passing an eagerly opened `FileStream` brings the O(N) peak back with no test failing.
3. What `Stream.Null`-ness *means*: "no factory" or "target == Stream.Null" (identity comparison against a singleton — brittle, and it is what the current code relies on implicitly).

Failure scenario: the executor implements the "optional factory" reading, keeps `Target` as the dispatch key, and `SubstreamRoutingWriter.cs:98` becomes `_segments[_index].Target.Write(chunk)`. The caller still eagerly opens (nothing forces the change), or worse: the caller passes factories but `Target` is `null`, `_current = seg.Open()` is only assigned on the completion path, and a partially-advancing index writes to a stale stream — one file receives another file's bytes, and the CRC check **cannot** catch it (see B3: CRC is computed over the byte stream inside the writer, never re-read from the file).

Required: one representation, one ownership rule (R1/R2 below).

### B2 — the factory must not close over the `for` loop variable **[DESIGN FLAW]**

`SevenZipArchiveDecoder.cs:1208` is a `for (int i = …)` loop; the proposal says the loop "still calls `CreateStagedPath` and `TrackUnpublishedStaged`" but says nothing about how the factory is built. The obvious rewrite is

```csharp
segments.Add(new Segment(() => new FileStream(ToFileSystemPath(fullPaths[i]), …), plan[i].Size, …));
```

In C# a `for` loop variable is **one** variable captured by reference, so all N factories open the staged path of the **last** `i`. Concrete result: N−1 staged files are never created; segment 0's bytes go into the last file, then the next open truncates it (`FileMode.Create`), so the last file ends up with only its own segment's bytes; then the publish loop (`:1300-1306`) calls `journal.Publish(stagedPath_of_k, …)` → `StagedExtractionJournal.cs:127 MoveFile(staged, final)` throws `FileNotFoundException` → outer `catch (IOException)` → `InternalError` + rollback. Fail-closed (no silent corruption) but a hard, whole-feature bug that the current suite would not catch, because **the suite has no extraction test with N>1 selected substreams in one LZMA2 folder on the stream path** (see TEST GAP T1).

Required: snapshot per-iteration locals (`string stagedPath = journal.CreateStagedPath(...)` already exists at `:1219` — use *that* local, or a fresh `string openedPath = stagedPath;`), never `fullPaths[i]`/`plan[i]`/`i` inside the lambda (R3).

### B3 — the proposal does not state that `Stream.Null` segments keep CRC validation **[DESIGN FLAW]**

§2.1 says only *"`Stream.Null` segments … must NOT invoke any factory and must NOT create files"*. The current writer validates CRC for those segments (`SubstreamRoutingWriter.cs:118-135`, `seg.HasCrc && Crc32.Finalize(_crcState) != seg.ExpectedCrc`) — for a partial extraction (`shouldExtract`) the unselected substreams are exactly the ones routed to `Stream.Null` (`:1228`), and that CRC check is the **only** structural validation of those substreams. An implementer who reads §2.1 literally ("Null segment → nothing happens") can add an early `continue`/skip around the Null case and silently drop archive-integrity validation for every unselected substream.

Note also that CRC is computed on the bytes flowing through `Write` (`:99`), never by re-reading the file. So neither truncation (B2, double open) nor "file never created" is detectable by CRC — file-level integrity rests entirely on the open/close discipline. That is why the exactly-once/no-double-truncate invariant must be a stated invariant, not an implementation detail.

### B4 — `Dispose` placement and close-error surfacing are undecided **[DESIGN FLAW]**

§2.2 says *"`openStreams` and the exception-safe disposal `finally` are replaced by disposing the routing writer (which owns the open target)"* but does not say **where** disposal happens or **what happens when closing fails**. Both choices are observable:

- If the disposal is moved to method level (e.g. `using` declared outside the folder loop) instead of folder level: folder k's file stays open while folder k+1 decodes → peak becomes O(folders), and the first `Publish` on Windows hits a file that is still open (`File.Move` fails → `InternalError`). The peak is bounded only if disposal is **per folder**, before `:1300`.
- If `Dispose` swallows close errors silently: a failed flush on the last file (data not on disk) is published as if successful — a truncation that no CRC check can see (B3).
- If `Dispose` rethrows: it masks the original exception, which is *parity* with today (`:1294-1296` rethrows `firstDisposeError` unconditionally, even when the try body threw), so not a regression — but it inherits today's pre-existing masking of `OperationCanceledException` (the method has no `catch` for it) and of `return InvalidData` paths.

Required: state the placement (per-folder, before publication) and the error policy (R5).

---

## Required changes to the design (concrete, minimal)

**R1 — one representation, one ownership rule.** Two constructors, no precedence logic:

```csharp
Segment(Stream target, long length, bool hasCrc, uint expectedCrc)      // fixed target, NOT owned: writer never closes it (legacy/test path, and Stream.Null)
Segment(Func<Stream> open, long length, bool hasCrc, uint expectedCrc)  // owned: opened exactly once, closed on completion/Dispose
```

Rule in words, verbatim in the XML doc: *the writer closes only streams it obtained from a factory; a fixed target is never disposed.* This keeps `SubstreamRoutingWriter.Tests.cs` compiling unchanged (verified: `Segment`'s ctor is used only at `SevenZipArchiveDecoder.cs:1224/1228` and in that test file — one production caller).

**R2 — single open point, single close point.** Call one private `EnsureCurrentOpen()` at the **end** of `AdvanceCompletedSegments` (`:118-135`) — the constructor already calls it at `:60`, so segment 0 and every subsequent segment (including length 0) are covered by exactly one code path. Call `CloseCurrent()` right after CRC validation and before `_index++`. Stated invariants:
- at most one target stream is open at any moment;
- a factory is invoked exactly once per segment, only when that segment becomes current;
- a length-0 segment is opened **and immediately closed** (file created exactly once), with its CRC still validated as `Crc32.Finalize(InitialState) == 0 == Crc32.Compute([])`;
- a `Stream.Null`/fixed-target segment never triggers a factory and never creates a file.

This variant (open in `Advance`, not "at first write") is one call site instead of two and keeps `Write` (`:98`) unchanged apart from reading a cached field. **[ASSUMPTION]** the resulting extra empty file for a segment that becomes current but receives no bytes (underrun archive) is acceptable: it is deleted by rollback and the extraction returns `InvalidData` either way.

**R3 — closure safety.** Only per-iteration locals inside the factories. Explicit design sentence: *no factory may reference `i`, `plan[i]` or `fullPaths[i]`.* Snapshot `size`, `hasCrc`, `expectedCrc` into the `Segment` as today.

**R4 — Null-segment CRC.** Add to §2.3: *"`Stream.Null` segments keep participating in CRC validation exactly as today; skipping them would drop structural validation of unselected substreams."* Plus the unit test in the test plan.

**R5 — disposal placement and error policy.** Keep the per-folder `try/finally`; `routing` declared before the `try` (`SubstreamRoutingWriter? routing = null;` so the `finally` tolerates a constructor that threw); `finally { routing?.Dispose(); }`; `Dispose` is idempotent and **never throws**, it records `CloseError`. Errors from close-on-completion inside `Write` must **not** be caught (they propagate exactly like a write `IOException` does today). Then, after the `finally` and **before** the publish loop at `:1300`:

```csharp
if (routing.CloseError is not null) return SevenZipArchiveDecodeResult.InternalError;
```

This removes today's masking (`:1294-1296`) at no extra cost and keeps the B5a MINOR-4 property in its only non-vacuous form ("the one owned target is closed on every path; the failure is surfaced"). Cosmetic imperfection to accept: the progress report at `:1270-1272` fires before the `CloseError` check, so one folder may be reported as done and then fail. **[ASSUMPTION]** that is acceptable; the alternative (explicit `Dispose()` inside the try before the report) is one extra line if the team prefers.

**R6 — keep the journal contract.** `CreateStagedPath` + `TrackUnpublishedStaged` stay up front for every selected entry; `folderStaged.Add(...)` and the factory-`Segment` must be added **in the same loop iteration** so the two lists cannot diverge; the invariant "`IsComplete` ⇒ every selected segment became current ⇒ every `folderStaged` path exists" must be written down.

**R7 — do not change `FileStream` construction.** Same `FileMode.Create, FileAccess.Write`, same default share (`FileShare.Read`) and default buffer. `FileShare.None` or `FileOptions.WriteThrough` would change flush/close timing, make the Windows observation channel in the test plan vacuous, and belong to a separate card.

**R8 [DOC ISSUE]** When the step lands: `docs/SDL.md:327` ("**[план]** … число одновременно открытых выходных файлов (шаг C9)") and `docs/plans/CURRENT_WORK_STATE.md:10` (`next_task`) must move to the completed side with honest wording. Permitted claim: *"the peak number of simultaneously open output files during 7z extraction is bounded to a constant per decoded folder (measured), not O(N)"*. Forbidden: anything implying resource exhaustion is eliminated. The doc must also keep the true remaining claims: the number of staged **files on disk** per folder is still O(N); `plan`, `fullPaths`, `folderStaged` and `StagedExtractionJournal._unpublishedStaged` are still O(N) in memory; `RemoveUnpublishedStaged` is a linear `List.Remove` (O(N²) over an archive with thousands of files, pre-existing, **not** fixed by C9); a malicious header can still declare up to `int.MaxValue` substreams (memory/disk pressure is C10's territory, not C9's).

---

## Cheaper alternative (and why I do not recommend it)

| Option | Peak open output files | Code size | Risk comparison |
|---|---|---|---|
| **Lazy open/close (proposal)** | 1 per folder | ~40 lines writer + ~15 lines caller | Medium-low. All the risk sits in four explicit invariants (R1–R5), each testable without a production seam. Open/close syscall count is **unchanged** vs today (one open + one close per file) — measured today: 16 files open at once, each opened and closed once. |
| LRU pool of K streams | K | larger: needs reopen-append (`FileMode.Open` + `Seek(Length)`), per-segment write-position bookkeeping, and a "which stream do I evict" policy; `Write` must be able to reopen mid-segment | **Worse.** More state, more failure modes (append semantics, position drift), and it still leaves >1 open. It buys nothing: open/close cost is identical to the lazy design (both open each file exactly once). No reason to prefer K>1 when 1 is reachable. |
| Hard cap per folder | cap | small (a reject path) | **Unacceptable and technically wrong.** A solid folder cannot be decoded without consuming *every* substream in order; to refuse one substream you must either abort the whole extraction (rejects legitimate archives — the owner's standing objection) or buffer the refused substream somewhere (unbounded memory, or a spill file needing a second split pass, i.e. the spool option). |
| Spool folder output to one temp file, then split | 2 | medium (new pass, second copy) | Simpler lifetime story, but it writes the folder twice and needs ~2× the free space for the largest folder, while the existing `InsufficientSpace` pre-flight is computed from **plan sizes only** (`SevenZipArchiveDecoder.cs:1081`). That converts a new class of legitimate near-full-disk extraction into a failure — a new documented limitation in exchange for code simplicity. Rejected. |

**Recommendation: keep the proposal's design** with R1–R8 folded into the implementation contract. It is the smallest change that gives peak = 1, and it removes a hazard along the way (no long-lived open `.tmp` windows during decode, so an external process can move/delete a completed file's `.tmp` earlier than before — **[ASSUMPTION]** not considered a regression: staged names are random and unpublished).

---

## Test plan — regressions that must exist BEFORE implementation (RED first)

### T0 — writer unit tests (no production seam; test-local `TrackingStream`) — `tests/Lzma.Core.Tests/SevenZip/Decoding/SubstreamRoutingWriter.Tests.cs`

A test-local `Stream` subclass records `Open/Write/Close` events and can throw on `Dispose`. Assertions:

1. **Exactly-once + one-at-a-time.** 3 segments with factories → event order `open0, w0…, close0, open1, w1…, close1, open2, w2…, close2`; `maxConcurrentOpen == 1`; each factory called once. *Kills B2-style double-open (truncation), which CRC cannot detect.*
2. **`Stream.Null` segment**: factory count 0, no file, and **CRC still validated** — `new Segment(Stream.Null, 3, hasCrc: true, expectedCrc: Crc32.Compute([]))` filled with 3 bytes → `CrcMismatch == true`. *Kills the B3 misreading; today's `НесовпадениеCrc_Помечается` uses a real target, so the Null variant is missing.*
3. **Leading zero-length segment with a factory**: `(factory, length: 0, hasCrc: true, Crc32.Compute([]))` → factory invoked exactly once, stream closed before any write, `IsComplete` immediately, `CrcMismatch == false`; with `expectedCrc: 0xDEADBEEF` → `CrcMismatch == true`.
4. **Trailing zero-length segments**: segment k filled exactly, k+1..n length 0 → a factory fires for each, all closed, `IsComplete`.
5. **Overflow, strict mode**: after `SubstreamRoutingOverflowException`, `SizeOverflow` stays true and `Dispose()` leaves no open tracking stream (in the current shape the abort happens only when `_index >= _segments.Length`, `:83-90`, i.e. after the last close — the test pins that).
6. **`Dispose` idempotent**: `Dispose()` twice → one `close` event, factory not re-invoked.
7. **Close-error policy** (per R5): a stream whose `Dispose` throws → `Dispose()` does not throw, `CloseError` is set, previously completed segments stay closed.
8. **Underrun**: partial write then `Dispose` → `IsComplete == false`, the current stream is closed, no segment after the current one was opened.

### T1 — wiring test: the peak open-file count is bounded, **without a test seam**

Owner rejected seams, so observe the real process. Three channels, all from the public API + OS state, measured from inside the public `IProgress<SevenZipProgress>` callback:

**Primary (portable, deterministic): count staged `*.tmp` files at mid-decode progress reports.**

*Fixture:* `SevenZipArchiveWriter.BuildLzma2SolidArchiveToStream` with **N = 16 files × 256 KiB** (one folder, 16 substreams) — a public writer API, same pattern as `SevenZipArchiveDecoderPartialExtract.Tests.cs:28-34`. Payload sizes must be ≥ the 64 KiB output chunk (`Lzma2Decoder.cs:20`) so at most one segment can complete per report.

*Observation:* in the progress callback record `(p.BytesProcessed, p.TotalBytes, Directory.GetFiles(dest, "*.tmp", SearchOption.AllDirectories).Length)`.

*Assertions:* `result == Ok`; all 16 files byte-equal; **for every report with `0 < BytesProcessed < TotalBytes`, `tmp <= 2`**.

*Why it is a true observation and not a proxy:* a staged file exists only if its factory ran, and factories are wired to run per current segment; the callback is invoked *after* `Lzma2IncrementalDecoder.ReturnWithProgress` fires and *before* the routing `Write` for that chunk (`Lzma2Decoder.cs:181-193` and `:299-307`), so at mid-decode reports the count equals the number of segments opened so far.

*Measured at HEAD (this is the RED baseline, commands in the appendix):*
- span path (`ExtractToDirectory`), N=16: 66 reports, **`tmp = 16` at every one of reports #1…#63**.
- stream path (`ExtractToDirectoryFromStream`), N=8: 36 reports, **`tmp = 8` from report #1**.

**Secondary (direct handle count, Windows-only guard):** `Process.GetCurrentProcess().HandleCount - baseline` sampled in the callback. Measured at HEAD for N=8: **+9 at every report after the first** (8 output `FileStream`s + 1). Tolerance for a bounded implementation: `<= 2`, threshold for RED: `>= 9`. Keep this as an auxiliary assertion only — `HandleCount` is process-wide and can drift; the tmp-file count is the primary channel. Mark it `OperatingSystem.IsWindows()`-guarded (`Process.HandleCount` is not supported on Unix).

**Tertiary (optional, platform-behaviour dependent): closedness.** At mid-decode, for every existing `.tmp` except the newest, try `new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)`; count successes. Measured at HEAD: **`exclusivelyOpenable = 0`** at all 36 reports (all 8 held open with `FileShare.Read`). A bounded implementation yields `>= tmp - 1`. **Verified working on Windows locally; on Linux/macOS it relies on .NET's advisory `FileShare` emulation and must be verified empirically before being relied on.**

### T2 — close-before-rollback (Windows-discriminating)

Solid 4-substream folder, flip one byte inside the packed region, extract, then assert `result == InvalidData`, `dest` does not exist, and no `*.tmp`/`*.bak` anywhere. **Measured at HEAD: `InvalidData`, `destExists=False`, `residue=[]` at positions 40 / 200 / 327 of a 655-byte archive.** Honest limitation: on Linux and macOS `unlink` of an open file succeeds, so this test only *bites* on `windows-latest` (CI matrix covers `ubuntu/windows/macos`, `.github/workflows/ci.yml:18`, so the guard is real, just not universal). Tune the corruption offset so at least one segment is complete and one is being written when the failure hits.

### T3 — C8 abort residue

Reuse the C8b fixture pattern (`Build7zSingleLzma2Folder`) with ≥2 substreams and a declared size far below the output; assert `InvalidData` + no residue. Together with T2 this covers "abort/exception while a target is open".

### T4 — behaviour-preservation regressions (must exist before the change; today absent)

1. **Zero-length `DataFile` segment** still creates an empty file exactly once and publishes it with CRC validated. Reachable from a hand-built header (`ExtractionPlan.cs:311-345` accepts `sizes[s] == 0`; only `> long.MaxValue` is rejected). **Verified not produced by real 7-Zip:** I parsed all six `TestData/Real/solid_a_empty_b_*.7z` fixtures — every one gives `EmptyFile` + two `DataFile`s (4096 / 6000), i.e. the empty member is `kEmptyStream`, not a 0-size substream. So *no existing test covers a zero-length segment in the decoder path*; if building an archive-level fixture is too costly for one micro-step, the writer-level test T0-3/T0-4 must be accepted as the pin and the gap recorded.
2. **CRC mismatch in an unselected substream** still yields `InvalidData` under `shouldExtract` (no such test exists; the partial-extract suite asserts only content/absence, `SevenZipArchiveDecoderPartialExtract.Tests.cs:44-140`).
3. **C8b test must stay green unmodified.** Its count threshold (`<= 4`, measured 2 / 7) is produced by `:1189` + `Lzma2IncrementalDecoder.ReturnWithProgress` + `:1271`, none of which C9 touches (see risk 6). If the executor is tempted to re-measure or relax it, stop and report.

### T5 — executor verification sequence (stale-DLL trap avoided)

```bash
git status --short ; git branch --show-current ; git diff --check ; git diff --name-only
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release      # check "Ошибок: 0"
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "<target>"
```
A green `--no-build` run after building only `src/Lzma.Core` can use a stale test DLL; the build-error count must be read before trusting any green run.

---

## Answers to risks 1–8 (with evidence)

**1. Rollback with a half-written segment — closed before rollback?** Yes, by language structure, provided R5 holds. Path: exception inside `decodeFolder` (`:1248`) → the per-folder `finally` (`:1274-1297`) runs `routing?.Dispose()` → method-level `finally` (`:1325-1330`) runs `journal.Rollback()`. C# runs the inner `finally` to completion before the outer one, so the single open target is closed first. Nothing between `Write` and the folder-level `finally` swallows it: `Lzma2Decoder.DecodeToStream`/`DecodeStreamToStream` have only a `finally` returning pooled buffers (`:210`, `:329-330`), `DecodeFolderStreamToStream` has no `catch` (verified: zero `catch` in `SevenZipFolderDecoder.cs`), and the only `catch` in the region is the `SubstreamRoutingOverflowException` one at `:1250`. **The silent part:** `Rollback` swallows per-item `IOException`/`UnauthorizedAccessException` (`StagedExtractionJournal.cs:266-270`), so a Windows delete of a still-open `.tmp` fails *silently* and leaves residue — hence T2, and hence the design must never rely on rollback to "notice" an unclosed stream. Measured at HEAD: mid-folder corruption → `InvalidData`, no residue.

**2. Zero-length / leading-zero-length segments — every empty file created exactly once, CRC validated?** With R2 yes. Today `AdvanceCompletedSegments` validates CRC *before* advancing (`:118-135`) and is called from the ctor (`:60`), so leading zero segments are validated with `_crcState = Crc32.InitialState`; `Crc32.Finalize(0xFFFFFFFF) == 0 == Crc32.Compute([])` (`Crc32.cs:23/47/57`), so the empty CRC comparison is exact. The change only moves *where the stream is opened/closed*; the CRC code path in `AdvanceCompletedSegments` must remain byte-for-byte. Reachability: `ExtractionPlan.cs:311-345` accepts `sizes[s] == 0`, so a hand-built/hostile header can produce a 0-size `DataFile`; no real fixture does (parsed all six `solid_a_empty_b_*`), and no test covers it → T4-1 + T0-3/4.

**3. Factory double invocation?** Impossible by construction if R2 is followed: `_index` is strictly increasing (`:127`, `AdvanceCompletedSegments`) and `_remaining` strictly decreasing; there is no retry of a folder anywhere in the extraction loop (the overflow path *returns*, `:1254`), so a segment cannot become current twice. The only realistic double-invoke bug is having **two** open sites (`Write` + ctor), which R2's single call site removes. Invoked for a `Stream.Null` segment: impossible if `Stream.Null` is expressed only through the *fixed-target* constructor (R1 — no factory exists there). **Why this matters more than it looks:** a double open with `FileMode.Create` truncates a partially written file, and `CrcMismatch` would *not* catch it, because CRC is computed over the bytes passed through `Write` (`:99`), not by re-reading the file. Hence T0-1 is mandatory, not nice-to-have.

**4. Exception safety of close — still close the rest, still surface the first error, masking?** With one owned target the "close the rest" clause is vacuous (the B5a MINOR-4 property degenerates to "the one target is always closed"), which is a simplification, not a loss. Close-on-completion errors (a flush failure) now surface from inside `Write` during decode; this is the same class as today's write `IOException` and reaches the outer `catch (IOException)` → `InternalError` + rollback — **provided the executor does not wrap the close in a swallowing `try`**. Masking: today `:1294-1296` rethrows `firstDisposeError` unconditionally, so a dispose error already masks a pending decode exception or an `InvalidData` return; doing the same in `Dispose` is *parity*, and R5's never-throw + `CloseError` removes the masking class entirely (including the pre-existing masking of `OperationCanceledException`, which the method does not catch).

**5. Publication ordering — no target open at `journal.Publish`, including on success with many segments?** Yes: the publish loop is **outside** the per-folder `try/finally` (`:1300-1306` vs `:1274-1297`), so on every path (success and all five `return`s at `:1254/1260/1262/1264/1268`) the `finally` has already completed. With lazy close the last segment is additionally closed at completion. **New requirement:** disposal must stay at folder scope; hoisting it to method scope would make peak O(folders) and would make the first `Publish` on Windows fail on an open file.

**6. Interaction with C7/C8 and the C8b report count.** No change expected, and none observed in the mechanism: reports come from (a) `:1189` initial, (b) `Lzma2IncrementalDecoder.ReturnWithProgress` per `Decode` call, deduplicated (`:365-373`), (c) `:1271` per-folder final. File opening happens between `decoder.Decode(...)` (which emits the report) and `output.Write` (`Lzma2Decoder.cs:181-193`, `:299-307`), so the report sequence is untouched by where files are opened. C8b's fixture (declared 4096 per MINOR-1 of my C8 review, one overflowing chunk) still yields 1 initial + 1 internal = 2, threshold 4 unchanged. Measured report counts on my fixtures: 66 (span, 16×256 KiB), 36 (stream, 8×256 KiB) — purely a function of output chunking (`_defaultOutputChunkSize = 64 * 1024`). C7/SEC-012's per-element output stop lives in `DecodeToArray(maxOutputBytes)` and never touches the file-opening path → no interaction. Also verified: the C8 abort fires only when `_index >= _segments.Length` (`:83-90`), i.e. after the last segment has already been closed, so the abort path holds no open target (nice property — but `Dispose` is still required for the `IOException`/cancel paths).

**7. Partial-folder failure semantics — does anything depend on all staged files existing up front?** No. `StagedExtractionJournal.Rollback` pass b guards with `if (FileExists(...))` (`:266-270`), so tracked-but-never-created paths are a harmless no-op. `Publish` on a missing staged file fails closed: `RegisterTarget` (`:127`) adds the entry, then `MoveFile(staged, final)` throws `FileNotFoundException` → outer `catch (IOException)` → `InternalError` → rollback restores any `.bak`. No test asserts "all staged files exist up front" (no test reads the `.tmp` set at all except the residue checks). The only behaviour that changes is the *number* of `.tmp` files mid-decode — which is exactly the observable T1 uses. Remaining O(N) items that C9 does **not** touch: `plan[]`, `fullPaths[]`, `folderStaged`, `_unpublishedStaged`, and the per-folder set of staged files on disk.

**8. Is there a cheaper design?** No — see the comparison table above. Lazy open/close is the minimum: one constructor, one field, one open site, one close site, one `IDisposable`, and it does not change the number of open/close syscalls (each file is still opened once and closed once; today 16 opens are simply all live at once). An LRU pool is strictly more code and more state for no gain; a hard cap must reject legitimate archives or buffer the refused substream (unbounded memory); the spool-and-split design doubles the folder's disk footprint against a pre-flight that models only plan sizes. I do **not** recommend a cap.

---

## WHAT I DID NOT VERIFY

- **No implementation was attempted.** The GREEN side of T1 (`tmp <= 2`, `ΔHandles <= 2`, `exclusivelyOpenable >= tmp-1`) is a prediction of the design, not a measurement; only the RED baseline was measured.
- **Linux/macOS behaviour of the closedness channel** (T1 tertiary) and of the residue channel (T2). Both were exercised only on Windows. `Process.HandleCount` is not available on Unix; `FileShare` enforcement on Unix is advisory and must be measured before any assertion relies on it.
- **A genuinely valid zero-length `DataFile` fixture** was not constructed. Reachability is established by reading `ExtractionPlan.cs:311-345` plus the absence of any zero-size substream in the six real `solid_a_empty_b_*` fixtures; no test proves today's behaviour for it.
- **The `NonClosingStream`-free ownership choice for the legacy constructor** was not compiled; I only verified that the `Segment` constructor's call sites are exactly `SevenZipArchiveDecoder.cs:1224/1228` plus `SubstreamRoutingWriter.Tests.cs`, so an overload-based split compiles the existing tests unchanged.
- **Non-LZMA2 folders** (BCJ2/PPMd/AES chains) go through `DecodeNonLzma2FolderFromStream`, which writes the whole folder output in a single `output.Write(decoded)` call. Lazy opening is still correct there, but the T1 tmp-count observable is weaker on that path (reports happen during the in-memory decode, before any routing write), so the wiring test must use the LZMA2 fast path. I did not measure the non-LZMA2 path.
- **Full-suite regression** was not run in the scratch copy (only the four probe tests, all green, and a Release build of `Lzma.Core.Tests` with `Ошибок: 0`). I did not reproduce the stated baseline (Core 1903/5/1908).
- **`HasInsufficientSpace` / space pre-flight interaction** (relevant to the rejected spool alternative) was read, not measured.
- **UI layer**: I did not check `Lzma.Ui` for any code that watches the destination directory during extraction (grep for `.tmp` found only unrelated staged-volume helpers in `Lzma.Ui/Services/`), so `[ASSUMPTION]`-level only.

---

## Appendix — exact commands and measured output

Scratch copy (repository untouched):

```bash
mkdir -p "$TEMP/c9design"    # %TEMP% = C:\Users\Артемий\AppData\Local\Temp
cd W:/Projects/Windows/LzmaSharp
tar -cf - --exclude='bin' --exclude='obj' --exclude='artifacts' --exclude='vendor' \
    --exclude='BenchmarkDotNet.Artifacts' --exclude='benchmark' --exclude='bench' \
    --exclude='diag' --exclude='.git' --exclude='.agent' \
    src tests LzmaSharp.sln Directory.Build.props global.json | tar -xf - -C "$TEMP/c9design"
cd "$TEMP/c9design"
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
#   "Предупреждений: 63"  "Ошибок: 0"   (16 s)
```

Probe 1 — stream path, solid LZMA2 folder, N=8 × 256 KiB, `ExtractToDirectoryFromStream`, destination `*.tmp` count + `Process.HandleCount` delta in the progress callback:

```
dotnet build ... -c Release        -> Ошибок: 0 (1 warning, the probe)
dotnet test ... --no-build --filter "FullyQualifiedName~ZZ_C9Probe"
#   Пройден! : не пройдено 0, пройдено 1, пропущено 0, всего 1
baselineHandles=286 archiveBytes=1224 reports=36
  #0: done=0       tmp=0 dHandles=1
  #1: done=65503   tmp=8 dHandles=9      <-- все 8 файлов уже созданы и открыты
  #2..#32:         tmp=8 dHandles=9
  #33..#35: done=2097152 tmp=8
```

Probe 2 — same fixture, closedness probe (`FileShare.None`, `ReadWrite`) per existing `.tmp`:

```
  #0: done=0/2097152 tmp=0 exclusivelyOpenable=0
  #1: done=65503/2097152 tmp=8 exclusivelyOpenable=0
  ...
  #35: done=2097152/2097152 tmp=8 exclusivelyOpenable=0
```

Probe 4 — span path (`ExtractToDirectory`), N=16 × 256 KiB:

```
span path: N=16 total=4194304 reports=66
  #0: done=0/4194304 tmp=0
  #1: done=65536/4194304 tmp=16      <-- RED: N файлов созданы до первого чанка
  #2..#63: tmp=16
  #64..#65: done=4194304 tmp=16
```

Probe 5 — close-before-rollback baseline (solid 4-substream folder, one corrupted byte in the packed region):

```
archive=655
  pos=40  result=InvalidData destExists=False residue=[]
  pos=200 result=InvalidData destExists=False residue=[]
  pos=327 result=InvalidData destExists=False residue=[]
```

Probe 3 — plan of the real solid fixtures (risk 2 evidence):

```
solid_a_empty_b_lzma2_d1m_mhc_off.7z: header=Ok  plan=Ok folders=1
  kind=EmptyFile folder=-1 size=0    hasCrc=False name=empty.bin
  kind=DataFile  folder=0  size=4096 hasCrc=True  name=a.bin
  kind=DataFile  folder=0  size=6000 hasCrc=True  name=b.bin
# same shape for bzip2 / deflate / deflate64 / lzma / ppmd variants; *_mhc.7z (encoded header) = NotSupported
```

Probe sources and outputs live only in the scratch copy (`%TEMP%\c9design\tests\Lzma.Core.Tests\SevenZip\ZZ_C9Probe*.Tests.cs`, `%TEMP%\c9probe*.txt`); nothing was written into `W:\Projects\Windows\LzmaSharp`.

---

## Suggested execution prompt (for the team lead's implementation contract, not a handoff I am issuing)

Micro-step 1 (RED): add T0-1…T0-8 to `SubstreamRoutingWriter.Tests.cs` (they cannot compile before the factory ctor exists — split into "tests that compile today" (T0-2, T0-4 via fixed targets) and "tests that need the new ctor"), plus T1 with N=16 and threshold `tmp <= 2`, plus T2 and T3. Confirm T1/T2 are RED at HEAD with the measured numbers above.
Micro-step 2: `SubstreamRoutingWriter.cs` — R1 (two ctors, ownership doc), R2 (`EnsureCurrentOpen`/`CloseCurrent` inside `AdvanceCompletedSegments`, `Dispose` + `CloseError`), R4 (keep Null-segment CRC). Allowlist: that file + its test file.
Micro-step 3: `SevenZipArchiveDecoder.cs` — R3 (per-iteration local, no closure over `i`), R5 (per-folder `finally` + `CloseError` check before `:1300`), R6 (`folderStaged` and the segment in the same iteration), remove `openStreams` and the old disposal loop. Allowlist: that file + `SevenZipArchiveDecoderExtractFromStream.Tests.cs`.
Micro-step 4 (docs): R8 in `docs/SDL.md` and `docs/plans/CURRENT_WORK_STATE.md` (+ README if it states the limitation), honest wording only.
No commit without an explicit owner command (AGENTS.md §7).