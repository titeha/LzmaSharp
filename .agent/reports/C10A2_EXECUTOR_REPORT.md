# C10A2 Executor Report

## STATUS: DONE

## TASK

Execute micro-step C10a2 (per `.agent/plans/security-remediation-2026-09-30/tasks/C10A2_SPEC_PACK.md`)
as executor: make the in-memory RES-002 checks (folder declared-unpack gate) consult a per-call
option instead of the hard policy, via a `MaxInMemoryFolderUnpackBytes` property on
`SevenZipDecodeOptions`. Additive, no behavior change at `Default`.

## SCOPE (allowlist, strict)

- Two production files only: `SevenZipMemoryPolicy.cs`, `SevenZipFolderDecoder.cs`.
- One test file only: `SevenZipFolderDecoderOptions.Tests.cs`.
- Did NOT touch the 7 codec-buffer limit points (reserved for C10a3).
- Did NOT move any check relative to an allocation; did NOT push the limit into codecs.
- Did NOT modify existing tests or their comments.
- No commit, no push.

## CHANGED FILES

1. `src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs`
   - Added `ResolveMaxUnpackBytes(long packedLength, SevenZipDecodeOptions options)` (resolver):
     `options.MaxInMemoryFolderUnpackBytes ?? GetMaxUnpackBytes(packedLength)`.
   - `null` in options = current policy; an explicit value OVERRIDES the computed limit (no
     amplification branch, per B1).

2. `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs`
   - `DecodeFolderToArray` RES-002 site (main route) changed to `ResolveMaxUnpackBytes(...)`.
   - BCJ2 overload `TryDecodeBcj2InputStreamsToArrays(..., options, out _)` added; old 4-arg
     overload delegates with `SevenZipDecodeOptions.Default`; new overload adds
     `ArgumentNullException.ThrowIfNull(options)` and its RES-002 site uses the resolver.
   - `:450` BCJ2 call in the main route now forwards `options`.

3. `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs`
   - 6 new C10 tests (cheap pattern) + 2 archive-build fixtures.

## VERIFICATION

- Language rule (top of spec): all new comments/test names in English; existing Russian comments
  and tests untouched.
- Baseline (clean rebuild before changes): 67 warnings, 0 errors; targeted regression
  `SevenZipFolderDecoder|SevenZipArchiveDecoder|SevenZipDecodeOptions` 479/0.
- **RED taken before wiring the sites** (§3.1 resolver + §3.2 overload applied, sites still using
  `GetMaxUnpackBytes`): 3/6 fail, 3/6 pass. Recorded:
  - `C10_InMemoryUnpackSite_HonoursLoweredLimit` FAIL — Expected `NotSupported`, Actual `Ok`
    (line 119).
  - `C10_InMemoryUnpackSite_RaisedLimitRestoresRefusal` FAIL — Expected `Not NotSupported`,
    Actual `NotSupported` (line 185).
  - `C10_Bcj2UnpackSite_HonoursLoweredLimit` FAIL — Expected `NotSupported`, Actual `Ok` (line 137).
  - `C10_Bcj2LegacyOverload_MatchesDefault`, `C10_Bcj2Overload_NullOptions_Throws`,
    `C10_ResolveMaxUnpackBytes_NullMeansPolicy_And_ValueOverrides` PASS.
- After §3.3 wiring: all 6 C10 tests pass (6 pass / 0 fail).
- Targeted regression (broad): **638 pass / 0 fail**, including C4, C5A, C5B, Real7z, Interop, and
  the BCJ2 test at `:1389`.
- Full core suite: **1941 pass / 5 skipped / 0 fail**.
- UI project builds: 0 errors (1 pre-existing UI warning, not in changed files).
- **Warning count: clean rebuild = 67 warnings, 0 errors — exactly baseline (no new warnings).**
- `git diff --check`: clean. `git status`: only the 3 allowlisted files modified. Branch
  `fix/sec004-codec-limits`, HEAD untouched (no commit).

## B2 (silent partial restore) MUTATION

- Recorded RED above proves the RES-002 sites were ignoring the option before wiring.
- The `C10_Bcj2Overload_NullOptions_Throws` test asserts the new overload rejects `null`
  (`ArgumentNullException`), guarding against a silently-permissive overload.
- `C10_Bcj2LegacyOverload_MatchesDefault` asserts the 4-arg overload returns the same result and
  the same bytes as the 5-arg overload with `Default`, so the delegation cannot diverge.

## NOTES / DESIGN

- The 6 tests use the cheap pattern: the two archives are real single-folder archives (LZMA2 and
  BCJ2) that decode `Ok` under `Default`; lowering the limit on them yields `NotSupported`. No
  large allocations (2 MiB payloads).
- `C10_InMemoryUnpackSite_RaisedLimitRestoresRefusal` uses the existing refusal fixture
  (`CreateSingleCopyStreamsInfo`, 300 MiB declared): `Default` → `NotSupported`, raised to 1 GiB →
  the policy gate no longer refuses (result != `NotSupported`), proving the option both lowers and
  can raise the limit.
- One reviewer note recorded: the `C10_Bcj2UnpackSite_HonoursLoweredLimit` test calls the 5-arg
  overload directly, so it verifies the overload exists and its `:1462` site is wired; the `:450`
  forwarding is verified by inspection (call now passes `options`). This is consistent with the
  spec's intended test body. No test beyond the 6 was added (spec limit).

## NEXT ACTION

C10a3 — the codec-buffer limit points (7 sites in `SevenZipCodecLimiters.cs` + `SevenZipBcj2Decoder`
+ `SevenZipBcj2Stream.cs` + `SevenZipLzma2Decoder.cs`), which need the `ResolveMaxCodecBufferBytes`
resolver (deferred here) and the `MaxCodecBufferBytes` option. Out of scope for C10a2.
