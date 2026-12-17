# SEC-012d Executor Report — STATUS: DONE

- **Report file language:** English (per owner language rule 2026-11-25).
- **New/edited test names and comments:** English.
- **Production code:** NOT modified (`git diff -- src/` is empty).
- **Allowlisted file changed (exactly one):** `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs`.
- **Commit / push:** neither performed.

## 1. What was done

All three findings from the cross-family review (`SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`,
MINOR-1/2/3) were covered by edits to the single allowlisted test file. Production branches
`SevenZipFolderDecoder.cs:1055`, `:1070-1081`, `:1697-1726` were read only, never touched.

### MINOR-1 — discriminating zero-declared guard (`SEC012A_DeclaredZero_Lzma2HasRealData_ReturnsInvalidData`)
- Deleted the non-zero fill loop (`plain[i] = (byte)(i + 1)`); payload is now `new byte[512]` (all
  zeros).
- Rewrote the test comment (English): with an all-zero packed tail the zero-tail allowance
  (`SevenZipFolderDecoder.cs:1070-1081`) accepts the folder, so only the `NeedMoreOutput` branch
  (`:1055`) rejects it — the assertion is now load-bearing.
- Test green.

### MINOR-2 — BCJ2 producer limit path (`SEC012B_Bcj2Lzma2Producer_BoundedLimit_ReturnsInvalidData`, new)
- Added an **overload** `CreateBcj2FolderWithLzma2Producer(byte propertiesByte, byte[] producerPacked,
  int producerDeclaredSize)` next to the existing single-parameter helper. Only two values change:
  `packSizes[3]` = `(ulong)producerPacked.Length` and `folderUnpackSizes[0][2]` (the producer's
  out-stream) = `(ulong)producerDeclaredSize`. The existing single-parameter helper is byte-for-byte
  unchanged, so the existing RES-003 BCJ2 test stays green without edits.
- Added one `[Fact]` with two sub-cases (`producerDeclaredSize` 16 and 0, all-zero 4096-byte payload),
  routed through the producer route `TryDecodeBcj2InputStreamsToArrays(...)`. Both assert
  `InvalidData` and empty output.
- Note on the reviewer sketch: the review suggested `DecodeFolderToArray`, but the producer limit
  branch (`:1697-1710`) lives inside `TryDecodeBcj2InputStreamsToArrays` (the existing RES-003 test
  uses that method). The test was written against the actual API; no assertion was forced.
- Test green.

### MINOR-3 — over-stated test name (`SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithEmptyOutput`)
- Renamed from `...WithoutAllocating` to `...WithEmptyOutput`.
- Replaced the vacuous `Assert.InRange(bytesConsumed, 0, packed.Length)`-only check with
  `Assert.True(bytesConsumed > 0, "the first chunk header must have been consumed before refusal")`
  plus the bounded-range assertion.
- Updated the comment so it no longer implies an allocation measurement.
- `bytesConsumed > 0` **holds** (the test passed on the first run, value was positive; no BLOCKED
  needed).

## 2. Verification (all executed)

| Step | Command | Result |
|---|---|---|
| Build test project | `dotnet build tests/Lzma.Core.Tests -c Release` | 0 errors, 62 warnings |
| Modified + related tests | `--filter "FullyQualifiedName~SEC012A|SEC012B|C5B"` | **17 passed / 0 failed / 0 skipped** |
| Targeted regression (§5.6) | `--filter "SevenZipFolderDecoder|Lzma2|BZip2|Bzip2|Real7z|Interop"` | **621 passed / 0 failed** |
| Full Lzma.Core.Tests (§5.7) | `dotnet test tests/Lzma.Core.Tests -c Release --no-build` | **1890 passed / 5 skipped / 1895 total** |
| UI tests (§5.8) | `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` | **239 passed / 0 / 0** |
| Rebuild (§5.9) | `dotnet build -c Release -t:Rebuild` | **0 errors / 67 warnings** |

Full-run count explanation: **1890 / 5 / 1895**. The baseline (SEC-012c) was 1889 / 5 / 1894.
MINOR-1 and MINOR-3 were in-place edits (no count change). MINOR-2 added exactly **one** new
`[Fact]`, which contains a two-iteration `foreach` — xUnit counts `[Fact]` methods (not `foreach`
iterations) as one test, so the total grew by exactly one test (1894 → 1895). This matches the
number the contract expected.

## 3. Acceptance criteria

- Only the allowlisted test file changed. `git diff -- src/` is empty. `git diff --numstat`:
  `73 12  tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs`.
- MINOR-1: payload is all zeros; team lead branch-removal experiment expected to FAIL with
  `Actual: Ok` when `:1055` is absent.
- MINOR-2: one new test, over-declared (16) and zero-declared (0) producer sizes, both `InvalidData`
  with empty output; existing RES-003 BCJ2 test green without edits.
- MINOR-3: name no longer overstates; `bytesConsumed > 0` asserted and passing.
- Full run **1890 / 5 / 1895** (explained above); UI 239 / 0 / 0; rebuild 0 errors / 67 warnings;
  existing tests otherwise untouched.
- No tabs, no stray non-CRLF line endings in the changed file.

## 4. Notes for the team lead

- The MINOR-2 test targets `TryDecodeBcj2InputStreamsToArrays`, not `DecodeFolderToArray` from the
  reviewer sketch — the producer limit branch is inside the former. No assertion was coerced; both
  sub-cases return `InvalidData` for a structural reason (the `NeedMoreOutput → InvalidData` mapping
  at `:1710`).
- Discrimination for MINOR-1 (`:1055`) and MINOR-2 (`:1710`) is left to the team lead's temporary
  branch-removal experiment, per the allowlist rule.
