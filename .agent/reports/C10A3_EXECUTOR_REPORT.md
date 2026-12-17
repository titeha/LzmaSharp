# C10a3 Executor Report

**Task:** Wire the seven codec-buffer limit checks (`MaxCodecBufferBytes`) in
`SevenZipFolderDecoder.cs` to honor `SevenZipDecodeOptions.MaxCodecBufferBytes`.
**Spec:** `.agent/plans/security-remediation-2026-09-30/tasks/C10A3_SPEC_PACK.md`
**Executor model:** `qwen3-max` (recommendation only)
**Branch:** `fix/sec004-codec-limits`

## 1. STATUS: DONE

All acceptance criteria met. The seven sites now consult the per-call resolved limit
(`options.MaxCodecBufferBytes`, fallback `1 GiB`) instead of the static
`SevenZipMemoryPolicy.MaxCodecBufferBytes` constant.

## 2. TASK

Per spec §3, four groups of changes:

1. **Sites 1, 2, 6, 7** — methods already carry `options` in scope; change the guard from
   `SevenZipMemoryPolicy.MaxCodecBufferBytes` to
   `SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options)`.
   - Site 1 (`DecodeFolderToStream`, LZMA2 dict, fast path).
   - Site 2 (`DecodeFolderStreamToStream`, LZMA2 dict, stream-from-archive path).
   - Site 6 (`TryDecodeBcj2InputStreamsToArrays`, BCJ2 LZMA2 producer).
   - Site 7 (`TryDecodeBcj2InputStreamsToArrays`, BCJ2 LZMA producer).
2. **Sites 3, 4, 5** — private helpers do not receive `options`; add a resolved `long`
   parameter (`maxCodecBufferBytes`), use it in the guard, and pass
   `ResolveMaxCodecBufferBytes(options)` at the single call site.
   - Site 3 (`TryDecodePpmdCoder`, PPMd `memSize`).
   - Site 4 (`TryDecodeLzma2Coder`, LZMA2 dict).
   - Site 5 (`TryDecodeLzmaCoder`, LZMA1 dict).
3. **Test** — 8 new tests in `SevenZipFolderDecoderOptions.Tests.cs` (sites 1-7 lowering +
   `C10_RaisedCodecLimitRestoresRefusal` + `C10_RepresentabilityGuardStillRejects`).
4. **§3.4 mutation check** — replace `options` with `SevenZipDecodeOptions.Default` at the
   BCJ2 call site; the BCJ2 producer test MUST fail.

## 3. CHANGED FILES (exactly 2, confirmed by `git diff --numstat`)

- `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` — 16 additions / 10 deletions.
- `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs` — 274 additions.

## 4. VERIFICATION

| Check | Result |
| --- | --- |
| Full solution build (`--no-incremental`) | **67 warnings, 0 errors** (baseline = 67, unchanged) |
| Test project build | 0 warnings, 0 errors |
| New `C10_` suite | **30 / 30 passed** (8 new + 22 pre-existing) |
| Full `SevenZipFolderDecoder` suite | **252 / 252 passed** (244 baseline + 8 new) |
| Full test project | **1949 passed, 0 failed, 5 skipped** (no regressions) |
| §3.4 mutation (`options` → `Default` at BCJ2 sites) | BCJ2 producer test **FAILS** as required |
| `git diff --check` | clean (no whitespace errors) |
| `git diff --numstat` | exactly 2 files |

## 5. SELF REVIEW

- **Correctness of resolution target.** `ResolveMaxCodecBufferBytes` is `internal static` on
  `SevenZipMemoryPolicy` (different class, same namespace `Lzma.Core.SevenZip`). It was
  qualified as `SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(...)` at every call site. This
  matches the existing fully-qualified style (`SevenZipMemoryPolicy.MaxCodecBufferBytes`).
- **Constraint compliance.** All checks verified *before* the respective
  `new byte[]` allocation (PMD `_alignOffset + memSize`, LZMA dictionary, LZMA2 dictionary)
  — not moved relative to allocations. The limit was not pushed into any codec. The
  `> int.MaxValue` representability guards on the LZMA2/LZMA1 producers were left in place.
- **Surgical.** The only semantic change is the guard comparison operand (and the two added
  helper parameters). Existing Russian comments preserved verbatim; no unrelated lines touched.
- **Test 7 deviation.** Original plan used a `[0x03]` LZMA2 garbage payload expecting
  `InvalidData` at the raised limit. Empirically `[0x03]` yields `NotSupported` at the raised
  limit (the LZMA2 chunk header, not the dictionary, is what fails). Replaced with a valid
  LZMA2 end-marker payload (`[0x00]`), which decodes to 0 bytes and is rejected as `InvalidData`
  against the declared 16-byte unpack size *after* the gate is crossed — without allocating the
  1.5 GiB dictionary. This preserves the spec's intent (raising the limit crosses the gate, the
  payload is still rejected, no dictionary allocation) while asserting the documented
  `InvalidData`.

### Notes for the reader

- The prior (compacted) plan assumed sites 1, 2, 6, 7 already resolved via `options`. They did
  not — all seven consulted the static policy constant. The wiring therefore covered all seven.
- No commit was made. No push, reset, or branch change was performed.

## 6. NEXT ACTION

Task C10a3 is complete. Optional follow-ups (not performed): review the diff with a reviewer,
then commit per the operator's separate commit command.
