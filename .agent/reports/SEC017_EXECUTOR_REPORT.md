# SEC-017 — Executor Report

> Incremental report. Section A = Version 1 (BLOCKED, historical record). Section B = Version 2
> (COMPLETED, this step). The Version 1 narrative is kept intact for continuity; only the language
> changed. Production code and test names stay in Russian per the contract; only this report is in
> English.

## Header summary

1. **STATUS: COMPLETED** (Version 2, see Section B). Version 1 was BLOCKED on the §5.1 RED check —
   cause documented in Section A.
2. **TASK:** SEC-017 — the total declared size of all elements of an in-memory ZIP is bounded by the
   same policy as the per-element bound. In Version 2 the in-loop accumulation is replaced by a
   preliminary pass over the central directory records before decompression (§4.2/§4.3).
3. **CHANGED FILES (allowlist, exactly two):**
   - `src/Lzma.Core/Zip/ZipReader.cs` — 59 insertions, 0 deletions (new private method
     `SumDeclaredSizes` + the call-and-check block before the loop). Version-1 code removed.
   - `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs` — 110 insertions, 0 deletions (helper
     `PatchUncompSizeAt`, the §5.1 test, and new §5.2/§5.3 tests). Existing tests and helpers
     (`BclCreateZip`, `PatchUncompSize`, `MakePseudoRandom`) untouched.
4. **VERIFICATION:** §5.1 run (RED green), §5.4, targeted regression, full run, UI, `-t:Rebuild` —
   facts in Section B.
5. **SELF REVIEW:** see Section B.2 and B.7 (byte-wise match to the contract, diff composition).
6. **NEXT ACTION:** none. Step closed. Do not commit, do not push.

---

## Section A — Version 1 (BLOCKED, historical record)

Version 1 accumulated `compSize` and the declared `uncompSize` inside the main central-directory
loop, after `TryReadLocalData` and before `byte[] content`. It was rejected as BLOCKED because the
§5.1 RED test did not go green with the verbatim §4 code. Details preserved below.

### A.1 Production (verbatim to §4)

- Declared `long packedTotal = 0;` and `long declaredTotal = 0;` before the loop, right after
  `int pos = (int)cdOffset;`.
- Accumulation and check after `TryReadLocalData` and before `byte[] content;`.
- Production diff: `1 file changed, 22 insertions, 0 deletions`. Both blocks matched the contract
  byte-wise. Order of the remaining checks, the Store branch, CRC, result set and public API
  unchanged.

### A.2 Tests

- Helper `PatchUncompSizeAt(byte[] zip, int entryIndex, uint uncompSize)` — finds the N-th central
  directory record by signature `0x02014b50` and writes a little-endian `uint` at offset `+24`.
  New. Existing `PatchUncompSize` untouched.
- §5.1 test `Read_СуммаЭлементов_ЗаПределомОперации_ОтказДоАлокации` — two Deflate elements of 64
  bytes each, declared `uncompSize` of 200 MiB each (per element). Two asserts: `NotSupported` and
  allocation delta `< 1 MiB`.
- §5.2/§5.3 tests were NOT added — step 4 (RED green) was not reached, so per the incremental
  protocol work stopped there.
- Test diff: `1 file changed, 51 insertions, 0 deletions`.

### A.3 Blockade: §5.1 RED not green with verbatim §4

Measured values:

- **Before the fix** (verbatim §4 not yet applied): result `InvalidData`, allocation delta
  `209 718 240` bytes (≈ 200 MiB).
- **After the fix** (verbatim §4 applied): result `InvalidData`, same delta `209 718 240` bytes.

The contract (§5.1) expects, after the fix, result `NotSupported` and delta `< 1 MiB`. Both fails.

Mechanics: in the test the first element declares `uncompSize = 200 MiB` with a tiny real content
(64 bytes). The loop processes the first element:

1. `TryReadLocalData` succeeds (`compSize` confirmed by real archive length).
2. Accumulation: `packedTotal ≈ 50`, `declaredTotal = 200 MiB`.
3. §4.2 check: `200 MiB > GetMaxUnpackBytes(≈50, 1032) = 256 MiB` (floor)? — **no**, `200 < 256`,
   passes.
4. Deflate branch, per-element SEC-014 check `200 MiB > 256 MiB`? — **no**, passes.
5. `content = new byte[200 MiB]` — allocates **200 MiB**.
6. `DeflateDecode` lays out the real 64 bytes, `written = 64 ≠ 200 MiB` → `InvalidData`.

The function returns `InvalidData` on the first element, never reaching the second, where the
total `400 MiB > 256 MiB` would have triggered `NotSupported`. The total check cannot fire: the
memory-blowing element crashes on its own decompression before the next element is accumulated.

This is an internal contract inconsistency: §5.1 requires the total check to reject the archive
*before* allocating 200 MiB, but at `200 MiB < 256 MiB` (floor) neither the total nor the
per-element check rejects it on the first element. The verbatim §4 code cannot make the test green.

### A.4 Regression (Version 1)

- Baseline (before fix): `ZipReader*` → **14 passed / 0 / 0**.
- After fix: `ZipReader*` → **14 passed / 1 / 0**. Exactly one fails — the new §5.1 test.
- All 14 existing `ZipReader` tests (incl. SEC-014 and SEC-014b) green without changes. No
  production regression.

### A.5 Open question (for review)

The §5.1/§4 mismatch is not resolvable within the allowlist without changing one of them. Options:
(1) change the §5.1 input (e.g. first element a Store with small `uncompSize` so it decompresses
and accumulation reaches the second element), or (2) change the position/form of the total check
in §4 (reject by declared total before allocation, accounting for what is already allocated).

---

## Section B — Version 2 (COMPLETED)

Version 2 replaces the in-loop accumulation with a preliminary pass over the central-directory
records before decompression (§4.2/§4.3). Production is verbatim; the §5.1 RED test is green.

### B.1 Rollback of Version 1 (§4.1)

The production file was returned to HEAD (`git checkout -- src/Lzma.Core/Zip/ZipReader.cs`) and the
§4.2/§4.3 blocks were re-applied. Accumulation inside the main loop is fully removed: `Read` no
longer declares `long packedTotal = 0;`/`long declaredTotal = 0;` before the loop, and the
accumulation block after `TryReadLocalData` is gone. The SEC-014 checks inside the Deflate branch
(`uncompSize > int.MaxValue` and `uncompSize > GetMaxUnpackBytes(...)`) are left unchanged.

Production diff: `1 file changed, 59 insertions, 0 deletions`. Both blocks matched the contract
byte-wise. Order of the remaining checks, the Store branch, CRC, result set and public API
unchanged. A grep for `packedTotal`/`declaredTotal` in `Read` returns nothing outside the new method
and its call — no Version-1 remnants remain.

### B.2 New method and call (§4.2, §4.3)

- New private static method
  `SumDeclaredSizes(ReadOnlySpan<byte> archive, int pos, int totalEntries, out long packedTotal,
  out long declaredTotal)` — a decompression-free pass: it sums `compSize` and the declared
  `uncompSize` only for non-directory records, saturates instead of overflowing, and stops on the
  first record it cannot parse, leaving what was accumulated (a lower bound on the real total).
- Call in `Read`, before the decompression loop: `SumDeclaredSizes(...)` then
  `if (declaredTotal > GetMaxUnpackBytes(packedTotal, DeflateMaxAmplification)) return
  NotSupported;`. The bound uses the same policy method with `DeflateMaxAmplification`; no new
  constants or new policy numbers. Refusal happens before any content allocation and before any
  decoder work.

### B.3 §5.1 RED test is green (proof of Version 2)

The helper `PatchUncompSizeAt` and the test `Read_СуммаЭлементов_ЗаПределомОперации_ОтказДоАлокации`
were unchanged. With the Version 2 fix the test is green:

