# SEC-016 — autonomous contract: cap the data-driven dictionary size in the public LZMA-Alone decoder

> Source: finding **m5** of the branch review `.agent/reports/BRANCH_REVIEW_phase-C.md`
> (public codec APIs have no limit; LZMA-Alone OOMs on a 29-byte input). The owner decided on
> 2026-11-19 to fix the code, and on 2026-11-28 confirmed the boundary after the team lead read the
> original SDK in `vendor/lzma-sdk`:
>
> - **data-driven sizes** (values that come from the archive/stream) → apply OUR limit
>   `MaxCodecBufferBytes = 1 GiB`, result `NotSupported`, consistent with RES-003 already shipped in
>   the 7z routes;
> - **caller-provided sizes** (`LzmaDecoder(props, int dictionarySize)`,
>   `Lzma2Decoder.DecodeToArray(..., int dictionarySize, ...)`) → **follow the original: no cap**,
>   allocate what was asked, document that the caller owns the choice.
>
> **The lower clamp to 4096 (`LZMA_DIC_MIN`) that was discussed is NOT part of this step — it was
> withdrawn after an experiment proved it unnecessary. See §3.3. Do not implement it.**
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of new tests
> in **English**; messages to the owner in chat in **Russian**; production comments in **Russian**,
> given verbatim below.
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests, on a failing
> existing test revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/SEC016_EXECUTOR_REPORT.md`.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     d954a97
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1890 passed / 5 skipped / 1895
          Lzma.Ui.Tests   → 239 / 0 / 0
Line numbers taken at HEAD d954a97; re-check by grep before every edit.
```

## 2. Allowlist (exactly two files)

```text
src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs
tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs
```

Do **not** touch `LzmaAloneHeader.cs` (its `ReadResult` enum has only `Ok / NeedMoreInput /
InvalidData` — extending a public enum is forbidden), `LzmaDecoder.cs`, `LzmaDictionary.cs`,
`Lzma2*`, `SevenZipMemoryPolicy.cs`, or any 7z file. The policy constant is `internal` in the same
assembly, so it is reachable by full qualification without a new `using`.

## 3. Background

### 3.1 The defect

`LzmaAloneIncrementalDecoder.Decode` parses the 13-byte header and then allocates the decoder:

```text
:110   if (LzmaAloneHeader.TryRead(...) != ReadResult.Ok) → InvalidData
:126   if (header.DictionarySize == 0)                    → InvalidData
:133   if (header.DictionarySize > int.MaxValue)          → NotSupported
:140   if (header.UncompressedSize > long.MaxValue)       → NotSupported
:147   _decoder = new LzmaDecoder(header.Properties, header.DictionarySize);   ← allocation from data
```

`LzmaAloneHeader.TryRead` (`LzmaAloneHeader.cs:92-94`) only rejects `dict == 0 || dict > int.MaxValue`.
There is no policy cap, so a **29-byte** input declaring dictionary `0x7FFFFFFF` makes
`new LzmaDecoder(...)` allocate a ~2 GiB window → `OutOfMemoryException` escapes the public API
(measured by the branch reviewer). The same malicious dictionary size is already rejected with
`NotSupported` in the 7z routes by RES-003 (`SevenZipFolderDecoder.cs`, C5a/C5b) — the inconsistency
is what this step removes.

### 3.2 What the original SDK does (read by the team lead, cited for the record)

- `vendor/lzma-sdk/25.01/C/LzmaDec.c:1258-1280` `LzmaProps_Decode`: only a **lower** clamp
  (`dicSize < LZMA_DIC_MIN → LZMA_DIC_MIN`, `LZMA_DIC_MIN = 1 << 12`, `:171`); **no upper cap**;
  props byte `d >= 225` → `SZ_ERROR_UNSUPPORTED`. Identical in 24.09 (verified by diff).
- `C/LzmaDec.c:1308-1336` `LzmaDec_Allocate`: allocates the **full** dictionary rounded up
  (mask 4 KiB / 1 MiB / 4 MiB by size); allocation failure → `SZ_ERROR_MEM`. No pre-validation cap.
- `CS/7zip/Compress/LZMA/LzmaDecoder.cs:167-176`: `blockSize = Math.Max(dicSizeCheck, 1 << 12)` →
  `m_OutWindow.Create(blockSize)`; no upper cap.
- The "1 GB" in `Lzma86.h:33` / `LzmaLib.h:61` is the documented **encoder** maximum for the
  convenience API, not a decoder check. `(UInt32)1 << 30` in `7zArcIn.c:1166` is `numFoldersMax`
  (a **count** of folders, checked at `:661`), not a byte limit.

