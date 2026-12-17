# TASK DOC-017 — fix three code comments that contradict the documentation

**Language note for the executor:** this task is written in simple English on purpose.
The replacement strings are in Russian and MUST be copied **verbatim** (byte for byte).
Do not translate them, do not rephrase them, do not "improve" them.

Repository: `W:\Projects\Windows\LzmaSharp`
Branch: `fix/sec002-multivolume-transaction` (do not switch branches)
Type of work: **comments only**. No executable code, no tests, no documentation files.

## Why

The project documentation was corrected: extraction is **not atomic** — on failure only the
files and directories **created by this operation** are rolled back, and previous bytes of an
overwritten file are NOT restored (open risk SEC-001). Three code comments still claim
"atomic rollback" or "member of any size", which now contradicts the documentation.

## Strict rules

1. Change **only** the three comment lines listed below. Nothing else.
2. Do **not** touch other occurrences of the word «атомарн» in the repository: the ones in
   `LzmaBitTreeDecoder.cs`, `LzmaDecoder.cs`, `SevenZipEncodedUInt64.cs`,
   `SevenZipSignatureHeader.cs`, `SevenZipPackInfoReader.cs`, `SevenZipUnpackInfoReader.cs`
   describe parsing/copying semantics and are correct.
3. Do **not** touch other occurrences of «2 ГиБ» — they are correct.
4. Do **not** create commits. Do **not** run `git add`, `git reset`, `git checkout`,
   `git stash`, `git branch`, `git push`.
5. Do **not** reformat surrounding lines, do **not** fix warnings, do **not** refactor.
6. Keep the existing comment style (`//` or `///`) and the existing indentation exactly.
7. If a FIND block does not match the file exactly — STOP and report `BLOCKED` with the actual
   file content. Do not guess.

## Edit 1 — file `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`, line 809

FIND (exactly this single line):

```
  // decodeFolder), с атомарным откатом при сбое и применением времён/атрибутов. Едино для span-
```

REPLACE WITH (exactly this single line):

```
  // decodeFolder), с откатом созданных операцией файлов (не атомарно) и применением времён/атрибутов. Едино для span-
```

## Edit 2 — same file, line 1358

FIND (exactly this single line):

```
  /// потока по смещению. Общая логика (план, проверки путей/метаданных, атомарный откат, времена/
```

REPLACE WITH (exactly this single line):

```
  /// потока по смещению. Общая логика (план, проверки путей/метаданных, откат созданного, времена/
```

## Edit 3 — file `src/Lzma.Core/Zip/ZipStreamExtractor.cs`, line 207

FIND (exactly this single line):

```
    // любого размера, в т.ч. >2 ГиБ.
```

REPLACE WITH (exactly this single line):

```
    // произвольного размера (кроме зашифрованного WinZip-AES — там предел 2 ГиБ, см. :126).
```

Reason for Edit 3 (for your understanding, not for the file): an encrypted WinZip-AES member
larger than 2 GiB is not supported — see `ZipStreamExtractor.cs:126`
(`return ZipExtractResult.InvalidData; // зашифрованный член > 2 ГиБ пока не поддерживается`).

## Verification (run all commands, attach real output)

```bash
git status --short
git diff --numstat
git diff --check
grep -n "атомарным откатом\|атомарный откат" src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
grep -n "любого размера" src/Lzma.Core/Zip/ZipStreamExtractor.cs
dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release
```

Expected results:

- `git status --short` shows exactly two modified files:
  `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` and
  `src/Lzma.Core/Zip/ZipStreamExtractor.cs`.
- `git diff --numstat` shows `2 2` for the decoder file and `1 1` for the extractor file
  (three changed lines in total, all of them comments).
- `git diff --check` prints nothing.
- Both `grep` commands print nothing (no matches left).
- `dotnet build` → 0 errors. Warning count must not grow
  (baseline for a full rebuild of the solution is 67 unique warnings; the Core project alone
  reports 62).
- No commit was created.

## Final answer format (write it in Russian)

```text
1. STATUS: DONE | BLOCKED
2. TASK: DOC-017 — три комментария
3. CHANGED FILES: (список)
4. VERIFICATION: (фактический вывод всех команд из раздела Verification)
5. SELF REVIEW: (что изменено; подтверждение, что другие вхождения «атомарн» и «2 ГиБ» не тронуты)
6. NEXT ACTION: (ожидание проверки тимлидом; коммит создаёт только владелец)
```
