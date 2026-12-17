# C10c — autonomous contract: opt-in dictionary limit for the public LZMA-Alone decoder

> Card C10, micro-step 5 of 6. C10a1–C10a3 made both 7z options live; C10b made the ZIP in-memory
> option live. This step adds the LZMA-Alone option — the last of the three broken cases.
> Design rules **R6, R3, R7, R9** of `.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`.
>
> **R6 is a binary-compatibility trap:** the class has an **implicit** parameterless constructor today.
> Adding ANY constructor removes it. You MUST declare `public LzmaAloneIncrementalDecoder()` explicitly
> with the same metadata signature (`void .ctor()`) so existing compiled consumers keep working.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests in
> **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat in
> **Russian**; production comments/XML docs in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests,
> on an unexpected failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C10C_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>`, verify `git status --short` shows ` M` not `MM`. Build the TEST project
> before `dotnet test --no-build`; check the build error count before trusting green. **Warning baseline
> is 67** — a new warning is a defect signal (in C10b an additive overload produced CS0419 in another
> file's XML doc; check for ambiguous `cref` references to anything you add an overload to).
> Verify `git diff --numstat` before reporting done.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     bd9123b
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1956 passed / 5 skipped / 1961
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (one production file, one test file)

```text
src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs
tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs
```

Do not touch `LzmaAloneHeader.cs` (its `dict > int.MaxValue` guard stays), `LzmaDecoder.cs`,
`LzmaDictionary.cs`, `SevenZipMemoryPolicy.cs`, `SevenZipDecodeOptions.cs`, `ZipReader.cs`, or any
workflow file. **Purely additive public API.**

## 3. The change

### 3.1 Two constructors (R6)

```csharp
  private readonly long? _maxDictionaryBytes;

  /// <summary>
  /// Создаёт декодер с действующей политикой предела словаря (1 ГиБ).
  /// </summary>
  public LzmaAloneIncrementalDecoder()
  {
  }

  /// <summary>
  /// Создаёт декодер с явным пределом размера словаря, байт.
  /// </summary>
  /// <param name="maxDictionaryBytes">
  /// Предел одной аллокации словаря. <see langword="null"/> — действующая политика (1 ГиБ).
  /// Значение должно быть больше нуля и не больше <see cref="int.MaxValue"/>.
  /// </param>
  /// <remarks>
  /// Если легитимный большой .lzma возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Восстанавливаются словари в диапазоне (1 ГиБ, 2 ГиБ): словарь 2 ГиБ и больше отклоняется
  /// независимо от этой опции guard'ом представимости в заголовке, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному заголовку для этого значения. Предел фиксируется при создании и не сбрасывается
  /// методом <see cref="Reset"/>.
  /// </remarks>
  public LzmaAloneIncrementalDecoder(long? maxDictionaryBytes)
  {
    if (maxDictionaryBytes is <= 0 or > int.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(maxDictionaryBytes), maxDictionaryBytes,
        "Предел словаря должен быть больше нуля и не больше int.MaxValue.");

    _maxDictionaryBytes = maxDictionaryBytes;
  }
```

The parameterless ctor must be **explicit and empty** (no optional parameter on it — that would be
binary-breaking). The limit is a `readonly` field captured at construction.

### 3.2 `Reset()` must not touch the limit

`Reset()` (`:57-70`) clears header/decoder/terminal/counters. **Do not add `_maxDictionaryBytes = …`
there** — the limit is a construction-time choice and survives reset. Add a test for it (§4.5).

### 3.3 Wire the check

At `:147` replace

```csharp
      if (header.DictionarySize > Lzma.Core.SevenZip.SevenZipMemoryPolicy.MaxCodecBufferBytes)
```

with

```csharp
      // C10: предел словаря с учётом явной опции вызывающего; null — действующая политика.
      if (header.DictionarySize > (_maxDictionaryBytes
            ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.MaxCodecBufferBytes))
