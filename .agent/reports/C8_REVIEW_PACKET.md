# Review packet: C8 + C8b — early decoder abort on routing overflow in the 7z extraction path

> Role: **independent cross-family reviewer** (`deepseek/deepseek-flash`, assigned by the owner for
> SEC-012 / C7 / C8). You run on the `oracle` agent: standard tools (`read`, `grep`, `find`, `ls`)
> plus **`bash`**, so you MAY build and run tests. Serena MCP is unavailable in child sessions — do
> not attempt it; the owner confirmed standard tools are fine.
> Editing/creating/deleting any repository file, committing, pushing, changing configuration or
> installing anything is **forbidden**. Scratch copies OUTSIDE the repository are allowed (the C7
> reviewer used `%TEMP%\c7check` with `tar` and swapped production files there — a good pattern).
> Report file: `.agent/reports/C8_CROSS_FAMILY_REVIEW_deepseek-flash.md` (the harness writes your
> final message there; make it self-contained).
> Report language: English or Russian. Messages to the parent/owner in chat: Russian.

## 1. Scope

```text
Repository: W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec004-codec-limits
Base:       4572e12      HEAD: cb95afe
Commits:    5850677  C8   production: opt-in strict mode + internal exception + caller wiring
            cb95afe  C8b  tests only: covers the wiring (production diff empty)
Files:      src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs
            src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
            tests/.../SubstreamRoutingWriter.Tests.cs
            tests/.../SevenZipArchiveDecoderExtractFromStream.Tests.cs
Contract:   .agent/plans/security-remediation-2026-09-30/tasks/C8_SPEC_PACK.md
Executor:   .agent/reports/C8_EXECUTOR_REPORT.md  (PARTIALLY DONE / PARTIALLY BLOCKED — read §6)
```

**Scope was narrowed by the owner (2026-11-29):** C8 delivers the early decoder abort ONLY. The
operation-wide `ExtractionBudget` is deferred to C10, because today it would be redundant: each folder
is bounded by its own segments (`plan[i].Size`), and `IsComplete` + `SizeOverflow` guarantee
actual == declared per folder. Do not propose adding the budget now; judge whether the deferral
reasoning is sound.

## 2. What was implemented

- `SubstreamRoutingWriter` gained `bool abortOnOverflow = false` (optional ctor parameter) and
  `_abortOnOverflow`. On overflow it still sets `SizeOverflow = true`, then throws
  `SubstreamRoutingOverflowException` (internal) **only** in strict mode; default behaviour unchanged.
- `ExtractHeaderToDirectory` constructs the writer with `abortOnOverflow: true` and catches that
  exception **inside the existing try**, returning `InvalidData`, so stream closing in `finally` and
  `StagedExtractionJournal` rollback are unchanged. No broader catch.
- C8b added `C8B_Extraction_OverflowAbortsDecoderEarly_WiringEnabled`: a valid writer-built archive
  (one file, 256 KiB of zeros, single LZMA2 coder) whose declared unpack size is lowered to 16 by
  patching the 3-byte encoding in the raw next header (C4 00 00 → C0 00 10) and recomputing both CRCs.
  Observable: **number of progress reports** (values are clamped by the caller, so only count differs).

## 3. Facts measured by the team lead (you may re-run them)

```text
dotnet build -c Release -t:Rebuild   → 0 errors / 67 warnings
Lzma.Core.Tests                      → 1903 passed / 5 skipped / 1908
Lzma.Ui.Tests                        → 239 / 0 / 0
C8 unit tests + C8b integration      → 5 passed / 0 failed
Existing SubstreamRoutingWriter tests→ 9 passed / 0 failed, unmodified (legacy preserved)
Wiring experiment (decisive):
  abortOnOverflow: true  at the call site → C8b test PASSES, reports = 2
  abortOnOverflow: false at the call site → C8b test FAILS,  reports = 7
  (before C8b, with the wiring removed the WHOLE suite still passed 1902/5/1907 — that was the gap)
Threshold in the test: reports.Count <= 4 (margin around the measured 2 / 7 split).
```

## 4. Two contract defects found by the executor and confirmed by the team lead (judge the handling)

The C8 contract prescribed a **Copy-coder** fixture and a **counting archive stream** as the RED
channel. Both were wrong:

