# C9b — autonomous contract: switch the 7z extraction caller to lazy factories and MEASURE the bounded peak

> Card C9, step 2 of 2. Step C9a (`fe034ad`) gave `SubstreamRoutingWriter` owned factory targets;
> the caller still opens every selected substream up front, so the peak is still O(N). This step
> switches the caller and **measures** that the peak became constant.
>
> Design verdict: SOUND_WITH_CHANGES (`.agent/reports/C9_DESIGN_REVIEW_deepseek-flash.md`).
> Rules **R3, R5, R6, R7** and test plan **T1, T2** are folded in below. Read that review's B1–B4
> before implementing — B2 (closure over the `for` variable) is the trap that the current suite
> cannot catch, which is why this contract requires a multi-substream test.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests
> in **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat
> in **Russian**; production comments in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing
> tests, on an unexpected failure revert and return `BLOCKED`, report incrementally with status first
> to `.agent/reports/C9B_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>` and verify `git status --short` shows ` M`, not `MM`. Always build the
> TEST project before `dotnet test --no-build` and check the build error count before trusting green.
> **Watch the warning count**: baseline is 67; a new warning is a defect signal (C9a's CS0108 was
> caught exactly this way).

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     fe034ad
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1914 passed / 5 skipped / 1919
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (one production file, two test files)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractFromStream.Tests.cs
tests/Lzma.Core.Tests/SevenZip/SevenZipArchiveDecoderPartialExtract.Tests.cs
```

Do not touch `SubstreamRoutingWriter.cs` (C9a is accepted), `StagedExtractionJournal.cs`, any workflow
file, or any other file. No public API change.

## 3. The change (rules verbatim from the design review)

### R3 — closure safety (the B2 trap)

The loop at `:1208` is `for (int i = …)`. In C# the `for` variable is **one** variable captured by
reference, so `() => new FileStream(ToFileSystemPath(fullPaths[i]), …)` would make **all N factories
open the last iteration's path**: N−1 staged files never created, segment 0's bytes go into the last
file, the next open truncates it, and publication throws `FileNotFoundException` → `InternalError`.

**Rule: no factory may reference `i`, `plan[i]` or `fullPaths[i]`.** Snapshot per-iteration locals.
`string stagedPath = journal.CreateStagedPath(fullPaths[i]);` already exists at `:1219` — snapshot the
file-system path from it into a fresh local and capture **that**:

```csharp
string stagedPath = journal.CreateStagedPath(fullPaths[i]);
journal.TrackUnpublishedStaged(stagedPath);
string openedPath = StagedExtractionJournal.ToFileSystemPath(stagedPath);
long size = plan[i].Size;
bool hasCrc = plan[i].HasCrc;
uint expectedCrc = plan[i].ExpectedCrc;
folderStaged.Add((stagedPath, fullPaths[i]));
segments.Add(new SubstreamRoutingWriter.Segment(
    () => new FileStream(openedPath, FileMode.Create, FileAccess.Write), size, hasCrc, expectedCrc));
```

### R6 — keep the journal contract

`CreateStagedPath` + `TrackUnpublishedStaged` stay **up front** for every selected entry (so rollback
can delete any staged file that ends up created). `folderStaged.Add(...)` and the factory `Segment`
must be added **in the same loop iteration** so the two lists cannot diverge. Invariant to write into
a comment: «`IsComplete` ⇒ каждый выбранный сегмент стал текущим ⇒ каждый путь из `folderStaged`
существует на диске».

### R5 — disposal placement and close-error policy

- Remove `var openStreams = new List<FileStream>();` and the whole exception-safe disposal `finally`
  that iterates it (`:1274-1296`).
- Declare `SubstreamRoutingWriter? routing = null;` **before** the `try` (so the `finally` tolerates a
  constructor that threw), assign it inside the `try` where it is created today (`:1237`).
- `finally { routing?.Dispose(); }` — **per folder**, before publication. `Dispose` is idempotent and
  never throws (C9a), it records `CloseError`.
- **After** the `finally` and **before** the publish loop (`:1300`):

```csharp
if (routing.CloseError is not null)
  return SevenZipArchiveDecodeResult.InternalError;
