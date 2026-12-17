# C8 — autonomous contract: abort the 7z folder decoder early when the routing writer overflows

> Card C8 of phase C (SEC-004). **Scope narrowed by the owner on 2026-11-29**: this step delivers the
> **early decoder stop** only. The operation-wide `ExtractionBudget` is deliberately **deferred to
> C10**, because today it would be redundant: every folder is already bounded by its own segments
> (`plan[i].Size`), and `IsComplete` + `SizeOverflow` guarantee actual == declared per folder, so the
> sum of actual output already equals the sum of declared sizes. An operation-level limit only becomes
> meaningful together with an absolute ceiling, which is what C10 (public options) introduces.
> Do **not** add an `ExtractionBudget` to the 7z path in this step.
>
> **Behaviour change:** a folder whose output exceeds the declared segment sizes now aborts the
> decoder instead of letting it run to the end of the packed stream. The result code stays
> `InvalidData`. Cross-family review by `deepseek/deepseek-flash` (agent `oracle`) is required after
> acceptance.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of new tests in
> **English** even though neighbouring tests are Russian; messages to the owner in chat in **Russian**;
> production comments in **Russian**, verbatim below. **Re-read this immediately before writing tests.**
>
> Self-contained contract for an executor in a separate session/window. General rules as in
> `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests, on an unexpected
> failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C8_EXECUTOR_REPORT.md`.
>
> **Navigation:** Serena works in the parent session but may be unavailable in yours; use
> `read`/`grep`/`find`/`ls` freely. **Git trap:** `git checkout <commit> -- <path>` updates the INDEX as
> well as the worktree; after taking RED that way, restore with `git checkout HEAD -- <path>` (or
> `git restore --staged --worktree <path>`) and verify `git status --short` shows only ` M`, not `MM`.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     4572e12
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1898 passed / 5 skipped / 1903
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (two production files, two test files)

```text
src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SubstreamRoutingWriter.Tests.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractFromStream.Tests.cs
```

Do not touch `ExtractionBudget.cs`, `SevenZipFolderDecoder.cs`, `SevenZipMemoryPolicy.cs`,
`ZipStreamExtractor.cs`, or the writer's `Segment` struct shape. No public API change: the new
exception type must be `internal`, and the new constructor parameter must be optional so every
existing call site compiles unchanged.

## 3. The defect (anchors read with Serena at HEAD 4572e12)

`SubstreamRoutingWriter.Write(ReadOnlySpan<byte>)` (`SubstreamRoutingWriter.cs:66-86`):

```csharp
while (!buffer.IsEmpty)
{
  if (_index >= _segments.Length)
  {
    SizeOverflow = true; // лишние байты — писать больше некуда
    return;              // ← молча возвращаемся: декодер продолжает работать
  }
  int take = (int)Math.Min(buffer.Length, _remaining);
  ...
}
```

The caller `SevenZipArchiveDecoder.ExtractHeaderToDirectory` checks the flag only **after** the whole
folder has been decoded (`:1252`):

```csharp
(SevenZipFolderDecodeResult fr, long written) = decodeFolder(folder, routing, folderProgress, token);
...
if (!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch)
  return SevenZipArchiveDecodeResult.InvalidData;
```

So a hostile archive that declares tiny unpack sizes but carries a large packed stream makes the
decoder process the **entire** packed region (CPU and I/O) before the refusal. Nothing extra reaches
the disk — the segments already bound the write volume — so this is a **CPU/DoS** gap, not a
write-volume gap. That distinction must be stated honestly in the report and later in the doc-tail.

## 4. The fix (code verbatim)

### 4.1 Internal exception type (in `SubstreamRoutingWriter.cs`, namespace level)

```csharp
/// <summary>
/// C8: выход folder'а превысил суммарный заявленный размер сегментов, и вызывающий включил
/// ранний останов. Исключение прерывает декодер изнутри write-колбэка, иначе он дорабатывал бы
/// весь packed-поток после отказа (затраты CPU). Перехватывается в SevenZipArchiveDecoder и
/// переводится в InvalidData. Тип internal, из публичного API не уходит.
/// </summary>
internal sealed class SubstreamRoutingOverflowException : Exception;
```

### 4.2 Opt-in strict mode in the writer

Constructor — add an optional parameter (existing one-argument calls keep working):

```csharp
  private readonly bool _abortOnOverflow;

  public SubstreamRoutingWriter(Segment[] segments, bool abortOnOverflow = false)
  {
    ArgumentNullException.ThrowIfNull(segments);

    _segments = segments;
    _abortOnOverflow = abortOnOverflow;
    _index = 0;
    _crcState = Crc32.InitialState;
    _remaining = segments.Length > 0 ? segments[0].Length : 0;

    // Ведущие сегменты нулевой длины закрываем сразу (валидируя их CRC как CRC пустого).
    AdvanceCompletedSegments();
  }
```

