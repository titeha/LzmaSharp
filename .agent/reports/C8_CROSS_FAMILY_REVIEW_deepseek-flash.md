# Cross-family review — C8 (`5850677`) + C8b (`cb95afe`) on `fix/sec004-codec-limits`

Reviewer: `deepseek/deepseek-flash` (agent `oracle`). Base `4572e12` → HEAD `cb95afe`.
Method: full read of the diff and of every symbol on the extraction path, plus **build + test + mutation experiments in a scratch copy outside the repository** (`W:\c8check\repo`, made with `tar`, repo untouched — `git status --short` empty at the end).

---

## VERDICT

**APPROVE_WITH_COMMENTS**

The production change is minimal, result-code-preserving, and does exactly one thing: it converts a silent "discard the excess and keep decoding" into an abort from inside the write callback. I found **no production defect**. The wiring gap that the team lead closed with C8b is real and C8b does catch it — I reproduced both directions independently (measured, not inferred). All findings below are test-fixture quality, test-comment accuracy and repository hygiene; none of them can produce a wrong extraction result or hide the specific regression C8b targets.

---

## BLOCKING / MAJOR / MINOR

**BLOCKING: 0.**
**MAJOR: 0.**

**MINOR: 6** (3 test-quality, 2 documentation-accuracy, 1 hygiene). Ordered by value.

| # | Category | Finding | Severity |
|---|---|---|---|
| MINOR-1 | test fixture + documentation | The header patch writes `C0 00 10`, which the 7z encoding decodes to **4096**, not 16 as every comment/commit message claims | MINOR |
| MINOR-2 | test gap | The assertion has only an upper bound (`reports.Count <= 4`), so a fixture rejected *before* decode (`reports=0`) or failing for an unrelated reason (`reports=1`) passes | MINOR |
| MINOR-3 | test comment (documentation) | "Counting bytes read from the archive does NOT work: the stream path reads the packed region into memory" is false for the single-LZMA2 fast path — a stronger channel existed | MINOR |
| MINOR-4 | scope / surgical rule | A pre-existing test line's comment was rewritten RU→EN inside `SubstreamRoutingWriter.Tests.cs` although the card forbids modifying existing tests | MINOR |
| MINOR-5 | hygiene | `144 KB` of duplicated production source left in the tree: `.agent/tmp/c8/dec.cs`, `.agent/tmp/c8/dec2.cs` (byte-identical to the shipped file) | MINOR |
| MINOR-6 | documentation (doc-tail) | The planned wording "устранена лишняя работа декодера после отказа" is accurate **only** for the single-LZMA2 incremental paths; for non-LZMA2 folders nothing is saved | MINOR |

### No code defects found

Explicitly: I looked for and did **not** find (a) a path where the new exception is swallowed or widened into a different result code, (b) a case where the abort changes the result of a legitimate archive, (c) a leak of the decoder's rented buffers, (d) a way for the abort to break the journal rollback or the stream disposal, (e) another writer in the 7z extract-to-directory path. Evidence in answers 2, 3, 42017 below.

---

## MINOR-1 — the fixture's declared size is 4096, not 16 (verified with the project's own decoder)

**File:** `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractFromStream.Tests.cs:222-235` (patch), `:170-171`, `:186-190` (comments), `:207` (signature), plus the C8b commit message.

**Fact.** 7z numbers are *not* varint: the first byte carries the count of extra little-endian bytes in its leading ones (`src/Lzma.Core/SevenZip/Model/SevenZipEncodedUInt64.cs:44-83`). Therefore:

```text
C4 00 00 -> 262144   (correct: 3-byte form of the real size)
C0 00 10 -> 4096     (what the test writes)
C0 10 00 -> 16       (what the test claims to write)
```

**Reproduction (ran it, in the scratch copy).** A probe test calling the production decoder directly:

```text
C0 00 10 -> 4096 (3 bytes)
C0 10 00 -> 16 (3 bytes)
C4 00 00 -> 262144 (3 bytes)
GetEncodedLength(16)=1  GetEncodedLength(262144)=3  TryWrite(16) len=1 bytes=10
```

Corroborated end-to-end: on the C8b fixture the progress denominator is **4096** (`reportvalues: 0/4096, 4096/4096`), i.e. `totalUnpackedBytes = 4096`, whereas the test name/comment says 16. The fixture was never checked by decoding the value it wrote — the only guard is `hits >= 1` (`:235`).

