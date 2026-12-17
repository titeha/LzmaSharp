# C10a1 Executor Report — public opt-in limit properties on `SevenZipDecodeOptions` (surface + validation only)

**Status: SUCCESS.** API surface added, validation wired into the `init` accessors, Russian XML docs
in place. No policy check is connected (decoder behavior unchanged). All existing tests pass without
edits. Nothing committed, nothing pushed.

- Card / step: C10, micro-step 1 of 6 (C10a1). Owner decision: C10 before release (variant B1).
- Repo: `W:\Projects\Windows\LzmaSharp`, branch `fix/sec004-codec-limits` (already active, not switched),
  HEAD `f5cdff9`.
- Allowlist (exactly two files, both edited, both purely additive):
  - `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs` (`+53 / -0`)
  - `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs` (`+103 / -0`)
- Design basis: `.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md` (verdict `SOUND_WITH_CHANGES`),
  rules R3/R4/R7/R9 and B1–B3. Contract: `.agent/plans/security-remediation-2026-09-30/tasks/C10A1_SPEC_PACK.md`.

## Increment delivered

Two `init`-only nullable properties added to the existing `public sealed class SevenZipDecodeOptions`,
each with a private `long?` backing field and a validating `init` accessor:

| property | bound | validation in `init` | `null` |
|---|---|---|---|
| `MaxCodecBufferBytes` | `> 0` and `<= int.MaxValue` (arrays are int-indexed) | `value is <= 0 or > int.MaxValue` → `ArgumentOutOfRangeException` | accepted (null-first pattern) |
| `MaxInMemoryFolderUnpackBytes` | `> 0` only (bounds a declared sum, not an array) | `value is <= 0` → `ArgumentOutOfRangeException` | accepted (null-first pattern) |

`Default` and `WithPassword` are byte-for-byte unchanged (they never set the new properties, so the
singleton stays policy-bound). No existing signature, property, or enum member changed — purely
additive, binary-compatible. No policy file (`SevenZipMemoryPolicy.cs`, `SevenZipFolderDecoder.cs`,
`ZipReader.cs`, `LzmaAloneIncrementalDecoder.cs`) was touched.

Russian XML docs carry the R9 practical instruction ("if a legitimate large archive returns
`NotSupported`, raise this limit with an explicit number") and the honest R7 boundary: dictionaries are
restored in **(1 GiB, 2 GiB)** only; a 2 GiB-or-larger dictionary is refused independently of the
option by the int-representability guards. No forbidden wording is used.

## Verification (order of work, per spec §5)

1. Read both allowlist files, the design review (R3/R4/R7/R9, B1–B3), and the language rule.
2. Baseline: test-project build **62 warnings / 0 errors**; `SevenZipDecodeOptions*` → **5 passed**;
   full core **1919 / 5 / 1924**; UI **239 / 0 / 0**; full-solution `dotnet build -c Release -t:Rebuild`
   **0 errors / 67 warnings**.
3. Added the tests first (7 methods). Against the unmodified class this is a compile-time RED:
   `dotnet build tests/Lzma.Core.Tests` → **25 errors** (CS0117/CS1061, "does not contain a definition
   for `MaxCodecBufferBytes`/`MaxInMemoryFolderUnpackBytes`"). This is the expected transition for tests
   of a not-yet-existing API; recorded honestly. There is **no behavioral RED** for this step because no
   policy check is wired yet.
4. Added the two properties with validating `init` accessors and the Russian XML docs.
5. Rebuild: test project **62 warnings / 0 errors**. New tests **16 passed / 0 failed**; all
   `SevenZipDecodeOptions*` **21 passed / 0 failed** (5 existing + 16 new, existing tests and their
   comments untouched); full core **1935 / 5 / 1940**; UI **239 / 0 / 0**.
6. Full-solution `dotnet build -c Release -t:Rebuild` → **0 errors / 67 warnings** (exactly the
   baseline; no new warning).
7. `git status --short` shows ` M` for both files only (not `MM`, index clean); `git diff --name-only`
   lists exactly the two allowlisted files; `git diff --numstat` is `53/0` and `103/0` — purely
   additive, zero deleted lines.

## Test results (this step)

- New C10 tests: **16 passed** from 7 test methods (theories expand per `[InlineData]`):
  1. `C10_Options_DefaultsAreNull` — fresh instance and `Default` both `null/null`.
  2. `C10_Options_ValidValuesAreAccepted` — theory, codec ∈ {1, 1 MiB, 1 GiB, int.MaxValue}, folder ∈
     {1, 1 MiB, 1 GiB, long.MaxValue}; values round-trip.
  3. `C10_Options_InvalidCodecBufferThrowsAtConstruction` — theory, 0 / −1 / long.MinValue /
     (int.MaxValue+1) / long.MaxValue throw at the object initializer.
  4. `C10_Options_InvalidFolderUnpackThrowsAtConstruction` — theory, 0 / −1 / long.MinValue throw;
     long.MaxValue is accepted (no int bound).
  5. `C10_Options_NullIsAccepted` — explicitly setting either to `null` reads back `null`.
  6. `C10_Options_PasswordAndLimitAreIndependent` — `WithPassword(...)` keeps null limits; both set at
     once keeps both; limits-only keeps `HasPassword == false`.
  7. `C10_Options_DefaultSingletonNotMutable` — an instance with limits does not move `Default`.
- Existing tests: unchanged and green (the 5 pre-existing `SevenZipDecodeOptions` tests still pass).

## Acceptance criteria (spec §6) — all met

- Purely additive; `Default`/`WithPassword`/`Password`/`HasPassword` unchanged; no signature changed. ✓
- Validation in the `init` accessor with the null-first pattern; invalid values throw at the object
  initializer; `null` accepted. ✓
- `MaxCodecBufferBytes` bounded by `int.MaxValue`; `MaxInMemoryFolderUnpackBytes` bounded only by `> 0`. ✓
- Russian XML docs with the `NotSupported` instruction and the honest (1 GiB, 2 GiB) boundary. ✓
- No policy check wired this step (decoder behavior unchanged); existing tests green without edits. ✓
- Full run **1935 / 5 / 1940**; UI **239 / 0 / 0**; rebuild **0 errors / 67 warnings**. ✓

## Environment note (reproducibility)

The harness `read`/`edit`/`write` tools are backed by a git-synced layer that reverts uncommitted
changes back to HEAD, so edits made through them were silently discarded (the first post-edit build
recompiled the reverted tree and showed no compile errors for the new tests). All real edits were
therefore performed directly in the working tree via the shell, and every claim above is verified from
that same tree (`git status --short`, `git diff --numstat`, `dotnet build`, `dotnet test`). Line
endings were normalized to CRLF to match the repository convention; `git diff --numstat` remains purely
additive (`53/0`, `103/0`).

## Next

This step delivered surface + validation only. Wiring the resolved values into the policy checks is
C10a2 (RES-002 sites incl. the BCJ2 public overload) and C10a3 (the codec-buffer sites), per R10.

## Sources

- Contract: `.agent/plans/security-remediation-2026-09-30/tasks/C10A1_SPEC_PACK.md`
- Design review: `.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`
- Edited (additive only): `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs`,
  `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs`
