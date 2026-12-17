# B7 Execution Report — SEC-001 TX-EX-05 multi-member semantics

## Status: DONE

## Context
- Branch: fix/sec002-multivolume-transaction
- HEAD: eea2789
- Allowlist: SevenZipArchiveDecoder.cs, SevenZipExtractTransactional.Tests.cs

## Pre-checks
- [x] git status --short: clean (before changes)
- [x] git branch: fix/sec002-multivolume-transaction
- [x] HEAD: eea2789

## Writer multi-folder confirmation (SELF REVIEW)
- SevenZipArchiveWriter with `SevenZipWriterCompressionMethod.Copy`: each non-empty file → own folder
  - `TryWriteCopyFoldersUnpackInfo`: writes `sizes.Length` folders, one per file
  - `TryBuildCopyPackedData`: packed data = concatenation of raw file contents
  - `Writing/SevenZipArchiveWriterMultiCopyStructure.Tests.cs`: confirms 2 files → 2 pack sizes, 2 CRCs, 2 folders
- Packed data layout: [signature 32 bytes][file1 raw][file2 raw][next header]
- **Conclusion**: Copy-writer gives separate folder per file — multi-folder TX-EX-05 scenario is valid

## Tests (RED-GREEN matrix)

### Test 1: TX-EX-05 — Multi-folder rollback
- **Name**: `Извлечь_Перезапись_MultiFolder_ОтказВторого_ПервыйВосстановлен`
- **RED phase** (before hardening): GREEN (characterization — rollback already works via B3/B5a)
- **GREEN phase** (after hardening): GREEN
- **Actual result code**: `InvalidData` (CRC mismatch on corrupted second folder)
- **Verified**: first sentinel restored (bytes + ReadOnly|Hidden attributes), second sentinel untouched, no .tmp/.bak residuals

### Test 2: Cancellation with pre-cancelled token
- **Name**: `Извлечь_Перезапись_ОтменённыйToken_OperationCanceledException_SentinelЦел`
- **RED phase**: GREEN (characterization)
- **GREEN phase**: GREEN
- **Actual behavior**: `OperationCanceledException` propagates (NOT caught by outer catches — they handle IOException/UnauthorizedAccessException/ArgumentException/NotSupportedException only)
- **Verified**: sentinel intact (bytes + attributes), no residuals

### Test 3: Locked destination (Windows-only)
- **Name**: `Извлечь_Перезапись_ЗаблокированноеНазначение_InternalError_SentinelЦел`
- **RED phase**: GREEN (characterization)
- **GREEN phase**: GREEN
- **Actual result code**: `InternalError` (IOException from Publish → caught by outer catch → InternalError + rollback)
- **Verified**: sentinel bytes intact after closing handle, no residuals
- **POSIX**: `Assert.Skip("FileShare.None locking is Windows-specific")`

### Test 4: Partial extraction + attributes
- **Name**: `Извлечь_Частичное_НеверныйПароль_АтрибутыВыбранногоСохранены`
- **RED phase**: GREEN (characterization)
- **GREEN phase**: GREEN
- **Fixture**: `aes_lzma2_solid_multifile_pwd_mhe_off.7z`
- **Verified**: selected sentinel restored (bytes + ReadOnly|Hidden attributes), non-selected not touched, no residuals

### Summary
| # | Test | RED (before hardening) | GREEN (after hardening) |
|---|------|----------------------|------------------------|
| 1 | TX-EX-05 Multi-folder | GREEN (characterization) | GREEN |
| 2 | Cancellation | GREEN (characterization) | GREEN |
| 3 | Locked destination | GREEN (characterization) | GREEN |
| 4 | Partial + attributes | GREEN (characterization) | GREEN |

All 4 tests are characterization tests — green immediately because rollback mechanism was already implemented in B3/B5a. This is expected per task description.

## Hardening

### MINOR-4: Exception-safe stream disposal
- **Location**: `SevenZipArchiveDecoder.cs:1229-1231` (finally block in folder loop)
- **Change**: `foreach (FileStream fs in openStreams) fs.Dispose();` → each Dispose wrapped in try/catch, first exception remembered via `firstDisposeError ??= ex`, thrown AFTER all streams disposed
- **Justification**: If Dispose of one stream fails, others must still be closed; otherwise Rollback cannot delete .tmp files (Windows locks open files). The exception still propagates to outer catch(IOException) → InternalError + rollback, but now ALL streams are closed first.
- **Semantic preservation**: Exception still reaches outer catch → InternalError + rollback; only difference is all streams are guaranteed closed before rollback runs.

### MINOR-5: Unreachable external catches for CleanupAfterCommit
- **Location**: `SevenZipArchiveDecoder.cs:1254-1256`
- **Investigation**: Read `StagedExtractionJournal.CleanupAfterCommit()` (lines 157-193) — it catches IOException, UnauthorizedAccessException, NotSupportedException, ArgumentException, SecurityException internally
- **Finding**: External catches for IOException and UnauthorizedAccessException were UNREACHABLE
- **Change**: Removed external try/catch, replaced with plain `journal.CleanupAfterCommit();` call
- **Justification**: Dead code removal — CleanupAfterCommit is self-contained in exception handling

## Verification

### Build
- `dotnet build LzmaSharp.sln -c Release` → 0 errors, 0 warnings from changed files

### Tests
- `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build` → 1759/0/0 (1755 existing + 4 new)
- `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build` → 226/0/0
- `--filter "FullyQualifiedName~SevenZipExtractTransactional"` → 8/8 (4 existing + 4 new)
- `--filter "FullyQualifiedName~StagedExtractionJournal"` → 3/3 (regression)
- `--filter "FullyQualifiedName~SevenZipExtractPreflight"` → 13/13

### Diff
- `git diff --numstat` → only 2 files (allowlist):
  - `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`: +23/-4
  - `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`: +324/-0
- `git diff --check` → clean (no whitespace errors)
- No commits created

## SELF REVIEW
1. **Multi-folder writer fact**: Confirmed by reading `TryWriteCopyFoldersUnpackInfo` — Copy gives 1 folder per file. Test uses this correctly.
2. **Actual result codes**: TX-EX-05 → `InvalidData` (CRC mismatch); Cancellation → `OperationCanceledException`; Locked → `InternalError`
3. **Unreachable catches confirmed**: `CleanupAfterCommit` catches IOException/UnauthorizedAccessException/NotSupportedException/ArgumentException/SecurityException internally — external catches were dead code
4. **Journal/enum/UI not touched**: Confirmed — only decoder and test file modified
5. **No new public API/exceptions**: Confirmed — only internal hardening
6. **No production seam for fault injection**: Confirmed — corruption is done at byte level in test

## Final status
```
1. STATUS: DONE
2. TASK: B7 — multi-member semantics (TX-EX-05), cancellation rollback, hardening
3. CHANGED FILES:
   src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs (+23/-4)
   tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs (+324/-0)
4. VERIFICATION: 1759/0/0 core, 226/0/0 UI, all targeted filters green
5. NEXT ACTION: B8 — integration: service and no bypass routes
```
