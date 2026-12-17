# C10b — autonomous contract: ZipReadOptions with ONE knob, applied to both in-memory ZIP policy sites

> Card C10, micro-step 4 of 6. C10a1–C10a3 made both 7z options live. This step adds the ZIP in-memory
> option. Design rules **R1, R5, R3, R7, R9** of
> `.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`.
>
> **R1 is a correction of the original proposal, measured by the reviewer:** two knobs
> (`MaxEntryUnpackBytes` + `MaxTotalUnpackBytes`) are wrong — on a single-file 1.2 GiB archive raising
> only the per-entry limit still returns the identical `NotSupported`, because the total check runs
> first and binds. **One property, applied to both sites.**
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests in
> **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat in
> **Russian**; production comments/XML docs in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests,
> on an unexpected failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C10B_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>`, verify `git status --short` shows ` M` not `MM`. Build the TEST project
> before `dotnet test --no-build`; check the build error count before trusting green. **Warning baseline
> is 67.** Verify `git diff --numstat` before reporting done.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     3c82691
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1949 passed / 5 skipped / 1954
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (two production files — one of them new — and one test file)

```text
src/Lzma.Core/Zip/ZipReadOptions.cs        (NEW)
src/Lzma.Core/Zip/ZipReader.cs
tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs
```

Do not touch `ZipStreamExtractor.cs` / `ZipExtractor.cs` (the streaming ZIP path has **no** total cap —
verified — so there is nothing to configure there), `SevenZipMemoryPolicy.cs`,
`SevenZipDecodeOptions.cs`, `SevenZipFolderDecoder.cs`, `LzmaAloneIncrementalDecoder.cs`, or any
workflow file. **Purely additive public API.**

## 3. The change

### 3.1 New public options class (one knob, R1)

```csharp
namespace Lzma.Core.Zip;

/// <summary>
/// Настройки in-memory чтения ZIP (<see cref="ZipReader.Read(ReadOnlySpan{byte}, ZipReadOptions, out ZipEntry[])"/>).
/// </summary>
public sealed class ZipReadOptions
{
  /// <summary>Настройки по умолчанию: действует текущая политика памяти.</summary>
  public static ZipReadOptions Default { get; } = new();

  private readonly long? _maxUnpackBytes;

  /// <summary>
  /// Абсолютный предел ЗАЯВЛЕННОГО распакованного объёма, байт. Применяется и к сумме по архиву,
  /// и к каждому отдельному элементу. <see langword="null"/> — действующая политика
  /// min(1 ГиБ, max(256 МиБ, 1032 × длина packed-данных)).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Заданное значение ЗАМЕНЯЕТ вычисленный политикой предел на обеих проверках (ветвь усиления
  /// формата Deflate 1032:1 не применяется). Значение должно быть больше нуля.
  /// Опция НЕ снимает guard представимости: элемент, заявивший больше <see cref="int.MaxValue"/>,
  /// отклоняется независимо от неё, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному центральному каталогу для этого значения. Потоковое извлечение ZIP
  /// (<c>ZipStreamExtractor</c>) этой политикой не ограничено и в настройке не нуждается.
  /// </remarks>
  public long? MaxUnpackBytes
  {
    get => _maxUnpackBytes;
    init
    {
      if (value is <= 0)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел распакованного объёма должен быть больше нуля.");

      _maxUnpackBytes = value;
    }
  }
}
```

No `int.MaxValue` upper bound on this property (it bounds a declared sum, not an array allocation);
the representability guard inside `ZipReader` stays independent.

### 3.2 Additive overload + both sites

```csharp
  // существующая перегрузка сохраняется и делегирует
  public static ZipReadResult Read(ReadOnlySpan<byte> archive, out ZipEntry[] entries)
    => Read(archive, ZipReadOptions.Default, out entries);

  public static ZipReadResult Read(ReadOnlySpan<byte> archive, ZipReadOptions options, out ZipEntry[] entries)
  {
    ArgumentNullException.ThrowIfNull(options);
    ... существующее тело ...
  }
