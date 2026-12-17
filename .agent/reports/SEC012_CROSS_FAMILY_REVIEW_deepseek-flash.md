I have all the evidence I need. Writing the final review report.

---

# SEC-012a + SEC-012b — cross-family review (`deepseek/deepseek-flash`)

**Review basis (honest statement first).** I read the code at HEAD `4a20b15`: `watchdog_diff` reports
*"No working-tree changes against reviewer-launch HEAD 4a20b1523cfc"*, so the tree I read is the
committed state. I had **no shell**, so I could not run `git diff a070f5c..4a20b15` and did **not**
review the commit range as a diff; I verified every change claimed in packet §3 at its HEAD location
instead (all confirmed, line numbers in the answers below). All build/test numbers and both independent
RED values are taken as **given facts** from packet §4; I re-checked their *plausibility* against the
code by arithmetic where possible (Q9) but did not run anything.

---

## VERDICT: APPROVE_WITH_COMMENTS

The fix does what it claims for both codecs. The load-bearing properties that matter for the security
goal were confirmed by reading:

1. The LZMA2 output span is genuinely clamped (`Lzma2Decoder.cs:403` + `:399`), so the decoder cannot
   write past the remaining allowance even though `GetSpan(sizeHint)` may return a longer span.
2. `DecodeToArrayBounded` returns `Lzma2DecodeResult.NeedMoreOutput` **only** on the limit path
   (`Lzma2Decoder.cs:396`; the loop returns every other result at `:421-427`), so the two callers'
   `NeedMoreOutput → InvalidData` mapping is unambiguous.
3. The BZip2 output is written through exactly one site (`BZip2Decoder.cs:177`), and that site refuses
   before the byte is written (`:158-162`), so the limit is enforced for every produced byte.
4. The explicit `NeedMoreOutput` branch at `SevenZipFolderDecoder.cs:1055` is **necessary**, not
   defensive decoration: without it a zero-declared folder with an all-zero packed tail would be
   reported `Ok` (counter-example in Q3).

One real code defect was introduced by SEC-012b (narrowing `long → int` for the BZip2 start capacity);
it is not reachable from the 7z routes and is a one-line fix, so I do not block the merge.

```
BLOCKING: 0 — none.
MAJOR:    1
MINOR:    6
```

---

## BLOCKING

**none.**

Why nothing is blocking: the measured attacks from `BRANCH_REVIEW_phase-C.md` MAJOR-1 are answered by
the diff (output not materialised on refusal in both codecs), the tight boundary does not chop a
legitimate last byte (`BZip2Decoder.cs:158-174` + tests at `SevenZipFolderDecoderBzip2.Tests.cs:205-217`),
the public codec APIs are unchanged (`Lzma2Decoder.cs:25/:40/:62` untouched, `BZip2DecodeResult` still
three values, `BZip2Decoder.cs:9-25`), and no `Emit` bypass exists (Q6). The regression I found needs a
≥ 512 MiB in-memory input on a codec API that no 7z route uses.

---

## MAJOR

### MAJOR-1 — code defect (introduced by `4a20b15`): unchecked `long → int` narrowing of the BZip2 start capacity breaks the public `Decode` for inputs ≥ 512 MiB

**Location:** `src/Lzma.Core/BZip2/BZip2Decoder.cs:199-204`

```csharp
199  long startCapacity = Math.Max(maxBlock, (long)_input.Length * 4);
201  if (startCapacity > _maxOutputBytes)      // long.MaxValue on the public path → no clamp
202    startCapacity = _maxOutputBytes;
204  _out = new byte[(int)startCapacity];      // ← unchecked narrowing of a long that can exceed int.MaxValue
```

**Why it is a regression, not a pre-existing limitation.** Before the change the expression was
`new byte[Math.Max(maxBlock, _input.Length * 4)]` — `int` arithmetic, so for `_input.Length ≥ 2^29` the
multiply wrapped negative and `Math.Max(maxBlock, negative)` returned `maxBlock` (900 000). That
behaviour is quoted verbatim from the base commit in `tasks/SEC012B_SPEC_PACK.md` §3 and in my own
`BRANCH_REVIEW_phase-C.md` (`BZip2Decoder.cs:130`). Now the arithmetic is done in `long` (correct) but
the result is narrowed without a check.

**Reproduction (call sequence; static arithmetic, not executed):**

| input to `BZip2Decoder.Decode(byte[], out byte[])` | `(int)startCapacity` | before the fix | at `4a20b15` |
|---|---|---|---|
| `new byte[600 << 20]` with `big[0..3] = 'B','Z','h','9'` | `2516582400 → −1778384896` | `InvalidData` (bad block magic) | **`OverflowException`** from `new byte[negative]` |
| `1 << 30` bytes = a small valid bzip2 stream padded with zeros to exactly 1 GiB (trailing bytes are ignored, `BZip2Decoder.cs:214-219`) | `4294967296 → 0` | decodes normally | **`OutputLimitExceededException` escapes the public API** (`:171 next <= _out.Length` → `:172 throw`; the public `Decode` catches only `NotSupportedBZip2Exception`/`InvalidBZip2Exception`, `:57`/`:62`) |
| `< 512 MiB` | correct | correct | correct (unchanged) |

