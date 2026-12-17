# C10a3 — autonomous contract: wire the seven codec-buffer checks to MaxCodecBufferBytes

> Card C10, micro-step 3 of 6. C10a1 (`eaeb706`) added the properties; C10a2 (`f5a0cbe`) wired the two
> RES-002 declared-unpack sites and added the public BCJ2 overload. **This step wires the seven
> codec-buffer checks** (LZMA/LZMA2 dictionary, PPMd `memSize`). After it, both 7z options are live.
>
> **Mandatory extra test (team lead, from a measured finding in C10a2):** the `options` pass at the
> BCJ2 call site is currently **unobservable** — see §3.4. This step MUST add the test that makes it
> observable, otherwise flaw B2 of the design review stays open.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests in
> **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat in
> **Russian**; production comments in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing tests,
> on an unexpected failure revert and return `BLOCKED`, report incrementally with status first to
> `.agent/reports/C10A3_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>`, verify `git status --short` shows ` M` not `MM`. Build the TEST project
> before `dotnet test --no-build`; check the build error count before trusting green. **Warning baseline
> is 67.** Verify `git diff --numstat` before reporting done (in C10a1 one quant lost its production part).

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     f5a0cbe
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1941 passed / 5 skipped / 1946
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (one production file, one test file)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs
```

`SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options)` already exists (added in C10a2) — use it,
do not modify the policy file. Do not touch `SevenZipDecodeOptions.cs`, `ZipReader.cs`,
`LzmaAloneIncrementalDecoder.cs`, any codec (`LzmaDecoder`, `Lzma2Decoder`, `Ppmd7Decoder`,
`LzmaDictionary`, `Ppmd7Model`), or any workflow file.

## 3. The change

### 3.1 The seven sites (verified at HEAD f5a0cbe)

| # | line | what | options in scope? |
|---|---|---|---|
| 1 | `:94` | LZMA2 fast stream path (`DecodeFolderToStream`) | yes — method parameter |
| 2 | `:215` | LZMA2 stream-from-archive (`DecodeFolderStreamToStream`) | yes — method parameter |
| 3 | `:794` | PPMd `memSize` (`TryDecodePpmdCoder`) | no — private helper |
| 4 | `:1030` | LZMA2 dictionary (`TryDecodeLzma2Coder`) | no — private helper |
| 5 | `:1122` | LZMA1 dictionary (`TryDecodeLzmaCoder`) | no — private helper |
| 6 | `:1705` | LZMA2 producer dictionary (BCJ2) | yes — new overload parameter |
| 7 | `:1764` | LZMA1 producer dictionary (BCJ2) | yes — new overload parameter |

Sites 1, 2, 6, 7: replace `SevenZipMemoryPolicy.MaxCodecBufferBytes` with
`SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options)`.

Sites 3, 4, 5: the private helpers have no `options`. **Pass a resolved `long` limit as a new
parameter** (design review R2), e.g. `long maxCodecBufferBytes`, and use it in the comparison. Update
every call site of those helpers to pass
`SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options)` from the enclosing scope where `options` is
available. If a helper is called from a scope without `options`, pass
`SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(SevenZipDecodeOptions.Default)` and **record that fact
in the report** — do not silently leave a site on the raw constant.

### 3.2 Hard constraints

- **Do not move any check** relative to the allocation it guards.
- **Do not push the limit into the codecs.** SDL records that codecs and their tests were deliberately
  left unchanged; moving a check would also break the `InvalidData → NotSupported` RED discriminator
  that the existing C5A/C5B tests rely on.
- Keep the existing `> int.MaxValue` representability guards exactly as they are — they are a separate
  concern and must keep rejecting dictionaries ≥ 2 GiB regardless of the option.
- Do not change the RES-002 sites (`:434`, `:1474`) — C10a2 is accepted.

### 3.3 Honest boundary to keep in comments

The option restores dictionaries in **(1 GiB, 2 GiB)** only. For LZMA2 that is exactly properties byte
37 (`-md=1536m`); bytes 38/39 (2 GiB / 3 GiB) stay refused permanently by the representability guards.
Do not write or imply "37–39 restored".

### 3.4 MANDATORY test — make the BCJ2 `options` pass observable

Measured by the team lead in C10a2: replacing `options` with `SevenZipDecodeOptions.Default` at the
BCJ2 call inside `DecodeFolderToArray` left the **entire suite green** (1941/5/1946). Reason: the two
RES-002 sites sum the same `folderUnpackSizes[folderIndex]` against the same resolver, so `:434` always
fires first and the BCJ2 RES-002 site is unreachable through `DecodeFolderToArray` when lowering the
unpack limit. The existing `C10_Bcj2UnpackSite_HonoursLoweredLimit` calls the BCJ2 method **directly**,
so it covers the overload but not the call-site wiring.

Once the producer codec-buffer checks (sites 6, 7) consult the option, the wiring becomes observable.
**Add this test:**

```text
C10_Bcj2ProducerSite_HonoursLoweredCodecLimit_ThroughDecodeFolderToArray
  fixture: the existing BuildBcj2Archive(...) shape (a real BCJ2 folder with LZMA2 producers),
           payload sized so the archive decodes Ok at Default
  act:     SevenZipFolderDecoder.DecodeFolderToArray(streamsInfo, packed, 0, options, out _)
           with options.MaxCodecBufferBytes lowered below the producers' dictionary size
  assert:  Default → Ok; lowered → NotSupported
