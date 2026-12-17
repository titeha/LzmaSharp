# SEC-016 Executor Report

1. STATUS: DONE

2. TASK:
   Cap the data-driven dictionary size in the public LZMA-Alone incremental decoder
   (`LzmaAloneIncrementalDecoder.Decode`) by the existing codec-buffer policy
   (`SevenZipMemoryPolicy.MaxCodecBufferBytes` = 1 GiB), returning `NotSupported`. Data-driven
   path only; caller-provided paths (`LzmaDecoder`, `Lzma2Decoder`) untouched; no lower clamp
   (`LZMA_DIC_MIN`); no new constant, enum value, or public API change. Per contract
   `tasks/SEC016_SPEC_PACK.md`.

3. SCOPE / ALLOWLIST (exactly two files):
   - `src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs` (production: +14 lines, one block)
   - `tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs` (tests: +93 / -0)
   No other file touched. `LzmaAloneHeader.cs`, `LzmaDecoder.cs`, `LzmaDictionary.cs`, `Lzma2*`,
   `SevenZipMemoryPolicy.cs`, and all 7z files left unchanged.

4. ENVIRONMENT:
   - Branch: `fix/sec004-codec-limits` (already active, not switched)
   - HEAD: d954a97, worktree clean at start
   - Runtime: .NET 10.0 (net10.0), VSTest 18.0.2

5. BASELINE (before any change):
   - `dotnet build tests/Lzma.Core.Tests -c Release`: 0 errors / 62 warnings
   - `LzmaAlone*` tests: 28 passed / 0 failed / 0 skipped

6. RED (recorded BEFORE the fix, per §5/§6 step 3):
   - Bomb (`0x7FFFFFFF` dictionary, `uncompressedSize=0`, header + 5 payload bytes):
     `System.OutOfMemoryException : Array dimensions exceeded supported range.`
     Stack: `LzmaDictionary..ctor` -> `LzmaDecoder..ctor` ->
     `LzmaAloneIncrementalDecoder.Decode` (line 147). The OOM escaped the public API exactly as
     the branch reviewer measured. (The machine has ~64 GiB RAM, so a ~2 GiB window could be
     attempted and rejected by the CLR array-size limit rather than the OS.)
   - Boundary `(1 << 30) + 1`: returned `Finished` instead of `NotSupported` — confirms no cap
     was present (this case allocated a 1 GiB window and then finished on the empty payload).
   - Small dictionary (16): round-trip already passed before the fix (no lower clamp existed).

7. THE FIX (production, verbatim from §4):
   One policy check inserted after the `header.DictionarySize > int.MaxValue` block and before the
   `header.UncompressedSize > long.MaxValue` block, i.e. before `new LzmaDecoder(...)`:
   ```csharp
   // SEC-016: размер словаря пришёл из данных, поэтому действует наш предел буфера кодека
   // (RES-003, 1 ГиБ) — тот же, что уже применяется в 7z-маррутхах до входа в кодек. Оригинал
   // LZMA SDK верхнего предела не имеет (LzmaDec.c LzmaProps_Decode клампит только снизу),
   // поэтому это наше осознанное отклонение: библиотека открывает недоверенные архивы, и
   // словарь 0x7FFFFFFF в заголовке на 29 байт не должен приводить к аллокации 2 ГиБ и
   // OutOfMemoryException наружу из публичного API. Размер, который явно передаёт вызывающий
   // в LzmaDecoder/Lzma2Decoder, этим пределом НЕ ограничивается — там потребителя выбор.
   if (header.DictionarySize > Lzma.Core.SevenZip.SevenZipMemoryPolicy.MaxCodecBufferBytes)
   {
     bytesConsumed = inPos;
     _totalBytesRead += bytesConsumed;
     return SetTerminal(LzmaAloneDecodeResult.NotSupported);
   }
   ```
   - The comment block was verified byte-for-byte identical to the contract (§4) using a Python
     comparison of the 7 source lines against the spec lines.
   - Terminal shape (`bytesConsumed = inPos; _totalBytesRead += bytesConsumed;
     return SetTerminal(...)`) matches the neighbouring checks exactly.
   - `MaxCodecBufferBytes` is `long` (1 GiB) and `header.DictionarySize` is `int`, so the
     `>` comparison needs no cast. Fully qualified `Lzma.Core.SevenZip.SevenZipMemoryPolicy`
     (no new `using`).