- result code: `NotSupported`
- allocation delta around the call: **104 bytes** (measured by a run, well under 1 MiB)

Mechanics: the total of the two declared `uncompSize` is 400 MiB > the operation bound
`max(256 MiB, 1032 × packedTotal)` = 256 MiB, and the refusal is returned by the preliminary pass
before the first element's content is allocated. Difference from Version 1: the check is no longer
tied to decompressing a specific element, so it needs no decompressed megabytes to fire.

### B.4 Positive tests §5.2 and §5.3

- §5.2 `Read_МногоЛегитимныхЭлементов_ЧитаетсяКорректно` — four elements of 4 KiB each → `Ok`,
  element count and content match the source byte-for-byte.
- §5.3 `Read_ЗаписьКаталога_НеЛомаетУчёт` — an archive with a directory record (name ending in `/`,
  empty content) and one file → `Ok`, the file reads correctly. Directory membership in the pass is
  decided by the last byte of the name without decoding.

Test diff: `1 file changed, 110 insertions, 0 deletions`. Existing tests and helpers untouched.

### B.5 Existing tests green without changes (§5.4)

Run of class `ZipReaderTests`: **17 passed / 0 / 0** (15 original + 2 new). Including:

- `Read_ОгромныйUncompSize_ЗаПределомInt_ОтказДоАлокации` (0xFFFFFFF0) → `NotSupported` (refusal now
  comes from the preliminary pass);
- `Read_ОгромныйUncompSize_ВПределахInt_ОтказДоАлокации` (0x7FFFFFC0) → `NotSupported`;
- `Read_НаГраницеПолитики_256МиБПограничноНеNotSupported` — 256 MiB + 1 → `NotSupported`, exactly
  256 MiB → not `NotSupported`;
- `Read_ЛегитимныйUncompSize_НижеПолитики_ЧитаетсяКорректно` → `Ok`;
- all SEC-014b tests (pure policy arithmetic).

### B.6 Full runs and build

- Targeted regression (`~ZipReader|~Zip`): **1466 passed / 2 skipped / 0 failed**.
- Full run `Lzma.Core.Tests`: **1868 / 5 / 1873** — exactly as expected.
- `Lzma.Ui.Tests`: **239 / 0 / 0**.
- `dotnet build -c Release -t:Rebuild`: **0 errors / 67 warnings**.

### B.7 Repository state (§6.10)

`git status --short` shows exactly two allowlist files. `git diff --numstat`:

- `src/Lzma.Core/Zip/ZipReader.cs` → 59 / 0;
- `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs` → 110 / 0.

The production diff contains only the new private method and the two-line block (call + check)
before the loop; no Version-1 in-loop accumulation remains.

### B.8 Behavior change (§3.1)

See A.5/§7. For a legit ZIP with a total decomposed size greater than **1 GiB**, the in-memory
route `ZipReader.Read` now returns `NotSupported` (upper cap `CapBytes` = 1 GiB). For larger
archives the streaming route (`ZipStreamReader`, `ZipStreamExtractor`) writes to disk and does not
use this policy. Lifting this fact into doc-tail and the 1.4.0 release notes is the review team's
job, via a separate step.

### B.9 Final summary

SEC-017 is completed. Production is verbatim to §4.2/§4.3; the Version 1 code is removed and there
is no in-loop accumulation. The §5.1 RED test is green (`NotSupported`, 104-byte delta instead of
`InvalidData` and 209 718 240 bytes) without changing the test itself. Existing tests are green
without changes; full run 1868 / 5 / 1873; UI 239 / 0 / 0; `-t:Rebuild` 0 errors / 67 warnings.
Public API unchanged, no new `public`/`internal` members. Do not commit, do not push.

### B.10 Forbidden wording

Not used: "fully safe", "atomic", "any size", "DoS excluded", "works everywhere", "false positives
excluded".