```

**R5:** non-nullable `ZipReadOptions options` + `ThrowIfNull` — the library convention
(`SevenZipArchiveDecoder.cs:103/178/669/773/1494`). `Default` stays public because the old overload
delegates to it.

Both policy sites become `options.MaxUnpackBytes ?? …GetMaxUnpackBytes(…)` :

- total site (`:70`, SEC-017 pre-pass):
  `options.MaxUnpackBytes ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(packedTotal, DeflateMaxAmplification)`
- per-entry site (`:132`, SEC-014):
  `options.MaxUnpackBytes ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(compSize, DeflateMaxAmplification)`

**Keep the per-entry check even though it becomes dominated when the option is set.** The SEC-017
pre-pass stops early on a malformed record and therefore produces only a *lower* bound
(`ZipReader.cs:173-210`), so the per-entry check still guards that window — defence in depth, no extra API.

**Keep the `uncompSize > int.MaxValue` guard** (`:129`) exactly as it is and **before** the policy
check: the option must not bypass representability.

Do not move any check relative to the allocation it guards. Do not change `SumDeclaredSizes`.

## 4. Tests (add to `ZipReader.Tests.cs`)

Existing tests and helpers (`PatchUncompSize`, `PatchUncompSizeAt`, `BclCreateZip`) must not be modified.
Cheap pattern: **lower** the limit on an archive that reads `Ok` at `Default`.

1. `C10_Zip_TotalSite_HonoursLoweredLimit` — a small multi-entry archive that reads `Ok` at `Default`;
   `MaxUnpackBytes = 1024` → `NotSupported` (the total site binds).
2. `C10_Zip_EntrySite_HonoursLoweredLimit` — a single-entry archive whose declared size is below the
   total but above the lowered limit; assert `NotSupported`. (With one knob both sites share the value;
   this test pins that the per-entry site also consults it.)
3. `C10_Zip_RaisedLimitRestoresRefusal` — reuse the existing refusal fixture
   (`Read_СуммаЭлементов_ЗаПределомОперации_ОтказДоАлокации` shape: declared sizes patched above the
   policy): `Default` → `NotSupported`; a raised `MaxUnpackBytes` → the refusal moves past the policy
   gate. Assert the actual resulting code and explain it in the report; prefer a fixture with a real
   payload so the result is `Ok`. **No gigabyte allocations** — keep the declared sizes in the MiB range
   and use the patch helper, so the raised-limit proof stays cheap.
4. `C10_Zip_RepresentabilityGuardStillRejects` — with a large `MaxUnpackBytes`, an entry declaring more
   than `int.MaxValue` (existing `PatchUncompSize` fixture) is still `NotSupported`.
5. `C10_Zip_LegacyOverload_MatchesDefault` — the 2-argument overload and the 3-argument one with
   `Default` give the same result and the same bytes.
6. `C10_Zip_NullOptions_Throws` — `ArgumentNullException`.
7. `C10_ZipOptions_Validation` — `Default.MaxUnpackBytes` is null; valid values round-trip
   (1, 1<<20, 1L<<30, long.MaxValue); 0 / −1 / long.MinValue throw at the object initializer;
   explicitly setting `null` is accepted (null-first pattern).

New tests: 6–7. Expected full run: state the actual number (estimate **1955 / 5 / 1960** …
**1962 / 5 / 1967**).

**RED:** take it before wiring — with the class present but the sites unchanged, the lowered-limit tests
fail because the option has no effect. Record actual results.

**Prohibitions:** no gigabyte allocations; no UNC paths; no wall-clock assertions; do not modify existing
tests or their comments; no files outside the allowlist.

## 5. Order of work

1. Read `ZipReader.cs` (both sites, the pre-pass, the representability guard) and the existing test file
   with its patch helpers. Read R1/R5/R3/R7/R9 of the design review. **Re-read the language rule.**
2. Baseline: build the TEST project, run `ZipReader*`, record.
3. Write the tests, take RED before wiring, record actual results.
4. Add `ZipReadOptions.cs`, the overload, and wire both sites (§3).
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~ZipReader|FullyQualifiedName~ZipStream|FullyQualifiedName~ZipExtract|FullyQualifiedName~WinZipAes|FullyQualifiedName~ZipAes7ZipInterop"`
   — all existing tests green **without edits**.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings.
7. `git status --short` (` M`), `git diff --numstat` → exactly three files (one new).
8. Report `.agent/reports/C10B_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- ONE property, applied to both sites; per-entry check kept; representability guard intact and first.
- Additive overload; old overload delegates with `Default`; non-nullable options + `ThrowIfNull`.
- Validation in the `init` accessor, null-first; `Default` singleton policy-bound.
- Streaming ZIP untouched; no check moved; `SumDeclaredSizes` unchanged.
- RED recorded; existing tests green without edits; full run number stated; UI 239/0/0; rebuild 0/67.
- XML docs in Russian with the practical `NotSupported` instruction and the honest boundaries.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
the streaming ZIP path needed or got a limit. Do not claim LZMA-Alone is configurable yet (C10c).