**Impact.** None on the current RED/GREEN discrimination: 4096 is still far below the first 64 KiB output chunk, so the abort fires and the measured 2 / 7 split stands. But (a) it is a false documented fact in a security test and in the commit message, and (b) it *narrows* the threshold margin: with the intended 16, the with-wiring report count stays 2 no matter how the output chunk size changes; with the actual 4096, any future reduction of the decoder's output chunk to ≤ 4096 bytes makes the count climb toward the `<= 4` limit and turns the test red for a wrong reason.

**Minimal fix** (3 lines, test file only):

```csharp
byte[] to = [0xC0, 0x10, 0x00];              // 3-byte encoding of 16
...
Assert.Equal(1, hits);                        // exactly one field, not ">= 1"
...
Assert.True(reports.Count >= 1);
Assert.Equal(expectedDeclared, reports[0].TotalBytes); // proves what the patch actually declared
```

**Assumption:** the team lead's intent was 16 (stated in `C8_REVIEW_PACKET.md` §2 and the commit message). If 4096 was intentional, then only the comment/message need fixing — but then `declaredUnpackSize: 16` at `:173` must go too.

---

## MINOR-2 — the assertion cannot distinguish "aborted by the wiring" from "never decoded"

**File:** `…ExtractFromStream.Tests.cs:189-190`.

**Finding.** `Assert.True(reports.Count <= 4, …)` is an upper bound only. Any outcome with 0 or 1 reports satisfies it together with `Assert.Equal(InvalidData, result)`.

**Reproduction (ran it, both cases).** Same fixture family, instrumented, current production code:

```text
[patched4096]                      result=InvalidData reports=2  reads=175   archive=246   <- intended
[valid archive, NextHeaderCrc flipped] result=InvalidData reports=0  reads=32    archive=246   <- listing rejection
[patched4096 + 1 corrupted packed byte] result=InvalidData reports=1  reads=99    archive=246   <- unrelated early failure
```

All three satisfy the shipped assertions. So if a future change to `SevenZipArchiveWriter.BuildLzma2ArchiveToStream` or to the header layout makes the hand-rolled byte patch land in the wrong field (or produce a header the reader rejects), C8b degrades silently into a "listing rejected" test and stays green — precisely the trap the team lead already hit once with the hand-built header. This is a **test gap**, not a code defect; the current fixture is verified to reach the overflow (see Q6), so the test is not vacuous *today*.

**Minimal fix:** `Assert.InRange(reports.Count, 1, 4)` (or `>= 2`, with the intent "the decoder reported at least once, so the plan and the decode started"), plus the `reports[0].TotalBytes` check from MINOR-1. This kills the `reports=0` class for one line. The `reports=1` class (an unrelated first-chunk decode failure) cannot be excluded without a test seam, which is out of scope — the honest move is to say so in the comment instead of implying the count proves the overflow.

---

## MINOR-3 — the stated reason for abandoning the bytes-read channel is wrong (the conclusion is right)

**File:** `…ExtractFromStream.Tests.cs:163-165`:

> "Counting bytes read from the archive does NOT work: the stream path reads the packed region into memory before decoding."

**Why it is inaccurate.** The "reads the whole region into memory" behaviour belongs to `SevenZipFolderDecoder.DecodeNonLzma2FolderFromStream` (`src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:299-313`: `byte[] localPacked = new byte[(int)regionSize]; ReadExactly(...)` then one `output.Write`). The fixture the test actually uses is a **single-LZMA2 folder**, which goes through `Lzma2Decoder.DecodeStreamToStream` (`src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs:226-330`) — it frames the packed stream chunk-by-chunk and writes `output.Write(outBuffer, 0, producedNow)` at `:306`. Bytes read from the archive therefore *do* differ before/after an abort on exactly this path.

**Measured (ran it):**

```text
zeros fixture (the shipped one):      wiring ON  reads=175      of 246       (1.4x  — weak channel)
                                      wiring OFF reads=246      of 246
incompressible 256 KiB fixture:       wiring ON  reads=60 101   of 266 086   (4.4x  — strong channel)
                                      wiring OFF reads=266 086  of 266 086
reports in all four rows: 2 (ON) / 7 (OFF)
```

**Consequence.** Choosing the report count was *correct for this fixture* (the packed region is only 153 bytes, so the I/O signature is 175 vs 246 — too tight to assert), but the recorded reason is a false generalization, and it closes off a strictly better channel: with an incompressible payload a bytes-read assertion (`reads < archive.Length / 2`) would be direct (I/O work), independent of the progress plumbing, and immune to the `reports=0` vacuity class of MINOR-2.

**Minimal fix:** rewrite the two comment lines to the real reason ("the packed region of this fixture is 153 bytes, so the I/O difference is only 175 vs 246; with an incompressible payload it is 60 101 vs 266 086"), and optionally keep the report count as the assertion. No test logic change is required.