```

**Verify it discriminates the wiring**: temporarily pass `SevenZipDecodeOptions.Default` at the BCJ2
call inside `DecodeFolderToArray`, rebuild the TEST project, and confirm this new test **fails**; then
restore the file byte-for-byte and record the sha256. If it does not fail, the test is vacuous for the
wiring — return `BLOCKED` with the facts rather than shipping it.

## 4. Other tests (cheap pattern: LOWER the limit on an archive that decodes at Default)

Add one test per site that is reachable through a public entry point, reusing existing fixtures:

1. `C10_FastStreamSite_HonoursLoweredCodecLimit` — site 1, via `DecodeFolderToStream`.
2. `C10_StreamFromArchiveSite_HonoursLoweredCodecLimit` — site 2, via `DecodeFolderStreamToStream`.
3. `C10_PpmdSite_HonoursLoweredCodecLimit` — site 3, PPMd `memSize` a few MiB, option 1 MiB.
4. `C10_Lzma2PipelineSite_HonoursLoweredCodecLimit` — site 4.
5. `C10_Lzma1PipelineSite_HonoursLoweredCodecLimit` — site 5.
6. The mandatory §3.4 test — sites 6/7 **through `DecodeFolderToArray`**.
7. `C10_RaisedCodecLimitRestoresRefusal` — reuse an existing C5A/C5B garbage-payload refusal fixture
   (properties byte 37 + garbage): `Default` → `NotSupported`; `MaxCodecBufferBytes = 2 GiB` →
   `InvalidData` (the gate is crossed without allocating, because the LZMA2 dictionary is lazy and the
   payload is rejected at the LZMA2 header). This is the cheap "raise restores the decision" proof.
8. `C10_RepresentabilityGuardStillRejects` — with a large `MaxCodecBufferBytes`, a dictionary
   ≥ 2 GiB (properties byte 38) is still refused; the option does not bypass the int guard.

New tests: 7–8. Expected full run: state the actual number (estimate **1948 / 5 / 1953** …
**1952 / 5 / 1957**).

**RED:** take it before wiring — with the resolver present but unused, the lowered-limit tests fail
because the option has no effect. Record actual results.

**Prohibitions:** no gigabyte allocations in permanent tests (the raised-limit proof uses the garbage
fixtures precisely to avoid them); anything that truly needs ~1 GiB must carry
`[Trait("Category","HeavyAlloc")]` (already excluded from CI). No UNC paths, no wall-clock assertions.
Do not modify existing tests or their comments. No new files.

## 5. Order of work

1. Read the seven sites and the three private helpers with their call sites. Read §3.4 and the C10a2
   commit message (`f5a0cbe`) for the measured wiring finding. **Re-read the language rule.**
2. Baseline: build the TEST project, run `SevenZipFolderDecoder*`, record.
3. Write the tests, take RED before wiring, record actual results.
4. Wire the seven sites (§3.1), keeping §3.2 constraints.
5. Run the §3.4 mutation check and record it with the sha256 restore proof.
6. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~C5A_|FullyQualifiedName~C5B_|FullyQualifiedName~C4_|FullyQualifiedName~C10_|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
   — all existing tests green **without edits**.
7. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, **67** warnings.
8. `git status --short` (` M`), `git diff --numstat` → exactly two files.
9. Report `.agent/reports/C10A3_EXECUTOR_REPORT.md` **in English**, status first, including the mutation
   result and any site left on `Default` with the reason. Do NOT commit/push.

## 6. Acceptance criteria (team lead)

- All seven sites consult the resolver (or a resolved parameter); none left on the raw constant without
  a recorded reason.
- No check moved; codecs untouched; representability guards intact; RES-002 sites untouched.
- The §3.4 test exists and **fails** when the BCJ2 call-site passes `Default` (mutation evidence).
- RED recorded; existing tests green without edits; full run number stated; UI 239/0/0; rebuild 0/67.
- No permanent test allocates ~1 GiB without the `HeavyAlloc` trait.

## 7. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
dictionaries ≥ 2 GiB are restored, and do not claim the ZIP or LZMA-Alone options work yet (C10b/C10c).
