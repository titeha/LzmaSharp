# C10a2 — autonomous contract: policy resolvers + the two RES-002 sites + the public BCJ2 overload

> Card C10, micro-step 2 of 6. Design verdict SOUND_WITH_CHANGES
> (`.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`), rules **R2, R3, R5** and blocking flaw **B2**.
> C10a1 (`eaeb706`) added the two `init`-only properties with validation; they are still ignored by the
> decoder. **This step wires the two declared-unpack (RES-002) sites only.** The seven codec-buffer
> sites are C10a3 — do not touch them here.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests in
> **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat in
> **Russian**; production comments/XML docs in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests,
> on an unexpected failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C10A2_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>`, verify `git status --short` shows ` M` not `MM`. Build the TEST project
> before `dotnet test --no-build`; check the build error count before trusting green. **Warning baseline
> is 67**; a new warning is a defect signal.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     eaeb706
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1935 passed / 5 skipped / 1940
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (two production files, one test file)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs
```

Do not touch `SevenZipDecodeOptions.cs` (C10a1 accepted), the codec-buffer checks
(`:94`, `:215`, `:793`, `:1029`, `:1121`, `:1693`, `:1752`), `ZipReader.cs`,
`LzmaAloneIncrementalDecoder.cs`, any codec, or any workflow file. **Purely additive public API.**

## 3. The change

### 3.1 Two internal resolvers in `SevenZipMemoryPolicy`

```csharp
  /// <summary>
  /// C10: предел заявленного распакованного объёма folder'а с учётом явной опции вызывающего.
  /// null в опции — действующая политика; заданное значение ЗАМЕНЯЕТ вычисленный предел
  /// (ветвь усиления не применяется).
  /// </summary>
  internal static long ResolveMaxUnpackBytes(long packedLength, SevenZipDecodeOptions options)
    => options.MaxInMemoryFolderUnpackBytes ?? GetMaxUnpackBytes(packedLength);

  /// <summary>
  /// C10: предел одной аллокации буфера кодека с учётом явной опции вызывающего.
  /// null в опции — действующая политика (1 ГиБ). Подключается к точкам проверки в C10a3.
  /// </summary>
  internal static long ResolveMaxCodecBufferBytes(SevenZipDecodeOptions options)
    => options.MaxCodecBufferBytes ?? MaxCodecBufferBytes;
```

Add `ResolveMaxCodecBufferBytes` now even though its call sites come in C10a3 — it is one line and keeps
the policy surface in one step. Do not change `GetMaxUnpackBytes`, `FloorBytes`, `CapBytes`,
`Amplification` or `MaxCodecBufferBytes`.

### 3.2 B2 — additive public overload for the BCJ2 entry point

`TryDecodeBcj2InputStreamsToArrays` (`:1422`) is **public** and has no `options` parameter, yet it
contains the RES-002 check at `:1462`. Without a new overload, a consumer setting
`MaxInMemoryFolderUnpackBytes` would still get `NotSupported` for the BCJ2 shape
(`-m0=BCJ2 -m1=LZMA2:d1536m`, typical for large executables) — a silent partial restore.

Add a new overload taking `SevenZipDecodeOptions options`; keep the existing 4-argument overload as a
one-line delegation with `SevenZipDecodeOptions.Default` (purely additive; the existing test at
`SevenZipFolderDecoder.Tests.cs:1389` stays valid):

```csharp
  public static SevenZipFolderDecodeResult TryDecodeBcj2InputStreamsToArrays(
      SevenZipStreamsInfo streamsInfo,
      ReadOnlySpan<byte> packedStreams,
      int folderIndex,
      out byte[][] decodedInputStreams)
    => TryDecodeBcj2InputStreamsToArrays(streamsInfo, packedStreams, folderIndex,
        SevenZipDecodeOptions.Default, out decodedInputStreams);

  public static SevenZipFolderDecodeResult TryDecodeBcj2InputStreamsToArrays(
      SevenZipStreamsInfo streamsInfo,
      ReadOnlySpan<byte> packedStreams,
      int folderIndex,
      SevenZipDecodeOptions options,
      out byte[][] decodedInputStreams)
  {
    ArgumentNullException.ThrowIfNull(options);
    ... существующее тело ...
  }
```

Follow the library convention: **non-nullable** options parameter + `ArgumentNullException.ThrowIfNull`
(as in `SevenZipArchiveDecoder.cs:103/178/669/773/1494`). Move the existing body into the new overload;
the old one becomes the delegation.

### 3.3 Wire the two RES-002 sites