---

## MINOR-4 — an existing test line was modified

**File:** `tests/Lzma.Core.Tests/SevenZip/Decoding/SubstreamRoutingWriter.Tests.cs` (hunk at old line 99):

```diff
-    Assert.False(writer.CrcMismatch); // CRC не задан — не сверяем
+    Assert.False(writer.CrcMismatch); // CRC not set — not checked
```

`C8_SPEC_PACK.md` §5.1 says "Existing tests must not be modified", and `AGENTS.md` §1/§5 require surgical changes. A comment-only edit has no functional effect and the neighbouring language rule argued for English in *new* tests, but this line belongs to a pre-existing test. **Minimal fix:** revert that one comment, or note it explicitly in the card as an approved deviation. Classification: documentation/scope, no risk.

---

## MINOR-5 — duplicated production source left in the repository tree

**Files:** `.agent/tmp/c8/dec.cs`, `.agent/tmp/c8/dec2.cs` (72 198 bytes each), gitignored via `.agent/`, so invisible to `git status`.

**Fact (ran it):** `diff .agent/tmp/c8/dec.cs src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` → **no differences**; no `MUTATION`/`EXPERIMENT` markers anywhere in them. This *corroborates* the C8 report's "file restored, sha256 verified" claim (the shipped file's hash is `f3e686db6159…`, matching the `f3e686db…` quoted in the C8 commit message) but leaves two stale copies of a security-critical file where a future agent or human may edit the wrong one. **Minimal fix:** delete `.agent/tmp/c8/`.

---

## MINOR-6 — doc-tail wording needs one qualifier

**Planned wording** (`C8_SPEC_PACK.md` §3/§8, `README`-tail): "объём записи уже был ограничен; устранена лишняя работа декодера после отказа; абсолютного потолка операции нет до C10".

**Assessment.** Two of three clauses are accurate as stated; the middle one is accurate only on part of the path:

- "write volume was already bounded" — accurate, in the precise sense *bounded by the sum of the declared per-substream sizes* (`SevenZipArchiveDecoder.cs:1224/:1228`, checked at `:1267`). It must not be read as a cap on declared volume: a hostile archive can still declare a huge volume (the disk side is caught by the free-space pre-flight, the memory side by the RES-002/RES-003 policy). The third clause already prevents over-reading.
- "removes the wasted decode work after refusal" — true for the single-LZMA2 incremental paths only (`DecodeFolderToStream` fast path → `Lzma2Decoder.DecodeToStream:191`, and `DecodeStreamToStream:306`; measured: decode stops at reads 175/246 and 60 101/266 086). For non-LZMA2 folders the fallback decodes fully in memory first (`SevenZipFolderDecoder.cs:299-313`), and every in-memory coder is bounded to its declared unpack size (`DecodeOneCoder` uses `folderUnpackSizes`, `:716-725`; `DecodeBounded`/`DecodeToArrayBounded`/buffer-sized `Decode` elsewhere), so an overflow there fires only after the whole decode — saving ≈ 0.
- "no absolute operation ceiling until C10" — accurate and must stay.

**Minimal fix:** "…устранена лишняя работа декодера после отказа **на инкрементальных LZMA2-путях; для не-LZMA2 folder'ов потоковый путь сначала декодирует packed-регион в память, поэтому там экономии нет**…". Classification: documentation accuracy.

---

## JUDGEMENT ON §4 (contract defects and the replacement channel)

**The two contract defects are real, and the executor's refusal was the correct behaviour. I verified both facts myself; the executor did not overstate them.**

1. `SevenZipFolderDecoder.DecodeNonLzma2FolderFromStream:299-313` — the whole packed region is materialized into `byte[] localPacked` and the result is written with a single `output.Write(decoded, 0, decoded.Length)` (`:313`). No byte-count difference can appear on the archive stream for a non-LZMA2 folder.
2. `SevenZipFolderDecoder.TryDecodeCopyCoder:1212-1221` — `decoded = input.ToArray(); return decoded.Length == expectedUnpackSize ? Ok : InvalidData;`. A Copy coder either returns `InvalidData` **before** any routing write, or writes exactly the declared size (exact fill, no overflow). A Copy fixture can never reach the overflow branch. Confirmed by reading and consistent with the executor's measured `NotSupported`/88-bytes RED.
   → Therefore C8 §5.2 was unachievable as written. Marking the executor PARTIALLY BLOCKED instead of weakening the assertion was right, and reverting the integration file was right.

**The replacement channel is genuine — verified by controlled mutation, in both directions:**

