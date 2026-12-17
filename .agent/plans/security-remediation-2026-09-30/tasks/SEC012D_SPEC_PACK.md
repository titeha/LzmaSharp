# SEC-012d — autonomous contract (tests only): make the SEC-012 guards discriminating and cover the BCJ2 producer limit

> Source: findings **MINOR-1, MINOR-2, MINOR-3** of the cross-family review
> `.agent/reports/SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`. No production code changes here.
> Run this step **after** SEC-012c is accepted (that step touches `BZip2Decoder.cs`; this one touches
> only the LZMA2/BCJ2 test file).
>
> **Language rule (owner, 2026-11-25):** the report FILE is in **English**; names and comments of new
> or edited tests are in **English**; messages to the owner in chat are in **Russian**.
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests other than the
> three explicitly listed below, on an unexpected failure revert and return `BLOCKED`, write the
> report incrementally with the status first to `.agent/reports/SEC012D_EXECUTOR_REPORT.md`.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     601a196  (SEC-012c accepted and merged; verify with git log -1)
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1889 passed / 5 skipped / 1894
          Lzma.Ui.Tests   → 239 / 0 / 0
Line numbers below were taken at 4a20b15; SEC-012c changed only BZip2Decoder.cs, so the anchors in
SevenZipFolderDecoder.cs and in the test file are unchanged — still re-check by grep before editing.
```

## 2. Allowlist (exactly one file)

```text
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs
```

**Production code must not be modified at all.** In particular do not remove or comment out the
`NeedMoreOutput` branches in `SevenZipFolderDecoder.cs` — the team lead verifies discrimination
himself by temporarily removing a branch and restoring it byte-for-byte (this was already done for
MINOR-1, see §3.1). Your job is to write tests that are green with the fix in place; the team lead
proves they are load-bearing.

## 3. The three findings

### 3.1 MINOR-1 — the zero-declared guard test does not discriminate (confirmed by experiment)

Test `SEC012A_DeclaredZero_Lzma2HasRealData_ReturnsInvalidData` (around `:2169`) fills the payload
with non-zero bytes (`plain[i] = (byte)(i + 1)`). `Lzma2CopyEncoder` writes copy chunks verbatim, so
the packed tail is non-zero, and the **zero-tail allowance** in `SevenZipFolderDecoder.cs:1070-1081`
rejects it even when the `NeedMoreOutput` branch at `:1055` is absent.

The team lead verified this by running the test with the branch temporarily removed:
- current test (non-zero payload), branch removed → **GREEN** (1/0/0) ⇒ does not discriminate;
- payload changed to 512 zero bytes, branch removed → **FAILED**, `Expected: InvalidData / Actual: Ok`
  ⇒ the folder would be silently accepted. Both files were restored byte-for-byte afterwards.

**Fix:** make the payload all zeros — delete the fill loop, keep `byte[] plain = new byte[512];`.
Keep both assertions (`InvalidData`, empty output). Update the test comment so it states the real
reason: with an all-zero packed tail the zero-tail allowance would accept the folder, so only the
`NeedMoreOutput` branch rejects it. Comment in English.

### 3.2 MINOR-2 — the BCJ2 producer limit path has no test at all

`SevenZipFolderDecoder.cs:1697` calls `DecodeToArrayBounded(..., maxOutputBytes: expectedSize, ...)`
and `:1710` maps `NeedMoreOutput → InvalidData`. The only existing BCJ2 producer test
(`C5B_RED_Bcj2Lzma2Producer_…`, around `:2099`) covers the RES-003 rejection **before** the decoder.
The producer route has its own zero-tail allowance (`:1718-1726`), so the same silent-accept hole
exists there: a producer declared as 0 bytes with an all-zero packed payload would be reported `Ok`
without the branch at `:1710`.

**Fix:** add one test with two sub-cases, using an overload of the existing private helper
`CreateBcj2FolderWithLzma2Producer` (around `:2065`). The reviewer's sketch (NOT compiled by the
reviewer — you must verify it by running, and iterate on pack-size/bind-pair details if needed):

```csharp
byte[] plain = new byte[4096];                                  // zeros → cheap copy chunks
byte[] producer = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte props);
SevenZipStreamsInfo si = CreateBcj2FolderWithLzma2Producer(props, producer, producerDeclaredSize: 16);
byte[] packed = new byte[6 + producer.Length];
producer.CopyTo(packed.AsSpan(6));                              // first three streams stay garbage
Assert.Equal(SevenZipFolderDecodeResult.InvalidData,
    SevenZipFolderDecoder.DecodeFolderToArray(si, packed, 0, SevenZipDecodeOptions.Default, out _));
