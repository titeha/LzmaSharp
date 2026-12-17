# C10a1 — autonomous contract: public opt-in limit properties on SevenZipDecodeOptions (surface + validation only)

> Card C10, micro-step 1 of 6 (split per rule R10 of the design review). Design verdict:
> **SOUND_WITH_CHANGES** (`.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`).
> Owner decision 2026-12-08: **C10 before the release**, principle "do not break what works".
> Approved approach В1 (owner 2026-10-12): additive init-only properties, default = current policy.
>
> **This step adds the API surface and its validation ONLY.** No policy check is wired yet — that is
> C10a2/C10a3. After this step the properties exist, validate, and are ignored by the decoder; every
> existing behaviour is unchanged.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests in
> **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat in
> **Russian**; production comments/XML docs in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests,
> on an unexpected failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C10A1_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>` and verify `git status --short` shows ` M`, not `MM`. Build the TEST
> project before `dotnet test --no-build` and check the build error count before trusting green.
> **Warning baseline is 67** (full-solution rebuild); a new warning is a defect signal.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     f5cdff9
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1919 passed / 5 skipped / 1924
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (exactly two files)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs
```

Do not touch `SevenZipMemoryPolicy.cs`, `SevenZipFolderDecoder.cs`, `ZipReader.cs`,
`LzmaAloneIncrementalDecoder.cs`, any workflow file, or any other file. **Purely additive**: no existing
signature, property, or enum member may change (published package — binary compatibility).

## 3. What to add (rules R3, R4, R7, R9 of the design review)

Two `init`-only nullable properties on the existing `public sealed class SevenZipDecodeOptions`.
`Default` and `WithPassword` stay exactly as they are (they never set the new properties, so the
singleton remains policy-bound).

**R3 — validation lives in the `init` accessor**, with a null-first pattern so `null` is accepted:

```csharp
  private readonly long? _maxCodecBufferBytes;

  /// <summary>
  /// Предел одной аллокации буфера кодека (словарь LZMA/LZMA2, память модели PPMd), байт.
  /// <see langword="null"/> — действующая политика (1 ГиБ).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Значение должно быть больше нуля и не больше <see cref="int.MaxValue"/> (массивы индексируются
  /// int). Восстанавливаются словари в диапазоне (1 ГиБ, 2 ГиБ): словарь 2 ГиБ и больше отклоняется
  /// независимо от этой опции guard'ом представимости, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному заголовку для этого значения.
  /// </remarks>
  public long? MaxCodecBufferBytes
  {
    get => _maxCodecBufferBytes;
    init
    {
      if (value is <= 0 or > int.MaxValue)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел буфера кодека должен быть больше нуля и не больше int.MaxValue.");

      _maxCodecBufferBytes = value;
    }
  }
```

Second property, same pattern but **no `int.MaxValue` upper bound** (it bounds a declared sum, not an
array allocation):

```csharp
  private readonly long? _maxInMemoryFolderUnpackBytes;

  /// <summary>
  /// Предел суммарного ЗАЯВЛЕННОГО распакованного объёма одного folder'а в in-memory маршруте, байт.
  /// <see langword="null"/> — действующая политика min(1 ГиБ, max(256 МиБ, 1024 × длина packed-слайса)).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Заданное значение ЗАМЕНЯЕТ вычисленный политикой предел (ветвь усиления не применяется).
  /// Значение должно быть больше нуля. Опция не снимает двух других границ: отдельный поток
  /// по-прежнему ограничен представимостью в int, а in-memory вывод накапливается по folder'ам.
  /// Подъём предела — явный выбор вызывающего и снимает соответствующую защиту для этого значения.
  /// </remarks>
  public long? MaxInMemoryFolderUnpackBytes
  {
    get => _maxInMemoryFolderUnpackBytes;
    init
    {
      if (value is <= 0)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел распакованного объёма folder'а должен быть больше нуля.");

      _maxInMemoryFolderUnpackBytes = value;
    }
  }
```

**R9 — `NotSupported` is overloaded** (unsupported method / encrypted / limit). Do **not** add an enum
member. The XML doc of each option must open with the practical instruction «если легитимный большой
архив возвращает NotSupported, поднимите этот предел явным числом» — that is the only diagnostic channel.