```text
call site abortOnOverflow: true   (HEAD)  -> C8B PASSES   reports=2
call site abortOnOverflow: false  (mutation, scratch) -> C8B FAILS   "reports=7: strict wiring must abort…"
full suite, wiring ON :  1903 passed / 5 skipped / 1908   (matches packet §3 exactly)
full suite, wiring OFF:  1902 passed / 1 FAILED (C8B) / 5 skipped / 1908
```

So C8b is the **only** test in the 1903-test suite that notices the wiring removal — the team lead's original gap analysis and the C8b commit message are accurate, and I reproduced them on a different SDK patch (`10.0.112`, the repo pins `10.0.101`).

**Is it robust?** Mostly. The abort is proven to come from the routing writer and not from an earlier rejection: with wiring ON the archive stream is abandoned mid-packed-region (`reads=175`, `filePos=114` of a 246-byte archive; `reads=60 101` of 266 086 on an incompressible fixture) while wiring OFF reads everything and yields 7 reports. The `hits >= 1` guard would fail loudly if the writer stopped emitting the 3-byte size encoding. Residual weakness is MINOR-2 (only an upper bound) and MINOR-1 (the declared value is not asserted).

**Is the report-count channel stable across platforms / GC / threading?** In principle yes, and I found no mechanism for instability: the decode of one folder is single-threaded (`Parallel.For` exists only in the *writer* paths, `SevenZipArchiveWriter.Streaming.cs:162/:314`, `…Solid.cs:210`; nothing in `src/Lzma.Core/SevenZip/Decoding`), the output chunk size is the constant `_defaultOutputChunkSize` (`Lzma2Decoder.cs`), the payload is fixed at test-compile time, and progress is delivered synchronously on the decoding thread (measured: `IProgress<string>` `currentFile` also fires exactly once, `currentFile=1`). The count is a function of payload size ÷ output chunk size, not of timing, GC or core count. I reproduced 2/7 bit-for-bit on a different SDK patch and in a fresh build tree. **I did not run Linux/macOS**, so cross-OS stability is argued, not measured.

**Is threshold 4 justified by the 2/7 split?** Justified in the sense that it has margin on both sides (2 → 7; the test needs an environment where the with-wiring count is 2–4 and the without-wiring count is ≥ 5). It is a coarse threshold, but the two populations are not close: with-wiring = 1 initial report + one internal report before the first overflowing write = 2 structurally; without-wiring = 1 + 5 internal + 1 per-folder = 7. Two caveats worth recording in the test comment: (a) the margin is a function of the *declared* size relative to the output chunk — with the intended 16 it is chunk-size-independent, with the actual 4096 it is not (MINOR-1); (b) if anyone later shrinks the 256 KiB payload to < 4 chunks, the without-wiring count drops into the accepted range and the test silently loses its discrimination (the payload size is the thing to protect, not the threshold).

---

## ANSWERS TO QUESTIONS 1–8

### Q1 — Legacy compatibility of the optional parameter

**Verdict: preserved. Verified by build + tests, and by mutation.**

* All constructions of `SubstreamRoutingWriter` in the repository (exhaustive `grep -rn "SubstreamRouting"` over `src/ tests/ bench/ benchmark/ diag/`):
  * production — exactly **one**: `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1237` (with `abortOnOverflow: true`); the delegate type is at `:814`, the `Segment` list at `:1202`, segment construction at `:1224` (file) and `:1228` (`Stream.Null`);
  * tests — `SubstreamRoutingWriter.Tests.cs:28, :52, :67, :82, :97` (one-argument, legacy, untouched) and `:114, :138, :153, :171` (new; `:138` intentionally one-argument to pin the legacy default).
* The class is `internal` (`SubstreamRoutingWriter.cs:31`) with `InternalsVisibleTo` only for `Lzma.Core.Tests`/`Benchmarks` (`Lzma.Core.csproj:36-37`), so there is no public API surface and no external caller to break; the default value `false` (`:49`) keeps the old behaviour for every omitted argument.
* Measured: `dotnet test --filter "~SubstreamRoutingWriter"` → **9 passed / 0 failed / 0 skipped** (5 legacy + 4 new). Full suite green (1903/5/1908).
* Mutation "flip the default to `true`" (scratch): the legacy test `ЛишниеБайты_ПомечаютПереполнение` **and** the new `C8_LegacyMode_Overflow_DoesNotThrow` both fail → backward compatibility is pinned by two independent tests, not by a comment.
* Only nit (MINOR-4): one pre-existing comment line was re-translated in the test file.