- `:434` (inside `DecodeFolderToArray`, `options` already in scope):
  `SevenZipMemoryPolicy.GetMaxUnpackBytes(packedStreams.Length)`
  → `SevenZipMemoryPolicy.ResolveMaxUnpackBytes(packedStreams.Length, options)`.
- `:1462` (inside the BCJ2 method): same replacement with the `options` parameter of the new overload.
- `:450` — the call from `DecodeFolderToArray` must pass `options` to the **new** overload, otherwise the
  option never reaches the BCJ2 path.

**Do not move any check** relative to the allocation it guards, and do not push limits into the codecs
(`LzmaDecoder`, `Lzma2Decoder`, `Ppmd7Decoder`) — SDL records that codecs and their tests were
deliberately left unchanged, and moving a check would break the `InvalidData → NotSupported` RED
discriminator the existing tests rely on.

## 4. Tests (add to `SevenZipFolderDecoderOptions.Tests.cs`)

Existing tests must not be modified. Use the **cheap pattern** from the design review: because a supplied
value *replaces* the policy in both directions, prove a site consults the override by **lowering** the
limit on an archive that decodes at `Default` — no large allocations.

1. `C10_InMemoryUnpackSite_HonoursLoweredLimit` — reuse the existing in-memory fixture shape
   (a folder with a real payload and a declared unpack sum of a few MiB, as in the C4 tests):
   `Default` → `Ok`; `MaxInMemoryFolderUnpackBytes = 1 << 20` → `NotSupported`.
2. `C10_Bcj2UnpackSite_HonoursLoweredLimit` — same shape through
   `TryDecodeBcj2InputStreamsToArrays(..., options, out _)`: `Default` → `Ok`; lowered option →
   `NotSupported`. **This is the test that catches B2 if the overload or the `:450` call is forgotten.**
3. `C10_Bcj2LegacyOverload_MatchesDefault` — the 4-argument overload and the 5-argument one with
   `Default` produce the same result and the same bytes on the same fixture.
4. `C10_Bcj2Overload_NullOptions_Throws` — `ArgumentNullException` for null options.
5. `C10_InMemoryUnpackSite_RaisedLimitRestoresRefusal` — reuse an existing refusal fixture whose declared
   sum exceeds the policy but is below a raised option: `Default` → `NotSupported`; raised option →
   the refusal moves past the policy gate (the result becomes whatever the next check yields — assert
   `NotEqual(NotSupported)` only if the fixture genuinely passes the gate; otherwise record the actual
   code and explain). Prefer a fixture with a real payload so the result is `Ok`.
6. `C10_ResolveMaxUnpackBytes_NullMeansPolicy` — unit-level: with `Default`, the resolver equals
   `GetMaxUnpackBytes(len)` for several lengths; with a supplied value it equals that value regardless
   of length (the amplification branch is bypassed).

New tests: 5–6. Expected full run: state the actual number (estimate **1941 / 5 / 1946** …
**1945 / 5 / 1950**).

**RED:** take it before wiring — with the properties present but unused, tests 1/2/5 fail because the
option has no effect. Record the actual results. If a fixture cannot be built cheaply, return `BLOCKED`
with the exact obstacle rather than allocating gigabytes.

## 5. Order of work

1. Read the design review B2/R2/R3/R5 and the site map (sites 3 and 7 are this step). Read
   `SevenZipFolderDecoder.cs:420-460` and `:1422-1470`, and the existing options test file.
   **Re-read the language rule before writing tests.**
2. Baseline: build the TEST project, run `SevenZipFolderDecoder*`, record.
3. Write the tests, take RED before wiring, record actual results.
4. Apply §3.1 → §3.2 → §3.3.
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~SevenZipDecodeOptions|FullyQualifiedName~C5A_|FullyQualifiedName~C5B_|FullyQualifiedName~C4_|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
   — all existing tests green **without edits**, including the C5A/C5B refusal tests and the BCJ2 test
   at `:1389`.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings.
7. `git status --short` (` M`), `git diff --numstat` → exactly three files.
8. Report `.agent/reports/C10A2_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- Resolvers added; `GetMaxUnpackBytes` and the constants unchanged.
- New public BCJ2 overload with non-nullable options + `ThrowIfNull`; old overload delegates with
  `Default`; `:450` passes `options`.
- Both RES-002 sites consult the resolver; **no check moved**; codecs untouched.
- Codec-buffer sites untouched (C10a3).
- RED recorded; the B2 test fails if the overload or the `:450` call is missing (verify by mutation in
  the report if feasible).
- Existing tests green without edits; full run number stated; UI 239/0/0; rebuild 0/67.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
the codec-buffer limit is configurable yet — that is C10a3. Do not claim dictionaries ≥ 2 GiB are
restored.