**R7 — honest boundary.** The option restores dictionaries in **(1 GiB, 2 GiB)** only. For LZMA2 that is
exactly properties byte 37 (`-md=1536m`); bytes 38/39 (2 GiB / 3 GiB) stay refused permanently by the
representability guards. Do not write "37–39 restored".

## 4. Tests (add to `SevenZipDecodeOptions.Tests.cs`)

Existing tests must not be modified. New tests in English:

1. `C10_Options_DefaultsAreNull` — `new SevenZipDecodeOptions()` and `SevenZipDecodeOptions.Default`
   both have `MaxCodecBufferBytes == null` and `MaxInMemoryFolderUnpackBytes == null`.
2. `C10_Options_ValidValuesAreAccepted` — theory: `MaxCodecBufferBytes` ∈ {1, 1<<20, 1L<<30, int.MaxValue};
   `MaxInMemoryFolderUnpackBytes` ∈ {1, 1<<20, 1L<<30, long.MaxValue}. Values round-trip.
3. `C10_Options_InvalidCodecBufferThrowsAtConstruction` — theory: 0, −1, long.MinValue,
   (long)int.MaxValue + 1, long.MaxValue → `ArgumentOutOfRangeException` thrown by the
   `new SevenZipDecodeOptions { MaxCodecBufferBytes = … }` expression itself.
4. `C10_Options_InvalidFolderUnpackThrowsAtConstruction` — 0, −1, long.MinValue →
   `ArgumentOutOfRangeException`; `long.MaxValue` is **accepted** (no int bound on this one).
5. `C10_Options_NullIsAccepted` — explicitly setting either property to `null` does not throw and
   reads back `null` (the null-first pattern; a naive `value.Value <= 0` would throw here).
6. `C10_Options_PasswordAndLimitAreIndependent` — `WithPassword(...)` still has null limits; an object
   with both password and limits keeps both; setting limits does not affect `HasPassword`.
7. `C10_Options_DefaultSingletonNotMutable` — constructing an instance with limits does not change
   `SevenZipDecodeOptions.Default` (both still null).

New tests: 6–7 (theories count per case). Expected full run: state the actual number; the contract's
estimate is **1925 / 5 / 1930** … **1935 / 5 / 1940** depending on theory cases.

**RED note:** these tests exercise a new API, so before the change they do not compile. That is the
expected transition; record it honestly. There is no behavioural RED for this step because no policy
check is wired yet — say so explicitly in the report rather than inventing one.

## 5. Order of work

1. Read `SevenZipDecodeOptions.cs` and its test file. Read rules R3/R4/R7/R9 and B1–B3 of the design
   review. **Re-read the language rule before writing tests.**
2. Baseline: build the TEST project, run `SevenZipDecodeOptions*`, record.
3. Add the tests (they will not compile against the old class — record that).
4. Add the two properties with validation in the `init` accessors and the Russian XML docs.
5. Run: new tests green, **all existing tests green without edits**.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings.
7. `git status --short` (` M`), `git diff --numstat` → exactly two files; verify the diff is purely
   additive (no existing line removed except where a field backing is introduced).
8. Report `.agent/reports/C10A1_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- Purely additive: `Default`, `WithPassword`, `Password`, `HasPassword` unchanged; no signature changed.
- Validation in the `init` accessor with the null-first pattern; invalid values throw at the object
  initializer, not later; `null` accepted.
- `MaxCodecBufferBytes` bounded by `int.MaxValue`; `MaxInMemoryFolderUnpackBytes` only by `> 0`.
- XML docs in Russian, contain the practical instruction about `NotSupported` and the honest
  (1 GiB, 2 GiB) boundary; no forbidden wording; no stray non-Russian words.
- No policy check wired in this step (decoder behaviour unchanged); existing tests green without edits.
- Full run number stated; UI 239/0/0; rebuild 0 errors / 67 warnings.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere", and do not
claim dictionaries ≥ 2 GiB are restored. Do not claim the limit is wired yet.
