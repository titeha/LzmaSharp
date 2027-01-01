# AUDIT15-R6b — Remaining command-boundary defects (extract/create commands)

**Report:** `.agent/reports/AUDIT15_R6B_REPORT.md`
**Branch:** `fix/audit15-sec015-remaining-commands` (from `main`, `bd4918f`)
**File limit:** 1 production file (`src/Lzma.Ui/ViewModels/MainViewModel.cs`); 1 new test file.

---

## 1. STATUS: DONE

## 2. TASK
Close the remaining part of SEC-015: for commands **other than Open** (Extract All, Extract
Selected, Extract single archive-file, Create from files/streaming), an unexpected exception thrown
by a picker/dialog that happens **before** `RunOperationAsync` (a wrapper entry) must not escape the
command boundary. R6 already fixed only the open commands.

## 3. SCOPE & CHANGED FILES

Production (1 file):
- `src/Lzma.Ui/ViewModels/MainViewModel.cs`
  - `ExtractAllAsync(...)` → `WithinCommandBoundaryAsync(ExtractAllCoreAsync(...))` + new `ExtractAllCoreAsync`.
  - `ExtractSelectedAsync(...)` → `WithinCommandBoundaryAsync(ExtractSelectedCoreAsync(...))` + core.
  - `ExtractArchiveFileAsync(...)` → `WithinCommandBoundaryAsync(ExtractArchiveFileCoreAsync(...))` + core.
  - `CreateFromSourceAsync` / `CreateStreamingFromSourceAsync` → wrapped as
    `WithinCommandBoundaryAsync(() => CreateFromSourceCoreAsync(pickSources, ...))` and the streaming
    equivalent; core methods carry the real body (the picker is invoked once inside the lambda, so no
    double wrapping).
  - One comment typo fixed (`Обираем` → `Оборачиваем`).

Test (1 new file):
- `tests/Lzma.Ui.Tests/MainViewModelCommandBoundaryTests.cs` — **11 tests**, all green.

Design note: the create commands were wrapped at the **command-call level** (inside the thin wrappers
that build the picker lambdas), not at the public-API level. This is the smallest correct change and
matches the packet's requirement that the pre-wrapper picker failure be caught. The picker is called
exactly once, so a single `WithinCommandBoundaryAsync` covers both the picker call and the core work.

## 4. VERIFICATION

### RED (team-lead method: revert production fix)
Reverted `MainViewModel.cs` to HEAD (`git checkout HEAD -- …`, wrappers gone). Rebuilt the test
project and ran the new suite:

```
Не пройден!: не пройдено 5, пройдено 6, пропущено 0, всего 11
```
Failing (exception escaped the boundary):
- `ExtractAll_PickerException_StopsAtBoundary(OutOfMemoryException)` — escape at `ExtractAllAsync()` line 1384
- `ExtractAll_PickerException_StopsAtBoundary(InvalidDataException)` — escape at `ExtractAllAsync()` line 1384
- `ExtractSelected_PickerException_StopsAtBoundary(OutOfMemoryException)` — escape at `ExtractSelectedAsync()` line 1449
- `ExtractArchiveFile_PickPathException_StopsAtBoundary(<any>)` — escape at `ExtractArchiveFileAsync()`
- `Create_PickerException_StopsAtBoundary(OutOfMemoryException)` — escape at `CreateFromSourceAsync(...)` → `CreateFromFilesAsync()` line 1737

Passing (cancellation / regression, correct on un-fixed code): the 4 cancellation tests + both
regression tests. This proves the defect is real for these commands and isolated to the missing
wrappers.

### GREEN (with fix applied)
```
Пройден! : не пройдено 0, пройдено 11, пропущено 0, всего 11
```

### Regression / build
- Full solution: `dotnet build LzmaSharp.sln -c Release --no-incremental` → **0 errors, 67 warnings**
  (= baseline; **0 new warnings** — my test file is clean).
- All UI tests: `dotnet test …/Lzma.Ui.Tests.csproj` → **288 passed, 0 failed** (277 existing + 11 new).

## 5. TEST COVERAGE (this file)
- Throwing destination-folder picker → `ExtractAllAsync` (2 types), `ExtractSelectedAsync`.
- Throwing archive-path picker (`PickArchivePathAsync`) → `ExtractArchiveFileAsync`.
- Throwing source-files picker → Create command.
- Cancellation (null picker) for each of the four command groups — asserted *not* an unexpected failure.
- Regression: normal Extract All (real file written) and normal Create (real `.7z` produced).
- Assertions per every failure path: `IsOperating == false`, `IsBusy == false` (no hung VM), status
  contains the exception type name **and** «непредвиденная ошибка» (same message as inside wrappers).

## 6. SELF REVIEW
- Exactly 1 production file and 1 new test file touched — within the allowlist.
- No existing tests modified; all 277 pre-existing tests still pass.
- Minimal, surgical changes: each public method split into thin wrapper + core, mirroring the R6
  pattern already present for Open/ExtractSelected/ExtractArchiveFile.
- No new warnings; no speculative features, abstractions, or API changes.
- The create-command wrapping is at the wrapper (call) level by necessity — the packet's rule forbids
  public-API changes; the pre-wrapper picker lives inside those thin wrappers.

## 7. NEXT ACTION
Commit on the branch and push to open a pull request for team-lead review (per packet §3). Do **not**
re-word the existing SEC-015 plan or its `SEC-015` label without a separate approved decision — this
change only closes the *remaining* defect class; the plan text itself was not part of this task's scope.

## 8. OUTPUT FORMAT (per packet §8)
```
1. STATUS: DONE
2. TASK: AUDIT15-R6b — catch pre-wrapper picker/dialog exceptions for extract/create commands.
3. CHANGED FILES: src/Lzma.Ui/ViewModels/MainViewModel.cs; tests/Lzma.Ui.Tests/MainViewModelCommandBoundaryTests.cs (new)
4. VERIFICATION: RED 5 fail / 6 pass on reverted code; GREEN 11/11 with fix; solution 0 err, 67 warn (baseline); UI tests 288/288 pass.
5. SELF REVIEW: within allowlist, no existing tests changed, no new warnings.
6. NEXT ACTION: commit + push for PR review.
```
