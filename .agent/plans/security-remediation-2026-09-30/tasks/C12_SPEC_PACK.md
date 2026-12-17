# C12 — autonomous contract: cheap cleanup of the branch-review MINORs (m2, m3, m4, m6)

> Source: MINOR findings m2, m3, m4, m6 of `.agent/reports/BRANCH_REVIEW_phase-C.md`, plus the same
> class of heavy-test issue in the SEC-012b boundary test. All are test-quality or comment-only; no
> behaviour change. The CI workflow itself is **out of scope** (see §3.1) — changing it is a separate
> owner decision.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests
> in **English**; do NOT translate or otherwise edit comments of EXISTING tests (review C8 MINOR-4
> was exactly that violation); messages to the owner in chat in **Russian**; production comments in
> **Russian**, verbatim below. **Re-read this immediately before editing tests.**
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, on an unexpected failure revert and return
> `BLOCKED`, report incrementally with status first to `.agent/reports/C12_EXECUTOR_REPORT.md`.
>
> **Git trap:** `git checkout <commit> -- <path>` updates the INDEX too; after any RED experiment
> restore with `git checkout HEAD -- <path>` and verify `git status --short` shows ` M`, not `MM`.
> **Build trap:** always build the TEST project before `dotnet test --no-build`, and check the build
> error count before trusting a green run.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     b5e6648
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1903 passed / 5 skipped / 1908
          Lzma.Ui.Tests   → 239 / 0 / 0
CI:       run 47193034128 for HEAD — success on all three OSes (macOS included)
Anchors verified at HEAD b5e6648; re-check by grep before editing.
```

## 2. Allowlist (one production file — comments only — and three test files)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs        (COMMENT ONLY, m6)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs   (m3, m2)
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs                    (m4)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderBzip2.Tests.cs  (m2, same class)
```

Do not change any executable production line. Do not touch CI workflow files, `ExtractionBudget.cs`,
`SevenZipMemoryPolicy.cs`, or any other file. No public API change.

## 3. The four findings

### 3.1 m2 — heavy boundary tests allocate ~1 GiB on every CI run, on three OSes

Tests:
- `C5A_Boundary_Ppmd_MemSizeExactlyOneGiB_IsNotRejectedByLimit` (`SevenZipFolderDecoder.Tests.cs:1342`)
- `C5A_Boundary_Lzma1_DictionaryExactlyOneGiB_IsNotRejectedByLimit` (`:1356`)
- `C5B_Boundary_Lzma2DictionaryExactly1GiB_IsNotRejectedByLimit` (`:2151`)
- same class: the SEC-012b boundary case in `SevenZipFolderDecoderBzip2.Tests.cs` that decodes with a
  declared size of exactly 256 MiB (find it by grep; it is the `DecodeBounded_ПределРовно…` /
  boundary test that really allocates).

Their comments say "run selectively", but nothing enforces it: they run in every full suite.

**Fix in this step (marking only, no coverage loss):** add `[Trait("Category", "HeavyAlloc")]` to each
of these tests, and add one English comment above the first of them in each file explaining that the
trait exists so the heavy cases can be excluded with
`--filter "Category!=HeavyAlloc"`, and that they still run by default so coverage is not lost.

**Explicitly out of scope:** editing `.github/workflows/*` to actually exclude them. That changes CI
behaviour for the whole repository and is the owner's decision; record in the report that the trait
is in place and the workflow change is pending. Do not skip or delete the tests, and do not weaken
their assertions.

### 3.2 m3 — dead measurement in a test helper

`DecodeSingleCoderFolderRed` (`SevenZipFolderDecoder.Tests.cs`, around `:1282-1292`) computes
`long before = GC.GetAllocatedBytesForCurrentThread();` and `long after = …` but never uses them.

**Fix:** delete the two dead locals (and nothing else). The helper must keep returning the same
result. Verify by grep that no other code in the file references those locals.

### 3.3 m4 — a test depends on whether the temp volume is measurable

`Извлечение_СуммаРовноLongMaxValue_GuardПропускает_InsufficientSpace`
(`ZipStreamExtractor.Tests.cs:254`) asserts `InsufficientSpace`, which only happens when the free-space
pre-flight can measure the volume. On an unmeasurable volume the guard passes and a different code is
returned, so the test is environment-dependent.