So our 1 GiB cap is **stricter than the original** — a deliberate, owner-approved deviation because
this library opens untrusted archives. It must be described that way in the doc-tail, not as a
format property.

### 3.3 Why the lower clamp was withdrawn (do not implement it)

The team lead initially proposed adding the original's lower clamp to 4096, assuming our decoder
might falsely reject legitimate streams with a tiny dictionary. **An experiment disproved that.**
A scratch console probe outside the repository (created and deleted by the team lead, referencing
`artifacts/bin/Lzma.Core/release/Lzma.Core.dll`) round-tripped 4096 bytes of data through
`LzmaAloneEncoder.Encode` + `LzmaAloneIncrementalDecoder.Decode` for dictionary sizes
**16, 64, 100, 1000, 4095, 4096, 65536** — every case returned `Finished` with byte-identical output.

Our `LzmaDictionary` is a ring buffer that works at any size ≥ 1 (its own unit tests use sizes 4 and
8), so there is no false-rejection defect. Adding the clamp would also **relax** distance validation
(our checks go through `_dictionary.TryGetByteBack`, which is bounded by the buffer size), making us
less strict than the original for declared sizes below 4096. Project rule: do not change green code
without a proven defect. **The clamp is therefore dropped, and the owner will be told.**

## 4. The fix (code verbatim)

Insert one policy check **after** the existing `header.DictionarySize > int.MaxValue` block
(ends around `:137`) and **before** the `header.UncompressedSize > long.MaxValue` block, i.e. among
the other header validations and definitely before `new LzmaDecoder(...)` at `:147`:

```csharp
      // SEC-016: размер словаря пришёл из данных, поэтому действует наш предел буфера кодека
      // (RES-003, 1 ГиБ) — тот же, что уже применяется в 7z-маршрутах до входа в кодек. Оригинал
      // LZMA SDK верхнего предела не имеет (LzmaDec.c LzmaProps_Decode клампит только снизу),
      // поэтому это наше осознанное отклонение: библиотека открывает недоверенные архивы, и
      // словарь 0x7FFFFFFF в заголовке на 29 байт не должен приводить к аллокации 2 ГиБ и
      // OutOfMemoryException наружу из публичного API. Размер, который явно передаёт вызывающий
      // в LzmaDecoder/Lzma2Decoder, этим пределом НЕ ограничивается — там выбор потребителя.
      if (header.DictionarySize > Lzma.Core.SevenZip.SevenZipMemoryPolicy.MaxCodecBufferBytes)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.NotSupported);
      }
```

The shape (`bytesConsumed = inPos; _totalBytesRead += bytesConsumed; return SetTerminal(...)`) is
copied from the neighbouring checks on purpose — keep it identical so terminal-state semantics do
not change. `MaxCodecBufferBytes` is `long` (1 GiB) and `header.DictionarySize` is `int`, so the
comparison needs no cast. No new constant, no new enum value, no public API change.

Do not change anything else in the file.

## 5. Tests (add to `LzmaAloneIncrementalDecoder.Tests.cs`)

Existing tests and helpers must not be modified. **Important trap:** the existing helper
`BuildLzmaAloneLiteralOnly(props, dictionarySize, plain)` constructs `new LzmaEncoder(props,
dictionarySize)`, which **allocates the dictionary** — calling it with a huge dictionary size would
OOM inside the test itself. For the oversized cases build the header **without** the encoder:

```csharp
var header = new LzmaAloneHeader(props, dictionarySize: unchecked((int)0x7FFFFFFF), uncompressedSize: 0UL);
Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
Assert.True(header.TryWrite(headerBytes, out _));
// плюс несколько байтов payload (например 5 нулей) — аллокации словаря не происходит
```

`LzmaAloneHeader` is a struct and `TryWrite` only writes 13 bytes, so this is allocation-free.

### 5.1 RED test (the m5 bomb)

Input: 13-byte header declaring dictionary `0x7FFFFFFF` (2 147 483 647) and `uncompressedSize = 0`,
plus a few payload bytes. Feed it to `Decode` and measure the allocation delta around the call
(`GC.GetAllocatedBytesForCurrentThread()`).

- Assertions AFTER the fix: result `NotSupported`, and allocation delta **< 1 MiB**.
- **RED BEFORE the fix:** `OutOfMemoryException` escapes, or (if the machine cannot allocate) a huge
  delta. Record the actual outcome. The test must assert only post-fix behaviour so it stays stable
  on CI machines with different free memory.
- Note: with `uncompressedSize = 0` the decoder would otherwise finish immediately after allocating
  the window — the allocation happens at `:147` before that, which is exactly the defect.

