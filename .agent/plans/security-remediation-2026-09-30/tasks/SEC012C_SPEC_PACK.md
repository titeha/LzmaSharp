# SEC-012c — autonomous contract: fix the `long → int` narrowing regression in the BZip2 start capacity

> Source: finding **MAJOR-1** of the cross-family review
> `.agent/reports/SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md` (reviewer `deepseek/deepseek-flash`,
> verdict APPROVE_WITH_COMMENTS, 0 BLOCKING). The regression was introduced by commit `4a20b15`
> (SEC-012b) — the code came verbatim from the team lead's contract, so the defect is the team lead's,
> not the executor's.
>
> **Language rule (owner, 2026-11-25):** the report FILE is written in **English**; names and comments
> of NEW tests are in **English**; messages to the owner in chat are in **Russian**; production code
> comments stay **Russian** and are given verbatim in this contract.
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests, on a failing
> existing test revert and return `BLOCKED`, write the report incrementally with the status first to
> `.agent/reports/SEC012C_EXECUTOR_REPORT.md`.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     4a20b15
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1878 passed / 5 skipped / 1883
          Lzma.Ui.Tests   → 239 / 0 / 0
Line numbers were taken at HEAD 4a20b15; re-check them by grep before every edit.
```

## 2. Allowlist (exactly two files)

```text
src/Lzma.Core/BZip2/BZip2Decoder.cs
tests/Lzma.Core.Tests/BZip2/BZip2Decoder.Tests.cs
```

Do not touch `SevenZipFolderDecoder.cs`, `Lzma2Decoder.cs`, `SevenZipMemoryPolicy.cs`, the public
`Decode` signature, or `public enum BZip2DecodeResult`. Adding one `internal static` method is allowed
(`Lzma.Core.csproj:36` declares `InternalsVisibleTo` for `Lzma.Core.Tests`).

## 3. The defect (verified by the team lead, not only by reading)

`Worker.Decode` computes the starting output capacity (`BZip2Decoder.cs:196-204`):

```csharp
long startCapacity = Math.Max(maxBlock, (long)_input.Length * 4);
if (startCapacity > _maxOutputBytes)
  startCapacity = _maxOutputBytes;
_out = new byte[(int)startCapacity];      // ← unchecked narrowing
```

On the public `Decode` path `_maxOutputBytes` is `long.MaxValue`, so the clamp does nothing and the
cast can narrow a value above `int.MaxValue`. The team lead recomputed the arithmetic (no allocation
needed) and confirmed the reviewer's numbers exactly:

| input length | `long startCapacity` | `(int)startCapacity` | old code (`int` arithmetic) |
|---|---|---|---|
| 600 MiB = 629 145 600 | 2 516 582 400 | **−1 778 384 896** → `new byte[negative]` throws | 900 000 |
| 1 GiB = 1 073 741 824 | 4 294 967 296 | **0** → `_out` empty → `Emit` throws the private `OutputLimitExceededException`, which the public `Decode` does not catch → **escapes the public API** | 900 000 |
| 512 MiB = 1 << 29 | 2 147 483 648 | **−2 147 483 648** | 900 000 |
| 100 MiB | 419 430 400 | 419 430 400 (correct) | 419 430 400 |

Before SEC-012b the expression was `new byte[Math.Max(maxBlock, _input.Length * 4)]` with `int`
arithmetic: the product wrapped negative and `Math.Max` returned `maxBlock` (900 000), so decoding
started small and grew by doubling. The change to `long` arithmetic was correct, but the narrowing
was left unchecked — that is the regression.

**Not reachable from the 7z routes:** `DecodeBounded` is called with `expectedUnpackSize`, which
RES-002 bounds at ≤ 1 GiB, so the clamp keeps the value ≤ `int.MaxValue` there
(`SevenZipFolderDecoder.cs:760`). Only direct consumers of the public codec API are affected — and a
library user loading a 512 MiB `.bz2` into memory is a plausible caller.

## 4. The fix (design decision of the team lead, differs from the reviewer's proposal)

The reviewer proposed a one-line clamp to `Array.MaxLength`. The team lead rejected that variant:
for a 1 GiB input that decompresses to a small output (the reviewer's own row 2 — a valid stream
padded with zeros) a clamp to `int.MaxValue` would allocate **2 GiB up front**, while the old code
started at 900 000 bytes and grew by doubling. Therefore:

- if the heuristic exceeds `int.MaxValue`, fall back to `maxBlock` (the format-bound block size,
  already computed, ≤ 900 000) and let the existing doubling grow the buffer;
- no new constant is introduced.

To make the regression permanently testable **without allocating 512 MiB in every CI run** (finding
m2 of the branch review), extract the computation into a pure `internal static` method. The reviewer
explicitly dissented ("I would not extract it for one call site"); the team lead's decision stands
because the project requires a blocking regression test for fixes, and without extraction such a
test would cost half a gigabyte per run.

### 4.1 New pure method (add next to the other private/internal members of `BZip2Decoder`)

```csharp
  /// <summary>
  /// SEC-012c: стартовая ёмкость выходного буфера BZip2 — эвристика «четыре длины входа, но не
  /// меньше размера блока», ограниченная пределом вывода. Выделена в чистый метод, чтобы
  /// арифметику можно было проверить тестом без аллокации сотен мегабайт.
  /// Если эвристика превышает int.MaxValue, возвращаем размер блока, а не усекаем значение:
  /// усечение давало отрицательную длину (исключение из new byte[]) или ноль (пустой буфер, из-за
  /// которого Emit бросал приватное исключение предела наружу из публичного Decode). Рост буфера
  /// обеспечивает существующее удвоение в Emit. Новых констант не вводится.
  /// </summary>
  internal static int ComputeStartCapacity(int inputLength, int maxBlock, long maxOutputBytes)
  {
    if (inputLength < 0)
      inputLength = 0;

    if (maxOutputBytes < 0)
      maxOutputBytes = 0;

    long capacity = Math.Max(maxBlock, (long)inputLength * 4);

    if (capacity > maxOutputBytes)
      capacity = maxOutputBytes;

    // Эвристика не помещается в int — начинаем с размера блока и растём удвоением.
    if (capacity > int.MaxValue)
      capacity = maxBlock;

    if (capacity < 0)
      capacity = 0;

    return (int)capacity;
  }
