# SEC-012C Executor Report

**STATUS: DONE**

Executor of step SEC-012c per `.agent/plans/security-remediation-2026-09-30/tasks/SEC012C_SPEC_PACK.md`.
Branch `fix/sec004-codec-limits`, HEAD `4a20b15`, clean worktree. Allowlist: exactly two files —
`src/Lzma.Core/BZip2/BZip2Decoder.cs` and `tests/Lzma.Core.Tests/BZip2/BZip2Decoder.Tests.cs`.
Public API (`Decode` signature, `BZip2DecodeResult`, three values) untouched. Exactly one new
`internal static` method. Nothing committed, nothing pushed.

## 0. Baseline (before any change)

- `dotnet build tests/Lzma.Core.Tests -c Release` → **0 errors / 62 warnings**.
- BZip2/Bzip2 filter → **40 passed / 0 skipped / 40**.
- Full run → **1878 passed / 5 skipped / 1883** (matches the contract's stated baseline).

## 1. Reading (order step §6.1)

Read `BZip2Decoder.cs`: public `Decode` (catches `NotSupportedBZip2Exception`, then `InvalidBZip2Exception`),
`DecodeBounded` (catches `OutputLimitExceededException` first, then the other two), the three private
exceptions (`:110-116`), `Worker` (fields, ctor, `Emit`, `Decode`, start capacity `:199-204`).
Read MAJOR-1 and MINOR-5 in `SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`. Re-grepped line numbers
before every edit. Confirmed the defect at `:199-204` and the typo at `:113`.

## 2. Phase 1 RED (extract with defect preserved — no fallback branch)

Extracted `internal static int ComputeStartCapacity(...)` whose body ends with `return (int)capacity;`
and has **no** `if (capacity > int.MaxValue)` branch. Wired `Worker.Decode` to it (the `:199-204`
block collapsed to one call). Added pure-arithmetic tests. Ran → RED.

### Actual failing values (RED, recorded verbatim — assertions not weakened)

| # | inputLength | maxBlock | maxOutputBytes | expected | ACTUAL (defect) |
|---|---|---|---|---|---|
| 1 | `600 << 20` = 629 145 600 | 900 000 | long.MaxValue | 900 000 | **−1 778 384 896** (narrowing → `new byte[negative]`) |
| 2 | `1 << 30` = 1 073 741 824 | 900 000 | long.MaxValue | 900 000 | **0** (empty buffer → `Emit` would escape the private exception on a real stream) |
| 3 | `1 << 29` = 536 870 912 | 900 000 | long.MaxValue | 900 000 | **−2 147 483 648** |
| 4 | int.MaxValue = 2 147 483 647 | 900 000 | long.MaxValue | 900 000 | **−4** |

These match the team lead's arithmetic in §2 of the contract (rows 1–3 exactly; row 4 `int.MaxValue`
gives `4·int.MaxValue mod 2^32 = −4`, which is likewise negative — same failure class).

RED run: **5 failed / 6 passed / 11 total** on the `ComputeStartCapacity` filter. The 5 failures were
the 4 `HeuristicExceedsIntMaxInt_ReturnsMaxBlock` cases plus the `ResultAlwaysWithinIntRange` invariant
fact. Cases 5–10 (defensive normalisation + normal arithmetic, no overflow) passed even with the
defect present, as expected.

## 3. Phase 2 GREEN (add fallback branch + MINOR-5)

Added the fallback (`if (capacity > int.MaxValue) capacity = maxBlock;`) plus the defensive
`if (capacity < 0) capacity = 0;` (§4.1). Re-ran → **GREEN: 11 passed / 0 failed / 11 total**.

Also applied MINOR-5:
- `:113` typo `превынил` → `превысил`.
- Added one line to the `OutputLimitExceededException` comment stating the three exception types are
  independent (all derive directly from `Exception`), so the catch order in `DecodeBounded` is for
  readability only and reordering changes nothing. No catch block reordered; no other comment touched.

## 4. Verification (order step §6.5–6.9)

| Check | Result |
|---|---|
| Targeted regression `BZip2\|Bzip2\|SevenZipFolderDecoder` | **279 passed / 0 skipped / 279** (existing BZip2 + SEC-012b folder tests green without edits) |
| Full `Lzma.Core.Tests` | **1889 passed / 5 skipped / 1894** |
| `Lzma.Ui.Tests` | **239 passed / 0 skipped / 239** |
| `dotnet build -c Release -t:Rebuild` | **0 errors / 67 warnings** (≤ 67; 0 warnings in the two changed files) |
| `git status --short` | exactly two files modified |
| `git diff --numstat` | `37/8` prod, `50/0` tests; no deletions in tests |

Full-run delta: baseline 1883 → 1894 = **+11 new test cases** (Theory 4 cases + Theory 4 cases +
Theory 2 cases + Fact 1 = 11). Skipped count unchanged at 5 (no `[Skip]` added). `CheckForOverflowUnderflow`
not enabled.

## 5. Acceptance criteria vs. result

- Narrowing cannot produce negative/zero length on the public path; fallback is `maxBlock`, not
  `Array.MaxLength`/`int.MaxValue` (team lead's design per §4). ✓
- Regression pinned by permanent pure-arithmetic tests that allocate nothing (no buffer, no disk, no
  wall-clock). ✓
- Public API unchanged; exactly one new `internal static` method. ✓
- RED with actual values (§2), GREEN (§3), both recorded. ✓
- Existing BZip2 + SEC-012b folder tests green without edits; full run stated and explained; UI
  239/0/0; rebuild 0 errors / ≤ 67 warnings. ✓
- MINOR-5 typo fixed and catch-order comment corrected, no reorder. ✓

## 6. Next action

None within this contract. The task is self-contained and not committed. If the team lead wishes to
close SEC-012, a follow-up step would wire this into the security-remediation plan state and update
`docs/plans/*` honesty markers.