```

Only two values change in the helper overload: `packSizes[3]` becomes `(ulong)producerPacked.Length`
and `folderUnpackSizes[0][2]` (the producer's out-stream) becomes `(ulong)producerDeclaredSize`.
The producer slice stays at offset 6 because the first three pack sizes stay `3, 2, 1`. Keep the
existing single-parameter helper working (the existing RES-003 test must stay green without edits) —
either add an overload or add optional parameters with the current values as defaults.

Sub-cases:
- **over-declared:** `producerDeclaredSize: 16` with a 4096-byte all-zero payload → `InvalidData`
  (the limit refuses before materialising the output);
- **zero-declared:** `producerDeclaredSize: 0` with the same all-zero payload → `InvalidData`
  (this is the case that discriminates the branch at `:1710`; the team lead will verify it by
  temporarily removing that branch).

Also assert that the returned output is empty in both sub-cases. If the folder-level call returns a
different code than `InvalidData` for a legitimate structural reason (for example the garbage in the
first three streams is rejected earlier), **do not force the assertion** — record the actual code and
the reason in the report and return `BLOCKED` with facts, so the team lead can adjust the fixture.

### 3.3 MINOR-3 — a test name promises an allocation assertion that does not exist

`SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithoutAllocating` (around `:2190`) asserts
`NeedMoreOutput`, empty output and `Assert.InRange(bytesConsumed, 0, packed.Length)` — the last is
satisfied by `bytesConsumed == 0`, and no allocation is measured. The allocation delta is already
covered by the §5.1 RED test, so coverage is not lost; the name overstates what this test proves.

**Fix (both parts):**
- rename to `SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithEmptyOutput`;
- add `Assert.True(bytesConsumed > 0, "the first chunk header must have been consumed before refusal");`
  — this also pins the `bytesConsumed` semantics discussed in answer Q4 of the review.
- correct the comment so it no longer implies an allocation measurement.

## 4. Prohibitions

Do not modify production code. Do not modify any existing test other than the three named above
(MINOR-1 payload, MINOR-3 rename/assertion/comment) and the helper overload needed for MINOR-2.
Do not allocate hundreds of megabytes (4096 bytes and 512 bytes are the payloads here). No disk, no
UNC paths, no wall-clock assertions, no new files. Do not weaken assertions to get a green run.

## 5. Order of work (each item is a fact for the report)

1. Read the three findings in the review report, then read the current tests and the helper
   `CreateBcj2FolderWithLzma2Producer`, and the production branches `:1055`, `:1070-1081`,
   `:1697-1726` (read only).
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (the `--no-build` trap is in
   `tasks/C3D_SPEC_PACK.md` §7), run `SevenZipFolderDecoder*` and record the number.
3. Apply MINOR-1 (§3.1) → run the test, green.
4. Apply MINOR-3 (§3.3) → run the test, green; verify the new `bytesConsumed > 0` assertion actually
   holds (if it does not, record the actual value and return `BLOCKED`, do not delete the assertion).
5. Apply MINOR-2 (§3.2): helper overload + one test with two sub-cases → run, green. If the fixture
   needs iteration, record what you changed and why.
6. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~Lzma2|FullyQualifiedName~BZip2|FullyQualifiedName~Bzip2|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
7. Full run `dotnet test tests/Lzma.Core.Tests -c Release` → 1890 / 5 / 1895 if the two MINOR-2
   sub-cases live in one new `[Fact]`; state the actual number if you group them differently
   (xUnit counts every `[Theory]` case separately, so methods and cases are not the same number).
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
10. `git status --short`, `git diff --numstat` → exactly one file, production diff empty.
11. Report `.agent/reports/SEC012D_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit,
    do NOT push.

## 6. Acceptance criteria (team lead)

- Only the allowlisted test file changed; `git diff -- src/` is empty.
- MINOR-1: payload is all zeros; the team lead will re-run his branch-removal experiment and expects
  the test to FAIL with `Actual: Ok` when the branch is absent (that is the proof of discrimination).
- MINOR-2: one new test covering over-declared and zero-declared producer sizes, both `InvalidData`
  with empty output; the existing RES-003 BCJ2 test green without edits; the team lead will verify
  discrimination of the `:1710` branch the same way.
- MINOR-3: name no longer overstates, `bytesConsumed > 0` asserted and passing.
- Full run number stated and explained; UI 239 / 0 / 0; rebuild 0 errors / ≤ 67 warnings;
  existing tests otherwise untouched.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Acceptable:
"the test now discriminates the guarded branch", "the producer limit path is covered for both
over-declared and zero-declared sizes".