```

This removes today's masking of the original failure by a dispose error. Accepted cosmetic
imperfection (state it in the report): the progress report at `:1270-1272` fires before the
`CloseError` check, so one folder may be reported as done and then fail.

### R7 — do not change `FileStream` construction

Same `FileMode.Create, FileAccess.Write`, same default share (`FileShare.Read`) and default buffer.
`FileShare.None` or `FileOptions.WriteThrough` would change flush/close timing and make the
observation channel below vacuous.

### Unchanged

`Stream.Null` segments for unselected entries stay exactly as they are (fixed target, no factory, no
file, CRC still validated). The C8 strict-mode abort (`abortOnOverflow: true`) stays.

## 4. Tests — T1 and T2 from the design review

### T1 — the peak open-file count is bounded, **without a test seam**

**Channel (measured by the reviewer at HEAD, this is the RED baseline):** count staged `*.tmp` files
in the destination from inside the public `IProgress<SevenZipProgress>` callback:

```csharp
Directory.GetFiles(dest, "*.tmp", SearchOption.AllDirectories).Length
```

Record `(p.BytesProcessed, p.TotalBytes, tmpCount)` per report.

**Fixture:** `SevenZipArchiveWriter.BuildLzma2SolidArchiveToStream` with **N = 16 files × 256 KiB**
(one folder, 16 substreams). Payload sizes must be ≥ the 64 KiB output chunk so at most one segment
completes per report. A local builder may be adapted from
`SevenZipArchiveDecoderPartialExtract.Tests.cs:25-31` (`BuildSolid`) — do not modify that file's
existing tests.

**Measured RED at HEAD (reviewer):**
- span path (`ExtractToDirectory`), N=16: 66 reports, **`tmp = 16` at every report #1…#63**;
- stream path (`ExtractToDirectoryFromStream`), N=8: 36 reports, **`tmp = 8` from report #1**.

**Assertions AFTER the fix:**
- result `Ok`; all 16 files byte-equal to the originals;
- for **every** report with `0 < BytesProcessed < TotalBytes`, `tmpCount <= 2`.

Run the test on **both** paths (span and stream). Take RED **before** the production change and record
the actual maximum `tmpCount` for each path.

**Auxiliary (Windows-only, optional):** `Process.GetCurrentProcess().HandleCount - baseline` sampled
in the callback; measured **+9** at N=8 before the fix, tolerance `<= 2` after. Guard with
`OperatingSystem.IsWindows()` (`Process.HandleCount` is unsupported on Unix). Keep it auxiliary —
`HandleCount` is process-wide and can drift; the tmp count is primary.

### T1b — multi-substream coverage that does not exist today (B2)

The suite has **no** extraction test with N>1 selected substreams in one LZMA2 folder on the stream
path. Add one: solid archive with ≥3 files, extract via `ExtractToDirectoryFromStream`, assert `Ok`
and **every** file byte-equal. This is the test that would catch the closure-over-`i` bug (B2): with
that bug, N−1 files are missing/truncated and publication fails.

Also add a **partial-extract** case with N>1 selected and ≥1 unselected substream in the same folder
(`shouldExtract` predicate), asserting the selected files are byte-equal and the unselected ones do
not exist. This pins R4 (Null segments keep CRC validation) end-to-end.

### T2 — close-before-rollback (Windows-discriminating)

Solid 4-substream folder, flip one byte inside the packed region, extract, then assert:
result `InvalidData`, destination does not exist, and no `*.tmp` / `*.bak` residue anywhere.
Reviewer measured at HEAD: `InvalidData`, `destExists=False`, `residue=[]` at corruption offsets
40 / 200 / 327 of a 655-byte archive. Tune the offset so at least one segment is complete and one is
being written when the failure hits.

**Honest limitation to state in the report and in a test comment:** on Linux/macOS `unlink` of an open
file succeeds, so this test only *bites* on `windows-latest`. The CI matrix covers all three OSes, so
the guard is real but not universal. Do not claim it proves close-before-rollback on every platform.

### Prohibitions

No hundreds of MiB (16 × 256 KiB = 4 MiB total is enough). No UNC paths, no wall-clock assertions.
Do not modify existing tests or their comments. Do not add a production seam. Do not weaken assertions.

New tests: 4–6. Expected full run: **1918 / 5 / 1923** … **1920 / 5 / 1925**; state the actual number.

## 5. Order of work

1. Read the design review B1–B4 and R3/R5/R6/R7. Read `ExtractHeaderToDirectory` `:1195-1310` and
   `StagedExtractionJournal` (`TrackUnpublishedStaged`, `Publish`, `RemoveUnpublishedStaged`,
   `Rollback`). **Re-read the language rule before writing tests.**
2. Baseline: build the TEST project, run the extraction filters, record.
3. Write T1 (both paths), T1b, T2. Take **RED before** the production change: record the actual
   maximum `tmpCount` per path (expected 16 and 8). If RED does not reproduce, `BLOCKED` with facts.
4. Apply §3. Re-run: new tests green, **all existing tests green without edits**.
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~SevenZipExtract|FullyQualifiedName~SubstreamRoutingWriter|FullyQualifiedName~C8_|FullyQualifiedName~C8B_|FullyQualifiedName~PartialExtract|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
   — the C8b progress-count assertion must stay green; if the lazy opening shifts it, STOP and report.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings (not more).
7. `git status --short` (` M`), `git diff --numstat` → exactly three allowlist files.
8. Report `.agent/reports/C9B_EXECUTOR_REPORT.md` **in English**, status first, with the measured
   before/after `tmpCount` numbers for both paths and the T2 platform limitation. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- No factory references `i` / `plan[i]` / `fullPaths[i]`; only per-iteration snapshots.
- `folderStaged` and the factory segment are added in the same iteration; journal tracking stays up front.
- Disposal is per-folder in `finally` before publication; `CloseError` → `InternalError` before publish.
- `FileStream` construction unchanged (R7); `Stream.Null` path unchanged; C8 abort unchanged.
- T1 measured: `tmpCount <= 2` at every mid-decode report on both paths, with the before numbers recorded.
- T1b multi-substream and partial-extract coverage added; T2 residue-free rollback.
- Existing tests green without edits; C8b assertion unchanged; warning count still 67.
- Full run number stated; UI 239/0/0; no public API change; `CheckForOverflowUnderflow` not enabled.

## 7. After this step (team lead, not the executor)

R8 doc updates: `docs/SDL.md` and `docs/plans/CURRENT_WORK_STATE.md` move C9 to the completed side.
Permitted claim: «пик одновременно открытых выходных файлов при извлечении 7z ограничен константой
на декодируемый folder (измерено), не O(N)». Forbidden: anything implying resource exhaustion is
eliminated. The honest remainders must stay: staged **files on disk** per folder are still O(N);
`plan`, `fullPaths`, `folderStaged`, `_unpublishedStaged` are still O(N) in memory;
`RemoveUnpublishedStaged` is a linear `List.Remove` (O(N²) over thousands of files, pre-existing,
**not** fixed by C9); a malicious header can still declare up to `int.MaxValue` substreams (C10).

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
resource exhaustion is eliminated, and do not claim T2 proves close-before-rollback on Linux/macOS.