**Fix (choose the weaker-but-honest assertion, do not delete the test):** replace the exact
`InsufficientSpace` assertion with `Assert.NotEqual(ZipExtractResult.InvalidData, result)` — that is
what the test actually proves (the overflow guard let the sum through instead of rejecting it as
corrupt). Add an English comment stating that the exact code depends on volume measurability, and
that the strong assertion lives in the pre-flight tests where the volume is controlled. Keep the
test name as is (it is an existing test; renaming is not required and the name still describes the
scenario). If the test currently asserts something else, record the actual assertion and adapt
minimally, explaining in the report.

### 3.4 m6 — duplicated broken comment fragment (production, comment only)

`SevenZipFolderDecoder.cs:420-424` and `:1448-1452` both read:

```csharp
    // RES-002: СУММА заявленных распакованных размеров потоков folder'а проверяется до любой
    // аллокации new byte[expectedUnpackSize] в кодеках; предел — от длины переданного
    // packed-слайса (в основном маршруте это packed-регион архива).
    // new byte[expectedUnpackSize] в кодеках. Сумма считается с насыщением: элементы — ulong
    // из недоверенного заголовка и могут превышать long.MaxValue.
```

The fourth line repeats a fragment of the second and reads as a broken sentence.

**Fix — replace both occurrences with exactly:**

```csharp
    // RES-002: СУММА заявленных распакованных размеров потоков folder'а проверяется до любой
    // аллокации new byte[expectedUnpackSize] в кодеках; предел — от длины переданного
    // packed-слайса (в основном маршруте это packed-регион архива).
    // Сумма считается с насыщением: элементы — ulong из недоверенного заголовка и могут
    // превышать long.MaxValue.
```

Comment lines only. After the fix `git diff -- src/` must contain **no executable line**, and
`grep -c "// new byte\[expectedUnpackSize\] в кодеках. Сумма"` must be 0.

## 4. Prohibitions

No executable production change. No CI workflow change. Do not skip, delete or weaken any test.
Do not translate or edit comments of existing tests except the single m4 comment addition and the
m2 trait comments described above. No new files. No hundreds of MiB of new allocations.

## 5. Order of work (each item is a fact for the report)

1. Read the four findings in `.agent/reports/BRANCH_REVIEW_phase-C.md` (MINOR section). Locate every
   anchor by grep. **Re-read the language rule before editing tests.**
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release`, run
   `SevenZipFolderDecoder*|ZipStreamExtractor*|SubstreamRoutingWriter*` and record.
3. Apply m6 (production comments), m3 (dead locals), m4 (assertion + comment), m2 (traits + comments).
4. Verify the heavy tests still run by default: `dotnet test … --filter "FullyQualifiedName~Boundary"`
   → same count as baseline; and that the exclusion filter works:
   `dotnet test … --filter "Category!=HeavyAlloc"` → the heavy cases are excluded (record the count
   difference).
5. Full run `dotnet test tests/Lzma.Core.Tests -c Release` → **1903 / 5 / 1908** (no test added or
   removed; if the number differs, explain).
6. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
7. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
8. `git status --short` (` M`, not `MM`), `git diff --numstat` → exactly four allowlist files;
   `git diff -- src/` contains only comment lines.
9. Report `.agent/reports/C12_EXECUTOR_REPORT.md` **in English**, status first. State explicitly that
   the CI workflow change is pending owner decision. Do NOT commit, do NOT push.

## 6. Acceptance criteria (team lead)

- `git diff -- src/` is comment-only; the duplicated fragment is gone in both places.
- Dead locals removed; helper behaviour unchanged.
- m4 assertion is environment-independent and the reason is documented.
- Heavy tests carry `Trait("Category","HeavyAlloc")`, still run by default, and the exclusion filter
  demonstrably works; no coverage lost, no assertion weakened.
- Full run 1903 / 5 / 1908; UI 239 / 0 / 0; rebuild 0 / ≤ 67; no existing test comment translated.
- Report states the pending CI workflow decision.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
the heavy tests are excluded from CI — they are only markable until the owner changes the workflow.
