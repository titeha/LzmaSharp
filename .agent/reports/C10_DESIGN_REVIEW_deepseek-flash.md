# C10 — cross-family DESIGN review (deepseek/deepseek-flash, agent `oracle`)

Subject: `.agent/reports/C10_DESIGN_PROPOSAL.md` (card C10 — public opt-in memory limits).
Repository `W:\Projects\Windows\LzmaSharp`, branch `fix/sec004-codec-limits`, HEAD `f5cdff9`
(`git status --short` empty before and after my work). Review is design-only: **nothing was implemented,
nothing in the repository was modified, committed or pushed.**

**Method.** The repository was read-only. All builds, test runs and mutations were done on throwaway
copies outside it: `%TEMP%\c10design\repo` (`git archive HEAD`), `%TEMP%\c10design\repo2` (pristine
baseline copy) and `%TEMP%\c10design\probe` (a console probe referencing the copied `Lzma.Core.csproj`).
Markers: **[RAN]** = executed, numbers verbatim; **[READ]** = source/static reading; **[ASSUMPTION]** =
unverified. Environment: Windows 11, .NET SDK 10.0.112 (global.json pins 10.0.101), 7-Zip 26.03
(`C:\Program Files\7-Zip\7z.exe`), 63.8 GB RAM, all builds `-c Release`.

Baseline reproduced in the pristine copy **[RAN]**:
`dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release` → **0 errors, 63 warnings**
(project build; the proposal's "67 warnings" is a full-solution rebuild figure — the difference is
project set, not drift); `dotnet test ... --no-build` → **1919 passed / 0 failed / 5 skipped / 1924 total**.
Targeted `--filter "FullyQualifiedName~ZipReader|FullyQualifiedName~SevenZipFolderDecoder"` → 255/255.

---

## VERDICT ON DESIGN: **SOUND_WITH_CHANGES**

The core decision is right and I could not break it: additive `init`-only properties whose `null` means
"today's policy" is the smallest shape that restores lost functionality without moving any default, and
I measured that it does restore all three broken cases on every route I could reach (15/15 route×shape
combinations flip `NotSupported → Ok` once the limit is raised, while 7-Zip 26.03 accepts the very same
archives). The *absolute-number* override model for RES-002 is not merely simpler than Cap/Floor/
Amplification exposure — it is **necessary**: I found a genuine 7-Zip archive whose legitimate
amplification (≈6861:1) exceeds the policy's 1024:1 branch, so a "raise only the Cap" model would **not**
restore it (§Risk 2, measured).

Two API-shape defects must be fixed **before** code is written, because both become permanent once
published:

1. the ZIP proposal exposes **two independent knobs with an undisclosed dependency**, and I measured that
   the knob a consumer will reach for first (`MaxEntryUnpackBytes`) restores **nothing at all**;
2. the 7z threading plan (§4) is under-specified for **3 of the 12 sites**, which sit inside a *public*
   method and cannot be reached by "the internal policy helper takes an optional override". Implemented
   as written, the BCJ2-producer route silently keeps refusing.

A third, delivery-level item is blocking for the release, not for the API: `docs/SDL.md` and
`docs/plans/CURRENT_WORK_STATE.md` currently define C10 as *"единый бюджет операции + абсолютный потолок
+ публичные опции"*; this proposal delivers only the third part, so the documentation will be false in
the release it accompanies unless the backlog is re-partitioned in the same phase.

---

## BLOCKING design flaws

### B1 — ZIP: two knobs, one of them useless on its own (measured)

`src/Lzma.Core/Zip/ZipReader.cs:70` (SEC-017, archive-total declared unpack, pre-pass) and
`src/Lzma.Core/Zip/ZipReader.cs:132` (SEC-014, per-entry declared unpack) are **two scopes of the same
policy function**, not two different quantities. The proposal exposes them as two independent properties
(`MaxEntryUnpackBytes`, `MaxTotalUnpackBytes`), but the total check runs first and is computed from the
same declared sizes. Measured **[RAN]** on two real archives built with 7-Zip (`one-1g2.zip`: one entry,
declared 1 288 490 188 B; `two-600m.zip`: two entries of 629 145 600 B each), with the two limits
temporarily overrideable in the scratch copy:

| overrides | `one-1g2.zip` (single 1.2 GiB entry) | `two-600m.zip` (2×600 MiB) |
|---|---|---|
| none (today) | `NotSupported` | `NotSupported` |
| entry = 2 GiB only | **`NotSupported`** | **`NotSupported`** |
| total = 2 GiB only | **`NotSupported`** | `Ok` (5.4 s) |
| entry + total = 2 GiB | `Ok` (5.3 s) | `Ok` (5.5 s) |

Concrete scenario: a consumer with a 1.2 GiB single-file ZIP reads "one entry is over the per-entry
limit", sets `MaxEntryUnpackBytes = 2 GiB`, re-runs, and gets the **identical** `NotSupported` with no
diagnostic difference (`ZipReadResult.NotSupported` is shared with "unsupported method" and
"encrypted"). The property does nothing for the case it is named after. The reverse failure is equally
real: `MaxTotalUnpackBytes` alone is not enough for `one-1g2.zip` (the entry check then binds).

Fix (smaller than the proposal, not larger): **one** property, applied to both sites (R1).

### B2 — 7z: 3 of the 12 sites are inside a **public** method and the plan does not say how they get the override

`SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays` (`SevenZipFolderDecoder.cs:1422`) is `public`
and has **no** `options` parameter. It contains three of the twelve checks:

- `:1462` — RES-002 declared-unpack sum;
- `:1693` — LZMA2 producer dictionary;
- `:1752` — LZMA1 producer dictionary.

