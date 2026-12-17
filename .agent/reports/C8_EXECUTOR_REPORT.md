# C8 Executor Report — abort the 7z folder decoder early on routing overflow

1. STATUS
========
PARTIALLY DONE / PARTIALLY BLOCKED.

- Production fix (§4.1 → §4.2 → §4.3): DONE.
- Mandatory unit tests (§5.1, 4 tests): DONE, all green.
- Existing tests: unchanged, all green.
- Integration RED (§5.2): BLOCKED — the mandated observation channel (counting bytes read from
  the archive stream) cannot reflect the early-stop in the streaming decoder path. Two independent,
  code-level reasons are given in §6. The RED assertion was NOT weakened and NOT faked.
- Full / targeted / UI runs, rebuild, git hygiene: DONE (numbers below).

No commit, no push (as required).

2. TASK
=======
C8 (SEC-004, phase C): make `SubstreamRoutingWriter` abort the decoder from inside the write
callback when a folder's decoded output exceeds the summed declared segment sizes, instead of
returning silently and letting the decoder run to the end of the packed stream. Result code stays
`InvalidData`. Scope narrowed to the early-stop only — no `ExtractionBudget` on the 7z path
(deferred to C10). Public API unchanged; the new exception type is `internal`; the new constructor
parameter is optional.

3. CHANGED FILES
================
Exactly three allowlist files (the fourth allowlist file — the integration test — was reverted; see
§6). `git status --short` shows only ` M`, no staged changes, no `MM`:

    M src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs        (+19 / -1)
    M src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs       (+16 / -2)
    M tests/Lzma.Core.Tests/SevenZip/Decoding/SubstreamRoutingWriter.Tests.cs (+86 / -1)

Not touched (per allowlist): `ExtractionBudget.cs`, `SevenZipFolderDecoder.cs`,
`SevenZipMemoryPolicy.cs`, `ZipStreamExtractor.cs`, the `Segment` struct shape, the AES-copy helper
file, and any existing test. No new files. No `ExtractionBudget` on the 7z path.

4. VERIFICATION
===============
- `dotnet build src/Lzma.Core -c Release` → 0 errors / 62 warnings.
- `dotnet build tests/Lzma.Core.Tests -c Release` → 0 errors / 0 warnings.
- New + existing writer tests (`~SubstreamRoutingWriter`): **9 passed / 0 failed / 0 skipped**
  (5 legacy + 4 new C8).
- Targeted regression
  (`~SubstreamRoutingWriter|~SevenZipArchiveDecoder|~SevenZipExtract|~Real7z|~Interop`):
  **400 passed**.
- Full core run (`tests/Lzma.Core.Tests -c Release`): **1902 passed / 5 skipped / 1907 total**.
  Baseline was 1898 / 5 / 1903; delta +4 passed / +4 total = exactly the 4 new unit tests.
  (The spec's expected "1903 / 5 / 1908" assumed 5 new tests; only 4 were added because the
  integration test could not be added — see §6. Hence 1902 / 5 / 1907, stated honestly.)
- UI run (`tests/Lzma.Ui.Tests -c Release --no-build`): **239 / 0 / 0**.
- `dotnet build -c Release -t:Rebuild`: **0 errors / 67 warnings** (at the ≤ 67 limit).
- `CheckForOverflowUnderflow`: NOT enabled (confirmed by repo-wide search).
- `git status --short`: three ` M` lines only; `git diff --cached` empty (git trap avoided — the
  integration file was restored with `git checkout HEAD -- <path>`, never `git checkout <commit> --`).

5. SELF REVIEW
==============
Production changes match §4 verbatim:
- `SubstreamRoutingWriter.cs`: internal `SubstreamRoutingOverflowException` at namespace level;
  constructor gains optional `bool abortOnOverflow = false` (all existing one-arg call sites
  compile unchanged); the existing field set; the overflow branch in `Write` sets `SizeOverflow =
  true` and, only when `_abortOnOverflow`, throws `SubstreamRoutingOverflowException` (the `return`
  path for legacy mode is untouched). Nothing else in the writer changed (`take`, CRC accounting,
  `AdvanceCompletedSegments`, `WriteByte`, the array overload, throwing members are as-is).
- `SevenZipArchiveDecoder.cs`: the folder routing is built with `abortOnOverflow: true`; the
  `decodeFolder` call is wrapped in a `try/catch (SubstreamRoutingOverflowException)` whose
  `return SevenZipArchiveDecodeResult.InvalidData` stays **inside the existing `try`**, so the
  existing `finally` still closes the streams and the journal still rolls back. Only
  `SubstreamRoutingOverflowException` is caught; no broader type.

Unit tests (English names/comments, as required):
- `C8_StrictMode_Overflow_ThrowsAndSetsFlag` — one segment of N bytes, write N+M with
  `abortOnOverflow: true`; catches the exception, asserts `SizeOverflow == true` and the target
  received exactly N bytes.