### Q2 — Exception routing, swallowing, stream/journal state

**Verdict: no decoder can swallow it; rollback and disposal are unaffected. Verified by code read over every catch in the path and by an end-to-end rollback measurement.**

* The only handler: `SevenZipArchiveDecoder.cs:1246-1255` — `try { decodeFolder(...) } catch (SubstreamRoutingOverflowException) { return InvalidData; }`, placed **inside** the existing per-folder `try`, whose `finally` (`:1277-1302`) disposes every open `FileStream`, and inside the operation-level `try/finally { if (!committed) journal.Rollback(); }` (`:1327-1333` / `:1336`). Result code is exactly the one the old flag check produced (`:1267`), so nothing downstream can behave differently.
* Exhaustive `catch` inventory for the decode path (`grep -n catch` over `src/Lzma.Core/SevenZip/Decoding/*.cs` and `src/Lzma.Core/Lzma2/Decoder/*.cs`):
  * `SevenZipFolderDecoder.cs` — **no catch at all** (neither in `DecodeFolderToStream`, `DecodeFolderStreamToStream`, `DecodeNonLzma2FolderFromStream`, nor in any coder);
  * `Lzma2Decoder.cs` — no catch; only `finally` returning pooled buffers (`:210`, `:329-330`) exactly once per unwind;
  * `Lzma2IncrementalDecoder.cs:224` — `catch (ArgumentOutOfRangeException)` around constructing the LZMA1 decoder (type mismatch → cannot intercept);
  * `SevenZipBcj2Decoder.cs:180` — `catch (InvalidOperationException)` around array output, and BCJ2 in this path never writes into a `Stream`;
  * `SevenZipArchiveDecoder.SafeExtraction.cs:329` — filtered (`IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException`) around reading FS attributes (path pre-flight, before decoding);
  * `SevenZipArchiveDecoder.cs:1354-1465` — `ArgumentOutOfRangeException` / `IOException` / `UnauthorizedAccessException` / `PlatformNotSupportedException` / `ArgumentException` / `NotSupportedException` for timestamps and FS metadata, after the data phase;
  * `SevenZipArchiveDecoder.cs:1287` — the only `catch (Exception ex)`; it is *inside* the disposal loop (`foreach (FileStream fs in openStreams) try { fss.Dispose(); } catch (Exception ex)`), so it cannot see the decoding abort.
* No `catch (Exception)` / `catch (System.Exception)` anywhere between the writer and `:1250`; therefore the abort cannot be converted into `InternalError`, `NotSupported`, a crash, or a wrapped `AggregateException`. There is no threading in the decode path (no `Task.Run`, no `new Thread`, no `Parallel.*` in `src/Lzma.Core/SevenZip/Decoding`), so no cross-thread marshalling of the exception exists.
* Journal/stream state, measured: after the aborting extraction the destination directory holds **0 entries** (`dest entries after: 0 []`) for both the corrupted-header and the overflowing fixture, i.e. the staged files were closed before `Rollback()` (Windows can delete them) and the rollback completed. Directory creation and empty-file staging happen before any decode and are tracked by the journal the same way.
* Archive-stream position: left mid-packed-region (measured `filePos=114`; the fast stream path sets `archive.Position = fileOffset` at `SevenZipFolderDecoder.cs:~222` and reads forward). This is *not* a new class of behaviour — the stream position after any failed extraction was never specified — and no subsequent folder is decoded, so it cannot affect rollback or a later folder. Worth one sentence in the doc-tail only if the owner wants to promise a position (I would not).

### Q3 — Where the saving is real, and the doc-tail wording

**Verdict: the saving is real on the incremental LZMA2 paths (both span and stream), and ~0 on the non-LZMA2 fallback. The wording is correct but needs the fallback qualifier (MINOR-6).**

