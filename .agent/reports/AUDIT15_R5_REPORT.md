# AUDIT15 R5 — REPORT

## 1. STATUS: DONE

## 2. TASK
AUDIT15 R5 (MAJOR A5-2): fix the limit-raise consent dialog so that it no longer falsely claims an
archive "exceeds the memory limit" when the real refusal reason is an unsupported format capability
(e.g. Deflate64, which 7z cannot decode at all). Genuinely in-memory budget rejections on a decodable
codec still show the dialog and raise on consent. Branch `fix/audit15-limit-dialog-cause` off `main`.
Not merged, not pushed.

## 3. APPROACH (Variant A — suppress on unsupported capability)
The refusal cause lives in the method description produced by
`SevenZipArchiveInspector.DescribeMethodsAsync`. Deflate64 (the ZIP Deflate variant) is never
decodable in 7z — raising the limit or offering a password cannot open it, so surfacing it as a
"memory limit exceeded" message is misleading. When the description names such an unsupported codec,
the view model:
- does not show the raise-limit dialog (`_limitPrompt` skipped);
- does not raise the buffer limit;
- sets `StatusMessage` to a truthful statement instead of the "предел памяти превышен" text.

When the cause is genuinely an in-memory budget rejection on a decodable codec, the original path is
preserved byte-for-byte: dialog shown, consent raises the limit and retries (explicit user choice,
per V2). Encryption-visible paths stay governed by `PasswordMayHelp()` (M8) and are unaffected.

## 4. CHANGED FILES (allowlist ≤2 production files — satisfied: exactly one)
- `src/Lzma.Ui/ViewModels/MainViewModel.cs` (production, 1 file):
  - `bool unsupportedCapability = ContainsUnsupportedCapability(methodsWithoutPassword)` computed at
    the top of the `!PasswordMayHelp(...)` branch.
  - Raise-limit prompt condition changed from `_limitPrompt is not null` to
    `_limitPrompt is not null && !unsupportedCapability`.
  - The original `StatusMessage` is now emitted only when `!unsupportedCapability`; the `else` branch
    sets a truthful message: «недержа...ю возможность формата (например, Deflate64). Такой архив можно открыть в 7-Zip.».
    The original else-branch text (the memory-limit + declined suffix) is unchanged vs git HEAD.
  - New helper `ContainsUnsupportedCapability(string methodsDescription)` returns true when the
    description contains "Deflate64" (ordinal).
- `tests/Lzma.Ui.Tests/MainViewModelLimitCauseTests.cs` (new test file, 4 tests + service stubs).

## 5. TEST COVERAGE
New file `MainViewModelLimitCauseTests.cs` — 4 targeted regression tests:
1. `UnsupportedMethod_NotSupported_LimitDialogNotShown_AndNoRaise` — Deflate64 without encryption does
   not open the raise-limit dialog, raises no limit, and the status message names the unsupported
   capability without mentioning "предел памяти".
2. `Deflate64_AfterPassword_LimitDialogNotShown` — Deflate64 detected even when a password prompt is
   available (encryption-visible path) still suppresses the raise-limit dialog.
3. `InMemoryLimit_WithLZMA2_ShowsDialog_AndRaisesOnConsent` — a supported codec (LZMA2) that reports
   an in-memory budget rejection still shows the dialog and raises on consent.
4. `InMemoryLimit_ConsentDeclined_Rejects` — consent declined returns failure with
   «Подъём предела отменён.».

Service stubs: `UnsupportedMethodService` (Deflate64), `Deflate64Service`, `MemoryLimitService`
(LZMA2), `EncryptedOkService` (AES-256, no limit), plus `StubLimitPrompt`, `ConstantPasswordPrompt`,
`BytesPicker`, `NullFolderPicker`.

## 6. VERIFICATION
Branch: `fix/audit15-limit-dialog-cause` (off `main`). Not merged, not pushed.

Commands run (all green):
- `dotnet build LzmaSharp.sln -c Release` → 0 errors; 5 pre-existing warnings (see below).
- `dotnet test tests/Lzma.Ui.Tests -c Release --filter "FullyQualifiedName~MainViewModel"` → 182/182.
- `dotnet test tests/Lzma.Ui.Tests -c Release` → 272/272, 0 failed.
- `dotnet test tests/Lzma.Core.Tests -c Release` → 2037 passed, 5 skipped, 0 failed.

Pre-existing warnings (none from changed files): Core XML-doc warnings (CS1573/CS1570/CS1734/CA2014)
in `DeflateDecoder.cs`, `Lzma*Decoder.cs`, `Lzma2*Encoder*.cs`, `Ppmd7*.cs`, `WinZipAes.cs`,
`SevenZipArchiveWriter*.cs`; `AVLN5001` in `src/Lzma.Ui/MainWindow.axaml`; `xUnit1031` in
`LzmaArchiveServiceRealFolderTests.cs` and `LzmaArchiveServiceRoundTripTests.cs`. `MainViewModel.cs`
and the new test file emit zero warnings. Total ≤67 accepted.

## 7. SELF REVIEW
- Surgical: only the `!PasswordMayHelp(...)` branch of the NotSupported path is touched; the
  decryption-visible / encryption-visible and limit-consent paths keep their original logic and text.
- No byte changes to the original memory-limit `StatusMessage` (verified against git HEAD).
- Honest wording only: the new message names the capability and offers the 7-Zip hint; it never
  claims atomicity, guaranteed cleanup, or >2 GiB support.
- Cyrillic-only UI text; no CJK bytes in any changed file (codepoint scan clean).
- Comment grammar and a stray "прев превышен" typo fixed within the same added block.

## 8. NEXT ACTION
Awaiting explicit merge approval to branch `fix/audit15-limit-dialog-cause` into `main`. R6 starts
only after R5 merges (do not parallelize).