```

Keep the surrounding comment block (it records why the cap exists and that caller-provided codec sizes
are deliberately unlimited). Keep the terminal shape (`bytesConsumed = inPos; _totalBytesRead += …;
return SetTerminal(NotSupported);`) exactly. **Do not move the check** relative to
`new LzmaDecoder(...)`, and do not push the limit into `LzmaDecoder`.

`LzmaAloneHeader.TryRead` keeps its own `dict == 0 || dict > int.MaxValue` guard — the option must not
bypass representability.

## 4. Tests (add to `LzmaAloneIncrementalDecoder.Tests.cs`)

Existing tests must not be modified. Reuse the existing control-file and garbage fixtures.

1. `C10_Alone_LoweredLimitRefusesControlFile` — a control file with a small dictionary (e.g. 1 MiB) that
   decodes `Finished` with `new LzmaAloneIncrementalDecoder()`; with
   `new LzmaAloneIncrementalDecoder(512 << 10)` → `NotSupported`. Cheap, no large allocation.
2. `C10_Alone_RaisedLimitRestoresRefusal` — the existing SEC-016 garbage fixture (29-byte header,
   dictionary `0x7FFFFFFF`, garbage payload): parameterless → `NotSupported`; with
   `maxDictionaryBytes = 2 GiB` → the gate is crossed and the result becomes `InvalidData` (the payload
   is rejected). **No 2 GiB allocation happens** because the dictionary is allocated lazily inside the
   codec and the garbage payload fails first — verify and record the actual result.
3. `C10_Alone_RepresentabilityGuardStillRejects` — a header declaring a dictionary > `int.MaxValue`
   (e.g. `0xFFFFFFFF`) is still refused even with a large `maxDictionaryBytes`; the option does not
   bypass the header guard.
4. `C10_Alone_Validation` — `null` accepted; valid values (1, 1<<20, 1L<<30, int.MaxValue) accepted;
   0, −1, long.MinValue, (long)int.MaxValue + 1, long.MaxValue throw `ArgumentOutOfRangeException`
   **at construction**.
5. `C10_Alone_ResetPreservesLimit` — construct with a lowered limit, decode/refuse, `Reset()`, then
   decode the same control file again → still `NotSupported` (the limit survived reset).
6. `C10_Alone_ParameterlessCtorExists` — `new LzmaAloneIncrementalDecoder()` compiles and behaves
   exactly as before (binary-compatibility guard for R6). Assert the default policy still refuses the
   oversized-dictionary garbage fixture.

New tests: 6. Expected full run: state the actual number (estimate **1962 / 5 / 1967** …
**1966 / 5 / 1971**).

**RED:** take it before wiring — with the ctor present but the check unchanged, test 1 fails because the
option has no effect. Record actual results.

**Prohibitions:** no gigabyte allocations; no UNC paths; no wall-clock assertions; do not modify existing
tests or their comments; no files outside the allowlist.

## 5. Order of work

1. Read `LzmaAloneIncrementalDecoder.cs` (ctors, `Reset`, the check at `:147`, `SetTerminal`) and
   `LzmaAloneHeader.TryRead`. Read the existing test file's fixtures. Read R6/R3/R7/R9 of the design
   review. **Re-read the language rule.**
2. Baseline: build the TEST project, run `LzmaAlone*`, record.
3. Write the tests, take RED before wiring, record actual results.
4. Add the two ctors, wire the check, keep `Reset` untouched (§3).
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~LzmaAlone|FullyQualifiedName~Lzma1|FullyQualifiedName~SEC016"`
   — all existing tests green **without edits**.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings. If a new warning
   appears (e.g. an ambiguous `cref` elsewhere), report it — do not silently leave it.
7. `git status --short` (` M`), `git diff --numstat` → exactly two files.
8. Report `.agent/reports/C10C_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- Explicit parameterless ctor preserved (R6); new overload validates at construction; limit is
  `readonly` and survives `Reset()`.
- Check wired with `?? policy`; not moved; header representability guard intact; codecs untouched.
- RED recorded; existing tests green without edits; full run number stated; UI 239/0/0; rebuild 0/67.
- XML docs in Russian with the practical `NotSupported` instruction and the honest (1 GiB, 2 GiB) boundary.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
dictionaries ≥ 2 GiB are restored. After this step all three broken cases have a supported opt-in path —
say so only with the (1 GiB, 2 GiB) qualification.
