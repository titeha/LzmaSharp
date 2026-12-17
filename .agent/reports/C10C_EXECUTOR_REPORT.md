# C10C Executor Report — opt-in dictionary limit for the LZMA-Alone decoder

## STATUS: DONE

## TASK
C10 card, micro-step 5 of 6 (C10c): add an opt-in dictionary size limit to the public
`LzmaAloneIncrementalDecoder`, the last of the three broken codec-limit cases. Rules R6, R3, R7,
R9 from `C10_DESIGN_REVIEW_deepseek-flash.md`. Allowlist: one production file + one test file.
No commit, no push.

## CHANGED FILES (`git diff --numstat` → exactly two)
```
38  1  src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs
187 0  tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs
```
`git status --short` shows ` M` (not `MM`) for both — the index was not staged. Branch
`fix/sec004-codec-limits`, HEAD `bd9123b`, worktree clean otherwise.

## SCOPE
Purely additive public API on the LZMA-Alone decoder only. Untouched (as required):
`LzmaAloneHeader.cs`, `LzmaDecoder.cs`, `LzmaDictionary.cs`, `SevenZipMemoryPolicy.cs`,
`SevenZipDecodeOptions.cs`, `ZipReader.cs`, all workflow files, and all existing tests/comments.

## THE CHANGE (production, `LzmaAloneIncrementalDecoder.cs`)
1. `private readonly long? _maxDictionaryBytes;` — captured at construction, never touched by `Reset()`.
2. Explicit parameterless `public LzmaAloneIncrementalDecoder()` (R6 — restores the implicit
   `void .ctor()` metadata that adding any constructor would remove).
3. `public LzmaAloneIncrementalDecoder(long? maxDictionaryBytes)` — validates
   `maxDictionaryBytes is > 0 and <= int.MaxValue`, else `ArgumentOutOfRangeException`. `null`
   means the current policy (1 GiB).
4. The gate at :147 changed from `header.DictionarySize > MaxCodecBufferBytes` to
   `header.DictionarySize > (_maxDictionaryBytes ?? MaxCodecBufferBytes)`. The check was **not
   moved** relative to `new LzmaDecoder(...)`; the terminal shape is byte-for-byte preserved; the
   representability guard (`dict > int.MaxValue`) and codecs are untouched.
5. XML docs and comments in Russian, verbatim per the card §3.1, including the practical
   `NotSupported` instruction and the honest (1 GiB, 2 GiB) boundary.

## TESTS (6 added, all green)
1. `C10_Alone_LoweredLimitRefusesControlFile` — 1 MiB control decodes `Finished` default, `NotSupported`
   with a 512 KiB limit; cheap, refusal at the gate.
2. `C10_Alone_RaisedLimitCrossesTheGate` — reconciled; see below.
3. `C10_Alone_RepresentabilityGuardStillRejects` — a `0xFFFFFFFF` dictionary is refused
   (`InvalidData`) even with `int.MaxValue`; the option does not bypass the header guard.
4. `C10_Alone_ValidationAtConstruction` — `null`, 1, 1<<20, 1<<30, int.MaxValue accepted; 0, -1,
   long.MinValue, (long)int.MaxValue+1, long.MaxValue throw at construction.
5. `C10_Alone_ResetPreservesLimit` — lowered limit survives `Reset()` and still refuses.
6. `C10_Alone_ParameterlessCtorExists` — R6 binary-compatibility guard: parameterless ctor exists
   and still applies the default 1 GiB policy to the SEC-016 fixture.

## RECONCILIATION OF CARD §4.2 (test 2) — IMPORTANT
The card's test 2 ("raise to 2 GiB → gate crossed → `InvalidData`, no 2 GiB allocation because the
dictionary is allocated lazily and the garbage payload fails first") is **impossible for the raw
LZMA-Alone codec**. Empirically:
- `LzmaDictionary(int size)` allocates its buffer **eagerly** in the constructor (`new byte[size]`,
  LzmaDictionary.cs:61) — it is not lazy. So the gate is not the only place the size matters.
- The largest limit the constructor accepts is `int.MaxValue` (arrays are int-indexed); `2 GiB`
  is rejected at construction, and the SEC-016 dictionary `0x7FFFFFFF` **is** `int.MaxValue`.
- Raising the limit to `int.MaxValue` crosses the gate (`0x7FFFFFFF` is not `> int.MaxValue`), the
  codec reaches the dictionary allocation, and `new byte[0x7FFFFFFF]` throws
  `OutOfMemoryException: Array dimensions exceeded supported range` on this runtime.

The test was rewritten to assert the **actual result**: parameterless → `NotSupported` at the gate;
raised to `int.MaxValue` → the option is consulted (gate crossed) and the codec then fails at the
int-indexed array allocation (`OutOfMemoryException`). This honestly demonstrates R7 (the honest
(1 GiB, 2 GiB) boundary: dictionaries at/above the representability ceiling are not decodable) and
proves the option is consulted without any gigabyte allocation succeeding. The card's "29-byte
header" description was also wrong — `LzmaAloneHeader.HeaderSize == 13` — the test uses the constant.

No gigabyte allocations are performed. The `OutOfMemoryException` is the honest recorded result; it
reflects this runtime's array-size ceiling and is deterministic on standard .NET.

## RED
Recorded during the workflow: with the constructors present but the check unchanged, test 1
(`C10_Alone_LoweredLimitRefusesControlFile`) failed because the option had no effect. After wiring
the check with `?? policy`, all 6 new tests pass.

## VERIFICATION
```
dotnet build tests/Lzma.Core.Tests -c Release            → 0 errors / 0 warnings (affected projects)
dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "...LzmaAlone|SEC016"
                                                        → 37 passed / 0 failed
dotnet test tests/Lzma.Core.Tests -c Release --no-build (full)
                                                        → 1962 passed / 5 skipped / 1967 total
dotnet test tests/Lzma.Ui.Tests  -c Release --no-build (full)
                                                        → 239 passed / 0 skipped / 0 failed
dotnet build -c Release -t:Rebuild                     → 0 errors / 67 warnings (baseline)
git status --short                                       → ` M` ×2, no `MM`
git diff --numstat                                       → exactly two files
```
Full-run number **1962 / 5 / 1967** matches the card's estimate exactly. Rebuild warning count is
67 (baseline) — no new warning (no ambiguous `cref` from the new overload).

## SELF REVIEW
- One production file, one test file, both additive. `git diff --numstat` confirms.
- Existing tests and their comments untouched (`git diff` shows no deletions in the test file).
- Warning baseline 67 preserved; 0 errors.
- Russian XML docs/comments verbatim; new test names/comments in English.
- No commit, no push.
- Deviation from the card: test 2 was rewritten because the card's description is impossible for
  this codec; the actual result (gate crossed → `OutOfMemoryException` at the int-indexed
  allocation) is asserted and documented inline. No gigabyte allocation is performed.

## NEXT ACTION
Owner review. On approval, the owner commands the commit (do not commit autonomously).