Note the leak in row 2 is of a **private nested exception type** the caller cannot even name — a
narration-level break of a method documented to return `BZip2DecodeResult`.

**Not reachable from the 7z route:** `DecodeBounded` is called with `expectedUnpackSize`, which RES-002
bounds at ≤ 1 GiB, so `startCapacity` is clamped to ≤ 2^30 and the cast is safe there
(`SevenZipFolderDecoder.cs:760`, `SevenZipMemoryPolicy.cs:26`). Only direct consumers of the public
codec API and the test at `SevenZipFolderDecoderBzip2.Tests.cs:208` (which passes `long.MaxValue` with a
small stream) touch this path; a decompression library user loading a 512 MiB `.bz2` into memory is a
plausible caller.

**Qualification:** MAJOR (fix before the 1.4.0 release; does **not** block merging this branch, and does
not weaken the SEC-012 security property).

**Minimal fix — one line** (restores the pre-fix behaviour exactly for the unbounded path):

```csharp
      if (startCapacity > _maxOutputBytes)
        startCapacity = _maxOutputBytes;

      if (startCapacity > Array.MaxLength)          // or: > int.MaxValue
        startCapacity = Array.MaxLength;

      _out = new byte[(int)startCapacity];
```

No permanent unit test is worth its cost (it needs a ≥ 512 MiB buffer); the clamp is verifiable by
reading, and the existing `Decode` tests stay green. If you want a cheap guard, assert on a
`[Fact(Skip=…)]`-free helper: `Assert.True(startCapacityClamp(600L << 20) <= int.MaxValue)` only if you
extract the computation — I would not extract it for one call site.

---

## MINOR

### MINOR-1 — test gap (discrimination): the zero-declared LZMA2 guard does not test the branch it documents

**Location:** `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs:2169-2188`
(the test) versus the branch it claims to protect, `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:1055-1063`.

The test uses a **non-zero** 512-byte payload (`plain[i] = (byte)(i + 1)`, `:2172-2174`);
`Lzma2CopyEncoder` writes copy chunks verbatim (`Lzma2CopyEncoder.cs:41-50`), so the packed stream is
`01 hi lo` + 512 non-zero bytes. Remove the `NeedMoreOutput` branch and the flow still ends in
`InvalidData` — but from the **zero-tail allowance** at `SevenZipFolderDecoder.cs:1070-1081`, because the
tail contains non-zero bytes. So the test is green with and without the guarded branch, and the comment
at `:2183-2187` ("без этой ветки … folder был бы принят как корректный") is not proven by it.

A discriminating input exists and is cheaper than the current one: **all-zero payload**. `plain = new
byte[512]` → packed `01 00 FF` + 512 × `0x00`; with the branch removed the tail check passes and the
folder is reported `Ok` (this is exactly the counter-example in Q3). Predicted by reading, not executed.

**Minimal fix:** change `plain` to all zeros (delete the fill loop at `:2172-2174`) and keep
`Assert.Equal(InvalidData)`. Two lines, no new helper, and the assertion becomes load-bearing.

### MINOR-2 — test gap: the BCJ2 producer call site has no test at all for the limit path

**Location:** `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:1697-1711`
(`DecodeToArrayBounded(... maxOutputBytes: expectedSize ...)` and the `NeedMoreOutput → InvalidData` branch
at `:1710`). The existing BCJ2 test only covers the RES-003 rejection before the decoder
(`SevenZipFolderDecoder.Tests.cs:2099-2111`, helper `:2065-2097`).

Severity is limited because the argument is provably the right one by reading: `expectedSize` is the
producer coder's own declared out-stream size (`:1656-1659`, `producerOutIndex` from `:1645`), and the
`decoded.Length != expectedSize` check is kept at `:1713` as a second line of defence. But `:1710` is a
branch with **no** test (not even a non-discriminating one), and the same silent-accept hole as Q3
exists in this route: the producer path also accepts an all-zero tail (`:1718-1726`), so without `:1710`
a producer declared as 0 bytes with an all-zero packed payload would be reported `Ok`.