It is called from `:450` (inside `DecodeFolderToArray`, where `options` **is** in scope) and directly from
a test (`SevenZipFolderDecoder.Tests.cs:1389`). The proposal's §4 ("the internal policy helper can take an
optional override") is implementable for the 6 private helpers (`:793`, `:1029`, `:1121`, plus the sites
above), but **not** for these three without one of: a new public overload, a thread/static side channel
(forbidden), or leaving them on the default policy. If the implementer picks the third, then
`-m0=BCJ2 -m1=LZMA2:d1536m` (the shape 7-Zip produces for large executables) **still returns
`NotSupported` after the consumer sets the option** — a silent partial restore, exactly the class of defect
that C10 exists to remove. Measured **[RAN]**: today all five archive-level routes refuse a BCJ2 fixture
(`bcj2.7z` with three LZMA2 producers at props byte 37), and all five return `Ok` when the limit is raised,
i.e. this route is genuinely restorable and must be configurable.

Fix: the design must name the mechanism — a new **additive public overload** that takes
`SevenZipDecodeOptions`, with the existing 4-argument overload delegating to it with
`SevenZipDecodeOptions.Default`, and `:450` calling the new one (R2).

### B3 — Documentation contract: C10 as defined in SDL/CWS is 3 deliverables, this proposal is 1