In `Write`, replace the overflow branch:

```csharp
      if (_index >= _segments.Length)
      {
        SizeOverflow = true; // лишние байты — писать больше некуда

        // C8: в строгом режиме прерываем декодер, а не возвращаемся молча. Флаг остаётся
        // выставленным, поэтому вызывающий, который проверяет SizeOverflow после декодирования,
        // видит ту же картину. Режим по умолчанию прежний — существующие потребители и тесты
        // не меняются.
        if (_abortOnOverflow)
          throw new SubstreamRoutingOverflowException();

        return;
      }
```

Nothing else in the writer changes: `take`, CRC accounting, `AdvanceCompletedSegments`, `WriteByte`,
the array overload and the throwing members stay as-is.

### 4.3 Caller: enable strict mode and translate the abort

In `ExtractHeaderToDirectory`, replace the construction (`:1235`):

```csharp
            var routing = new SubstreamRoutingWriter([.. segments]);
```

with

```csharp
            // C8: ранний останов — при переполнении раскладки декодер прерывается, а не
            // дорабатывает весь packed-поток. Код результата прежний (InvalidData).
            var routing = new SubstreamRoutingWriter([.. segments], abortOnOverflow: true);
```

and wrap the `decodeFolder` call (`:1243`) so the abort becomes a result code **inside the existing
try**, so the `finally` still closes the streams and the journal still rolls back:

```csharp
            (SevenZipFolderDecodeResult fr, long written) frWritten;
            try
            {
              frWritten = decodeFolder(folder, routing, folderProgress, token);
            }
            catch (SubstreamRoutingOverflowException)
            {
              // C8: выход превысил заявленные размеры сегментов — повреждённый или враждебный
              // архив. Отказ тот же, что и при проверке SizeOverflow ниже, но без лишней работы.
              return SevenZipArchiveDecodeResult.InvalidData;
            }

            (SevenZipFolderDecodeResult fr, long written) = frWritten;
```

If that tuple dance is awkward, an equivalent local-function or a `try/catch` around the whole
block that keeps the existing `fr`/`written` checks is acceptable — but the `return` MUST stay inside
the existing `try` so rollback semantics are unchanged. Do not catch any broader exception type.

Do not change anything else in `SevenZipArchiveDecoder.cs`.

## 5. Tests

### 5.1 Unit tests (`SubstreamRoutingWriter.Tests.cs`) — mandatory, cheap

Existing tests must not be modified; they use the one-argument constructor and therefore keep the
legacy behaviour (flag set, excess discarded, no throw). Add:

1. `C8_StrictMode_Overflow_ThrowsAndSetsFlag`: one segment of N bytes, write N + M bytes with
   `abortOnOverflow: true` → expect `SubstreamRoutingOverflowException`, and assert the target stream
   received exactly N bytes. (The flag cannot be read after the throw unless you catch it yourself —
   catch it in the test, then assert `SizeOverflow` is true.)
2. `C8_LegacyMode_Overflow_DoesNotThrow`: same input with the default constructor → no throw,
   `SizeOverflow` true, target has exactly N bytes. This pins backward compatibility.
3. `C8_StrictMode_ExactFill_DoesNotThrow`: write exactly N bytes in strict mode → no throw,
   `IsComplete` true, `SizeOverflow` false. Boundary: the abort must not fire on a legitimate fit.
4. `C8_StrictMode_MultipleSegments_OverflowAfterLast`: two segments, fill both exactly then write one
   more byte → throws. Confirms the abort happens at the segment-list end, not mid-routing.

### 5.2 Integration RED (`SevenZipArchiveDecoderExtractFromStream.Tests.cs`) — mandatory

**Fixture.** There is a working precedent for hand-building a 7z with arbitrary declared sizes:
`tests/Lzma.Core.Tests/SevenZip/Crypto/SevenZipArchiveDecoderAesCopy.Tests.cs` contains
`Build7zArchive_SingleFile_AesThenCopy` (`:234`), `WriteStreamsInfo` (`:299`), `WritePackInfo` (`:315`),
`WriteUnpackInfo` (`:328`), `WriteFolderAesThenCopy` (`:356`), `WriteCoderInfo` (`:383`),
`WriteSubStreamsInfoEmpty` (`:412`), `WriteFilesInfo` (`:418`), `WriteEncodedUInt64` (`:448`).
Adapt that pattern into a **private helper in the allowlisted test file** (do not modify the AES file)
to build a single-file 7z with a **Copy coder** (method id `[0x00]`, no properties), where:

- the packed payload is e.g. **256 KiB** of zeros (copy coder emits them verbatim);
- the declared unpack size for the folder/substream is **16** bytes;
- `NextHeaderOffset` = packed length, CRCs computed consistently so the archive parses and the
  refusal comes from the routing overflow, not from a header/CRC error.

**Observable channel.** Wrap the archive in a private counting `Stream` (read-only decorator that
counts bytes read) and pass it to `ExtractToDirectoryFromStream`. Assert:

- result `InvalidData` (unchanged before/after);
- **bytes read from the archive** after the fix are far below the packed payload — pick the threshold
  from two measured numbers (before and after), as in previous steps, and justify it in the report.
  Expectation: before the fix the copy decoder consumes the whole 256 KiB region; after the fix it
  stops at the first chunk that overflows the 16-byte allowance.

**RED before the fix:** same `InvalidData`, but bytes read ≈ the full packed region. Record both
actual numbers. The RED is carried by the read-count assertion, not by the result code — say so
explicitly in the report.

If the fixture cannot be built without touching production code or files outside the allowlist,
return `BLOCKED` with the exact obstacle (which header field, which helper is missing). Do not weaken
the assertion and do not fake a RED.

### 5.3 Prohibitions

No hundreds of MiB (256 KiB payload is enough). No disk writes beyond the existing temp-dir pattern.
No UNC paths, no wall-clock assertions. Do not modify existing tests or the AES helper file. Do not
add an `ExtractionBudget` to the 7z path. Do not catch broader exception types. No new files.

New tests: 5 (4 unit + 1 integration). Expected full run: **1903 / 5 / 1908**; state the actual number.

## 6. Order of work (each item is a fact for the report)

1. Read `SubstreamRoutingWriter.cs` fully and `ExtractHeaderToDirectory` around `:1190-1290`
   (segment construction, `decodeFolder`, the `IsComplete/SizeOverflow/CrcMismatch` check, the
   `finally` that closes streams, and the journal rollback). Read the AES-copy fixture helpers listed
   in §5.2. **Re-read the language rule before writing tests.**
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (build the TEST project — building only
   `src/Lzma.Core` leaves a stale test DLL for `--no-build`), run
   `SubstreamRoutingWriter*|SevenZipArchiveDecoderExtractFromStream*` and record.
3. Write the unit tests (§5.1) and the integration test (§5.2). Take RED **before** the production
   change: unit tests 1/3/4 will not compile against the old constructor — that is expected; take the
   integration RED first (it compiles against the old code), record the read-count, then add the
   production change and record the unit RED/GREEN transition honestly.
4. Apply §4.1 → §4.2 → §4.3. Re-run: all new tests green, existing tests green without edits.
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SubstreamRoutingWriter|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~SevenZipExtract|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
6. Full run `dotnet test tests/Lzma.Core.Tests -c Release`.
7. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
8. `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
9. `git status --short` (must show ` M`, not `MM`), `git diff --numstat` → exactly four allowlist files.
10. Report `.agent/reports/C8_EXECUTOR_REPORT.md` **in English**, status first, with both read-count
    numbers and the threshold justification. Do NOT commit, do NOT push.

## 7. Acceptance criteria (team lead) and review questions

- Legacy behaviour preserved: default constructor does not throw; all existing writer tests green
  without edits.
- Strict mode throws only on overflow, after setting `SizeOverflow`; exact fill does not throw.
- The caller's `return InvalidData` stays inside the existing `try`, so streams are closed and the
  journal rolls back exactly as before. Only `SubstreamRoutingOverflowException` is caught.
- No `ExtractionBudget` added to the 7z path; no public API change; the exception type is `internal`.
- Integration RED recorded with two actual read-count numbers; result code unchanged.
- Full run number stated; UI 239 / 0 / 0; rebuild 0 / ≤ 67; `CheckForOverflowUnderflow` not enabled.
- For the reviewer: (a) can any folder decoder swallow the exception or leave the archive stream at a
  wrong position, affecting the next folder or rollback? (b) is the CPU saving real for the LZMA2 /
  BCJ2 / BZip2 decoders, or do they buffer the whole packed stream before writing? (c) does the
  `Stream.Null` routing for unselected entries (`:1228`) interact correctly with the abort?
  (d) is the doc-tail wording accurate: "write volume was already bounded; this removes the wasted
  decode work after refusal", plus "no absolute operation ceiling until C10"?

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
this step bounds write volume (it was already bounded) or that it adds an operation ceiling.
Acceptable: "the decoder is interrupted at the first overflow instead of processing the whole packed
stream", "the result code is unchanged", "the operation-wide budget is deferred to C10".
