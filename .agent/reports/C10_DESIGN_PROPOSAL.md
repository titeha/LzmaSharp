# C10 — design proposal: public opt-in limits so the security policy stops breaking legitimate archives

> Status: **design for cross-family review BEFORE implementation**. Public API of a published package
> (`Ti-Soft.LzmaSharp 1.3.0`) — hard to change later, so the shape is reviewed first.
> Reviewer: `deepseek/deepseek-flash` on agent `oracle` (bash available; scratch copies outside the repo).
> Repository `W:\Projects\Windows\LzmaSharp`, branch `fix/sec004-codec-limits`, HEAD `f5cdff9`.
> Baseline: Core 1919/5/1924, UI 239/0/0, rebuild 0 errors / 67 warnings.

## 1. Why this step exists (owner decision 2026-12-08)

Owner's principle: **do not break what works**. The security phase introduced limits that also refuse
**legitimate** archives. Verified against the code:

| Case | Before | Now | Escape hatch today |
|---|---|---|---|
| 7z with LZMA2 dictionary > 1 GiB (properties byte 37–39, e.g. 7-Zip `-md=1536m`) | decoded | `NotSupported` on **all four** routes (7 checks in `SevenZipFolderDecoder`) | **none** |
| LZMA-Alone with dictionary > 1 GiB from the header | decoded | `NotSupported` (`LzmaAloneIncrementalDecoder.cs:147`) | **none** |
| In-memory ZIP (`ZipReader.Read`) with total decompressed > 1 GiB | worked if RAM allowed | `NotSupported` (`ZipReader.cs:70`, `:132`) | use the streaming API (no total cap there — verified) |

Owner's decision: implement C10 **before** the release, so the lost functionality has a supported path.
Version stays minor (1.4.0) per the owner's standing rule "minor when default behaviour changes".

## 2. Approved approach (owner, 2026-10-12, variant В1)

**Additive init-only properties, default = current policy.** No existing signature changes, no default
behaviour change. A consumer who needs a bigger limit opts in explicitly.

## 3. Proposed API shape

### 3.1 7z — extend the existing options class

`SevenZipDecodeOptions` (public sealed, already has `init`-only `Password`) gains:

```csharp
/// <summary>Предел одной аллокации буфера кодека (словарь LZMA/LZMA2, memSize PPMd), байт.
/// null — действующая политика (1 ГиБ). Значение должно быть > 0 и <= int.MaxValue.</summary>
public long? MaxCodecBufferBytes { get; init; }

/// <summary>Предел суммарного ЗАЯВЛЕННОГО распакованного объёма одного folder'а в in-memory маршруте,
/// байт. null — действующая политика min(1 ГиБ, max(256 МиБ, 1024 × packedLength)).
/// Если задано, заменяет вычисленный предел. Значение должно быть > 0.</summary>
public long? MaxInMemoryFolderUnpackBytes { get; init; }
```

`Default` stays untouched (both null). `WithPassword` unchanged.

### 3.2 ZIP in-memory — new options class + additive overload

```csharp
public sealed class ZipReadOptions
{
  public static ZipReadOptions Default { get; } = new();
  public long? MaxEntryUnpackBytes { get; init; }   // null = policy per element
  public long? MaxTotalUnpackBytes { get; init; }   // null = policy over the archive
}

// существующая перегрузка сохраняется и делегирует с Default
public static ZipReadResult Read(ReadOnlySpan<byte> archive, out ZipEntry[] entries);
public static ZipReadResult Read(ReadOnlySpan<byte> archive, ZipReadOptions? options, out ZipEntry[] entries);
```

### 3.3 LZMA-Alone — additive constructor overload

```csharp
public LzmaAloneIncrementalDecoder();                       // существующий, поведение прежним
public LzmaAloneIncrementalDecoder(long? maxDictionaryBytes); // null = политика
```

(An optional parameter on the existing ctor would be source-compatible but **binary-breaking** for a
published package; a new overload is both.)

### 3.4 Validation rules (proposed)