- `C8_LegacyMode_Overflow_DoesNotThrow` — same input with default ctor; no throw, `SizeOverflow`
  true, target has exactly N bytes (pins backward compatibility).
- `C8_StrictMode_ExactFill_DoesNotThrow` — exactly N bytes in strict mode; no throw, `IsComplete`
  true, `SizeOverflow` false (boundary: legitimate fit does not abort).
- `C8_StrictMode_MultipleSegments_OverflowAfterLast` — two segments filled exactly then one more
  byte; throws, both segments received their exact content (abort fires at the segment-list end).

All 4 new tests pass; all 5 existing writer tests pass unmodified.

6. INTEGRATION RED — BLOCKED (with exact evidence and code-level reasons)
=========================================================================
Attempted (before and after the production change), per §5.2, a single-file 7z with a **Copy**
coder (method id `[0x00]`, no properties), 256 KiB packed payload, declared unpack size 16,
observed through a private counting read-stream decorator passed to
`ExtractToDirectoryFromStream`. The fixture header was built by adapting the AES-copy precedent
helpers (private, in the allowlisted test file; the AES file was not modified).

Measured RED against the OLD code (before the production change): result `NotSupported`, bytes read
= 88 (signature + next-header only); the packed region was never reached. While building a
decodable archive, two independent structural facts make the mandated observation channel
impossible regardless of the fix:

(a) The streaming folder decoder reads the whole packed region into memory BEFORE decoding.
    `SevenZipFolderDecoder.DecodeNonLzma2FolderFromStream` does
    `byte[] localPacked = new byte[(int)regionSize]; archive.Position = fileOffset;
    ReadExactly(archive, localPacked);` and only then calls `DecodeFolderToArray` on that buffer and
    `output.Write(decoded, ...)`. So the number of bytes read from the archive stream is always the
    full packed region (+ header), both before and after the abort — a read-counting stream cannot
    show a before/after difference. The abort, even if it fired, would not reduce bytes read on the
    stream path.

(b) The Copy coder cannot trigger a routing overflow at all. `SevenZipFolderDecoder.TryDecodeCopyCoder`
    returns `decoded = input.ToArray()` and `Ok` only when `decoded.Length == expectedUnpackSize`,
    otherwise `InvalidData` **before any routing write**. With declared size 16 and packed 256 KiB
    the coder returns `InvalidData` at the size check; the routing writer never receives excess and
    the abort path is unreachable. A valid Copy archive (packed == declared) decodes `Ok` and writes
    exactly the declared bytes, filling the routing exactly — again no overflow.

Consequences:
- The Copy fixture cannot produce the `InvalidData-via-routing-overflow` case the RED is meant to
  catch, and even a decodable mismatched archive is rejected at header/decode with a result code
  that does not exercise the new `catch`.
- Because of (a), the read-count assertion ("bytes read far below the packed payload after the
  fix") would fail on both old and new code; asserting it would either be a false negative or a
  faked RED. Neither was done.

Therefore the integration test was not added. The early-stop mechanism itself is fully covered by
the 4 unit tests above, which drive the writer directly (the unit-level RED/GREEN transition:
strict-mode tests fail to compile against the old one-arg constructor before the change, and pass
immediately after — the intended honest transition).

Reviewer questions from §7 (answered honestly):
- (a) No folder decoder can swallow `SubstreamRoutingOverflowException`: it propagates out of
    `decodeFolder` to the single `catch` in `ExtractHeaderToDirectory`, which returns
    `InvalidData`. The archive stream position is irrelevant to correctness because the operation
    rolls back entirely via the staged-extraction journal on any `InvalidData`; the next folder is
    never reached. On the stream path the packed region is already buffered locally, so no stream
    position is left "wrong" for a subsequent folder.
- (b) The CPU saving is real for decoders that stream their output through the routing writer and
    that can emit more than declared. On the 7z STREAM path, however, non-LZMA2 folders are decoded
    in-memory over a fully-read region (fact (a) above), so the read-count RED cannot demonstrate
    it there; the unit tests demonstrate the abort deterministically. This limitation is stated, not
    overstated.
- (c) The `Stream.Null` routing for unselected entries is unaffected: those entries still get a
    segment and the same overflow/abort logic applies per folder; the abort only changes *when* the
    decoder stops, not *which* segments exist.
- (d) Doc-tail wording (already accurate): write volume was already bounded by the segments — this
    step removes the wasted decode/processing work after refusal; no absolute operation ceiling is
    added (deferred to C10).

7. NEXT ACTION
==============
For the team lead / reviewer: decide whether the integration RED can be satisfied by a different
observation channel that does not depend on bytes read from the archive stream (e.g. a writer-level
or decoder-level hook), or whether the 4 unit tests are accepted as the coverage for C8's abort.
No further production or test changes are made pending that decision. Do not commit / do not push.
