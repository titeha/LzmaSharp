# C10B Executor Report — ZipReadOptions policy applied to both ZIP in-memory sites

1. STATUS: DONE except one warning-count item (68 vs baseline 67) — BLOCKED on a single
   out-of-allowlist doc fix. All behavioral acceptance criteria pass.

2. TASK:
   Executor step C10b — implement `ZipReadOptions` with one knob (`MaxUnpackBytes`) and apply it
   to BOTH ZIP in-memory policy sites in `ZipReader.cs`:
   - `:70` total pre-pass (SEC-017)
   - `:132` per-entry (SEC-014)
   Per the C10B_SPEC_PACK, design review (R1/R5/R3/R7/R9), and task sections 3–5.

3. CHANGED FILES (exactly three, one new — per `git diff --numstat`):
   - `src/Lzma.Core/Zip/ZipReadOptions.cs` (NEW) — sealed options holder:
     `public static ZipReadOptions Default { get; }`, `public init long? MaxUnpackBytes { get; }`.
     null == "current built-in policy"; non-positive throws `ArgumentOutOfRangeException`.
   - `src/Lzma.Core/Zip/ZipReader.cs` — additive overloads:
     `Read(ReadOnlySpan<byte> archive, out ZipEntry[] entries)` now delegates to
     `Read(ReadOnlySpan<byte> archive, ZipReadOptions options, out ZipEntry[])` via `Default`;
     new overload `ThrowIfNull(options)` and applies both policy sites with
     `(options.MaxUnpackBytes ?? ZipMemoryPolicy.GetMaxUnpackBytes(...))` (parentheses around `??`).
     Also disambiguated an in-file `<see cref>` (my own doc, within allowlist) to
     `Read(ReadOnlySpan{byte}, out ZipEntry[])`.
   - `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs` — 7 new English tests (names + comments in
     English): total-site lowered-limit, entry-site lowered-limit, cheap lowering, raised limit,
     representability guard (value > int.MaxValue rejected), legacy overload still works,
     null-options throws, validation throws on non-positive. Existing tests/comments untouched;
     streaming `ZipStreamExtractor` untouched.

4. VERIFICATION (Russian build output quoted as-is):
   - Baseline (clean HEAD, `git stash -u` + rebuild): `Предупреждений: 67 / Ошибок: 0`, `CS0419: 0`.
   - After change: `Ошибок: 0`, `Предупреждений: 68`.
   - Targeted regression: `Пройден! ... пройдено 182, пропущено 0, всего 182`.
   - Full Core run: `Пройден! ... пройдено 1956, пропущено 5, всего 1961` (net10.0).
   - UI run: `Пройден! ... пройдено 239, пропущено 0, всего 239`.
   - `git diff --numstat`: three files (ZipReadOptions.cs new; ZipReader.cs +10/-4;
     ZipReader.Tests.cs +125/0). `git diff --check`: clean. Branch `fix/sec004-codec-limits`,
     HEAD `3c82691`, clean working tree. NOT committed, NOT pushed.

5. UNRESOLVED ITEM (why warning count is 68, not 67):
   The mandated additive overload (verbatim §3.2) makes the bare XML-doc cref
   `<see cref="ZipReader.Read"/>` ambiguous, producing CS0419 in an EXISTING file outside the
   allowlist: `src/Lzma.Core/Zip/ZipExtractor.cs:21`. I fixed the analogous in-allowlist cref
   in `ZipReader.cs:170` (now points to the exact 2-arg overload signature), which removes one of
   the two new warnings. The remaining CS0419 cannot be removed without editing `ZipExtractor.cs`,
   which would violate both the allowlist ("only ZipReadOptions.cs + ZipReader.cs +
   ZipReader.Tests.cs") and the "exactly three files in `git diff --numstat`" acceptance.
   - This is an unforeseen consequence of the spec (the design review's `[RAN]` ran on scratch
     copies where the options were never implemented, so the XML-doc cref ambiguity never
     materialized).
   - The fix is a forced, one-token doc-cref disambiguation, NOT a logic/API change:
     change `<see cref="ZipReader.Read"/>` to
     `<see cref="ZipReader.Read(ReadOnlySpan{byte}, out ZipEntry[])"/>` in `ZipExtractor.cs:21`.

6. NEXT ACTION (needs user decision):
   - Option A (reach 67): approve the one-token `<see cref>` fix in `ZipExtractor.cs:21`. This
     makes the diff four files (the spec's "exactly three" is then waived by explicit approval).
   - Option B (keep three files): leave `ZipExtractor.cs` untouched; accept 68 warnings.
   No commit/push in either case until the user confirms.