### 5.2 Boundary pair (discriminates `>` vs `>=`)

- dictionary exactly `1 GiB` (`1 << 30`) → **not** `NotSupported` from the new check. Build the header
  with `uncompressedSize = 0` so no real decoding is needed; the expected result is `Finished`
  (empty output). **Warning:** this case still allocates a 1 GiB window at `:147`, so it is a HEAVY
  test. Do **not** add it as a permanent always-run test. Instead assert the boundary through the
  cheap case below and record in the report that the exact-1-GiB case was verified by reading the
  comparison (`>` not `>=`) — or, if you can verify it without a 1 GiB allocation, do so and explain.
- dictionary `1 GiB + 1` (`(1 << 30) + 1`) → `NotSupported`, delta < 1 MiB. Cheap, permanent.
- dictionary `0x7FFFFFFF` → covered by §5.1.

### 5.3 Positive control (cheap)

A normal small dictionary (e.g. 4096 or 65536) with a real round-trip must still work. The existing
tests `Decode_RoundTrip_OneShot_ДаетТочныйРезультат` and
`Decode_РаботаетПриПотоковойПодаче_КрошечнымиКусками` already cover this and must stay green without
edits — cite them in the report instead of duplicating. Add one cheap test only if you need a
streamed-feed case for the new refusal (header split across tiny chunks still ends in
`NotSupported`, not in a wrong code).

### 5.4 Small dictionaries stay accepted (guards against an accidental clamp)

One cheap test: dictionary **16** with a real round-trip (encode with `LzmaAloneEncoder.Encode`,
decode, compare bytes) → `Finished`, output identical. This pins the fact established by the team
lead's experiment (§3.3) and would fail if someone later added a lower clamp that breaks tiny
dictionaries. Keep the payload small (a few hundred bytes) so the test is cheap.

New tests: 3–4. Expected full run: **1893 / 5 / 1898** … **1894 / 5 / 1899**; state the actual number.

### 5.5 Prohibitions

No allocation of hundreds of megabytes or gigabytes in any permanent test (the exact-1-GiB boundary
case is explicitly excluded from permanent tests, §5.2). No disk, no UNC paths, no wall-clock
assertions. Do not modify existing tests or helpers. Do not add other files. Do not weaken assertions.

## 6. Order of work (each item is a fact for the report)

1. Read `LzmaAloneIncrementalDecoder.cs` around `:100-160` (header validations and the allocation),
   `LzmaAloneHeader.cs:78-103` (what the parser already rejects), and
   `SevenZipMemoryPolicy.cs` (`MaxCodecBufferBytes`). Read §3.2–§3.3 of this contract.
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (the `--no-build` trap is in
   `tasks/C3D_SPEC_PACK.md` §7), run `LzmaAlone*` and record the number.
3. Write the tests (§5.1, §5.2 cheap half, §5.4) and take RED **before** the fix: record the actual
   exception or delta. If RED cannot be reproduced, return `BLOCKED` with facts.
4. Apply §4 → tests GREEN; existing tests green without edits.
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~LzmaAlone|FullyQualifiedName~Lzma1|FullyQualifiedName~Lzma2"`
6. Full run `dotnet test tests/Lzma.Core.Tests -c Release`.
7. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
8. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
9. `git status --short`, `git diff --numstat` → exactly two allowlist files; the production diff
   contains only the new check block.
10. Report `.agent/reports/SEC016_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit,
    do NOT push.

## 7. Acceptance criteria (team lead)

- The cap is applied to the **data-driven** path only, before `new LzmaDecoder(...)`; the terminal
  shape matches the neighbouring checks; result `NotSupported`; no new constant, no enum change,
  no public API change.
- Caller-provided paths (`LzmaDecoder`, `Lzma2Decoder`) are **untouched** — verify by
  `git diff --name-only` and by grep that no cap was added there.
- No lower clamp was added anywhere (`LzmaDictionary.cs`, `LzmaDecoder.cs` unchanged).
- RED recorded with the actual exception/delta; the bomb input no longer allocates.
- Small dictionaries (16 bytes) still round-trip — the §5.4 test is green.
- Existing tests green without edits; full run number stated; UI 239 / 0 / 0; rebuild 0 errors /
  ≤ 67 warnings; `CheckForOverflowUnderflow` not enabled; no permanent test allocates ≥ 1 GiB.

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere", and do not
describe the 1 GiB cap as a property of the LZMA format or of the original SDK — it is our own
stricter policy. Acceptable: "the data-driven dictionary size is capped by our codec-buffer policy",
"caller-provided sizes remain the caller's choice, as in the original SDK".
