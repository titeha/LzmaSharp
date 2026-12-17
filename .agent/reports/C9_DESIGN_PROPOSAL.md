# C9 — design proposal: bound the number of simultaneously open output files (lazy open/close per segment)

> Status: **design for cross-family review BEFORE implementation** (the phase plan marks C9 as
> `design STRONG_ONLY`). Reviewer: `deepseek/deepseek-flash` on agent `oracle` (has bash; may build,
> run tests and experiment in a scratch copy outside the repository).
> Repository: `W:\Projects\Windows\LzmaSharp`, branch `fix/sec004-codec-limits`, HEAD `4dbfcaf`.
> Baseline: Core 1903/5/1908, UI 239/0/0, rebuild 0 errors / 67 warnings; CI 47535405936 success.

## 1. The defect (audited at HEAD 4dbfcaf)

`SevenZipArchiveDecoder.ExtractHeaderToDirectory` opens **every selected substream of a folder before
decoding it**:

```text
:1201   var openStreams = new List<FileStream>();
:1208   for (int i = 0; i < plan.Length; i++)          // все подпотоки folder'а
:1216     if (!filterActive || selected[i])
:1219       string stagedPath = journal.CreateStagedPath(fullPaths[i]);
:1220       journal.TrackUnpublishedStaged(stagedPath);
:1221       var fs = new FileStream(..., FileMode.Create, FileAccess.Write);
:1222       openStreams.Add(fs);
:1224       segments.Add(new Segment(fs, plan[i].Size, ...));
:1228     else segments.Add(new Segment(Stream.Null, ...));
:1237   var routing = new SubstreamRoutingWriter([.. segments], abortOnOverflow: true);
:1248   decodeFolder(folder, routing, folderProgress, token);
:1274   finally { foreach (FileStream fs in openStreams) fs.Dispose(); }   // exception-safe
:1300   foreach ((staged, final) in folderStaged) journal.Publish(...);
```

So the peak number of simultaneously open output `FileStream`s is **O(N)**, where N is the number of
selected files in one folder. A solid 7z folder can legitimately contain thousands of files, and a
hostile archive can declare many more. Consequences: exhaustion of file handles / OS limits, and on
Windows each open `.tmp` also blocks rollback deletion until disposed.

Confirmed by the branch review (answer Q8): "пик O(N) открытых FileStream на folder сохраняется…
Не исправлено."

Note the routing writer already advances segments **sequentially**
(`SubstreamRoutingWriter.AdvanceCompletedSegments`, `:96-110`), so at any moment only one segment is
being written. That is what makes a lazy design possible.

## 2. Proposed design: lazy open + close-on-completion inside the routing writer

**Idea.** A segment carries a *factory* instead of an already-open stream. The writer opens the target
when the segment becomes current, and closes it as soon as the segment is complete. Peak open output
files becomes **O(1)** (one per folder being decoded).

### 2.1 Shape changes

- `SubstreamRoutingWriter.Segment` gains a `Func<Stream>` target factory (or keeps `Stream Target` for
  the `Stream.Null` case and adds an optional factory). Existing constructor overload kept so current
  tests and any other caller compile unchanged.
- The writer becomes `IDisposable`: it closes the currently open target on `Dispose`, and closes each
  target when its segment completes.
- Zero-length segments must still **create an empty file**: when a zero-length segment becomes current,
  the factory is invoked and the stream immediately closed (the existing CRC-of-empty validation in
  `AdvanceCompletedSegments` is preserved).
- `Stream.Null` segments (unselected entries) must NOT invoke any factory and must NOT create files.

### 2.2 Caller changes

- The pre-open loop no longer creates `FileStream`s. It still calls `journal.CreateStagedPath` and
  `journal.TrackUnpublishedStaged` for every selected entry **before** decoding, so rollback can delete
  any staged file that ends up created.