- `SevenZipFolderDecoder.DecodeNonLzma2FolderFromStream` (`:240-317`) reads the ENTIRE packed region
  into `byte[] localPacked` before decoding and writes the result with one `output.Write`. So bytes
  read from the archive cannot differ before/after an abort.
- `TryDecodeCopyCoder` (`:1210-1219`) returns `InvalidData` on a length mismatch **before** any routing
  write, so a Copy coder can never overflow the routing.

The executor returned PARTIALLY BLOCKED with these code-level reasons, did not weaken or fake the
assertion, and reverted the integration file. The team lead verified both facts, then designed and
**empirically verified** the replacement channel himself before writing the test (C8b). The team
lead's first hand-built header fixture was rejected at listing (`ListEntriesFromStream` →
`InvalidData`), which would have made the test pass trivially; he detected this with a diagnostic and
switched to the writer-built + patched-header fixture.

**Your judgement:** is the resulting test genuine and robust? Is the report-count channel stable
across platforms and GC/threading (progress is delivered synchronously here)? Is the threshold 4
justified by the measured 2/7, or brittle?

## 5. Questions to answer (verdict + `file:line` each)

1. **Legacy compatibility.** Does the optional parameter truly preserve every existing call site and
   test? Find all constructions of `SubstreamRoutingWriter` and confirm.
2. **Exception routing.** Can any folder decoder swallow `SubstreamRoutingOverflowException`? Check
   the catch blocks in `SevenZipFolderDecoder`, `Lzma2Decoder`, `LzmaDecoder`, `BZip2Decoder`,
   `DeflateDecoder` and the BCJ2 path. Does the abort leave the archive stream or the journal in a
   state that affects rollback or a subsequent folder?
3. **Where the saving is real.** Confirm that the LZMA2 fast path (`DecodeFolderToStream` →
   `Lzma2Decoder.DecodeToStream`, `:161-211`) writes incrementally in 64 KiB chunks, so the abort
   saves decode work; and that the non-LZMA2 stream fallback decodes fully in memory first, so the
   saving there is limited. Is the doc-tail wording plan accurate: "write volume was already bounded;
   this removes wasted decode work after refusal; no absolute operation ceiling until C10"?
4. **`Stream.Null` routing for unselected entries** (`SevenZipArchiveDecoder.cs:1228`): does the abort
   interact correctly with segments that route to `Stream.Null`? Can an unselected entry cause an
   abort that would not otherwise happen?
5. **Deferral of the operation budget.** Is the redundancy argument correct (per-folder segments +
   `IsComplete`/`SizeOverflow` ⇒ sum actual == sum declared)? Is there any path where the sum could
   exceed the declared total, which would make the budget non-redundant even before C10?
6. **Test quality.** Any vacuous test among the five? Does the C8b fixture really reach the routing
   overflow (not an earlier rejection)? Verify by experiment if useful. Is the header patch
   (3-byte → 3-byte encoding, CRC recomputation) sound, and does it depend on writer internals that
   could change silently?
7. **Boundary.** Exact fill must not abort; overflow after the last segment must abort. Are both
   covered, and is `SizeOverflow` still set when the exception is thrown (so a caller checking the
   flag sees the same picture)?
8. **Anything missed** in the two production files that still lets a decoder run to completion after
   a refusal, or any other unbounded writer in the 7z extraction path.

## 6. Out of scope

C10 (public limits + operation budget), C9 (open file handles), C12 (cheap MINORs), C13 (UI),
architecture separation, P/Invoke/`unsafe`, test seams, changing approved policy numbers
(256 MiB / 1024 / 1 GiB) or the Deflate bound 1032 without a concrete legitimate scenario.

## 7. Report format

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING / MAJOR / MINOR: counts and lists
JUDGEMENT ON §4 (contract defects and the replacement channel): explicit verdict
ANSWERS TO QUESTIONS 1–8: one section each, file:line evidence
WHAT I DID NOT VERIFY: honest list; state which commands you actually ran
```

Every finding: `file:line`, reproduction, BLOCKING/MAJOR/MINOR, minimal fix. Mark assumptions.
Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated", "works
everywhere". Do not claim an absolute operation ceiling exists.