`docs/SDL.md:271` ("единый бюджет операции и публичный потолок отложены до шага C10"), `:313`
("это зона модели бюджета операции (шаг C10)"), `:327` ("**[план]** остаются: единый бюджет операции и
абсолютный потолок вместе с публичными опциями (шаг C10)"), `:345` ("давление на память и диск остаётся
территорией C10") and `docs/plans/CURRENT_WORK_STATE.md:10` (`C10 (единый бюджет операции + абсолютный
потолок + публичные опции, отдельное подтверждение владельца)`) all promise a unified operation budget
and an absolute ceiling. The owner's variant В1 (2026-10-12) approved **only** the public options.
Nothing in the proposal says what happens to the other two parts. If C10 ships as proposed and the docs
are not re-partitioned, the release notes contradict SDL in the same commit — a documentation-honesty
violation by the project's own §9 rule. This is not an API defect; it is a release gate. Fix: state in the
C10 contract that "unified operation budget + absolute ceiling" moves to a new card, and update
`SDL.md:271/313/327/345` + `CURRENT_WORK_STATE.md:10` in the same phase (R8).

---

## Required changes (concrete, minimal)

**R1 (replaces proposal §3.2) — one ZIP knob.** Replace `MaxEntryUnpackBytes` + `MaxTotalUnpackBytes`
with a single property:

```csharp
public sealed class ZipReadOptions
{
  public static ZipReadOptions Default { get; } = new();
  /// MaxUnpackBytes: абсолютный предел ЗАЯВЛЕННОГО распакованного объёма, байт — применяется и к сумме
  /// по архиву (SEC-017), и к каждому элементу (SEC-014). null — действующая политика.
  /// При заданном значении ветвь усиления политики (min(1 ГиБ, max(256 МиБ, 1032 x compSize)))
  /// НЕ применяется. Значение должно быть > 0.
  public long? MaxUnpackBytes { get; init; }
}
```
Both sites become `options.MaxUnpackBytes ?? SevenZipMemoryPolicy.GetMaxUnpackBytes(...)` (`:70` with
`packedTotal`, `:132` with `compSize`). Keep the per-entry check even though it becomes dominated — the
SEC-017 pre-pass stops early on a malformed record and therefore produces only a *lower* bound
(`ZipReader.cs:173-210`), so the per-entry check still guards that window (defence in depth, no extra API).
No `int.MaxValue` validation is needed on this property: an entry declaring more than 2 GiB is already
rejected by `ZipReader.cs:129` before any allocation.

**R2 (fills the gap in §4) — 7z site threading, explicitly per site.** Add
`TryDecodeBcj2InputStreamsToArrays(streamsInfo, packedStreams, folderIndex, SevenZipDecodeOptions options,
out byte[][] decodedInputStreams)`; the existing 4-argument overload keeps working as a one-line delegation
with `SevenZipDecodeOptions.Default` (purely additive; test `:1389` stays valid). Add
`internal static long ResolveMaxUnpackBytes(long packedLength, SevenZipDecodeOptions options)` /
`internal static long ResolveMaxCodecBufferBytes(SevenZipDecodeOptions options)` to `SevenZipMemoryPolicy`
and pass the resolved `long` into the private helpers `TryDecodePpmdCoder`, `TryDecodeLzma2Coder`,
`TryDecodeLzmaCoder`. **Do not move any check** relative to the allocation it guards, and **do not** push
the limit into `LzmaDecoder`/`Lzma2Decoder`/`Ppmd7Decoder` (SDL:301-302 records that codecs and their tests
were deliberately left unchanged; moving the check would also break the `InvalidData → NotSupported` RED
discriminator the existing tests use).

**R3 — validation belongs in the `init` accessor, not at call sites.** The only way to set an `init`
property is its accessor, so a throwing accessor makes "an invalid value cannot reach a policy check"
true *by construction*, with no duplication across the 12 call sites. Mind the null-first pattern (a naive
`value.Value <= 0` throws for `null`):

```csharp
private readonly long? _maxCodecBufferBytes;
public long? MaxCodecBufferBytes
{
  get => _maxCodecBufferBytes;
  init
  {
    // null does not match either pattern -> accepted, means "current policy"
    if (value is <= 0 or > int.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(value), value, "...");
    _maxCodecBufferBytes = value;
  }
}
```
`SevenZipDecodeOptions.Default` and `ZipReadOptions.Default` never set the properties, so the singletons
stay policy-bound. The exception surfaces at the `new X { ... }` expression, i.e. at options construction —
what callers expect. `ParamName = "value"` is acceptable; naming it after the property is cosmetic.

**R4 — collapse the API to 4 numbers, but keep three shapes** (see Risk 8): 2 properties on
`SevenZipDecodeOptions`, 1 property on `ZipReadOptions`, 1 ctor parameter on
`LzmaAloneIncrementalDecoder`. Reject a shared `MemoryLimitOptions` type.

**R5 — `ZipReadOptions` must not be nullable in the signature.** The proposal writes
`Read(ReadOnlySpan<byte> archive, ZipReadOptions? options, out ZipEntry[] entries)`. The library's existing
convention is non-nullable + `ArgumentNullException.ThrowIfNull(options)` everywhere
(`SevenZipArchiveDecoder.cs:103/178/669/773/1494`, `SevenZipFolderDecoder.cs:80/197/401`). Use
`ZipReadOptions options` + `ThrowIfNull`; `ZipReadOptions.Default` stays public because the old 2-argument
overload delegates to it (mirrors `SevenZipDecodeOptions.Default`).

**R6 — LZMA-Alone: keep the ctor overload and write the parameterless ctor out explicitly.** The class has
an *implicit* parameterless ctor today; adding any ctor removes it, so `public LzmaAloneIncrementalDecoder()`
must be declared explicitly with the same metadata signature (`void .ctor()`) to preserve binary
compatibility, and must not carry an optional parameter (§3.3 is right about that). The limit is a
`readonly` field captured at construction; `Reset()` must not touch it.

**R7 — document the honest boundary of the restore (currently overstated).** The proposal's §1 table says
"properties byte 37–39". The actual mapping and the guards **[READ]/[RAN]**: `37 → 3<<29 = 1 610 612 736`
(1.5 GiB), `38 → 2<<30 = 2 147 483 648` (2 GiB), `39 → 3<<30 = 3 221 225 472` (3 GiB), `40 → 0xFFFFFFFF`.
Values ≥ 2 GiB are rejected **independently of any option** by `SevenZipFolderDecoder.cs:1024`, `:1116`,
`:1688`, `:1747` and (LZMA-Alone) by `LzmaAloneHeader.cs:94` (`dict > int.MaxValue` → `InvalidData`).
Therefore the option restores dictionaries in **(1 GiB, 2 GiB)** only: for LZMA2 that is *exactly props
byte 37*, i.e. `-md=1536m` works while `-md=2048m` / `-md=3g` stay refused permanently. The XML docs and
release notes must say "restored up to 2 GiB − 1; dictionary ≥ 2 GiB is refused because arrays are
int-indexed", not "37–39 restored". Same for the in-memory 7z route: a single stream is still capped by the
per-stream `int.MaxValue` representability guard, and in-memory output still accumulates across folders
(`SevenZipMemoryPolicy.cs:24-27`); raising `MaxInMemoryFolderUnpackBytes` lifts neither bound.

**R8 — re-partition the backlog and SDL in the same phase** (B3): C10 keeps only the opt-in limits;
"unified operation budget + absolute ceiling" becomes an explicit new card; `SDL.md:271/313/327/345` and
`CURRENT_WORK_STATE.md:10` updated. Wording stays inside the allowed vocabulary: "known limitation with a
supported opt-out", never the forbidden phrases.

**R9 — say plainly that `NotSupported` is overloaded.** After C10, `NotSupported` can mean *unsupported
method*, *encrypted*, or *limit*. Do **not** add an enum member (`ZipReadResult` /
`SevenZipFolderDecodeResult` are public contracts; a new member is binary-compatible but changes documented
semantics and every exhaustive `switch`, i.e. outside the additive-only decision). Instead the XML doc of
each option opens with the practical instruction: "если легитимный большой архив возвращает NotSupported,
поднимите этот предел явным числом". That is the only diagnostic channel C10 has.

**R10 — the micro-step split must respect the two-production-file rule.** Proposal §7's "C10a (7z options +
threading)" would touch `SevenZipDecodeOptions.cs`, `SevenZipMemoryPolicy.cs` **and**
`SevenZipFolderDecoder.cs` = 3 production files, which AGENTS.md §5 forbids. Split:
C10a1 = options surface + validation + 1 test file (1+1);
C10a2 = policy resolvers + the 2 RES-002 sites incl. the public BCJ2 overload (2+1);
C10a3 = the 7 codec-buffer sites (1+1 or 2+1, splitting off the BCJ2 producers if the diff is too large);
C10b = `ZipReadOptions` + `ZipReader` (2+1); C10c = `LzmaAloneIncrementalDecoder` (1+1);
C10d = docs (≤3 Markdown files).

---

## Answers to the risks in proposal §5

### Risk 1 — binary vs source compatibility: **purely additive; three implementation hazards, one of them real**

[READ] Public surface today: `SevenZipDecodeOptions` is `public sealed` with `Default`, `Password` (init),
`HasPassword`, `WithPassword`; `ZipReader.Read(ReadOnlySpan<byte>, out ZipEntry[])`; `ZipReader`,
`ZipStreamExtractor`, `ZipStreamReader`, `SevenZipFolderDecoder`, `SevenZipArchiveDecoder` are `static`
classes; `LzmaAloneIncrementalDecoder` is `public sealed` with an **implicit** ctor.

- Adding `init`-only properties to a sealed class: binary-safe (no consumer-visible layout/vtable contract,
  no derived types possible). No existing member changes; `Default`/`WithPassword` semantics untouched →
  **safe**.
- New `ZipReader.Read` overload: `Read(bytes, out entries)` still binds to the exact 2-argument metadata
  signature, and the 3-argument overload is not applicable to a 2-argument call → no source ambiguity, no
  binary break. **Safe.**
- Hazard (must be in the contract): `LzmaAloneIncrementalDecoder` — adding `(long?)` **deletes the implicit
  parameterless ctor**. Without an explicit `public LzmaAloneIncrementalDecoder()`, already-compiled
  consumers fail at `newobj …::.ctor()` with `MissingMethodException` and source consumers using `new()`
  stop compiling. With it, the emitted signature is identical to the old implicit one → **safe** (R6).
- Hazard (do not do): do not turn `SevenZipDecodeOptions` into a record/struct, do not make `Default` a
  method, do not add an enum member (R9), do not add overloads that differ only by nullable annotation.

### Risk 2 — RES-002 override semantics: **an absolute single number is correct; Cap/Floor/Amplification must NOT be exposed — and a Cap-only model would not even fix the bug**

[READ] Policy: `GetMaxUnpackBytes(len) = min(Cap, max(Floor, A·len))` with `Cap = 1 GiB`,
`Floor = 256 MiB`, `A = 1024` (`SevenZipMemoryPolicy.cs:26-60`); ZIP passes `A = 1032` because that is
Deflate's *format* limit (`ZipReader.cs:33-37`).

[RAN] The decisive measurement: a **genuine 7-Zip 26.03 archive** (`7z a -t7z -m0=LZMA2 -md=1536m` over
1.6 GiB of zeros; 250 393 B on disk, declared unpack 1 717 986 918 B, props byte 0x25 = 37) has a
legitimate amplification of **6861:1**. With the Cap raised to 2 GiB but the amplification branch left
alone, the in-memory routes still refuse it, because the binding limit is `A·len = 1024 × 250 393 ≈
256 MiB`, not the Cap:

| configured | `DecodeSingleFileToArray` | `DecodeToArray` | `ExtractToDirectory` | `ExtractFromStream` |
|---|---|---|---|---|
| today (Cap 1 GiB, A 1024) | `NotSupported` | `NotSupported` | `NotSupported` | `NotSupported` |
| Cap raised to 2 GiB, A unchanged | **`NotSupported`** | **`NotSupported`** | `Ok` | `Ok` |
| absolute unpack override = 2 GiB | `Ok` (1 717 986 918 B) | `Ok` | `Ok` | `Ok` (peak heap ≈ 7.99 GB) |

Consequences for the shape decision:
- exposing `Cap`/`Floor`/`Amplification` separately **fails** this real case unless the consumer also guesses
  `Amplification` — which is a compression ratio, not a memory budget, and the consumer cannot know it;
- a single absolute number expresses exactly what the consumer knows ("my budget is N bytes") and is
  auditable;
- the alternative `limit = max(userValue, policy(len))` is worse than either: it can exceed the number the
  consumer set (set 100 MiB, get 256 MiB) — rejected;
- the cost the absolute model does carry: the amplification/floor guard is not applied for that caller, so
  the check degenerates to "the consumer's number is the bound". Right trade, and it must be in the XML doc —
  the proposal's sentence "Если задано, заменяет вычисленный предел" is accurate; keep it verbatim;
- side effect to document: the option can also **tighten** (a value below 256 MiB is accepted and is
  strictly smaller than the policy). Consistent with "replaces the policy" and useful for the cheap tests.

### Risk 3 — does the override restore each broken case on **every** refusing route? **Yes, measured 15/15 — with four honest boundaries**

Sites and the route that reaches each [READ + grep]:

| # | site | limit | reached from | `options` in scope today |
|---|---|---|---|---|
| 1 | `SevenZipFolderDecoder.cs:94` | codec buffer | `DecodeFolderToStream` fast path ← `ExtractToDirectory(bytes)` | yes (param) |
| 2 | `SevenZipFolderDecoder.cs:215` | codec buffer | `DecodeFolderStreamToStream` fast path ← `ExtractToDirectoryFromStream` | yes (param) |
| 3 | `SevenZipFolderDecoder.cs:434` | unpack (RES-002) | `DecodeFolderToArray` ← all in-memory routes + stream fallback | yes (param) |
| 4 | `SevenZipFolderDecoder.cs:793` | codec buffer (PPMd `memSize`) | linear pipeline | no (private helper) |
| 5 | `SevenZipFolderDecoder.cs:1029` | codec buffer (LZMA2) | linear pipeline | no (private helper) |
| 6 | `SevenZipFolderDecoder.cs:1121` | codec buffer (LZMA1) | linear pipeline | no (private helper) |
| 7 | `SevenZipFolderDecoder.cs:1462` | unpack (RES-002) | `TryDecodeBcj2InputStreamsToArrays` ← `:450`, tests | **no (public, no options)** |
| 8 | `SevenZipFolderDecoder.cs:1693` | codec buffer (LZMA2 producer) | BCJ2 producers | **no** |
| 9 | `SevenZipFolderDecoder.cs:1752` | codec buffer (LZMA1 producer) | BCJ2 producers | **no** |
| 10 | `ZipReader.cs:70` | unpack (total) | `ZipReader.Read` | n/a (new param) |
| 11 | `ZipReader.cs:132` | unpack (per entry) | `ZipReader.Read` | n/a |
| 12 | `LzmaAloneIncrementalDecoder.cs:147` | codec buffer | `Decode()` after the 13-byte header | field |

The proposal's §4 count (7 + 1 buffer, 2 + 2 unpack = 12) is **exactly right** [READ].

**Case 1 — 7z, dictionary > 1 GiB**, three folder shapes (single LZMA2; BCJ+LZMA2 chain; BCJ2 with three
LZMA2 producers). Fixtures: real 7-Zip archives whose props byte was patched from `0x10` to `0x25` with the
7z header CRCs recomputed (`NextHeaderCRC` + `StartHeaderCRC`); **7-Zip 26.03 `7z t` accepts all three and
decodes them with 1.5 GiB dictionaries**, so they are legitimate, not synthetic garbage. [RAN]

| route | single LZMA2 | BCJ chain | BCJ2 (3 producers) |
|---|---|---|---|
| `DecodeSingleFileToArray` | `NotSupported` → **`Ok`** | `NotSupported` → `Ok` | `NotSupported` → `Ok` |
| `DecodeToArray` | `NotSupported` → `Ok` | `NotSupported` → `Ok` | `NotSupported` → `Ok` |
| `DecodeToEntries` | `NotSupported` → `Ok` | `NotSupported` → `Ok` | `NotSupported` → `Ok` |
| `ExtractToDirectory` (bytes) | `NotSupported` → `Ok` | `NotSupported` → `Ok` | `NotSupported` → `Ok` |
| `ExtractToDirectoryFromStream` | `NotSupported` → `Ok` | `NotSupported` → `Ok` | `NotSupported` → `Ok` |

("→ Ok" = after raising the limit in the scratch copy; the simulation raised the two constants, not
per-call options — see "WHAT I DID NOT VERIFY".) Peak heap per process: 1.5–3.1 GB.

**Case 2 — LZMA-Alone**: control (dict 1 MiB) → `Finished`; header patched to 1.5 GiB → `NotSupported`
(`consumed = 13`, refused inside the header path at `:147`) → after raising the limit → `Finished`.

**Case 3 — in-memory ZIP**: both archives `NotSupported` (0 ms, before any allocation) → `Ok` after the
raise (1.2 GiB materialised, 5.1–5.5 s). Streaming ZIP is confirmed **uncapped**: `ZipStreamExtractor`
wrote 1 288 490 188 B and 1 258 291 200 B to disk for the same declared sizes (6.1 s / 5.9 s) — the
proposal's "escape hatch" claim is correct and streaming ZIP needs no knob.

**Honest boundaries the design must carry (R7):** (a) dictionaries ≥ 2 GiB are refused by representability
guards, not policy, so `-md=2048m`/`-md=3g` are **not** restored; (b) the in-memory route keeps the
per-stream `int.MaxValue` bound and still accumulates across folders; (c) `ExtractToDirectoryFromStream`
refuses any `EncodedHeader` archive regardless of options (`SevenZipArchiveStreamReader.cs:73`) while the
in-memory route decodes `EncodedHeader` with the same options (`SevenZipArchiveReader.cs:147-153`), so for
such archives the restore is route-dependent for an unrelated, pre-existing reason; (d) for a large,
highly compressible archive the in-memory route needs **both** 7z knobs (measured above: the buffer knob
alone left `NotSupported` in memory while unlocking both streaming routes) — that is a documentation and
test requirement (T19), not a design flaw, because the two quantities are genuinely different (dictionary
vs declared output).

### Risk 4 — where validation is enforced: **in the `init` accessor, with a null-first pattern** (R3)

- [READ] `init` accessors are ordinary method bodies and may throw; the throw surfaces inside the
  `new X { P = v }` expression, i.e. at options construction — where callers expect it.
- [READ] Because an `init` accessor is the only way to assign, no internal or external path can produce an
  invalid instance: the invariant holds for all 12 checks without repeating validation at 12 call sites
  (which *is* bypassable — internal callers, tests and future overloads construct options too).
- Validating at first use is worse: the exception escapes from a decode call far from the offending line,
  and `NotSupported`-vs-throw semantics become inconsistent per route.
- `Default` singletons are built with `null` → policy → no validation branch executes.
- Only `MaxCodecBufferBytes` and `maxDictionaryBytes` need the `≤ int.MaxValue` rule (arrays are
  int-indexed). With the single ZIP knob (R1) **no** upper rule is needed for ZIP (`ZipReader.cs:129`
  already rejects per-entry > `int.MaxValue` before allocating).

### Risk 5 — interaction with C7/C8/C8B/C9: **none, provided the checks keep their positions**

- [READ] C7 (`ZipStreamExtractor.cs:270-283`, `ZipStreamEncryption.Tests.cs`, `ZipStreamExtractor.Tests.cs`)
  and C8/C8B (7z output-overflow abort, `SevenZipArchiveDecoderExtractFromStream.Tests.cs:171`) live in the
  **output-budget** layer (`ExtractionBudget`, `Crc32WriteStream`, `abortOnOverflow`), not in the policy
  layer. C10 changes only the *value* compared at 12 pre-allocation gates; with `null` even the values are
  identical.
- [READ] C9's T1 peak-open-file measurement is a progress-callback channel (`*.tmp` re-open with
  `FileShare.None`); the new options add and remove no progress report, no segment, no file open.
- [READ] C8B's assertion band (`>= 1 && <= 4` reports; measured 2 with wiring / 7 without) is reached via
  `SevenZipDecodeOptions.Default` and a writer fixture, untouched by C10.
- Requirements that follow and must be in the contract: (a) never move a policy check after the allocation
  it guards; (b) never delete or merge the duplicated RES-002 blocks at `:434` and `:1462` (SDL:231-232 pins
  both as dominant entry points); (c) do not reorder the SEC-017 pre-pass relative to the main loop in
  `ZipReader.Read`; (d) a non-null option must not change the result code when the archive is *still* over
  the limit (`NotSupported`, not `InvalidData`).
- [RAN] Baseline suite green (1919/1924) in a pristine copy — the C10 additions must keep it green
  **without editing any existing test**; that is the cheapest proof of "default unchanged".

### Risk 6 — security regression risk: **the default path is not weakened; the consumer's path is, by design and by measurement**

- [READ] No archive can raise a limit for itself: values come only from the caller (properties/ctor), never
  from a header. There is no "unlimited" sentinel, so the guard cannot be disabled, only re-scaled.
- [RAN] The re-opened shape, measured from the consumer's side: 250 393 B of packed data declaring
  1 717 986 918 B is *the same shape* a hostile archive can present, and with the override it materialises
  ~1.7 GB (peak heap ~8 GB with the 1.5 GiB dictionary). The docs must say: raising these limits means a
  hostile archive can make the process allocate up to your number; the library only guarantees that the
  number is not exceeded.
- [READ] Nothing else is re-opened: `int.MaxValue` representability guards stay, output-overflow aborts
  (C7/C8) stay, CRC/HMAC checks stay, and ZIP streaming behaviour is unchanged (it never had a total cap —
  [RAN] 1.2 GiB written to disk for the same archives that the in-memory reader refuses).

### Risk 7 — test plan: the dedicated section below (RED first, per-site matrix).

### Risk 8 — a single shared options type: **no — it is worse; three shapes with four numbers is the minimum**

| criterion | 3 shapes (proposed, with R1/R4) | 1 shared `MemoryLimitOptions` |
|---|---|---|
| numbers a consumer reasons about | 4 (7z: dict + folder unpack; ZIP: unpack; Alone: dict) | 2 fields, but see next row |
| dead knobs | none | `MaxCodecBufferBytes` is meaningless for ZIP (fixed 32 KiB Deflate window, no header-derived buffer) and `MaxUnpackBytes` is meaningless for LZMA-Alone (its only limit is the dictionary) → **silent no-ops** |
| convention fit | matches `SevenZipDecodeOptions` (flat `init` props, static `Default`) | nests an object (`new SevenZipDecodeOptions { Limits = new() { … } }`) beside a flat `Password` — two styles in one class |
| call-site readability | `Read(bytes, new ZipReadOptions { MaxUnpackBytes = n }, out e)` | `Read(bytes, new MemoryLimitOptions { MaxUnpackBytes = n }, out e)` — no better |
| failure mode of the wrong knob | named and documented | silent no-op, indistinguishable from "not supported" |
| LZMA-Alone ctor | `new LzmaAloneIncrementalDecoder(2L << 30)` | an options class for one number |
| extra public types | 1 (`ZipReadOptions`) | 1, but exported on three unrelated APIs |

Verdict: three shapes. The only real cost is naming drift; mitigate by using the same words for the same
semantic in both XML docs ("absolute declared-unpack ceiling; replaces the amplification policy") for
`SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes` and `ZipReadOptions.MaxUnpackBytes` (the 7z name keeps
the "folder" qualifier because 7z's unit of check is a folder).

---

## Test plan (RED first)

Naming: `C10_<KIND>_<site>_<expectation>`. The twins reuse the fixtures of the existing refusal tests
(`SevenZipFolderDecoder.Tests.cs:1241-1390` C5A, `:2018-2160` C5B, `LzmaAloneIncrementalDecoder.Tests.cs:145`
SEC-016, `ZipReader.Tests.cs:270-330`), so the cheap half needs no new archive infrastructure.

**Cheap pattern (primary, no large allocations).** Because a supplied value *replaces* the policy in both
directions (Risk 2), every site can be proven to consult the override by **lowering** the limit on an
archive that decodes at `Default`:

- T1 [site 4, PPMd] `memSize = 2 MiB`: `Default` → `Ok`; `MaxCodecBufferBytes = 1 << 20` → `NotSupported` (no allocation).
- T2 [site 5, LZMA2 pipeline] dict 2 MiB: `Default` → `Ok`; option 1 MiB → `NotSupported`.
- T3 [site 6, LZMA1 pipeline] dict 2 MiB: same shape.
- T4 [sites 8/9, BCJ2 producers] LZMA2/LZMA1 producer dict 2 MiB: `Default` → `Ok`; option 1 MiB → `NotSupported` — this is the test that catches B2 if the public overload is forgotten.
- T5 [site 1, fast stream] and T6 [site 2, stream-from-archive] 1 MiB-dict archive: `Default` → `Ok`; option 512 KiB → `NotSupported` (catches "plumbed only through `DecodeFolderToArray`").
- T7 [site 3, in-memory unpack] 4 MiB-declared folder with a real payload: `Default` → `Ok`; option 1 MiB → `NotSupported`.
- T8 [site 7, BCJ2 unpack sum] declared sum 4 MiB: `Default` → `Ok`; option 1 MiB → `NotSupported`.
- T9 [site 12, LZMA-Alone] control file (dict 1 MiB): `new LzmaAloneIncrementalDecoder()` → `Finished`; `new LzmaAloneIncrementalDecoder(512 << 10)` → `NotSupported`.
- T10 [sites 10/11, ZIP] small archive: `Default` → `Ok`; `MaxUnpackBytes = 1024` → `NotSupported` (total site).
- T11 [hostile declaration] with a large `MaxUnpackBytes`, a central-directory entry declaring > `int.MaxValue` still returns `NotSupported` from `ZipReader.cs:129` — proves the option does not bypass the representability guard.

**Discriminating "raise restores the decision" (still cheap).** Reuse the existing garbage-payload RED
fixtures, where the LZMA2 dictionary allocation is lazy (SDL:308-309) and the payload is rejected at the
LZMA2 header, so the gate is crossed **without** allocating: props byte 37 + garbage + `MaxCodecBufferBytes
= 2 GiB` → `InvalidData` (was `NotSupported`); the same for the PPMd/LZMA1/BCJ2 twins and for
`MaxInMemoryFolderUnpackBytes` at `:434`/`:1462`.

**True positives, `[Trait("Category","HeavyAlloc")]`** (the convention already exists —
`SevenZipFolderDecoder.Tests.cs:1342/1357/2153`, excluded from CI by the owner's 2026-11-29 decision,
`ci.yml:107-111`, `publish-core.yml:31-34`):
- T12 7z LZMA1 coder, dict = 1 GiB + 1 MiB, real payload, `MaxCodecBufferBytes = 2 GiB` → `Ok`; `Default`
  → `NotSupported`. (~1.07 GB — the cheapest true positive; avoids the 1.5 GiB LZMA2 step.)
- T13 optional: LZMA2 props 37 real archive → `Ok` (~1.5 GB) — the exact §1 case, only if 2–3 GB peak
  outside CI is acceptable.
- T14 LZMA-Alone dict = 1 GiB + 1 MiB → `Finished` with the option, `NotSupported` without.
- T15 ZIP single entry declared 1 GiB + 1 MiB (Deflate of zeros, built by the writer) → `Ok` with
  `MaxUnpackBytes`, `NotSupported` without (~1.1 GB).
- T16 optional: the real `-md=1536m` over 1.6 GiB case — measured to need ~8 GB peak; keep it as a
  manual/release-gate measurement, not a unit test.

**Contract / negative tests** (cheap, guard the invariants):
- T17 default unchanged: `SevenZipDecodeOptions.Default.MaxCodecBufferBytes is null`,
  `…MaxInMemoryFolderUnpackBytes is null`, `ZipReadOptions.Default.MaxUnpackBytes is null`; plus the full
  suite with **zero** edits to existing tests.
- T18 validation: `0`, `-1`, `int.MaxValue + 1` → `ArgumentOutOfRangeException` for `MaxCodecBufferBytes`
  and the Alone ctor; `null` accepted; `int.MaxValue` accepted; `MaxUnpackBytes = 0` rejected.
- T19 independence: with **only** `MaxCodecBufferBytes` set, a folder whose declared unpack exceeds the
  policy still returns `NotSupported` (and vice versa) — pins the documented two-knob reality for 7z.
- T20 boundary honesty: props 38 (2 GiB) stays `NotSupported` even with `MaxCodecBufferBytes =
  int.MaxValue` — pins R7 so the release notes cannot claim "37–39".
- T21 compat source-level: `new LzmaAloneIncrementalDecoder()` and `new LzmaAloneIncrementalDecoder(2L << 30)`
  both compile and behave as documented (guards R6; binary compatibility cannot be proven by a unit test —
  record it as a manual IL/reflection check in the step report).

**Mutation discipline** (the C9 lesson — a vacuous regression nearly shipped a defect): each new positive
test must be shown RED by reverting the single `?? options.X` substitution it targets, and each negative
test must assert the *specific* result code, never "not Ok".

---

## WHAT I DID NOT VERIFY

1. **The options were never implemented** — no `MaxCodecBufferBytes` / `MaxInMemoryFolderUnpackBytes` /
   `ZipReadOptions` / ctor overload exists. "Restores the case" was proven by raising the two
   `SevenZipMemoryPolicy` constants and (for the real archive) by replacing the two RES-002 call sites with
   an absolute 2 GiB constant **in the scratch copy**. That proves *the gate is the only obstacle*, **not**
   that a future implementation reaches every site — per-site coverage is exactly what the test matrix
   above must establish.
2. **The BCJ2 producer path** was exercised end-to-end through `DecodeFolderToArray`/`:450`, but I did not
   build a fixture that calls the public `TryDecodeBcj2InputStreamsToArrays` directly with an override (the
   method cannot take one yet); the three-site claim is source reading plus the archive-level measurement.
3. **PPMd `memSize` > 1 GiB with a real payload** was not decoded; whether PPMd works at, say, 1.1 GiB in
   this implementation is unverified.
4. **`EncodedHeader` (mhe) archives** were not tested at all. [READ] options do reach that path in memory
   (`SevenZipArchiveReader.cs:147`) and the streaming reader refuses `EncodedHeader` outright, but I did not
   measure an archive whose *header* is LZMA2-compressed with a big dictionary.
5. **Multi-volume (`SevenZipVolumes`) and `SevenZipArchiveInspector`**: [READ] neither reaches a policy
   site, so they were not exercised.
6. **Binary compatibility is argued, not measured**: I did not build a shim against the published
   `Ti-Soft.LzmaSharp 1.3.0` assembly and re-run it against a new build (no package restore in the
   sandbox). The `LzmaAloneIncrementalDecoder` implicit-ctor hazard (R6) is a source/IL-rule argument, not
   an observed `MissingMethodException`.
7. **CI behaviour** of the ~1.07 GB HeavyAlloc tests is unverified (GitHub-hosted runners, 16 GB, parallel
   collections); I only confirmed the `Category!=HeavyAlloc` filter exists. **`[ASSUMPTION]`** one HeavyAlloc
   test per format is safe there; if not, T12/T14/T15 move to the manual release gate.
8. **Peak figures** (3.1 GB, 7.99 GB) are `GC.GetGCMemoryInfo().HeapSizeBytes` plus observed behaviour, not
   a profiler measurement of resident memory.
9. The **writer** side was not reviewed beyond confirming that `BuildLzma2ArchiveToStream` has a
   `dictionarySize` parameter; if T12 builds its fixture through the writer, the writer's own 2 GiB cap
   (`СловарьБольше2ГиБ_NotSupported`) must be checked first.
10. **Versioning** (`1.4.0` vs `1.3.1`) was not verified: the proposal justifies the minor bump with "minor
    when default behaviour changes", but C10 itself changes no default behaviour — that justification
    belongs to the C1–C9 security phase. Cosmetic wording, not a design defect.

---

## Appendix A — exact commands and verbatim key output of everything marked [RAN]

```
# baseline (pristine copy: git archive --format=tar HEAD | tar -x -C %TEMP%\c10design\repo2)
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release  -> Предупреждений: 63, Ошибок: 0
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
   -> Пройден!: не пройдено 0, пройдено 1919, пропущено 5, всего 1924, длительность 7 s
