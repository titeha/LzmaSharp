# C7 — autonomous contract: stop actual ZIP output at the declared element size, on BOTH deflate paths

> Card C7 of phase C (SEC-004). Requirements come from answer **Q4** of the branch review
> `.agent/reports/BRANCH_REVIEW_phase-C.md` (reviewer `deepseek/deepseek-flash`), which confirmed
> that `ExtractionBudget` is sufficient as a fail-closed counter and named three things the wrapper
> must do. All three are mandatory here (§3).
>
> **Behaviour change:** extraction now refuses an element whose actual output exceeds its declared
> size **before** writing the excess, and the decoder is interrupted instead of running to the end.
> The result code stays `InvalidData`. Cross-family review by `deepseek/deepseek-flash` is required
> after acceptance (owner decision 2026-11-19).
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of new tests
> in **English**; messages to the owner in chat in **Russian**; production comments in **Russian**,
> given verbatim below.
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests, on a failing
> existing test revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C7_EXECUTOR_REPORT.md`.
>
> **Navigation:** use Serena (`find_symbol`, `find_referencing_symbols`, `get_symbols_overview` with
> `depth: 2` for C#) to locate symbols and references instead of long grep chains.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (in bash terminals /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     529e090
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1893 passed / 5 skipped / 1898
          Lzma.Ui.Tests   → 239 / 0 / 0
Anchors below were read with Serena at HEAD 529e090; re-check before every edit.
```

## 2. Allowlist (one production file, two test files)

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs
tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs
```

Two test files are needed because encrypted fixtures live in `ZipStreamEncryption.Tests.cs` while
plain fixtures live in `ZipStreamExtractor.Tests.cs`; the micro-step cap is on production files
(≤ 2), and here there is exactly one. Do **not** modify `ExtractionBudget.cs` (the type is
sufficient as-is), `DeflateDecoder.cs`, `ZipStreamReader.cs`, `ZipExtractor.cs`,
`StagedExtractionJournal.cs`, or any 7z file. No public API change.

## 3. The defect and the three mandatory requirements

### 3.1 Current state (read with Serena)

| Symbol | Location | What it does today |
|---|---|---|
| `ZipStreamExtractor.WriteEntry` | `:81-146` | validates untrusted fields, opens the staged `FileStream`, dispatches to the three writers |
| `ZipStreamExtractor.InflateToFile` | `:233-256` | wraps `file` in `Crc32WriteStream`, calls `DeflateDecoder.Decode(archive, entry.CompressedSize, crcStream, …)`, then checks `written != entry.UncompressedSize` **after** the whole decode |
| `ZipStreamExtractor.WriteEncryptedEntry` | `:150-201` | Store branch requires `compressed.Length == entry.UncompressedSize`; **Deflate branch calls `DeflateDecoder.Decode(compressed, file, …)` writing straight to the file, bypassing `Crc32WriteStream`**, and checks `written` afterwards |
| `ZipStreamExtractor.CopyStore` | `:204-230` | writes directly to `file`; `WriteEntry` already requires `CompressedSize == UncompressedSize`, and `CompressedSize` is bounded by the archive length |
| `ZipStreamExtractor.Crc32WriteStream` | `:259-296` | primary constructor `(Stream inner, IProgress<SevenZipProgress>? progress, long total, long[] processed)`; both `Write` overloads update CRC, write to `inner`, then `Report(count)`; **no budget** |
| `ExtractionBudget` | `src/Lzma.Core/ExtractionBudget.cs:17-73` | `internal sealed`; `TryWrite(long count)` is all-or-nothing (refuses if `count < 0 || count > RemainingBytes`, state unchanged on refusal); `TryBeginEntry()`, `RemainingBytes`, `WrittenBytes` |

So a deflate member that declares 16 bytes but expands to 1 MiB writes the whole megabyte to disk
and only then returns `InvalidData`; the decoder is never interrupted. The encrypted deflate path
has the same hole and does not even go through the counting wrapper.

### 3.2 Mandatory requirements (from review answer Q4)

1. **Interrupt the decoder.** `TryWrite` refusal must abort `DeflateDecoder.Decode`, not merely be
   recorded. Mechanism: a private exception thrown from the write callback and caught in the
   extraction method, translated to `ZipExtractResult.InvalidData`. Without this the decoder keeps
   burning CPU after the refusal.
2. **Cover the second path.** `WriteEncryptedEntry`'s deflate branch must be budgeted too.
3. **Per-element limit.** Use a second budget instance per element:
   `new ExtractionBudget(entry.UncompressedSize, 1)`. An operation-wide budget alone would let an
   element exceed its own declared size while staying inside the total.

### 3.3 Deliberately out of scope (do not implement)

- **Store paths stay unchanged.** Plain Store is bounded by `CompressedSize == UncompressedSize`
  plus `CompressedSize ≤ archiveLength − dataStart` (`WriteEntry`); encrypted Store is bounded by
  `compressed.Length == entry.UncompressedSize`. Both already cannot write more than declared.
  Record this reasoning in the report; do not add budgets there.
- **No absolute operation ceiling.** The budget model only catches "actual > declared"; against a
  huge *declared* total the only defence remains the best-effort free-space pre-flight. Public
  limits are step C10. This limitation must be stated in the doc-tail (team lead does it).
- **No thread safety.** Extraction is sequential (no `Parallel`/`Task.Run` in these paths).

## 4. The fix (code verbatim)

### 4.1 Private limit exception

Add next to `Crc32WriteStream` (inside `ZipStreamExtractor`):

```csharp
  // C7: фактический вывод элемента превысил заявленный размер. Исключение прерывает
  // DeflateDecoder.Decode изнутри write-колбэка (иначе декодер продолжал бы жечь CPU после отказа)
  // и перехватывается в InflateToFile/WriteEncryptedEntry с переводом в InvalidData.
  // Тип приватный, наружу из публичного API не уходит.
  private sealed class OutputLimitExceededException : Exception;