* LZMA2 span fast path: `SevenZipFolderDecoder.cs:72-108` → `Lzma2Decoder.DecodeToStream` (`:141-206`) writes `output.Write(buffer, 0, writtenNow)` at `:191` per output chunk of `_defaultOutputChunkSize` (64 KiB). The throw therefore lands on the first chunk that overflows. **Measured:** on the C8b zeros fixture the abort happens with `reads=175` of 246 (the decoder was stopped inside the packed region, not after it).
* LZMA2 stream fast path: `SevenZipFolderDecoder.cs:217-231` → `Lzma2Decoder.DecodeStreamToStream` (`:226-330`) frames the packed stream chunk by chunk (`ReadExact` + `output.Write(outBuffer, 0, producedNow)` at `:306`), so the abort stops **both** decode and further reads. **Measured:** `reads=60 101` vs `266 086` on an incompressible 256 KiB fixture (4.4×).
* Non-LZMA2 fallback: `SevenZipFolderDecoder.cs:299-313` reads the entire packed region into `byte[] localPacked` before decoding and writes once (`:313`). In addition, every in-memory coder is bounded by its declared unpack size (`DecodeOneCoder(..., expectedUnpackSize: expectedSize)` at `:716-725`; `BZip2Decoder.DecodeBounded`, `DecodeToArrayBounded`, a pre-sized `byte[expectedUnpackSize]` for Deflate/PPMd), so an overflow there is reachable only when the header's substream sizes disagree with the coder's unpack size — and even then it fires *after* the full decode. Saving ≈ 0. C8b correctly uses an LZMA2 folder; a Copy/BCJ2/PPMd fixture would not have demonstrated anything.
* Wording judged accurate with one qualifier: "write volume was already bounded" (by the declared per-substream sizes — not an absolute ceiling), "removed wasted decode work after refusal" (**on the incremental LZMA2 paths**), "no absolute operation ceiling until C10" (must stay). No absolute ceiling is claimed anywhere by the change, and none exists.
* One structural point worth putting in the doc-tail: the change **cannot** alter a result code, because `!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch` (`:1267`) already returned `InvalidData` for every overflow; this is corroborated by the untouched 1903-test suite.

### Q4 — `Stream.Null` routing for unselected entries

**Verdict: interacts correctly; an unselected entry cannot cause an abort that would not otherwise happen. Verified by code and by experiment on a real solid multi-substream archive.**

* Code: both branches add exactly one segment of identical geometry — `new Segment(fs, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc)` (`:1224`) vs `new Segment(Stream.Null, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc)` (`:1228`). Segment count, order, lengths and CRCs are selection-independent; only the sink differs, and `Stream.Null.Write` is a no-op that cannot fail. The CRC of an unselected substream is still validated (it is computed in `Write` before the target call), so the abort does not weaken CRC checking.
* Experiment (span path, strict mode ON — the same shared core `ExtractHeaderToDirectory`), asset `TestData/Real/solid_a_empty_b_lzma2_d1m_mhc.7z` (one folder, `a.bin` 4096 + `b.bin` 6000 as two substreams):
  ```
  no filter          -> Ok, files=[a.bin:4096, b.bin:6000]
  select a.bin only  -> Ok, files=[a.bin:4096]      (b.bin -> Stream.Null, second segment)
  select b.bin only  -> Ok, files=[b.bin:6000]      (a.bin -> Stream.Null, FIRST segment)
  ```
  Exact fill across a `Stream.Null` segment in both orderings, no spurious abort, byte-exact output. (The stream path on that asset returns `NotSupported` even for listing — a pre-existing limitation of `SevenZipArchiveStreamReader`, unrelated to C8.)
* New false-accepts: none. An overflow inside an unselected region returns `InvalidData`, exactly as the legacy flag path did.

### Q5 — Is deferring the operation budget to C10 sound?

**Verdict: yes, the redundancy argument holds for the extract-to-directory path; I could not construct a path where the sum of actual output exceeds the sum of declared sizes while the operation reports `Ok`.**

* Every data-file plan entry is exactly one header-declared substream size: `ExtractionPlan.cs:218-251` takes `sub.UnpackSizesPerFolder`, or, when `SubStreamsInfo` is absent, derives the single size from the folder's final output size (`TryGetFolderFinalOutSize`); `:263-270` requires `totalUnpackStreams == nonEmptyFilesCount`, so the 1:1 mapping is enforced. Every substream becomes exactly one segment (`:1210-1233`). Therefore `sum(segments) == sum(declared substream sizes)` per folder.
* Per folder the operation can only return `Ok` when the routing reports `IsComplete && !SizeOverflow && !CrcMismatch` (`:1267`) — i.e. actual == declared. C8 only makes that refusal happen earlier; it adds no new acceptance and removes no acceptance.
* Folders skipped by the filter (`:1172-1178`) contribute 0 to both the actual sum and the `totalUnpackedBytes` denominator (`:1177-1191`), so the invariant is preserved for partial extraction.
* Hence a budget derived from the declared sizes would be decorative today; it becomes meaningful only with an attacker-independent absolute ceiling, which is C10's public-options work. I agree with the deferral, and the difference from ZIP is legitimate: in ZIP the budget exists because the per-entry check is only a post-decode comparison (`ZipStreamExtractor.cs:197, :257`), a reason that does not transfer to 7z.
* Honest caveats to keep in the doc-tail: the per-folder bound is the **declared** size, so a hostile archive can declare an enormous volume (the disk side is caught by the free-space pre-flight, the memory side by RES-002/RES-003); and an underrun (output < declared) is still only detected after the packed stream ends. Neither is a budget defect; both are the reason "no absolute operation ceiling" must stay in the wording.