dotnet test ... --filter "FullyQualifiedName~ZipReader|FullyQualifiedName~SevenZipFolderDecoder"
   -> пройдено 255, всего 255

# fixtures (7-Zip 26.03), then the props byte patched with recomputed header CRCs
7z a -t7z -m0=LZMA2 -md=1536m -mx1 arch/dict1536.7z data/small.bin   (props 0x10 -> 0x25 at 0x112)
7z a -t7z -m0=BCJ  -m1=LZMA2:d1m -mx1 arch/chain.7z data/small.bin   (props 0x10 -> 0x25 at 0x112)
7z a -t7z -m0=BCJ2 -m1=LZMA2:d1m -m2=LZMA2:d1m -m3=LZMA2:d1m -mb0:1 -mb0s1:2 -mb0s2:3 -mx1 arch/bcj2.7z
                                                                   (props 0x10 -> 0x25 at 0x11c/0x120/0x124)
7z t arch/dict1536.7z | arch/chain.7z | arch/bcj2.7z -> "Everything is Ok"   (legitimate archives)
7z a -t7z -m0=LZMA2 -md=1536m -mx1 arch/big-real-1536.7z data/big16g.bin (real; props 0x25; 250 393 B)
7z a -tzip -mx1 arch/one-1g2.zip data/big1g2.bin                    (1 512 116 B; declared 1 288 490 188)
7z a -tzip -mx1 arch/two-600m.zip data/e600a.bin data/e600b.bin     (1 476 834 B; 2 x 629 145 600)