```

### 4.2 Budget inside `Crc32WriteStream`

Change the primary constructor and both `Write` overloads:

```csharp
  private sealed class Crc32WriteStream(
      Stream inner, IProgress<SevenZipProgress>? progress, long total, long[] processed,
      ExtractionBudget budget) : Stream
```

```csharp
    public override void Write(byte[] buffer, int offset, int count)
    {
      // C7: учёт «всё или ничего» ДО записи: чанк, превышающий остаток заявленного размера,
      // отклоняется целиком, поэтому на диск не попадает больше заявленного.
      if (!budget.TryWrite(count))
        throw new OutputLimitExceededException();

      _state = Crc32.Update(_state, buffer.AsSpan(offset, count));
      inner.Write(buffer, offset, count);
      Report(count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
      if (!budget.TryWrite(buffer.Length))
        throw new OutputLimitExceededException();

      _state = Crc32.Update(_state, buffer);
      inner.Write(buffer);
      Report(buffer.Length);
    }
```

Everything else in the class stays as-is (`CurrentCrc`, `Report`, `Flush`, the throwing members).

### 4.3 `InflateToFile`

Replace the body's wrapper creation and try/catch:

```csharp
    // C7: поэлементный предел — фактический вывод не может превысить заявленный размер элемента.
    var budget = new ExtractionBudget(entry.UncompressedSize, 1);
    var crcStream = new Crc32WriteStream(file, progress, total, processed, budget);
    DeflateDecodeResult result;
    long written;
    try
    {
      result = DeflateDecoder.Decode(archive, entry.CompressedSize, crcStream, deflate64: false, out written);
    }
    catch (EndOfStreamException)
    {
      return ZipExtractResult.InvalidData;
    }
    catch (OutputLimitExceededException)
    {
      // C7: вывод превысил заявленный размер — отказ, декодер прерван, лишнее на диск не попало.
      return ZipExtractResult.InvalidData;
    }
```

The existing post-checks (`result != Ok || written != entry.UncompressedSize`, then CRC) stay.

### 4.4 `WriteEncryptedEntry`, deflate branch only

Replace

```csharp
    if (entry.Method == MethodDeflate)
    {
      DeflateDecodeResult result = DeflateDecoder.Decode(compressed, file, deflate64: false, out long written);
      if (result != DeflateDecodeResult.Ok || written != entry.UncompressedSize)
        return ZipExtractResult.InvalidData;

      processed[0] += written;
      progress?.Report(new SevenZipProgress(processed[0], total));
      return ZipExtractResult.Ok;
    }
```

with

```csharp
    if (entry.Method == MethodDeflate)
    {
      // C7: второй путь вывода (шифрованный член) тоже ограничен поэлементным пределом. Раньше он
      // писал прямо в file, минуя Crc32WriteStream, и сверял длину уже после полного декодирования.
      // CRC здесь не сверяется (целостность даёт HMAC, а AE-2 хранит CRC=0), но обёртка его считает
      // и не использует — это безвредно. Учёт прогресса теперь делает обёртка, поэтому ручной
      // processed[0] += written и progress?.Report(...) убраны, иначе байты считались бы дважды.
      var budget = new ExtractionBudget(entry.UncompressedSize, 1);
      var counted = new Crc32WriteStream(file, progress, total, processed, budget);
      DeflateDecodeResult result;
      long written;
      try
      {
        result = DeflateDecoder.Decode(compressed, counted, deflate64: false, out written);
      }
      catch (OutputLimitExceededException)
      {
        return ZipExtractResult.InvalidData;
      }

      if (result != DeflateDecodeResult.Ok || written != entry.UncompressedSize)
        return ZipExtractResult.InvalidData;

      return ZipExtractResult.Ok;
    }
```

**Intentional behaviour change to declare in the report:** for encrypted deflate members progress is
now reported per write chunk instead of once at the end, and `processed[0]` is accumulated by the
wrapper. Total accounting must stay exactly once per byte. Existing encrypted tests pass
`progress: null` (verified by the team lead), so they are unaffected.

Do not change anything else in the file.

## 5. Tests

Existing tests and helpers must not be modified. Useful existing helpers:
`ZipWriter.Build([...], out byte[] archive)` and `NewTempDir()` / `ExtractAndAssert(...)` in
`ZipStreamExtractor.Tests.cs`; `F(name, content)` and `TempDir()` in `ZipStreamEncryption.Tests.cs`;
`SyncProgress` (in `ZipStreamExtractor.Tests.cs`) collects reports synchronously.

### 5.1 How to observe the defect (important — rollback hides the file)

Extraction rolls back staged files on failure, so the destination file does not exist afterwards and
its length cannot be asserted. **Observe the progress reports instead:** `processed[0]` accumulates
the bytes actually written, and `Crc32WriteStream.Report` publishes it. Collect reports with
`SyncProgress` and assert on the **maximum `BytesProcessed`** ever reported.

### 5.2 RED test, plain deflate path (`ZipStreamExtractor.Tests.cs`)

Fixture: `ZipWriter.Build` with one member whose content is ~1 MiB of zeros (deflate compresses it
to a few KiB). Then **patch the declared uncompressed size to 16** in the central directory record
(4 bytes little-endian at offset **+24** from the `0x02014b50` signature). If
`ZipStreamReader.ReadCentralDirectory` or `WriteEntry` cross-checks the local header, patch the local
header too (uncompressed size at offset **+22** from `0x04034b50`); verify by running and record what
was needed. Add a small private patch helper in this test file; do not reuse helpers from other files.

Assertions AFTER the fix:
- result `InvalidData`;
- maximum reported `BytesProcessed` **≤ 16** (in practice 0, because the first deflate chunk already
  exceeds the 16-byte allowance and `TryWrite` is all-or-nothing).

**RED BEFORE the fix:** result is also `InvalidData`, but the maximum reported `BytesProcessed` is
about 1 MiB. Record the actual number. The RED is carried by the progress assertion, not by the
result code — state this explicitly in the report so nobody "fixes" the test by asserting the code.

Keep the payload at ~1 MiB (not hundreds of MiB): the test must stay cheap in CI (finding m2).

### 5.3 Boundary test, plain path

A legitimate member whose actual output **exactly equals** the declared size must still extract `Ok`
with identical bytes. Existing tests already cover normal extraction; add one explicit small case
(e.g. 100 bytes) only if it makes the boundary unambiguous, and cite the existing tests in the report.

### 5.4 RED test, encrypted deflate path (`ZipStreamEncryption.Tests.cs`)

Build an encrypted ZIP with the existing writer helpers (see `Зашифровать_Прочитать_Извлечь_RoundTrip`
for the write→read→extract chain), with a member whose real content is ~256 KiB of zeros, then patch
the declared uncompressed size to 16 as in §5.2. Extract with the correct password and a
`SyncProgress` collector.

Assertions AFTER the fix: result `InvalidData`, maximum reported `BytesProcessed` ≤ 16.
**RED BEFORE the fix:** `InvalidData` with ~256 KiB reported. Record the actual number.

Note: patching the declared size may break the AES extra-field/HMAC expectations — if the fixture
cannot be built without changing production code, return `BLOCKED` with the exact obstacle instead of
weakening the test.

### 5.5 No double accounting (encrypted path)

One test: a legitimate encrypted deflate member (e.g. 200 KiB of compressible data) extracts `Ok`,
and the **final** reported `BytesProcessed` equals the sum of the members' real uncompressed sizes
exactly — not twice that. This pins the removal of the manual accounting in §4.4.

### 5.6 Prohibitions

No hundreds of MiB or GiB in permanent tests. No UNC paths, no wall-clock assertions. Do not modify
existing tests or helpers. Do not add files outside the allowlist. Do not weaken assertions.

New tests: 3–4. Expected full run: **1896 / 5 / 1901** … **1897 / 5 / 1902**; state the actual number.

## 6. Order of work (each item is a fact for the report)

1. Locate the symbols with Serena (`find_symbol` for `Crc32WriteStream`, `InflateToFile`,
   `WriteEncryptedEntry`, `CopyStore`, `ExtractionBudget`; `find_referencing_symbols` for
   `Crc32WriteStream` to confirm every construction site is updated). Read `ExtractionBudget.TryWrite`
   semantics — all-or-nothing, state unchanged on refusal.
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (the `--no-build` trap is in
   `tasks/C3D_SPEC_PACK.md` §7), run `ZipStreamExtractor*|ZipStreamEncryption*|ZipExtract*` and record.
3. Write the RED tests (§5.2, §5.4) and take RED **before** the fix: record the actual maximum
   reported `BytesProcessed` and the result code. If RED cannot be reproduced, `BLOCKED` with facts.
4. Apply §4.1 → §4.2 → §4.3 → §4.4. **Every** `new Crc32WriteStream(...)` site must pass a budget —
   verify with Serena references, the compiler will also catch it.
5. Add §5.3 / §5.5, run.
6. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~ZipStreamExtractor|FullyQualifiedName~ZipStreamEncryption|FullyQualifiedName~ZipExtract|FullyQualifiedName~ZipStreamReader|FullyQualifiedName~WinZipAes|FullyQualifiedName~ZipAes7ZipInterop"`
   — all existing tests green **without edits**, especially the progress-monotonicity test
   `Извлечение_РепортитПрогресс_МонотонноДоИтога` and the encrypted round-trip / wrong-password tests.
7. Full run `dotnet test tests/Lzma.Core.Tests -c Release`.
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
10. `git status --short`, `git diff --numstat` → exactly three allowlist files; production diff only
    the exception type, the wrapper constructor + two `Write` overloads, and the two call sites.
11. Report `.agent/reports/C7_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 7. Acceptance criteria (team lead) and review questions

- Refusal happens **before** `inner.Write`, so no byte beyond the declared size reaches the disk;
  the decoder is interrupted (exception), not merely flagged.
- Both deflate paths are budgeted; Store paths untouched with the reasoning recorded.
- Per-element budget instance (`entry.UncompressedSize, 1`); `ExtractionBudget.cs` unchanged.
- No double accounting of progress on the encrypted path; the intentional granularity change declared.
- The private exception never escapes the public API (all throw sites are inside the two methods that
  catch it).
- RED recorded with actual progress numbers; result code unchanged (`InvalidData`).
- Existing tests green without edits; full run number stated; UI 239 / 0 / 0; rebuild 0 / ≤ 67;
  `CheckForOverflowUnderflow` not enabled; no public API change.
- For the reviewer: (a) is all-or-nothing per chunk acceptable, given a legitimate stream can never
  exceed its declared total? (b) can `DeflateDecoder.Decode` swallow the exception internally or
  leave the archive stream in a wrong position after the abort, affecting the next entry or the
  journal rollback? (c) does the encrypted path's unused CRC computation cost anything measurable?
  (d) is the progress-granularity change for encrypted members acceptable for the UI?

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
an absolute operation ceiling — the model only catches actual > declared. Acceptable: "actual output
is stopped at the declared element size on both deflate paths", "the decoder is interrupted on
refusal", "the absolute ceiling remains a documented limitation (C10)".