- `null` → current policy, unchanged behaviour.
- A supplied value must be `> 0`; otherwise `ArgumentOutOfRangeException` at construction/init.
- Buffer-size values (`MaxCodecBufferBytes`, `maxDictionaryBytes`) must be `<= int.MaxValue`
  (arrays are int-indexed); larger → `ArgumentOutOfRangeException`.
- **No "unlimited" sentinel.** A consumer who wants a very large limit sets an explicit large number.
  Rationale: an explicit number is auditable and cannot silently disable the guard.
- Raising a limit never lowers another: the codec-buffer limit and the folder-unpack limit are
  independent, exactly as today.

## 4. Threading (where the values must reach)

Policy is consumed at 12 sites (verified by grep):
- `MaxCodecBufferBytes`: 7 in `SevenZipFolderDecoder`, 1 in `LzmaAloneIncrementalDecoder`.
- `GetMaxUnpackBytes`: 2 in `SevenZipFolderDecoder` (RES-002), 2 in `ZipReader` (SEC-014/017).

`SevenZipDecodeOptions` already reaches `SevenZipFolderDecoder.DecodeFolderToArray(..., options, ...)`,
so the 7z path needs the options plumbed into the policy checks (the internal policy helper can take
an optional override). `ZipReader` and `LzmaAloneIncrementalDecoder` need the new entry points.

**Streaming ZIP extraction is deliberately untouched** — it has no total cap, so nothing to configure.

## 5. Risks the reviewer must attack

1. **Binary vs source compatibility.** Any change to an existing public signature, enum, or ctor is
   breaking for a published package. Verify the proposal is purely additive (new properties, new
   overload, new ctor) and that `Default`/`WithPassword` semantics are unchanged.
2. **Override semantics for RES-002.** The policy is a *function* of packed length
   (`min(Cap, max(Floor, 1024 × len))`). Replacing it with a single number changes the shape: a small
   archive with a huge declared folder would now be allowed up to that number. Is a single override the
   right model, or should the options expose Cap/Floor/Amplification separately? Argue the tradeoff.
3. **Does the override actually restore the broken cases?** Trace each of the three cases in §1 and
   confirm that setting the option makes a legitimate archive decode again, on every route that
   previously refused it (including the streaming 7z routes).
4. **Validation placement.** init-only properties cannot throw in the setter without a backing field;
   where is validation enforced so that an invalid value cannot reach a policy check? Is throwing at
   first use acceptable, or must it be at construction?
5. **Interaction with C7/C8/C9.** Do the new options change the abort behaviour, the progress-report
   counts pinned by `C8B_…`, or the peak-open-file measurement? They must not.
6. **Security regression risk.** Can an option value be used to re-open the original DoS (e.g. a huge
   `MaxInMemoryFolderUnpackBytes` on a tiny archive)? That is the consumer's explicit choice, but the
   docs must say so plainly. Is any *default* path weakened?
7. **Test plan.** Which regressions must exist: default unchanged (all existing tests green without
   edits), each option restores its case, invalid values rejected, options independent, and a test
   proving the 7z streaming routes honour the override too.
8. **Cheaper alternative.** Would a single shared public options type across 7z/ZIP/LZMA-Alone be
   simpler than three shapes? Compare on API surface and consistency with the existing convention.

## 6. Deliverable

```text
VERDICT ON DESIGN: SOUND | SOUND_WITH_CHANGES | UNSOUND
BLOCKING design flaws: file:line + concrete scenario
Required changes: concrete, minimal
Answers to risks 1–8 with evidence
Test plan (RED first)
WHAT I DID NOT VERIFY
```

Read-only wrt the repository; scratch copies outside it are allowed. Do not implement.
Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere".

## 7. After the verdict

Team lead folds it into implementation contracts, split so each micro-step touches at most two
production files: likely C10a (7z options + threading), C10b (ZIP options + overload), C10c (LZMA-Alone
ctor overload), then a cross-family review of the implementation, then release notes with a
compatibility section that names the new options as the supported path for large archives.