8. TESTS ADDED (3 new, permanent; existing tests/helpers untouched, 0 deletions):
   - `Decode_НеПоддерживается_ЕслиСловарьИзДанныхПревышаетПределКодека` — the m5 bomb. Builds the
     header via `LzmaAloneHeader.TryWrite` only (no `LzmaEncoder`, so the test itself does not
     allocate a dictionary). Asserts `NotSupported`, `consumed == HeaderSize` (13; payload is not
     processed on refusal, like the other NotSupported checks), `written == 0`, and allocation
     delta `< 1 MiB`.
   - `Decode_НеПоддерживается_ЕслиСловарьНаБайтБольше1Гиба` — the cheap boundary half:
     `(1 << 30) + 1` -> `NotSupported`, delta `< 1 MiB`. Discriminates `>` vs `>=`.
   - `Decode_Работает_ЕслиСловарьМаленький_16Байт` — §5.4 guard: real round-trip through
     `LzmaAloneEncoder.Encode` + `Decode` with dictionary 16 -> `Finished`, byte-identical output.

9. VERIFICATION (all post-fix):
   - Targeted `LzmaAlone*`: 31 passed / 0 / 0  (28 baseline + 3 new)
   - Targeted `FullyQualifiedName~LzmaAlone|Lzma1|Lzma2`: 416 passed / 0 / 0
   - Full `Lzma.Core.Tests`: 1893 passed / 5 skipped / 1898 (baseline was 1890/5/1895; +3 new)
   - `Lzma.Ui.Tests`: 239 passed / 0 / 0
   - `dotnet build -c Release -t:Rebuild`: 0 errors / 67 warnings (<= 67)
   - `CheckForOverflowUnderflow`: not enabled in any csproj/props/targets (confirmed)
   - `git status --short`: exactly the two allowlist files modified
   - Production `git diff`: only the new check block (14 insertions, 0 deletions); no other line
     changed; trailing newline of the file preserved.

10. BOUNDARY 1 GiB — how it was handled:
    The exact "1 GiB" (`1 << 30`) case was NOT added as a permanent test (it allocates a 1 GiB
    window and is heavy). Instead the discrimination `>` vs `>=` is proven two ways:
    - `(1 << 30) + 1` -> `NotSupported` (permanent test, cheap);
    - reading the inserted comparison: it is `>`, not `>=`, so exactly `1 << 30` passes the new
      check and reaches `new LzmaDecoder(...)` (empty output -> `Finished`), while `1 << 30 + 1`
      is refused. This is consistent with the 7z routes using the same `>` test.

11. ACCEPTANCE CRITERIA CHECK:
    - Cap on data-driven path only, before `new LzmaDecoder(...)`; terminal shape matches
      neighbours; result `NotSupported`; no new constant / enum / public API.  PASS
    - Caller-provided paths untouched (verified by `git diff --name-only` = 2 files, and no
      `MaxCodecBufferBytes` in `LzmaDecoder.cs` / `LzmaDictionary.cs`).  PASS
    - No lower clamp anywhere (`LzmaDictionary.cs`, `LzmaDecoder.cs` unchanged).  PASS
    - RED recorded with the actual exception/delta; the bomb no longer allocates (delta < 1 MiB).  PASS
    - Small dictionary (16) round-trips; §5.4 test green.  PASS
    - Existing tests green without edits; full run 1893/5/1898; UI 239/0/0; rebuild 0 errors /
      67 warnings; `CheckForOverflowUnderflow` not enabled; no permanent test allocates >= 1 GiB.  PASS

12. NOTES / LANGUAGE RULE:
    - Production comment is in Russian, verbatim from §4. Test names and comments are English.
    - The 1 GiB cap is described as our own stricter policy (a deliberate deviation from the
      original LZMA SDK, which has no upper cap and only a lower clamp) — not as a format or SDK
      property. Forbidden wording ("fully safe", "guaranteed", "any size", "DoS eliminated",
      "works everywhere") is not used.
    - No commit made, no push performed (per contract).

13. NEXT ACTION (optional, not executed): none required by the contract. If the team lead wants,
    the exact-1-GiB case could be added as a skipped/`[Ignore]` permanent test that allocates a
    1 GiB window on demand, but this is outside the current allowlist and scope.