- `openStreams` and the exception-safe disposal `finally` are replaced by disposing the routing writer
  (which owns the open target). The exception-safety property from review B5a MINOR-4 must be preserved:
  a failure to close one target must not prevent closing others / must not prevent rollback.
- `folderStaged` and the publication loop stay as they are: publication happens after the writer is
  disposed, so every staged file is closed before `journal.Publish` (Windows cannot move an open file).

### 2.3 Invariants that must not break

1. Transactional semantics: on any failure before `journal.Commit()`, `journal.Rollback()` restores
   previous bytes and deletes staged files. No staged file may remain open at rollback time.
2. Publication only after all targets are closed.
3. Result codes unchanged (`Ok` / `InvalidData` / `NotSupported` / `InsufficientSpace` / `PathTooLong`).
4. C8 early abort still works: `SubstreamRoutingOverflowException` propagates and the open target is
   closed during unwinding.
5. CRC and completeness checks (`IsComplete`, `SizeOverflow`, `CrcMismatch`) unchanged.
6. Empty files still produced and published.
7. Unselected entries still routed to `Stream.Null` and never create files.

## 3. Risks the reviewer must attack

1. **Rollback with a half-written segment.** If decoding fails mid-segment, is the open target closed
   before `Rollback` tries to delete it? On Windows an open file cannot be deleted. Trace the exact
   unwinding order with the new `IDisposable` writer and the existing `try/finally`.
2. **Zero-length and leading-zero-length segments.** The current constructor closes leading
   zero-length segments immediately. With factories, does every empty file still get created exactly
   once, and is its CRC still validated?
3. **Factory invocation count.** Can a factory be invoked twice for one segment (e.g. after an abort and
   a retry), creating/truncating a file twice? Can it be invoked for a `Stream.Null` segment?
4. **Exception safety of close.** If `Dispose` of a target throws, does the writer still close the rest
   and still surface the first error (the B5a MINOR-4 property)? Does a close failure mask the original
   decoding failure?
5. **Publication ordering.** Is it guaranteed that no target is open when `journal.Publish` runs, including
   on the success path with many segments?
6. **Interaction with C7/C8.** Does lazy opening change when the overflow abort fires, or the number of
   progress reports that the C8b regression test asserts (measured 2 with wiring, 7 without, threshold 4)?
   If the report count changes, the C8b test may need a re-measured threshold — flag it.
7. **Partial-folder failure semantics.** Today all staged files of a folder are created up front, so a
   failure leaves N staged files for rollback. With lazy creation fewer files exist. Does any test or
   journal invariant depend on all of them existing?
8. **Is there a cheaper design?** e.g. a hard cap on files per folder with a distinguishable refusal, or
   an LRU pool of open streams. Compare against lazy open/close on risk and code size. The owner's
   standing preference is the smallest correct change; a cap that rejects legitimate archives is
   probably unacceptable, but say so explicitly if you disagree.

## 4. What the reviewer must deliver

```text
VERDICT ON DESIGN: SOUND | SOUND_WITH_CHANGES | UNSOUND
BLOCKING design flaws: list with file:line and a concrete failure scenario
Required changes to the design: concrete, minimal
Cheaper alternative (if any): with a risk comparison
Test plan: which regressions must exist before implementation (RED first), including a test that
  proves the peak open-file count is bounded (how to observe it without a test seam — the owner
  rejected seams; consider counting via a factory that records invocations, or via journal state)
Answers to risks 1–8: each with evidence
WHAT I DID NOT VERIFY
```

Read-only with respect to the repository. Scratch copies outside it are allowed for experiments.
Do not implement the design; this is a design review.

## 5. After the design review

The team lead folds the verdict into an implementation contract (allowlist likely
`SubstreamRoutingWriter.cs` + `SevenZipArchiveDecoder.cs` + their test files), the executor implements
it in micro-steps, and a second cross-family review covers the implementation. No implementation starts
before the design verdict is in.