```

### 4.2 Use it in `Worker.Decode`

Replace (`:196-204`)

```csharp
      // Стартовая ёмкость выхода: оценка по размеру входа (bzip2-сжатие текста ~3-9×), но не меньше
      // размера блока — и не больше предела вывода (SEC-012b), иначе «бомба» платила бы памятью
      // ещё до первого удвоения.
      long startCapacity = Math.Max(maxBlock, (long)_input.Length * 4);

      if (startCapacity > _maxOutputBytes)
        startCapacity = _maxOutputBytes;

      _out = new byte[(int)startCapacity];
```

with

```csharp
      // Стартовая ёмкость выхода: оценка по размеру входа (bzip2-сжатие текста ~3-9×), но не меньше
      // размера блока — и не больше предела вывода (SEC-012b), иначе «бомба» платила бы памятью
      // ещё до первого удвоения. SEC-012c: вычисление вынесено в ComputeStartCapacity, чтобы
      // усечение long → int не могло дать отрицательную или нулевую длину на больших входах.
      _out = new byte[ComputeStartCapacity(_input.Length, maxBlock, _maxOutputBytes)];
```

### 4.3 MINOR-5 of the same review (same production file)

- `:113` — typo in the comment: `превынил` → `превысил`.
- Add one line to the comment of `OutputLimitExceededException` stating that the three exception types
  are independent (all derive directly from `Exception`), so the catch order in `DecodeBounded` is for
  readability only and reordering it changes nothing. The reviewer found that the claim "catch order
  matters" (it was in the team lead's contract, not in the code) invites a future bogus "fix".

Do not change any other comment, and do not reorder the catch blocks.

## 5. Tests (add to `tests/Lzma.Core.Tests/BZip2/BZip2Decoder.Tests.cs`)

All new tests are **pure arithmetic** on `ComputeStartCapacity` — no buffer is allocated, so a length
of `int.MaxValue` costs nothing. Existing tests and helpers (`AssertRoundTrip`, `SharpZipLibCompress`)
must not be modified. Names and comments of new tests in English.

### 5.1 Two-phase RED → GREEN (mandatory, this is what makes the test load-bearing)

1. First extract the method **with the defect preserved**, i.e. the body ends with
   `return (int)capacity;` and has **no** `if (capacity > int.MaxValue) capacity = maxBlock;` branch.
   Wire `Worker.Decode` to it (§4.2). Build and run the new tests: they must FAIL, and the report must
   quote the actual returned values (expected negative numbers and zero).
2. Then add the fallback branch (§4.1) and re-run: all new tests GREEN.

This gives a real RED on the arithmetic without allocating half a gigabyte. Record both phases with
actual numbers in the report. If you cannot reproduce RED, return `BLOCKED` with facts — do not
weaken the assertions.

### 5.2 Cases to cover

| # | inputLength | maxBlock | maxOutputBytes | expected |
|---|---|---|---|---|
| 1 | `600 << 20` | 900000 | `long.MaxValue` | 900000 |
| 2 | `1 << 30` | 900000 | `long.MaxValue` | 900000 |
| 3 | `1 << 29` | 900000 | `long.MaxValue` | 900000 |
| 4 | `int.MaxValue` | 900000 | `long.MaxValue` | 900000 |
| 5 | 1000 | 900000 | `long.MaxValue` | 900000 (block dominates) |
| 6 | 1 000 000 | 100000 | `long.MaxValue` | 4 000 000 |
| 7 | 1 000 000 | 100000 | 16 | 16 (limit clamps) |
| 8 | 1 000 000 | 100000 | 0 | 0 |
| 9 | 1000 | 900000 | −1 | 0 (defensive normalisation) |
| 10 | −1 | 900000 | `long.MaxValue` | 900000 (defensive normalisation) |

Plus one invariant test: for a set of lengths `{0, 1, 1000, 1<<20, 1<<28, (1<<29)-1, 1<<29, 600<<20,
1<<30, int.MaxValue}` and limits `{0, 16, 1L<<30, long.MaxValue}` the result is always
`>= 0 && <= int.MaxValue`. Use `[Theory]`/`[InlineData]` or a loop inside one `[Fact]` — your choice,
but keep the total number of new test methods small (target: 4–6 methods covering the table).

Expected full run: **1882 / 5 / 1887** … **1884 / 5 / 1889** depending on how you group the cases;
state the actual number and explain it.

### 5.3 Positive control

Existing BZip2 tests (including the SharpZipLib round-trip cases and `Decode_Пусто`, `Decode_Нули`)
must stay green **without edits** — that is the proof that the public `Decode` behaviour for normal
inputs did not change. Additionally the SEC-012b tests in
`SevenZipFolderDecoderBzip2.Tests.cs` must stay green without edits (they are outside the allowlist:
run them, do not change them).

### 5.4 Prohibitions

Do not allocate hundreds of megabytes or gigabytes in any test. Do not use disk, UNC paths or
wall-clock assertions. Do not modify existing tests or helpers. Do not add other files. Do not weaken
assertions to get a green run.

## 6. Order of work (each item is a fact for the report)

1. Read `BZip2Decoder.cs`: public `Decode` and its catch blocks, `DecodeBounded`, the three private
   exceptions, `Worker` (fields, ctor, `Emit`, `Decode`, start capacity, tables). Read the review
   finding MAJOR-1 and MINOR-5 in `.agent/reports/SEC012_CROSS_FAMILY_REVIEW_deepseek-flash.md`.
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (the `--no-build` trap is described in
   `tasks/C3D_SPEC_PACK.md` §7), run `BZip2|Bzip2` and record the number.
3. Phase 1 of §5.1: extract with the defect preserved, wire the call site, write the tests, run →
   record the actual failing values (RED).
4. Phase 2 of §5.1: add the fallback branch → GREEN. Apply §4.3 (typo + comment).
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~BZip2|FullyQualifiedName~Bzip2|FullyQualifiedName~SevenZipFolderDecoder"`
6. Full run `dotnet test tests/Lzma.Core.Tests -c Release`.
7. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
8. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
9. `git status --short`, `git diff --numstat` → exactly two allowlist files; in the production diff
   only the new method, the replaced start-capacity block, and the two comment corrections.
10. Report `.agent/reports/SEC012C_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit,
    do NOT push.

## 7. Acceptance criteria (team lead)

- The narrowing cannot produce a negative or a zero length for a large input on the public path;
  the fallback is `maxBlock`, not `int.MaxValue` (the team lead's design decision, justified in §4).
- The regression is pinned by permanent pure-arithmetic tests that allocate nothing.
- Public API unchanged: `Decode` signature and `BZip2DecodeResult` (three values) untouched; exactly
  one new `internal static` method.
- RED demonstrated with actual values in phase 1, GREEN in phase 2, both recorded.
- Existing BZip2 tests and the SEC-012b folder tests green without edits; full run number stated and
  explained; UI 239 / 0 / 0; rebuild 0 errors / ≤ 67 warnings; `CheckForOverflowUnderflow` not enabled.
- MINOR-5 typo fixed and the catch-order comment corrected.

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Acceptable:
"the start capacity cannot become negative or zero because of narrowing", "the public Decode
behaviour for normal inputs is unchanged", "the regression is pinned by an arithmetic test".