**Cheapest test (~20 lines, no new machinery):** add an overload of the existing private helper
`CreateBcj2FolderWithLzma2Producer` (`SevenZipFolderDecoder.Tests.cs:2065`) taking
`byte[] producerPacked, int producerDeclaredSize`; only two values change — `packSizes`
`[3, 2, 1, (ulong)producerPacked.Length]` and `folderUnpackSizes[2]` (the producer's out-stream) —
the producer slice stays at offset 6 because the first three pack sizes stay `3,2,1`:

```csharp
byte[] plain = new byte[4096];                                 // zeros → cheap copy chunks
byte[] producer = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte props);
SevenZipStreamsInfo si = CreateBcj2FolderWithLzma2Producer(props, producer, producerDeclaredSize: 16);
byte[] packed = new byte[6 + producer.Length];
producer.CopyTo(packed.AsSpan(6));                             // first three streams stay garbage
Assert.Equal(SevenZipFolderDecodeResult.InvalidData,
    SevenZipFolderDecoder.DecodeFolderToArray(si, packed, 0, SevenZipDecodeOptions.Default, out _));
```

Variant that discriminates the branch on `:1710` itself: `producerDeclaredSize: 0` with the all-zero
payload. My recommendation: keep both halves in one test (over-declared and zero-declared) — still one
test, one helper overload, one file. I would close this **before the release**, not before the merge: it
is the only place in the change where behaviour depends on an argument that no test pins.

### MINOR-3 — test quality: test name and comment promise an allocation assertion that does not exist

**Location:** `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs:2190-2206`
(`SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithoutAllocating`).

The name says "WithoutAllocating" and the comment at `:2202-2204` describes `bytesConsumed` as
"заголовок чанка + часть payload, уложенная в предел", but the assertions are `NeedMoreOutput`,
`Assert.Empty(output)` and `Assert.InRange(bytesConsumed, 0, packed.Length)` — the last is satisfied by
`bytesConsumed == 0`, and no allocation is measured. The §5.1 test (`:2140`) already carries the delta
assertion, so the coverage is not lost; the name simply overstates what this test proves.

**Minimal fix:** rename to `SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithEmptyOutput`, or keep
the name and add `Assert.True(bytesConsumed > 0, "заголовок первого чанка должен быть потреблён")` —
which also pins the semantics discussed in Q4.

### MINOR-4 — documentation inaccuracy (already scheduled): `docs/SDL.md` states the pre-fix state

**Location:** `docs/SDL.md:249-251`: *"Остаются открытыми: единого бюджета фактически выданного вывода
нет … в 7z вывод ограничен только заявленными размерами сегментов"*, and `:292-293` (`[план]
остаются: … фактический останов вывода (SEC-004, шаги C6–C8)`).

After these two commits the 7z in-memory route no longer pays memory for LZMA2/BZip2 output beyond the
declared size, so that sentence now *understates* the protection (it is not a forbidden claim — nothing
in SDL says "fully safe"; the error direction is safe). The roadmap already defers this:
`.agent/plans/security-remediation-2026-09-30/02_ROADMAP.md:5550` — *"doc-tail одним проходом (MAJOR-4,
MAJOR-5, SEC-012..017)"*. **Report-only for this merge**; make sure the doc-tail pass picks up exactly
these two sentences, and phrases the remaining bound precisely: the *materialised output* is bounded by
the declared size, while the `ArrayBufferWriter` transient can reach ~2× while filling (see Q1).

### MINOR-5 — cosmetic (production comment, new code): typo and a misleading claim about catch order

**Location:** `src/Lzma.Core/BZip2/BZip2Decoder.cs:113` — *"фактический вывод превынил предел"*
(`превынил` → `превысил`); and `BZip2Decoder.cs:91`/`tasks/SEC012B_SPEC_PACK.md` §4.3 — *"Порядок
catch-блоков важен: более конкретное исключение предела — первым"* is not true here:
`OutputLimitExceededException`, `NotSupportedBZip2Exception` and `InvalidBZip2Exception` all derive
directly from `Exception` (`:106-116`), so the order is irrelevant (harmless, but it invites a future
"fix" that reorders them believing it matters).

**Minimal fix:** correct the word; change the comment to *"ветка предела стоит первой для читаемости, типы
независимы"*.

### MINOR-6 — test-quality note (no action): the `GC.Collect()` calls in the BZip2 RED test do not do anything for this metric

**Location:** `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderBzip2.Tests.cs:139-141`,
`:159-160`.

`GC.GetAllocatedBytesForCurrentThread()` is a cumulative allocation counter, not live-heap size, so
collections before/after cannot change it. Not a defect (it costs milliseconds), but the comment implies
the measurement is GC-sensitive, which it is not — and that is precisely why the threshold is robust
(Q11). Recording it so nobody "stabilises" the test later by adding more GC calls.

---

## ANSWERS TO QUESTIONS 1–11

### 1. LZMA2 span clamping — CORRECT. `GetSpan(0)` does not throw; `Advance(written)` is valid for every `written ≤ chunk`.

Evidence: `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs:399-412`.

* `GetSpan(sizeHint)` (`ArrayBufferWriter<byte>`, TFM `net8.0` per `Lzma.Core.csproj:4`) returns a span
  that starts at `WrittenCount` and is **at least** `sizeHint` long — it may be longer. `.Slice(0, chunk)`
  at `:403` can therefore only *shorten* a valid span, never exceed it, and it is load-bearing: without
  it the decoder could write into the extra free capacity and blow the limit (exactly what the comment
  at `:385-387` says).
* `Advance(written)` at `:412`: after `GetSpan(chunk)` the free capacity is ≥ `chunk`, and
  `written ≤ chunk = outSpan.Length`, so `0 ≤ written ≤ free capacity` — the documented precondition.
  `written` cannot exceed the span either: the decoder derives it from `Math.Min(…, output.Length)`
  (`Lzma2IncrementalDecoder.cs:238` for copy chunks, `:299-300` for LZMA chunks).
* `GetSpan(0)`: legal — a `sizeHint` of `0` means "no minimum" and only a **negative** hint throws
  `ArgumentOutOfRangeException`. It returns the free-capacity span, sliced to empty at `:403`, then
  `Advance(0)` — both valid.
* The important structural detail: the refusal check at `:389-397` runs **before** `GetSpan`, and the
  loop only continues after a `NeedMoreOutput` (which sets the flag at `:416`). Therefore `GetSpan` is
  called with `chunk == 0` **only** on the first iteration when `maxOutputBytes ≤ 0` — it can never cause
  a doubling of an already-populated buffer, so refusal does not pay an extra resize.
* Residual (pre-existing, **not** introduced by this diff, no action requested): the writer doubles its
  internal buffer, so on a decode path with declared size `L` the transient buffer can reach up to
  ~`2L + 64 KiB` and the `ToArray()` at `:425` adds another `L`. That is the pre-existing shape of the
  in-memory route; it only matters for the wording of any "costs no more than the declared size" claim
  (MINOR-4). *Assumption:* BCL doubling growth — from the documented behaviour of
  `ArrayBufferWriter<T>.CheckAndResizeBuffer`, **not measured** by me.

### 2. LZMA2 termination with `chunk == 0` — SAFE. No spin, no allocation, and no input can make it return `NeedMoreOutput` forever with `0/0`.

Evidence: `Lzma2Decoder.cs:377-427` plus `Lzma2IncrementalDecoder.cs:248-250`, `:293-295`, `:344-352`.

* `chunk == 0` happens only when `remaining = maxOutputBytes − WrittenCount ≤ 0` (`:387-401`).
* **Case A — first iteration, `maxOutputBytes ≤ 0`:** `chunk = 0`; the decoder is called with an empty
  span. All header/state work needs no output (`Lzma2IncrementalDecoder.cs:171-233`), so it either reaches
  `Finished`/`InvalidData` (returned at `:421-427`) or returns `NeedMoreOutput` from `:250` or `:295`
  (both behind `output.IsEmpty`). The flag is set at `:416`, the old invariant does not fire because
  `chunk > 0` is false (`:419-420`), and the **next** iteration hits `:389` with `remaining` still `≤ 0`
  and returns `NeedMoreOutput` at `:396`. Exactly two iterations.
* **Case B — later iteration:** to reach `:389` with the flag still `false` you would have to have
  written exactly up to the limit without ever seeing `NeedMoreOutput` — impossible, because such an
  iteration *returns* at `:421-427` instead of looping.
* **Answer to the sharp question:** there is no input where the decoder keeps returning `NeedMoreOutput`
  with `consumed == 0 && written == 0` while `chunk == 0`, because the *second* such call is pre-empted by
  the flag check. The flag is a one-step lookahead that turns "the span is full" into "the output is too
  long".
* Also verified: with `chunk > 0` the decoder can return `NeedMoreOutput` only after it shortened `output`
  to empty, which implies `bytesWritten ≥ 1` (`:235-241`, `:312-318`). Hence the `consumed == 0 &&
  written == 0 && chunk > 0` guard at `:419` cannot fire there either — the pre-existing invariant was
  preserved, not weakened. (That also means the guard is unreachable in practice today; keeping it is
  correct as a decoder-defect tripwire.)

### 3. LZMA2 zero declared size — `Finished` with empty output IS guaranteed, and yes, the `NeedMoreOutput → InvalidData` branch at `:1055`/`:1710` is necessary.

Evidence: `Lzma2IncrementalDecoder.cs:160-191`, `Lzma2Decoder.cs:387-403`,
`SevenZipFolderDecoder.cs:1055-1063` and `:1063-1081`.

* End-marker-only stream, `maxOutputBytes = 0`: iteration 1 has `remaining = 0`, flag `false`, so
  `chunk = 0`; `Decode([0x00], empty)` reads the control byte (`:160-180`), sees `Lzma2ChunkKind.End`,
  and returns `Finished` with `bytesWritten = 0` (`:186-191`); the loop returns at `:421-427` with an
  empty output and `bytesConsumed = 1`. Matches the test at `SevenZipFolderDecoder.Tests.cs:2224-2236`.
* Necessity of `:1055` — **yes, and here is the counter-example.** Without it, control reaches
  `:1063` (`decoded.Length` 0) `!=` 0 → false, then `:1066` (`(uint)0 ≤ input.Length`), then the
  zero-tail allowance at `:1070-1081`, which accepts any all-zero tail. Take a folder with one LZMA2
  coder, `packed = 01 00 63` followed by 100 × `0x00` (a copy chunk declaring 100 unpacked bytes) and
  declared unpack size `0`: the refusal at `Lzma2Decoder.cs:396` yields `decoded = []`, and without
  `:1055` the folder would be reported **`Ok` with empty output** for a stream that claims 100 output
  bytes. The same hole exists at the BCJ2 producer branch `:1710` (its own zero-tail check is
  `:1718-1726`).
* Extra confidence that this mapping is unambiguous: `DecodeToArrayBounded` never forwards a
  `NeedMoreOutput` produced by the decoder itself — every non-`NeedMoreOutput` result is returned at
  `:421-427`, so the only source of `NeedMoreOutput` is the refusal at `:396`. Mapping it to
  `InvalidData` cannot misfire.
* Caveat (test, not code): the test that documents this branch does not discriminate it — MINOR-1.

### 4. `bytesConsumed` after refusal — harmless; no caller reads it; the value is meaningful but unstated.

Evidence: `Lzma2Decoder.cs:392-396` (`bytesConsumed = inputOffset; output = []`), callers at
`SevenZipFolderDecoder.cs:1055-1062` and `:1710-1711`.

* The value equals the input consumed before the refusal (chunk header + the payload that fitted), and is
  always `0 ≤ bytesConsumed ≤ input.Length` because every `consumed` returned by the decoder is bounded by
  the sliced input (`Lzma2IncrementalDecoder.cs:226`, `:239`).
* Both callers return `InvalidData` immediately (`:1060`, `:1711`); the only consumer of `bytesConsumed`
  in the pipeline is the tail check at `:1070-1081`, and in the producer at `:1713-1726` — both reached
  only on a non-`NeedMoreOutput` result. The stream fallback (`SevenZipFolderDecoder.cs:109`, `:308`) and
  the public `DecodeToArray` overloads (`long.MaxValue`) are untouched.
* So: not misleading for any existing caller, but the internal XML summary (`Lzma2Decoder.cs:80-86`) does
  not state the failure-path semantics, and the test only asserts `InRange(0, packed.Length)` (MINOR-3).
  Optional one-line doc: *"при отказе по пределу возвращается потреблённый префикс ввода, выход пуст"*.

### 5. BCJ2 producer coverage — real gap, low risk. For the **merge** code reading + the shared-core test is sufficient; for the **release** I would close it (cheapest test in MINOR-2).

Evidence: `SevenZipFolderDecoder.cs:1655-1659` (`expectedSize` = the producer's own declared out size),
`:1696-1711` (bounded call + branch), `:1713` (length check kept), helper
`SevenZipFolderDecoder.Tests.cs:2065-2097` (hard-coded `packSizes [3,2,1,4]`, `folderUnpackSizes
[1,123,4,3]`).

* Reading is genuinely sufficient to conclude the *argument* is right: `producerOutIndex` comes from the
  bind-pair walk (`:1645`), `expectedSize` is that out-stream's declared size, and the length check is
  retained. A wrong limit here could only cause a wrong refusal/latency, not a wrong accept — **except**
  in the zero-declared case, where `:1710` is the only thing preventing an empty decode from being
  accepted (same reasoning as Q3, because `:1718-1726` allows an all-zero tail).
* That asymmetry is why I recommend closing it: the *safety-relevant* hand
  (`NeedMoreOutput → InvalidData` at `:1710`) has zero test coverage, in either direction. It is a
  ~20-line addition using an overload of an existing helper, so it is cheap. Not a release stopper on its
  own if the team records it as a known coverage gap.

### 6. BZip2 bypass of `Emit` — NONE. Every produced byte goes through `Emit`.

Evidence: exhaustive grep of `_out|_outLen` in `src/Lzma.Core/BZip2/BZip2Decoder.cs` yields exactly
`:147` (declaration), `:148` (`_outLen`), `:158`, `:161`, `:165`, `:171`, `:174`, `:177`, `:204`, `:205`,
`:223`. Of these, the only element write is `:177 _out[_outLen++] = b` inside `Emit` (`:156-178`), the
only allocation is `:204` (capacity, no data), and `:223` is a read-only copy for the return value.

* Whole `Worker.Decode()` body (`:181-224`) reviewed: header parse, `_tt`/`_ll8` allocation, start
  capacity, block loop with `ReadBits(48)` magic and `ReadBits(32)` CRC — no `_out` access.
* `DecodeBlock` (`:226-253`) → `ReadSymbolMap`, `ReadSelectors`, `ReadHuffmanTables`,
  `DecodeMtfValues` (`:421-479`), `InverseBwtAndRle1` (`:567-620`). The RLE2 expansion writes into
  `_ll8` (`:451`, `:473`, `:486-487`, `:502`) — a block table bounded by `maxBlock`, not the output —
  and `BuildInverseBwt` writes `_tt` (`:553-555`). The final RLE1 stage is the only producer of output and
  it uses `Emit` twice (`:602`, `:617`). No `Array.Copy`, no block copy, no direct indexing into `_out`.
* The final "CRC stage" in `Decode()` only *reads* bits (`:217`, `:221`); it produces no output.

### 7. BZip2 exception routing — correct; nothing swallows the limit exception, and the catch order in `DecodeBounded` is harmless (though the comment overstates it). The real hole is the *public* `Decode`, which does not catch it.

Evidence: `BZip2Decoder.cs:92` (`catch (OutputLimitExceededException)` first), `:97`, `:102`, throw sites
`:162` and `:172`, and the full grep of `catch` in the file: only `:57`, `:62` (public `Decode`), `:92`,
`:97`, `:102` (`DecodeBounded`).

* There is **no** `try`/`catch` inside `Worker.Decode()` or any of its helpers, and no `catch (Exception)`
  anywhere in the file, so the limit exception cannot be reclassified deeper as "corrupted data" or
  `NotSupported`.
* Order: the three private types are unrelated (all `: Exception`), so ordering is irrelevant for
  correctness. The comment at `:91`/contract §4.3 claiming "more specific first" is inaccurate but
  harmless (MINOR-5).
* **Answer to the sharp question:** `OutputLimitExceededException` *can* escape the public API, but not
  through a swallowed catch — through the absence of one. It becomes reachable on the public path exactly
  when `_out.Length == 0` (the `next <= _out.Length` progress guard at `:171`), which happens only via
  the narrowing defect in MAJOR-1. With a correct capacity that path is unreachable for the public
  `Decode` (limit `long.MaxValue` ⇒ `next > _out.Length` always).
* Also verified for MAJOR-1's judgement: within `DecodeBounded` the classification is right — limit
  exhaustion → `InvalidData`, the same code the caller returned for a length mismatch before
  (`SevenZipFolderDecoder.cs:763-766`).

### 8. BZip2 boundary — `Ok` with the full output at an exact limit; the start-capacity clamp is safe for limit 0 and for `maxBlock > limit`; the only sharp edge is the pre-existing unbounded path (> 1 GiB output).

Evidence: `BZip2Decoder.cs:156-178`, `:199-223`.

* Refusal happens only when a **new** byte needs capacity *and* `_outLen >= _maxOutputBytes` (`:158-162`).
  Writing the N-th byte with limit N never triggers it: the growth at `:165-174` targets
  `min(2·len, limit)`, so capacity ≥ N by the time byte N is written. Verified against the tests —
  `SevenZipFolderDecoderBzip2.Tests.cs:205-217` (limit == real output → `Ok`, bytes identical) and the
  pre-existing folder-level positive controls `:11-37` (declared == actual → `Ok`) and `:39-64`
  (declared == actual − 1 → `InvalidData`, i.e. the boundary is not over-strict by one byte).
* Limit 0 with an empty stream: `new byte[0]` (`:204`), the block loop is never entered, `EndOfStreamMagic`
  returns `_outLen == _out.Length ? _out : …` → empty array (`:220-223`), `Ok`
  (test `:219-227`). Safe.
* `maxBlock > limit` (e.g. limit 16, `maxBlock` 900 000): the clamp at `:201-202` picks 16, so the
  "bomb" pays 16 bytes for `_out` instead of 900 000. Safe, and it is what makes the measured post-fix
  delta tables-only (Q9).
* Pre-existing edge, unchanged by the diff and out of scope (SEC-016): on the public path
  (`long.MaxValue`) both `(int)startCapacity` (`:204`) and `(int)next` (`:174`) narrow `long` values, so
  an output above ~1 GiB can produce a negative `(int)` and a throwing `Array.Resize`. SEC-012b did not
  introduce it (`_out.Length * 2` wrapped in `int` before), but MAJOR-1 is the *same* narrowing in a spot
  where the diff *did* change behaviour.

### 9. Format tables not bounded by the limit — I agree; ~4.3 MiB per BZip2 folder is acceptable as a per-decode transient, with two honest caveats.

Evidence: `BZip2Decoder.cs:186-194` (`_blockSize100k` validated to 1..9 by `:186-190`; `maxBlock ≤
900 000`; `_tt = new int[maxBlock + 1]`, `_ll8 = new byte[maxBlock]`), selectors are compile-time arrays
(`:85-86`).

* Arithmetic check against the given measurement: `900 001 × 4 + 900 000 = 4 500 004 B ≈ 4.29 MiB`; the
  measured post-fix delta is `4 550 808 B` (given fact) — the ~50 KB difference is the jagged tables,
  `mtf`, `unzftab` and scratch. The GREEN number is therefore explained by the code, which is a good
  consistency check on the threshold (Q11).
* Acceptable: it is per-decode, freed with the `Worker`, and not accumulated across folders.
* Caveat 1 (honest bound, no action): the tables are allocated **before** the first output byte
  (`:193-194` precede any `Emit`), so a BZip2 folder declared as 0 bytes still costs ~4.3 MiB of
  allocation + zeroing. RES-002 bounds the declared sum per folder, not the number of folders
  (`SevenZipMemoryPolicy.cs:12-13` states this explicitly), so N crafted BZip2 folders cost N × 4.3 MiB
  of *work* (sequential, not peak memory). That is a CPU/bandwidth residual, not a memory-safety one, and
  it is inherent to the format.
* Caveat 2: the same tables dominate the RED test's post-fix delta, which is why the threshold had to be
  raised to 8 MiB (Q11).

### 10. Behaviour change and consumers — only memory and the number of progress ticks change; result codes, partial output, `bytesConsumed` and cancellation are unchanged; no release-note entry is required, only the SDL wording (MINOR-4).

Evidence: `SevenZipFolderDecoder.cs:1055-1063`, `:758-767`, `:1070-1081`; `BZip2Decoder.cs:92-95`;
`SevenZipArchiveDecoder.cs:484-487`; `SevenZipEncodedHeaderDecoder.cs:87`;
`SevenZipFolderDecoder.cs:109-112`, `:308`.

* **Result codes:** unchanged — `InvalidData` before (length check) and after (limit), for both codecs
  (given fact; consistent with the code paths above, which return the same enum value).
* **Partial output:** none observable; refusal sets `decoded`/`output` to `[]` (`:1059`, `BZip2Decoder.cs:94-95`),
  and the pre-fix caller discarded the materialised output anyway.
* **Progress:** the LZMA2 decoder reports fewer/earlier values before the refusal
  (`Lzma2IncrementalDecoder.cs:344-352`); the 7z denominator is `totalUnpackedBytes` from *declared*
  sizes and is untouched (`SevenZipArchiveDecoder.cs:484-485`). A progress run that stops short and ends
  in `InvalidData` already happens for any corrupt archive, so no new UI state is introduced.
* **`bytesConsumed`:** unread after a refusal (Q4).
* **Cancellation:** LZMA2 still checks the token per output chunk (`Lzma2Decoder.cs:382-383`); a hostile
  folder now stops *earlier*, so cancellation is at least as prompt. BZip2 has no token, unchanged.
* **Also improved, unadvertised:** the encoded-header route (`SevenZipEncodedHeaderDecoder.cs:87`) and the
  non-LZMA2 stream fallback (`SevenZipFolderDecoder.cs:109`, `:308`) now go through the bounded core —
  this closes three of the four reach paths I listed in `BRANCH_REVIEW_phase-C.md` §8 item 1.
* **Docs:** since the result code is unchanged there is no compatibility break, so
  `docs/SDL.md`/release notes are not *blocked*; but SDL `:249-251` is now stale (MINOR-4, already
  scheduled in `02_ROADMAP.md:5550`). When the doc-tail runs, add: (a) the materialised output of LZMA2/
  BZip2 in the 7z in-memory route is bounded by the declared size; (b) the writer's transient buffer can
  reach ~2× that while filling (Q1); (c) the tables remain format-bounded (~4.3 MiB per BZip2 folder) by
  design.

### 11. Test quality — no vacuous test; two tests do not discriminate what their comments claim; the 8 MiB BZip2 threshold is robust (the `GC.Collect()` calls are decorative for this metric).

Evidence: the ten new tests at `SevenZipFolderDecoder.Tests.cs:2140, 2169, 2190, 2208, 2224` and
`SevenZipFolderDecoderBzip2.Tests.cs:126, 157, 181, 197, 213`; grep for `Fact(Skip`, `#if`, and the
`SEC012A_ENABLED`/`SEC012B_ENABLED` markers in both files returns **nothing** — no skipped or
conditionally-compiled tests survived.

* **Vacuous?** No. Each asserts a result code that could flip, and the two delta tests carry a RED
  guarantee by construction (the result code is the same before and after, which the comments state
  honestly: `Tests.cs:2131-2138`, `Bzip2.Tests.cs:117-125`).
* **Non-discriminating:** MINOR-1 (`Tests.cs:2169` — passes with the guarded branch removed) and
  MINOR-3 (`Tests.cs:2190` — name promises an allocation assertion that is not there).
* **Is 8 MiB robust across CI machines with different GC behaviour?** Yes, and the reason is stronger
  than the test's own wording: `GC.GetAllocatedBytesForCurrentThread()` is a *precise per-thread
  cumulative allocation counter*, not a live-heap measurement, so `GC.Collect()` /
  `WaitForPendingFinalizers()` (`Bzip2.Tests.cs:139-141`, `:159-160`) cannot move it, and xUnit
  parallelism cannot pollute it because the decode runs synchronously on the same thread. The value is
  deterministic modulo JIT/tiering noise (kilobytes). Measured headroom: post-fix `4 550 808` vs
  threshold `8 388 608` = **1.84×**, pre-fix `22 244 424` = **2.65×** above the threshold (both given
  facts). The only way to flip it is ~3.8 MB of *new* same-thread allocation inside the measured region,
  which would itself be the regression the test exists to catch.
* **Tighter or looser?** Keep 8 MiB. Tightening to, say, 6 MiB would gain little signal and start
  competing with the format tables, which are fixed by SharpZipLib's default block size 9 (they can only
  get *smaller* if that default changed, so the threshold stays safe in that direction). The LZMA2
  threshold (`< 1 MiB`) is far more generous than needed (post-fix delta is tens of KB), which is
  conservative in the right direction — no change recommended.

---

## WHAT I DID NOT VERIFY

1. **Nothing was built or run.** No shell in this role: I did not execute `dotnet build`/`dotnet test`,
   and I did not reproduce any of the measured allocation deltas. Packet §4 numbers (LZMA2 RED
   `6 251 672`, post-fix `< 1 MiB`; BZip2 RED `22 244 424`, GREEN `4 550 808`, threshold `8 388 608`;
   `1878/5/1883`, `239/0/0`, `0 errors / 67 warnings`, CI runs `45631833413` / `46060329810`) are taken
   as given facts. My only independent cross-check is arithmetic from code constants (Q9).
2. **The commit range was not reviewed as a diff.** `watchdog_diff` covers only the working tree (clean
   vs `4a20b15`), and I have no git access, so `git diff a070f5c..4a20b15` was not inspected. I verified
   each claimed change at its HEAD location instead (all five files, all anchors from packet §3
   confirmed). Anything that changed *and was then reverted* inside the range would be invisible to me.
3. **MAJOR-1 was not executed.** The `OverflowException` / escaped `OutputLimitExceededException` for
   ≥ 512 MiB inputs is derived from the C# `long → int` conversion rule, `newarr` semantics for negative
   lengths, and the code order at `BZip2Decoder.cs:181-204`. It also needs ~0.5–1 GiB of RAM to run, so I
   did not and will not run it. **Marked as code-reading + language-rule reasoning, not a measurement.**
4. **`ArrayBufferWriter<T>` growth algorithm** (doubling, 256-byte default buffer, `MaxArrayLength` clamp)
   is from the documented .NET 8 behaviour and my knowledge of the BCL source, **not** measured or
   disassembled in this repo. Only two conclusions depend on it: the 256-byte allocation on the
   `limit == 0` first iteration (Q1/Q2, immaterial) and the "~2× transient" remark (Q1 residual,
   MINOR-4 wording).
5. **The MINOR-1 discriminator is a prediction, not a run.** I did not execute the all-zero-payload
   variant; the claim "without `:1055` the folder would be `Ok`" follows from reading
   `SevenZipFolderDecoder.cs:1063-1081` and `Lzma2CopyEncoder.cs:41-50`.
6. **The MINOR-2 BCJ2 test sketch was not compiled.** The mapping reasoning (producer slice stays at
   offset 6, `folderUnpackSizes[2]` is the producer's out-stream) comes from
   `SevenZipFolderDecoder.Tests.cs:2065-2097` and `SevenZipFolderDecoder.cs:1620-1660`; it may need one
   iteration on pack-size/bind-pair details when actually written.
7. **UI and platform behaviour not exercised.** I did not run the UI (so the progress-tick argument in
   Q10 is code reading); Linux/macOS results are the CI statuses quoted in the packet, not my runs. No
   multi-OS filesystem or GC differences were observed by me.
8. **Exotic-stream false-rejection analysis is by reading.** I argued that a legitimate stream whose
   output exactly equals the declared size cannot be refused early, from the state machine
   (`Lzma2IncrementalDecoder.cs:243-250`, `:283-295`: the "skip remaining packed bytes" path precedes the
   `output.IsEmpty` check, and `Finished` needs no output). Empirically supported only by the copy-chunk
   case (`Tests.cs:2208-2222`) and by the interop/fixture runs quoted in the packet — not by me, and not
   by an LZMA-chunk stream sitting exactly on the limit.
9. **Reachability from third-party consumers of `BZip2Decoder.Decode`** (MAJOR-1) is an assessment of
   plausibility; in-repo callers are only the benchmark (`bench/Lzma.Core.Benchmarks/BZip2Benchmarks.cs:34`)
   and two tests, neither with a large buffer.
10. **Owner-policy questions** (whether ~4.3 MiB per BZip2 folder is acceptable, whether the BCJ2 test is
    required for release) are recommendations, not verdicts — the numbers 256 MiB / 1024 / 1 GiB and the
    Deflate bound 1032 were treated as fixed per packet §6, and I propose no change to them.