### Q6 — Test quality (vacuity, fixture reachability, header patch soundness)

**Verdict: no vacuous test among the five; the C8b fixture demonstrably reaches the routing overflow; the header patch is mechanically sound but patches the wrong value and is only partially guarded.**

* The four unit tests are all discriminating — verified by mutation in the scratch copy:
  * "throw removed" (`if (false && _abortOnOverflow)`) → `C8_StrictMode_Overflow_ThrowsAndSetsFlag` **and** `C8_StrictMode_MultipleSegments_OverflowAfterLast` fail, the other 7 pass;
  * "default flipped to `true`" → `C8_LegacyMode_Overflow_DoesNotThrow` and the pre-existing `ЛишниеБайты_ПомечаютПереполнение` fail;
  * `C8_StrictMode_ExactFill_DoesNotThrow` is a genuine boundary (it fails if the throw is hoisted above the fill path) — unchanged by both mutations, as expected.
* C8b is genuine: with the wiring removed the same fixture decodes all 256 KiB (`reads=246`, `reports=7`), with the wiring present the decode stops mid-region (`reads=175`, `reports=2`) — the only difference between the two runs is the `throw` inside the writer, so the overflow branch was reached. It is also the only test that notices the regression (`1902 passed / 1 failed` in the mutated tree).
* Not vacuous, but **not specific** (MINOR-2): `reports=0` and `reports=1` outcomes also satisfy the assertions — proven with a broken `NextHeaderCrc` (reports=0) and with one corrupted byte inside the packed chunk (reports=1).
* Header patch soundness: length-preserving 3-byte → 3-byte rewrite plus `NextHeaderCrc` and `StartHeaderCrc` recomputation (`:237-243`) is mechanically correct (the archive parses, lists and decodes in all my probes), and `nh.CopyTo(archive.AsSpan((int)nhOffset))` is length-safe. Two defects: the replacement value is 4096, not 16 (MINOR-1), and the loop rewrites **every** occurrence of `C4 00 00` (`:227-234`) while the guard only requires `hits >= 1` — in this fixture exactly one occurrence exists (I printed the raw next header and counted: `hits=1`), but a second occurrence in a size/CRC/name field would be silently corrupted into a fixture that no longer tests the overflow. Dependence on writer internals: it depends on (a) the 256 KiB payload continuing to be encoded as the 3-byte `C4 00 00`, (b) the next header staying unencoded, (c) the writer continuing to emit `kCodersUnpackSize` in that length. (a)/(b) fail loudly (`hits == 0` → assertion); (c) or a wrong-field hit can fail silently (MINOR-2). Fixes: `Assert.Equal(1, hits)`, the correct `C0 10 00`, and `reports[0].TotalBytes` as the value assertion.

### Q7 — Boundary: exact fill must not abort, overflow after the last segment must abort

**Verdict: both covered, and `SizeOverflow` is set before the throw so a flag-checking caller sees the same picture.**

* Exact fill in strict mode: `SubstreamRoutingWriter.Tests.cs:148-160` — write exactly N bytes, no throw, `IsComplete == true`, `SizeOverflow == false`, target content exact.
* Overflow after the last segment: `:164-190` — two segments filled exactly, one extra byte → `SubstreamRoutingOverflowException`, `SizeOverflow == true`, and **both** targets received their exact content (so the abort fires at the segment-list end, not mid-routing).
* Flag-before-throw: `SubstreamRoutingWriter.cs:83-90` sets `SizeOverflow = true` and only then throws; asserted in `:128` after catching. The production caller returns `InvalidData` without reading the flag (`:1254`), which is the same result the flag check at `:1267` would produce — no divergence.
* Integration-level exact fill under strict mode: covered indirectly and verified — the pre-existing tests that extract valid archives still pass (`1903/5/1908`), and my probe on a valid 256 KiB single-LZMA2 archive returns `Ok` with the full 262 144 bytes extracted and 8 reports (no spurious abort).
* Gap (informational, not a defect): an *underrun* (decoder stops short of the declared size) is still detected only after the packed stream ends — `IsComplete` false → `InvalidData`. There is no early detection possible for underruns, and none is claimed.

### Q8 — Anything missed: decoders still running to completion, other unbounded writers

**Verdict: no other writer in the 7z extract-to-directory path; two residual "no saving" areas are already documented or belong to other cards. Nothing here is a C8 defect.**