# probe, BEFORE any change (scratch copy of HEAD)
7z dict1536 / chain / bcj2  x 5 routes -> 15/15 NotSupported
LZMA-Alone control -> Finished (in=231, out=1048576); dict1536 -> NotSupported (in=13, out=0)
one-1g2 / two-600m -> ZipReader.Read NotSupported (0 ms); ZipStreamExtractor Ok, 1 288 490 188 / 1 258 291 200 B
big-real-1536.7z -> 3 in-memory routes + both streaming routes = NotSupported

# probe, AFTER raising only the two constants (MaxCodecBufferBytes = CapBytes = 2 GiB)
dict1536 / chain / bcj2 x 5 routes -> 15/15 Ok (heap 1544-3080 MB)
LZMA-Alone dict1536 -> Finished ; ZIP one-1g2 / two-600m -> Ok (5.1-5.5 s)
big-real-1536.7z, Cap-only       -> in-memory still NotSupported, streaming Ok   << amplification finding
big-real-1536.7z, absolute 2 GiB -> all 5 routes Ok (heap 7987 MB)

# ZIP knob matrix (constants restored to 1 GiB; per-site env overrides in the scratch copy only)
entry = 2 GiB only -> one-1g2 NotSupported, two-600m NotSupported
total = 2 GiB only -> one-1g2 NotSupported, two-600m Ok
entry + total      -> one-1g2 Ok (5250 ms), two-600m Ok (5515 ms)
```

## Appendix B — optional worker prompt (only if the team lead starts C10a1 immediately)

```
Micro-step C10a1 (API surface only, no policy effect).
Repo: W:\Projects\Windows\LzmaSharp, branch fix/sec004-codec-limits, HEAD f5cdff9.
Allowlist: src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs,
           tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptionsLimits.Tests.cs (new).
Add TWO init-only nullable properties to SevenZipDecodeOptions, each with a backing field and a validating
init accessor that throws ArgumentOutOfRangeException when (value is <= 0 or > int.MaxValue) for
MaxCodecBufferBytes and (value is <= 0) for MaxInMemoryFolderUnpackBytes; null must be accepted and must
mean "current policy". Default and WithPassword behaviour must stay identical. XML docs in Russian stating:
absolute replacement of the computed policy; no amplification branch when set; the 2 GiB-1 ceiling on a
codec buffer because arrays are int-indexed; and, for the unpack property, that the in-memory route still
accumulates across folders.
Do NOT wire the properties into any policy check in this step (that is C10a2). Acceptance: Default is
null/null, valid values round-trip, invalid values throw, WithPassword unchanged.
Verification: git status --short; git diff --check; dotnet build tests/Lzma.Core.Tests -c Release
(expect 0 errors / 63 warnings); dotnet test tests/Lzma.Core.Tests -c Release --no-build
--filter "FullyQualifiedName~SevenZipDecodeOptionsLimits"; then the full suite (expect 1919/0/5).
Report per AGENTS.md §11. No commit.
```
