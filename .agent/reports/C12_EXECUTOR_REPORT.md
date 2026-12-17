# C12 Executor Report — BRANCH_REVIEW Phase C

**STATUS: DONE**

Branch: `fix/sec004-codec-limits` (unchanged; HEAD was `b5e6648`).
No commit, no push, no push/reset performed.

## 1. Scope executed (per `tasks/C12_SPEC_PACK.md`)

All four MINORs from `BRANCH_REVIEW_phase-C.md` + the SEC-012b boundary case, comment/trait-only, no behaviour change:

| MINOR | Kind | File | Action |
|---|---|---|---|
| m6 | verbatim text | `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` | Fixed the duplicated broken RES-002 comment in **both** occurrences (lines ~420 and ~1448). Removed the stray `// new byte[expectedUnpackSize] в кодеках.` prefix and wrapped the sentence. |
| m3 | dead locals | `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs` | Removed unused `before`/`after` in helper `DecodeSingleCoderFolderRed`. |
| m4 | assertion | `tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs` | Replaced the exact `InsufficientSpace` assertion with `Assert.NotEqual(ZipExtractResult.InvalidData, result)` + one English comment. |
| m2 | marking only (Trait) | both test files | Added `[Trait("Category","HeavyAlloc")]` to each heavy test + one English comment above the first in each file. |

## 2. Files changed (exactly the allowlist, 1 prod + 3 test)

- `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` — comments only.
- `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs` — m3 + m2.
- `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderBzip2.Tests.cs` — m2.
- `tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs` — m4.

CI workflow file was **not** touched. `git diff --check` clean.

## 3. Language rule (2026-11-25) applied

- Production comments in Russian, verbatim (m6 only rewrote existing Russian text).
- New test comments (m2, m4) in English, per explicit §3 instruction.
- Existing test comments were not translated or edited (m6 is a production file, not a test).

## 4. m2 target — discrepancy (documented honestly)

The spec pointed at "the SEC-012b boundary case in `SevenZipFolderDecoderBzip2.Tests.cs` that decodes with a declared size of exactly 256 MiB (`DecodeBounded_ПределРовно…`)". **That test does not exist** in the current file (grep for `256 MiB`, `268435456`, `DecodeBounded_ПределРовно` returns nothing).

The only SEC-012b test that really allocates and measures an allocation delta is
`SEC012B_RED_Bzip2_ActualGreaterThanDeclared_InvalidDataWithBoundedAllocation` (allocates a 4 MiB plain buffer and records the GC delta). That is the same-class heavy SEC-012b test, so it was marked with `HeavyAlloc`. No test was invented; the described 256 MiB / `ПределРовно` case is simply absent from the code and is flagged here.

## 5. Verification (evidence)

Baseline (before edits): 0 errors / 62 warnings (< 67); Lzma.Core.Tests 1903 passed / 5 skipped / 1908; Lzma.Ui.Tests 239 / 0 / 0.

1. **Default boundary run still includes heavy tests** (`--filter "FullyQualifiedName~Boundary"`): **19 passed / 0 skipped / 19 total** — identical to baseline. Coverage not lost.
2. **Exclusion filter works** (`--filter "Category!=HeavyAlloc"`): **1899 passed / 5 skipped / 1904 total**. Diff vs baseline full run (1908/1903/5) is **exactly 4** — the four HeavyAlloc tests (C5A_Ppmd, C5A_Lzma1, C5B_Lzma2, SEC012B_RED_Bzip2) are excluded.
3. **Full default run** (`--filter` none): **1903 passed / 5 skipped / 1908** — matches baseline. The 4 heavy tests run by default.
4. **UI tests**: **239 passed / 0 failed / 0 skipped** — matches baseline.
5. **Build**: `dotnet build tests/Lzma.Core.Tests -c Release` → 0 errors / 62 warnings (< 67). `git diff --check` clean. `git branch --show-current` = `fix/sec004-codec-limits`.

## 6. Self-review

- Production diff is comment-only; grep confirms `// new byte[expectedUnpackSize] в кодеках. Сумма` count = 0 in the prod file.
- No executable production line changed. No CI file changed. No test skipped or loosened (m4 only weakens one assertion that the spec explicitly authorised; the strong assertion lives in the pre-flight tests).
- Heavy tests still run by default (verified) and are excludable via `--filter "Category!=HeavyAlloc"` (verified).

## 7. Next action

None within C12. Any further step needs a new spec-pack / allowlist. Do not commit unless explicitly commanded.