* Only sinks: `:1224` (staged `FileStream`) and `:1228` (`Stream.Null`). Empty files are created with `File.WriteAllBytes(path, [])` (`:1159`), directories with `Directory.CreateDirectory` (`:1088`) — both bounded. The journal copies/restores *pre-existing* files only. No other `Stream` receives decoded output.
* The only way a decoder can still run to completion after a refusal is an **underrun** (Q7) or the **non-LZMA2 fallback** (Q3), where the refusal is computed after the in-memory decode. Both are consequences of the decoder architecture, not of a missing abort; the doc-tail must say so (MINOR-6). The `SizeOverflow` thrown in the fallback also only fires post-decode — the change is neutral there, not harmful.
* `DecodeToArray` / `DecodeToEntries` (in-memory listing routes) are a different entry point, already bounded by RES-002/RES-003, and out of C8's scope. I did not audit them beyond confirming they never write into `SubstreamRoutingWriter`.
* One cosmetic observation, no action: because the caller clamps every value to `totalUnpackedBytes` (`:1242-1243`), the progress *values* are identical for "aborted" and "fully decoded" — only the count differs. That is what makes the C8b channel work, but it also means a UI progress bar cannot distinguish the two; it will simply show 100 % on both. Not a defect (the result code is `InvalidData`), worth knowing for C13.

---

## WHAT I DID NOT VERIFY

Ran (exact commands, scratch copy `W:\c8check\repo`, SDK `10.0.112` — the repo's `global.json` pins `10.0.101`):

```text
tar -cf - --exclude=./.git --exclude=./.agent … | tar -xf - -C /w/c8check/repo     # 20 MB source copy
dotnet build tests/Lzma.Core.Tests -c Release              -> 0 errors / 63 warnings
dotnet test  … --no-build --filter "~SubstreamRoutingWriter" -> 9 passed / 0 failed / 0 skipped
dotnet test  … --no-build (whole suite, wiring ON)          -> 1903 passed / 5 skipped / 1908
dotnet test  … --no-build (whole suite, wiring OFF = false) -> 1902 passed / 1 FAILED (C8B) / 5 skipped / 1908
mutation "throw removed"                                    -> 2 failed (the two throw tests) / 7 passed
mutation "ctor default = true"                              -> 2 failed (legacy+neighbour) / 7 passed
instrumented probes (7 of them) for reports/reads/result/rollback/entry-encoding
git status --short (repo) -> empty;  git diff 5850677..cb95afe -- src/ -> empty
git diff 4572e12..cb95afe --numstat -> 4 files: 16/2, 19/1, 95/0 (test), 86/1 (test)
sha256 SevenZipArchiveDecoder.cs = f3e686db6159… (matches the hash quoted in the C8 commit message)
```

Not verified:

* I did **not** run `Lzma.Ui.Tests` (239/0/0 is taken from the packet/commit message).
* I did **not** run a whole-solution `dotnet build -c Release -t:Rebuild`; my figures (0 errors / 63 warnings) are for `Lzma.Core` + `Lzma.Core.Tests` only, so the packet's "67 warnings" is a different scope and I cannot confirm the "≤ 67" acceptance criterion.
* I did **not** run on Linux or macOS, and not on a second machine. Cross-platform stability of the 2/7 report counts is argued from the code (single-threaded decode, constant chunk size, fixed payload) and reproduced across SDK patch versions only.
* I did **not** exercise a **spanned/multi-volume** archive, an **AES/GOST/PPMd/BCJ2** folder, or a **2-substream folder on the stream path** at integration level (only by code reading for exception routing). The only real multi-substream fixture I could drive was `solid_a_empty_b_lzma2_d1m_mhc.7z` on the span path; solid archives are `NotSupported` through `SevenZipArchiveStreamReader` even for listing (pre-existing, unrelated to C8).
* I did **not** mutate `SevenZipArchiveWriter` to prove that `hits == 0` fires if the size encoding changes; the guard is read, not exercised.
* I did **not** measure CPU time or wall-clock — "saving" is evidenced by bytes read from the archive stream and by the number of decode reports, not by timing.
* I did **not** audit the ZIP path, the UI layer, C9 (open handles) or C10 (public limits); no budget has been added to the 7z path (confirmed: `ExtractionBudget` is referenced only from `ZipStreamExtractor.cs:197/:257`).
* I did **not** verify why the 5 skipped tests are skipped.

The repository itself is unmodified by this review: every write went to `W:\c8check\` and `%TEMP%`; `git status --short` in `W:\Projects\Windows\LzmaSharp` is empty.