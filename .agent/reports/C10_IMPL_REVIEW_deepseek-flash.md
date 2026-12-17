# C10 — cross-family IMPLEMENTATION review (`deepseek/deepseek-flash`, agent `oracle`)

Subject: card C10 (public opt-in memory limits), commits `eaeb706 f5a0cbe 3c82691 bd9123b 35ca730 6b91178` on
`fix/sec004-codec-limits`, base `f5cdff9`, HEAD `6b91178`. Baseline for the judgement: my DESIGN review
`.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md` (SOUND_WITH_CHANGES, R1–R10, B1–B3).

**Method.** The repository was **read-only**: `git status --porcelain` → 0 lines before and after my work,
`git diff --check` → clean, worktree = HEAD = `6b91178`. Everything else ran on throwaway copies outside the
repository: `C:\temp\c10impl\{head, base, mut, probe_base, probe_head, restore, apidump, mddump, inspect}`
(`git archive` of `6b91178` and of `f5cdff9`). Markers: **[RAN]** = executed, numbers verbatim;
**[READ]** = source/static reading; **[ASSUMPTION]** = unverified.
Environment: Windows 11, .NET SDK 10.0.112 (`global.json` pins 10.0.101), 63.8 GB RAM, all builds `-c Release`.

---

## VERDICT: **APPROVE_WITH_COMMENTS**

No blocking defect was found. The three properties that mattered most all hold, and I established them by
measurement rather than by reading:

1. **Binary compatibility is exact.** The public-surface dump of the two assemblies is purely additive (9 new
   lines, 0 removed, 0 changed), and the `LzmaAloneIncrementalDecoder` parameterless ctor has a **byte-identical
   metadata signature** to the pre-C10 one (`20-00-01`, i.e. `instance void .ctor()`).
2. **The default path is unchanged.** 665 measurement lines over 108 archives × up to 7 routes, produced by the
   same probe source compiled against `f5cdff9` and against `6b91178`, are **identical** (`diff` empty), and the
   whole pre-existing suite passes **without a single edit** to any existing test.
3. **All 12 policy sites are wired**, none left on the raw constant, no check moved relative to the allocation
   it guards, the codecs themselves untouched. I verified this per site by mutation, not by grepping: 11 of 13
   mutations are caught by a discriminating test.

Two MAJOR items remain, both affordable in follow-up micro-steps and **neither of them a production-code
defect**: one of the seven codec-buffer sites (`:1770`, the BCJ2 **LZMA1** producer) has **no** discriminating
test — a mutation there leaves all 43 new tests green (measured), and the same is true by construction for the
ZIP per-entry site (`ZipReader.cs:138`); and the documentation-honesty item R7 was fixed in `SDL.md` but **not**
in the `CURRENT_WORK_STATE.md` file the same commit edited, where the "bytes 37–39" overstatement survives
verbatim (`CURRENT_WORK_STATE.md:151`).

Negative results are worth stating explicitly: I found **no** default-path weakening, no way for an archive to
raise its own limit, no bypass of the representability guards, and no vacuous test other than the two named
above. The restore the card exists for is real and I measured it end-to-end on all three broken classes.

---

## BLOCKING

**0 (zero).** Nothing in the five code commits must change before merge.

---

## MAJOR (2)

### M1 — `SevenZipFolderDecoder.cs:1770`: the BCJ2 **LZMA1** producer gate is not observed by any test (mutation-silent)

`file:line`: `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:1770`
(`if (dictU32 > SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options))`), test claimed to cover it:
`tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs:397`
(`C10_Bcj2ProducerSite_HonoursLoweredCodecLimit_ThroughDecodeFolderToArray`).

Reproduction **[RAN]**, in a pristine copy of HEAD:

```bash
sed -i '1770s/ResolveMaxCodecBufferBytes(options)/MaxCodecBufferBytes/' \
    src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release   # Ошибок: 0
dotnet test  tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
             --filter "FullyQualifiedName~C10"
# → Пройден!: не пройдено 0, пройдено 43, всего 43        << mutation NOT detected
```

Cause, measured: the C10a3 test builds its BCJ2 fixture with `SevenZipArchiveWriter.BuildBcj2Archive`
(`Tests.cs:269`), and that writer emits **only LZMA2 producers** — I dumped the coder list
**[RAN]**: `method=21 props=0C`, `method=21 props=00`, `method=21 props=00`, `method=03-03-01-1B`. The
fixture therefore exercises `:1711` (LZMA2 producer) and never `:1770`. The repository, meanwhile, already
ships **real 7-Zip fixtures with LZMA1 producers** in a BCJ2 folder — `bcj2_solid_a_empty_b_lzma_d1m_mhc.7z`,
`bcj2_x86_lzma_d1m_mhc.7z` (`method=03-01-01` ×3 each) **[RAN]**. So the shape is legitimate and common, and
the spec `C10A3_SPEC_PACK.md:123` itself named this test as "sites 6/7".

Why it matters: `:1770` is what keeps `-m0=BCJ2 -m1=LZMA,d1536m` configurable. If a later refactor dropped
the resolver there, a BCJ2/LZMA1 archive would return the same refusal *after* the consumer sets the option —
silent partial restore, exactly the defect class B2 exists to prevent — and nothing would go red. Severity is
MAJOR rather than BLOCKING because the wiring **is** present and correct today.

Minimal fix (verified working, both directions) **[RAN]**: add one test that reuses an existing real fixture
instead of the writer's LZMA2-only shape:

```csharp
[Fact]
public void C10_Bcj2Lzma1ProducerSite_HonoursLoweredCodecLimit()
{
  byte[] archive = ReadTestDataBytes("../TestData/Real/bcj2_solid_a_empty_b_lzma_d1m_mhc.7z");
  var reader = new SevenZipArchiveReader();
  Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
  SevenZipStreamsInfo streamsInfo = reader.Header!.Value.StreamsInfo;
  byte[] packed = reader.PackedStreams.ToArray();

  Assert.Equal(SevenZipFolderDecodeResult.Ok, SevenZipFolderDecoder.DecodeFolderToArray(
      streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out _));

  Assert.Equal(SevenZipFolderDecodeResult.NotSupported, SevenZipFolderDecoder.DecodeFolderToArray(
      streamsInfo, packed, 0, new SevenZipDecodeOptions { MaxCodecBufferBytes = 8 * 1024 }, out _));
}
```

Measured: on pristine HEAD this test **passes**; with `:1770` mutated to the raw constant it **fails**
(`Expected: NotSupported / Actual: Ok`) and it is the *only* failing test of the 44. `ReadTestDataBytes` is the
`[CallerFilePath]` helper already used by `SevenZipExtractTransactional.Tests.cs:173`.

### M2 — R7 fixed in `SDL.md` only: the "bytes 37–39" overstatement and the "options are planned" claim survive in the files that ship

`file:line`:
* `docs/plans/CURRENT_WORK_STATE.md:151` — "легитимный архив со словарём больше 1 ГиБ (**байт свойств LZMA2
  37–39**) теперь отклоняется `NotSupported`; **подъём предела станет возможен** публичными опциями (шаг C10)."
* `README.md:33-34` — "**в работе** (фаза C): … единый бюджет операции и абсолютный потолок вместе с
  публичными опциями для изменения пределов (C10)."
* `README.md:95` — "единый бюджет операции и абсолютный потолок — в работе (C10, см. «Статус»)."
* `src/Lzma.Core/Lzma.Core.csproj` (`<Description>`) — "**публичные опции для изменения пределов планируются**".

Reproduction: `grep -n "37–39" docs/ README.md` → only `CURRENT_WORK_STATE.md:151`;
`grep -o "публичные опции[^;]*" src/Lzma.Core/Lzma.Core.csproj` → `планируются`.

Why MAJOR: `6b91178`'s own message states "**ИСПРАВЛЕНО завышение (R7)**: формулировка «байт свойств LZMA2 37–39»
заменена на точную" — true for `SDL.md:298-310` only. The identical wrong claim, and the future tense
("станет возможен"), remain in the very file the commit edited, in the planning document the 1.4.0 release
notes are assembled from; and the `<Description>` is the published package text (it is also the string the
project already treats as a contract — `CURRENT_WORK_STATE.md:154` records updating it in an earlier step).
After C10 ships, "options are planned" is false in the same release that delivers them, i.e. the §9
documentation-honesty rule fails in the shop window. I did **not** find any *overclaim* in the new text: the
added SDL block, the XML docs and the test comments stay inside the allowed vocabulary (checked by grep for
all forbidden phrases over every added line of the five commits — zero hits).

Minimal fix: three one-line edits — `CURRENT_WORK_STATE.md:151` → "байт свойств 37 (`-md=1536m`) … поднимается
явной опцией, но только в (1 ГиБ, 2 ГиБ)"; `README.md:33-34`/`:95` → move C10 to the "готовится к 1.4.0" list and
rename the remaining item to C14; `csproj` `<Description>` → "публичные опции действуют с шага C10" + the
(1 ГиБ, 2 ГиБ) qualifier.

---

## MINOR (7)

### m1 — `ZipReader.cs:138`: the per-entry site's option wiring is unobservable *by construction*, but the test says otherwise

`file:line`: test `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs:360` (`C10_Zip_EntrySite_HonoursLoweredLimit`),
comment `:371` "With one knob both sites share the value; the per-entry site (SEC-014) also consults it";
source `src/Lzma.Core/Zip/ZipReader.cs:138`.

Reproduction **[RAN]**: strip the option from `:138` only → `dotnet test --filter "FullyQualifiedName~C10"` →
**43/43 green**. The same input also passed the identical mutation the team lead ran on `:76` (which does get
caught, 2 tests red).

Analysis (this is why I do not treat it as MAJOR): with one knob both sites compare against the *same* number
`options.MaxUnpackBytes`, and `declaredTotal ≥ uncompSize_i` for every entry the main loop reaches
(`SumDeclaredSizes` stops exactly where the main loop stops — same three conditions,
`ZipReader.cs:180-194` vs `:86-90,100`), so when the option binds, the total pre-pass always fires first. No
behavioural test can therefore observe `:138`'s wiring; the gap is structurally unclosable. Note also that the
spec's justification for keeping the check ("the pre-pass gives only a lower bound",
`C10B_SPEC_PACK.md:125-127`) does not apply in practice: the pre-pass's early stop coincides with the main
loop's abort, so the "window" is empty. The check is still worth keeping (it costs nothing and carries the
**default** path's SEC-014 semantics, where it genuinely is not dominated).

Minimal fix: rename to e.g. `C10_Zip_EntrySite_SharesTheSingleKnob` and replace `:371` with the honest
statement ("with one knob the total pre-pass always binds first; this test pins the shared value, not the
per-entry site"), plus one sentence in `SDL.md` recording that dominance.

### m2 — `C10_Alone_RaisedLimitCrossesTheGate` pins an `OutOfMemoryException` escaping a public API, and there is no test for the LZMA-Alone restore direction

`file:line`: `tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs:234`
(`Assert.Throws<OutOfMemoryException>` at `:267`).

The rewrite of the spec's `C10_Alone_RaisedLimitRestoresRefusal` is **honest and correct** — the card's premise
("the dictionary is allocated lazily, so the gate is crossed without allocating") is false for LZMA-Alone, and
the executor documented the reconciliation in the test comment instead of faking it. Two residual points:
(a) the test's pass criterion is a runtime-implementation detail (`new byte[int.MaxValue]` exceeds the CLR
array limit) and it now *documents* an OOM from a 13-byte untrusted header as expected behaviour of the public
API at the maximum settable option value — a future change that clamps the allocation (the very thing
SEC-016 was about) would break this test while doing the right thing; (b) no permanent test proves the
positive direction. I measured it **[RAN]** — `new LzmaAloneIncrementalDecoder(int.MaxValue)` decodes a real
1.5 GiB-dictionary control file to `Finished` (1 048 576 B, heap ≈1 573 MiB) — so the capability is real; it is
only unwitnessed by the suite.
Minimal fix: nothing mandatory. If a permanent witness is wanted, one `[Trait("Category","HeavyAlloc")]` test
with a ~1.1 GiB dictionary (the cheapest true positive) closes (b); for (a), assert
`Assert.NotNull(record.Exception)` is **not** what I recommend — rather note in the comment that the assertion
is a representability pin, not a contract.

### m3 — "raise to 2 GiB" cannot be expressed: the codec-buffer knobs cap at `int.MaxValue`, which is < 2 GiB

`file:line`: `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs:57` (`value is <= 0 or > int.MaxValue`),
`src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs:82` (same), narrative `docs/SDL.md:308, :348`.

Reproduction **[RAN]**: `new SevenZipDecodeOptions { MaxCodecBufferBytes = 2L << 30 }` →
`ArgumentOutOfRangeException: … не больше int.MaxValue. Actual value was 2147483648.` The only working value for
"restore a 1.5 GiB dictionary" is `int.MaxValue` (2 147 483 647, i.e. one byte *below* 2 GiB), while
`ZipReadOptions.MaxUnpackBytes` has no upper bound and happily accepts `2L << 30` (asymmetry confirmed **[RAN]**).
The XML doc states the bound, so this is not a lie — but SDL/README give the reader "raise the limit to
2 GiB" with no runnable value, and the first thing a consumer writes throws.
Minimal fix: one clause in each of the two XML `<remarks>` and in `SDL.md:348` — "наибольшее допустимое
значение — `int.MaxValue` (2 147 483 647), т.е. чуть меньше 2 ГиБ".

### m4 — "there is no unlimited sentinel" is inaccurate: `long.MaxValue` *is* one for the two unpack knobs

`file:line`: `docs/SDL.md:341-343` ("Сентинела «без предела» нет: потребитель задаёт явное большое число");
`src/Lzma.Core/Zip/ZipReadOptions.cs:33` and `SevenZipDecodeOptions.cs:85` validate only `> 0`.

Reproduction: `MaxUnpackBytes = long.MaxValue` is accepted, and both declared sums saturate at `long.MaxValue`
(`ZipReader.cs:197-200`, `SevenZipFolderDecoder.cs:421-428`), so `declared > long.MaxValue` is never true — the
gate is disabled for that caller. `MaxInMemoryFolderUnpackBytes = long.MaxValue` behaves the same. This is the
consumer's explicit choice and the XML remarks do say the raise removes the protection, so the *behaviour* is
fine; only the SDL sentence is wrong.
Minimal fix: replace the sentence with "значение `long.MaxValue` фактически отключает суммарный предел
(суммы насыщаются на `long.MaxValue`) — это осознанный выбор вызывающего, а не сентинел API".

### m5 — five NEW tests were named in Russian, against the mandatory language rule of the step

`file:line`: `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs:11, :30, :50, :73,
:89` (`DecodeFolderToArray_СтараяПерегрузка_…`, `…_НоваяПерегрузкаСDefaultOptions_…`, `…_СПаролем_…`,
`…_СNullOptions_…`, `…_AesБезПароля_…`). `C10A2_SPEC_PACK.md:9-10`: "names and comments of **NEW tests** in
**English**". The whole file is new (`git diff --numstat` → `423 0`), so these are new tests, not preserved
ones; the 33 C10-named tests in the same file are correctly English.
Minimal fix: rename the five (mechanical, no behaviour change) or record an explicit owner-approved exception.

### m6 — one route still refuses with no opt-in available: `SevenZipArchiveInspector`

`file:line`: `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveInspector.cs:22-27` builds its options internally
(`Default` or `WithPassword`), and `:24`/`:34` decode an `EncodedHeader` through
`SevenZipFolderDecoder.DecodeFolderToArray`. An archive whose *header* is compressed with a > 1 GiB dictionary
therefore cannot be inspected, and the diagnostic message ("заголовок не разобран (NotSupported) — возможно,
многотомный/обрезанный архив") points the user in the wrong direction. This is out of the card's 12 sites and
I did not measure it (only read); flagged because the packet asks for routes with no option.
Minimal fix (future): an additive `TryDescribeMethods(…, SevenZipDecodeOptions, …)` overload — explicitly
**outside** C10's scope, do not add it in this phase.

### m7 — the 2-argument `ZipReader.Read` lost its XML `<summary>` to the new 3-argument overload

`file:line`: `src/Lzma.Core/Zip/ZipReader.cs:38-40` (2-arg, now comment-only) vs `:42-45` (3-arg, carries the
moved `/// Читает ZIP-архив…`). `GenerateDocumentationFile=true`, so the docs are published in the `.xml`;
legacy consumers, who keep calling the 2-arg overload, now see an undocumented member in IntelliSense.
Minimal fix: duplicate a one-line `<summary>` on the 2-arg overload (`<inheritdoc cref="Read(ReadOnlySpan{byte},
ZipReadOptions, out ZipEntry[])"/>` is the cheapest).

### Accepted, no action — `ZipExtractor.cs` outside the C10b allowlist

`C10B_SPEC_PACK.md:24-25` says "do not touch `ZipExtractor.cs`"; `bd9123b` changed its line 21 anyway
(cref `ZipReader.Read` → `ZipReader.Read(ReadOnlySpan{byte}, out ZipEntry[])`). The alternative was CS0419 →
warnings 68 vs the 67 baseline, i.e. a new-warning defect signal. The change is comment-only, one line, and
disclosed in the packet and the commit body; the compile output confirms it is a comment (0 errors, warning
list identical to base). I accept it.

---

## ANSWERS TO QUESTIONS 1–12

### 1. Binary compatibility (R6) — **PASS** [RAN]

I dumped every exported type, ctor, method, property, field and enum member of
`base/…/Lzma.Core.dll` and `head/…/Lzma.Core.dll` by reflection (1205 vs 1214 lines, sorted ordinal) and diffed:

```text
+ CTOR LzmaAloneIncrementalDecoder..ctor(Nullable<Int64>)
+ CTOR ZipReadOptions..ctor()
+ METH SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(…,SevenZipDecodeOptions,ref Byte[][])
+ METH ZipReader.Read(ReadOnlySpan<Byte>,ZipReadOptions,ref ZipEntry[])
+ PROP SevenZipDecodeOptions.MaxCodecBufferBytes : Nullable<Int64>
+ PROP SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes : Nullable<Int64>
+ PROP ZipReadOptions.Default, + PROP ZipReadOptions.MaxUnpackBytes
+ TYPE ZipReadOptions
```

**Nine additions, zero removals, zero changes** — no existing public signature, enum member or property moved.

The ctor hazard is closed, verified at the IL level with `System.Reflection.Metadata` **[RAN]**:

```text
BASE  LzmaAloneIncrementalDecoder::.ctor  sig=()->Void  blob=20-00-01
HEAD  LzmaAloneIncrementalDecoder::.ctor  sig=()->Void  blob=20-00-01      << byte-identical
HEAD  LzmaAloneIncrementalDecoder::.ctor  sig=(Nullable`1<Int64>)->Void  blob=20-01-01-15-11-80-D5-01-0A
```

Source: explicit ctor at `LzmaAloneIncrementalDecoder.cs:61-63` with no optional parameter.
`ZipReadOptions` is `public sealed class` (`ZipReadOptions.cs:6`), its setter carries `modreq(IsExternalInit)`
**[RAN]** → genuinely `init`-only.

Old overloads exist and delegate:
`ZipReader.Read(ReadOnlySpan<byte>, out ZipEntry[])` → `ZipReader.cs:39-40` delegates with `ZipReadOptions.Default`;
`TryDecodeBcj2InputStreamsToArrays(4-arg)` → `SevenZipFolderDecoder.cs:1429-1435` delegates with
`SevenZipDecodeOptions.Default`; their behaviour is pinned by `C10_Zip_LegacyOverload_MatchesDefault` and
`C10_Bcj2LegacyOverload_MatchesDefault`. `DecodeFolderToArray(4-arg)` still delegates
(`SevenZipFolderDecoder.cs:47-62`, unchanged). No API-shape regression vs my R4/R5/R6 baseline.

### 2. Default path unchanged — **PASS (measured; see the DEFAULT-PATH MEASUREMENT section)** [RAN]

`Default` behaves identically to pre-C10 on 108 archives across 7 routes (665 data points, byte-equal hashes),
and all 1919 pre-existing tests pass unmodified (`git diff --numstat` on the four test files: `187 0`, `103 0`,
`423 0`, `125 0` — **zero deleted lines**, so no existing test was edited, which is the cheapest proof of
"default unchanged" my R5/Risk 5 required).

### 3. All 12 policy sites wired — **PASS** [READ + RAN]

| # | site | evidence | mutation caught by |
|---|---|---|---|
| 1 | `SevenZipFolderDecoder.cs:94` | `ResolveMaxCodecBufferBytes(options)` | `C10_FastStreamSite_…` |
| 2 | `:215` | same | `C10_StreamFromArchiveSite_…` |
| 3 | `:434` | `ResolveMaxUnpackBytes(packedStreams.Length, options)` | `C10_InMemoryUnpackSite_…` ×2 |
| 4 | `:798` via `:624` | resolved `long` parameter | `C10_Lzma2PipelineSite_…`, `C10_RaisedCodecLimitRestoresRefusal` |
| 5 | `:1128` via `:632` | resolved `long` parameter | `C10_Lzma1PipelineSite_…` |
| 6 | `:1035`… PPMd `:795` via `:643` | resolved `long` parameter | `C10_PpmdSite_…` |
| 7 | `:1480` | `ResolveMaxUnpackBytes(…)` | `C10_Bcj2UnpackSite_…` |
| 8 | `:1711` | `ResolveMaxCodecBufferBytes(options)` | `C10_Bcj2ProducerSite_…` |
| 9 | `:1770` | same | **nothing — M1** |
| 10 | `ZipReader.cs:76` | `options.MaxUnpackBytes ?? …` | `C10_Zip_TotalSite_…`, `C10_Zip_RaisedLimitMovesPastPolicyGate` |
| 11 | `ZipReader.cs:138` | same | **nothing — m1 (unclosable)** |
| 12 | `LzmaAloneIncrementalDecoder.cs:183-184` | `_maxDictionaryBytes ?? MaxCodecBufferBytes` | 3 Alone tests |

None on the raw constant: `grep -rn "MaxCodecBufferBytes\|GetMaxUnpackBytes"` over `src/` leaves only the
constant definition (`SevenZipMemoryPolicy.cs:30`), the two resolvers (`:67-75`), the six
`ResolveMax…` call sites, the two ZIP `??` expressions and the Alone default branch.

No check moved: the complete set of **removed** lines in `git diff f5cdff9..6b91178 -- src/` is 22 lines, and
every one of them is (a) the old boolean comparison, (b) the old helper call whose parameter list gained a
`long`, (c) one of the four re-indented BCJ2 signature lines, (d) one of the two disambiguated crefs, or (e) the
old 2-arg `Read` signature. Nothing was reordered; each guard still sits immediately before the allocation it
protects (`ZipReader.cs:135` `<` `:138` `<` `:145 new byte[uncompSize]`; `:1030 > int.MaxValue` `<` `:1035
policy` `<` `:1046` codec entry; `LzmaAloneHeader.cs:94` `<` `:183` `<` `:196 new LzmaDecoder`).

Codecs untouched: the diff contains no change to `LzmaDecoder`, `Lzma2Decoder`, `Ppmd7Decoder`,
`LzmaDictionary`, `Ppmd7Model` or any codec test — the only file in a codec directory is the public facade
`Lzma1/Alone/LzmaAloneIncrementalDecoder.cs`, and its `Decode` body gained exactly one expression.

### 4. B2 wiring is genuinely covered — **PASS for the forwarding call, FAIL for site 9** [RAN]

I re-ran the mutation myself. Replacing `options` with `SevenZipDecodeOptions.Default` at the BCJ2 call inside
`DecodeFolderToArray` (`SevenZipFolderDecoder.cs:454`), rebuilding the **test project** (build `Ошибок: 0`,
not stale) and running the C10 filter:

```text
Не пройден Lzma.Core.Tests.SevenZip.SevenZipFolderDecoderOptionsTests
      .C10_Bcj2ProducerSite_HonoursLoweredCodecLimit_ThroughDecodeFolderToArray [10 ms]
  Assert.Equal() Failure: Values differ  Expected: NotSupported  Actual: Ok
Не пройден!: не пройдено 1, пройдено 42, всего 43
```

The B2 gap is closed for the forward, as the team lead reported. File restored byte-for-byte
(sha256 `8202f972…a1f01` before and after).

Other forwarding call sites with the same class of risk — I enumerated all of them:
`DecodeOneCoder` (local function, `:573`; its only call site forwards `options` at `:728`),
`DecodeNonLzma2FolderFromStream` → `DecodeFolderToArray(…, options, …)` (`:308`),
`SevenZipEncodedHeaderDecoder.TryDecode` → `options` (`:87`), `SevenZipArchiveDecoder` →
`DecodeFolderToArray/Stream/StreamToStream` all pass the caller's `options` (`:487`, `:803`, `:1510`). The
only unobservable site left is `:1770` (M1).

### 5. R1 one ZIP knob — **PASS**, with a documented caveat about the per-entry rationale [READ + RAN]

`ZipReadOptions` has exactly one property (`ZipReadOptions.cs:28`) plus `Default` (`:9`); it is applied to both
sites (`:76`, `:138`) with the identical expression. The per-entry check is kept (`:138`) and the
`uncompSize > int.MaxValue` guard still runs **before** it (`:135` → `:138`, confirmed by reading the hunk in
the diff: only the second line changed). The caveat is in m1: the spec's "the pre-pass gives only a lower
bound" justification does not hold in practice, and the option wiring at `:138` cannot be observed.

### 6. Validation (R3) — **PASS** [READ + RAN]

`init` accessors with a null-first pattern: `SevenZipDecodeOptions.cs:57-62` (`value is <= 0 or > int.MaxValue`)
and `:84-89`; `ZipReadOptions.cs:31-38` (`value is <= 0`); ctor validation at
`LzmaAloneIncrementalDecoder.cs:80-87`. `null` does not match a relational pattern on `long?`, so it is accepted
and means "current policy" — pinned by `C10_Options_NullIsAccepted`, `C10_ZipOptions_Validation` and
`AssertConstructs(null)` in `C10_Alone_ValidationAtConstruction`. Invalid values throw inside the
`new X { … }` expression (`C10_Options_InvalidCodecBufferThrowsAtConstruction` ×5, `…FolderUnpack…` ×3,
`C10_ZipOptions_Validation`, `C10_Alone_ValidationAtConstruction` — the team lead's C10a1 mutation removed the
validation and 5 tests went red, consistent with my findings). Both `Default` singletons are built with `null`
and their fields are `readonly` per instance, so a configured instance cannot touch them
(`C10_Options_DefaultSingletonNotMutable`, `C10_ZipOptions_Validation` first assertion). The team lead's
reported warning count is right: my full-solution rebuild produced the **same 68 unique warnings** for base and
head (67 project warnings + 1 `MINVER1001` artifact of the `git archive` copy, which has no `.git`) — **parity,
no new warning**.

### 7. Representability guards intact — **PASS** [READ + RAN]

Dictionary ≥ 2 GiB: `SevenZipFolderDecoder.cs:1030` / `:1706` / `:1765` (`> int.MaxValue` →
`NotSupported`) fire before the policy line, so `props` byte 38/39/40 stay refused with any option —
`C10_RepresentabilityGuardStillRejects`, and independently my probe: `policy:lzma2-props38/39/40` →
`NotSupported` on both builds. ZIP: `:135` (`uncompSize > int.MaxValue`) fires before `:138`;
`C10_Zip_RepresentabilityGuardStillRejects` with `MaxUnpackBytes = long.MaxValue` still returns
`NotSupported`. LZMA-Alone: `LzmaAloneHeader.cs:94` (`dict > int.MaxValue` → `InvalidData`) precedes the gate
at `:183`; `C10_Alone_RepresentabilityGuardStillRejects`. The option bypasses none of them.

### 8. Reset semantics — **PASS** [READ + RAN]

`Reset()` (`LzmaAloneIncrementalDecoder.cs:95-108`) clears `_headerFilled`, `_headerParsed`, `_decoder`,
`_remainingOutput`, `_isTerminal`, `_terminalResult`, `_totalBytesRead`, `_totalBytesWritten` — and does **not**
touch `_maxDictionaryBytes` (`:32`, `readonly`, assigned only at `:86`).
`C10_Alone_ResetPreservesLimit` is not vacuous: after `Reset()` the `_isTerminal` early-return is cleared, so
the second `Decode` genuinely re-parses and re-checks; with the option disconnected from the check the test
goes red (measured, 3 Alone tests red).

### 9. Honest boundaries in the docs (R7/R8/R9) — **PASS for SDL, FAIL for CWS/README/Description** [READ]

`docs/SDL.md:333-352` (new block) correctly states: `Default` = current policy and default behaviour unchanged;
three shapes / four numbers; validation in the init accessor; "восстанавливаются **только в (1 ГиБ, 2 ГиБ)**"
and that byte 38/39 stay refused by the `int` representability guard; "опция не снимает guard'ы и не двигает
проверки"; "подъём — явный выбор вызывающего"; "потоковое извлечение ZIP суммарным пределом не ограничено";
"`NotSupported` перегружен … отдельного кода для предела нет, enum не расширялся"; "абсолютного потолка
операции по-прежнему нет — это карточка C14". The budget/ceiling references at `SDL.md:271, :313, :327, :345`
are all re-pointed to C14, the two forbidden-phrase lists show **zero** hits over every added line of the five
commits, and the "37–39" overstatement is gone **from SDL**. What did not get fixed is M2 (CWS, README,
`<Description>`). `CURRENT_WORK_STATE.md:8-10` metadata (`active_work_commit: 35ca730`, C10 in the closed list
with the (1 ГиБ, 2 ГиБ) qualifier, `next_task` → C10d/review/release notes) is accurate.

### 10. Test quality — **two findings, the rest sound** [RAN]

43 new C10-named tests + 5 new overload-guard tests. The cheap-pattern requirement (lower the limit on an
archive that decodes at `Default`) is met everywhere it is possible, and each negative test asserts the
*specific* result code (`NotSupported`, `InvalidData`), never "not Ok" — the one `Assert.NotEqual(NotSupported,
…)` (`C10_InMemoryUnpackSite_RaisedLimitRestoresRefusal`) is the intended RED discriminator and it *does*
discriminate (mutation at `:434` → red). Vacuity audit = the mutation table above: **11 of 13 mutations
caught**; the two that are not are M1 (`:1770`, fixable — verified) and m1 (`:138`, unclosable). No test passes
with its option disconnected other than those two. No-gigabyte-allocation rule: honoured — the whole suite runs
in **2 s** and the C10 filter in ~650 ms, so no test allocates ~1 GiB; the heaviest new allocation is one
200 MiB buffer in `C10_Zip_RaisedLimitMovesPastPolicyGate` (declared 200 MiB, payload 64 B, decode fails
immediately), below the "gigabyte" threshold and no `HeavyAlloc` trait needed. The raised-limit cheap pattern
(`C10_RaisedCodecLimitRestoresRefusal`, props byte 37 + LZMA2 end-marker) really does cross the gate **without**
allocating the 1.5 GiB dictionary — proven by the timing, not by trust.

### 11. Security regression — **PASS** [RAN + READ]

The default path cannot be weakened: the option can only appear as a *value* substituted into
`x > (option ?? policy)`, there is no saturating/unlimited path in the default, and the 665-point differential
measurement shows identical decisions and identical output bytes. No archive can raise its own limit: values
come only from the caller's property/ctor, never from a header, and there is no "disable" value. A non-null
option does re-scale the guard, and that is plainly documented as the consumer's explicit choice
(`SevenZipDecodeOptions.cs:38-40`, `:74-77`; `ZipReadOptions.cs:20-24`; `LzmaAloneIncrementalDecoder.cs:74-78`).
Measured shape of the re-opened exposure: a 1.5 GiB-dictionary 7z with 4 MiB of output is 1 626 B on disk and
materialises ≈1.5 GiB of heap once the option is set (below); a 1 145 813-byte ZIP declaring 1 178 599 424 B
materialises exactly that. Everything else stays: `int.MaxValue` representability guards, the C7/C8
output-overflow aborts, CRC/HMAC, and the streaming ZIP route's pre-existing absence of a total cap (unchanged).
The one thing a consumer can do that the docs describe imprecisely is disable a total cap outright with
`long.MaxValue` (m4).

### 12. Anything missed — **two route-level observations, no defect** [READ]

* `SevenZipArchiveInspector.TryDescribeMethods` has no `SevenZipDecodeOptions` parameter
  (`SevenZipArchiveInspector.cs:15, :22-27`), so a header compressed with a > 1 GiB dictionary cannot be
  inspected and the failure message misleads (m6). Out of C10's 12 sites; record, don't fix now.
* An option that "silently does nothing": none is mis-wired, but two are structurally inapplicable and the
  docs do say so — `MaxUnpackBytes` on the streaming ZIP route (`ZipReadOptions.cs:22-23`) and
  `MaxInMemoryFolderUnpackBytes` on the single-LZMA2 streaming fast paths, which have no declared-sum gate at
  all because they stream (`SevenZipFolderDecoder.cs:70-110`, `:203-234`). `DecodeAllFilesToArray` has no
  options overload but `DecodeToArray(archive, options, out files)` covers it, so no route is stranded.
  `SevenZipVolumes` reaches no policy site (confirmed by grep), consistent with my design review.
* C14 is correctly carved out (`C14_CARD.md`, out of git) and no C14 deliverable is claimed.

---

## DEFAULT-PATH MEASUREMENT

**Environment.** Two `git archive` copies: `base` = `f5cdff9`, `head` = `6b91178`, both under
`C:\temp\c10impl`. One probe source (`probe/Program.cs`, ~330 lines) compiled twice — against
`base/artifacts/bin/Lzma.Core/release/Lzma.Core.dll` and against `head/…/Lzma.Core.dll` — so **the same
IL-equivalent probe code** exercised both builds. The probe uses only public API that exists in both builds
(no C10 member appears in it), prints one tab-separated line per (fixture, route) and contains **no absolute
paths in its output**, so the two runs are diffable.

**Builds [RAN]**

```bash
dotnet build LzmaSharp.sln -c Release -t:Rebuild            # base and head
# both: Ошибок: 0, 68 unique warnings; sorted warning lists differ only in the MINVER1001 path line
#       (the archive copies have no .git) → 67 project warnings = the stated baseline, parity exact
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release   # Ошибок: 0 / Предупреждений: 1
```

**Suites [RAN]**

```text
base: dotnet test tests/Lzma.Core.Tests -c Release --no-build
      → не пройдено 0, пройдено 1919, пропущено 5, всего 1924, 2 s
head: → не пройдено 0, пройдено 1962, пропущено 5, всего 1967, 2 s        (+43 new, 0 edits to old)
head: dotnet test tests/Lzma.Ui.Tests  → не пройдено 0, пройдено 239, пропущено 0, всего 239
head: --filter "FullyQualifiedName~C10" → 43 passed
```

**Differential probe [RAN]**

```bash
dotnet run -c Release --no-build -- "C:\temp\c10impl\run_base" "…\tests\Lzma.Core.Tests\SevenZip\TestData\Real" > res_base.txt
dotnet run -c Release --no-build -- "C:\temp\c10impl\run_head" "…\tests\Lzma.Core.Tests\SevenZip\TestData\Real" > res_head.txt
diff res_base.txt res_head.txt      →  IDENTICAL (empty)
```

Coverage of the 665 measured points:

```text
108 fixtures × routes: DecodeToArray, DecodeToEntries, DecodeSingleFileToArray,
                       ExtractToDirectory(bytes), ExtractToDirectoryFromStream,
                       SevenZipArchiveReader.Read, SevenZipArchiveInspector, DecodeToArray(password)
   = 86 archive-derived fixtures (85 real 7-Zip fixtures from TestData/Real incl. AES/mhe/BCJ2/solid/
     multi-folder/Deflate64/BZip2/PPMd/Delta/Swap, plus 8 writer-built Copy/LZMA2/PPMd/Auto/BCJ2)
   + 7 policy-refusal fixtures: LZMA2 props 37/38/39/40, Copy with 300 MiB declared, LZMA1 dict
     1 GiB+1 MiB, PPMd memSize 0x7F000000  → all NotSupported on BOTH builds
   + 7 ZIP fixtures (3-entry, 64 KiB, stored, dirs, 8 MiB zeros, declared 2×200 MiB, declared
     0xFFFFFFF0) × {ZipReader.Read, ZipExtractor, ZipStreamReader, ZipStreamExtractor}
   + 4 LZMA-Alone control files (dict 1/4/64 MiB, 1 GiB) + 4 patched headers
     (0x40100000, 0x7FFFFFFF → NotSupported; 0x80000000, 0xFFFFFFFF → InvalidData) + DecodeAfterReset
result distribution: 467 Ok (with SHA-256+length of every produced byte and of every extracted file tree),
                     97 NotSupported, 6 InvalidData, 82/4 bool inspector results, 8 Finished, 4 builds
```

Both runs also produced the same file contents on disk (the tree hash covers every extracted file).

**Restore measurement (does C10 actually do its job?) [RAN]** — separate probe compiled **only** against the
head assembly; three real, legitimate cases, `Default` vs an explicit limit:

```text
CASE 1  7z, writer-built, Lzma2DictionarySize = 1536 MiB, 4 MiB payload, archive = 1 626 B on disk
        DecodeToArray(Default)                  -> NotSupported
        DecodeToArray(MaxCodecBufferBytes=int.MaxValue) -> Ok [f.bin sha256:…D1CE4:4194304] 648 ms
                                                  heap ≈1 536 MiB
        ExtractToDirectoryFromStream(Default)   -> NotSupported
        ExtractToDirectoryFromStream(same opt)  -> Ok, identical file hash
        (MaxCodecBufferBytes = 2L << 30 is itself rejected: ArgumentOutOfRangeException — see m3)

CASE 2  LZMA-Alone, dictionary 1536 MiB, 1 MiB payload
        new LzmaAloneIncrementalDecoder()          -> NotSupported (consumed=13, written=0)
        new LzmaAloneIncrementalDecoder(int.MaxValue) -> Finished (consumed=681 977, written=1 048 576) 601 ms
                                                   heap ≈1 573 MiB

CASE 3  in-memory ZIP, one entry of 1.1 GiB of zeros, 1 145 813 B on disk, declared 1 178 599 424
        ZipReader.Read(Default)                -> NotSupported (0 ms, before any allocation)
        ZipReader.Read(MaxUnpackBytes=2 GiB)   -> Ok [big.bin sha256:…9729:1178599424]
```

So the card's premise holds **on the implementation**, not just in the design simulation: all three
legitimate classes are refused at `Default` and decode when the caller raises the corresponding number, on the
in-memory route, the streaming-extraction route and the LZMA-Alone API. The honest boundaries from my R7 hold
too: a dictionary ≥ 2 GiB stays refused with the option at its maximum, and the option cannot exceed
`int.MaxValue`.

**Mutation matrix [RAN]** (each mutation applied to a pristine copy of HEAD, **test project rebuilt** before
`--no-build`, build error count checked first — the stale-DLL trap the packet warns about bit me once and I
caught it: a broken build once produced a misleading "43/43 green", after which I made the harness abort on
non-zero build errors):

```text
mutation (site)                              build  C10 filter (43)   verdict
:454 forward options -> Default              0 err  1 failed            caught (B2 closed)
:94  fast stream -> raw constant             0 err  1 failed            caught
:215 stream-from-archive -> raw constant     0 err  1 failed            caught
:434 in-memory RES-002 -> policy             0 err  2 failed            caught
:1480 BCJ2 RES-002 -> policy                 0 err  1 failed            caught
:624 LZMA2 pipeline forward -> raw           0 err  2 failed            caught
:632 LZMA1 pipeline forward -> raw           0 err  1 failed            caught
:643 PPMd forward -> raw                     0 err  1 failed            caught
:1711 BCJ2 LZMA2 producer -> raw             0 err  1 failed            caught
:1770 BCJ2 LZMA1 producer -> raw             0 err  0 failed            NOT CAUGHT  (M1)
ZipReader :76 total -> policy                0 err  2 failed            caught
ZipReader :138 entry -> policy               0 err  0 failed            NOT CAUGHT  (m1, unclosable)
Alone :183 -> raw constant                   0 err  3 failed            caught
proposed M1 fix test, pristine                0 err  pass
proposed M1 fix test, with :1770 mutated      0 err  1 failed (only it) valid fix
```

All mutations restored: `diff` = 0 and sha256 of `SevenZipFolderDecoder.cs` = `8202f972…a1f01`,
`ZipReader.cs` = `3d1039ff…eb17`, `LzmaAloneIncrementalDecoder.cs` = `9e52d96d…7b56b` in the scratch copy equal
to the repository's files.

**Public-surface and metadata dumps [RAN]** — described in answer 1 (reflection dump diff + `PEReader`
signature blobs).

**Repository hygiene [RAN]** — `git status --porcelain` = 0 lines, `git diff --check` clean, branch
`fix/sec004-codec-limits`, HEAD `6b91178`, before and after the review. Nothing was committed, pushed, edited
or installed.

---

## WHAT I DID NOT VERIFY

1. **The published `Ti-Soft.LzmaSharp 1.3.0` assembly.** Binary compatibility was proven **base `f5cdff9` →
   HEAD `6b91178`** (the question the card asks) and the ctor signature against the pre-C10 build; I did not
   `nuget`-restore the published 1.3.0 package and re-run a shim against it, so an *earlier* (pre-`f5cdff9`)
   break cannot be excluded by me.
2. **Peak/committed memory.** Heap figures (1 536 / 1 573 / ≈2 200 MiB) are
   `GC.GetGCMemoryInfo().HeapSizeBytes` plus observed behaviour, not a profiler or working-set measurement.
3. **`EncodedHeader` (mhe) archives whose *header* folder uses a > 1 GiB dictionary.** I read the paths
   (`SevenZipArchiveReader` passes `options`; `SevenZipArchiveStreamReader.cs:73` refuses `EncodedHeader`
   outright; `SevenZipArchiveInspector` cannot be configured) but tested no such archive. Assumption: the
   `mhe` real fixtures in the repo (small dictionaries) behave as the probe says.
4. **PPMd with `memSize` > 1 GiB and a real payload.** Only refusal/permission at the gate was measured
   (my probe's `policy:ppmd-mem2G` → `NotSupported`); whether this implementation actually decodes a 1.1 GiB
   PPMd model is unverified, so the PPMd half of the restore window is still argued, not measured.
5. **The BCJ2 producer restore with real LZMA1 producers at 1.5 GiB.** I verified the *refusal* direction on
   real fixtures (`bcj2_solid_a_empty_b_lzma_d1m_mhc.7z`: `Default → Ok`, `MaxCodecBufferBytes = 8 KiB →
   NotSupported`) but did not build an archive whose LZMA1 producer dictionary exceeds 1 GiB, so the M1 fix I
   propose closes the *observability* gap for the lowering direction only.
6. **CI/HeavyAlloc behaviour on other OSes** — all of my runs are Windows x64. `C10_Alone_RaisedLimitCrossesTheGate`
   depends on the CLR byte-array limit (`0x7FFFFFC7`); `[ASSUMPTION]` that ubuntu/macos 64-bit runtimes behave
   the same (they should: it is a CLR constant, not an OS limit).
7. **The UI layer's use of the new options** — `Lzma.Ui/Services/LzmaArchiveService.cs:609` still selects
   `SevenZipDecodeOptions.Default` on one path; I built and ran `Lzma.Ui.Tests` (239/0/0) but did not review UI
   wiring, since C13 is out of scope per packet §5.
8. **Whether any 7-Zip release actually produces the > 1 GiB-dictionary shapes I used.** All three restore
   fixtures are built by this repository's own writer or the BCL, not by `7z.exe`; my design review established
   with 7-Zip 26.03 (`-md=1536m`, `7z t` → "Everything is Ok") that the shape is legitimate, but I did not
   re-run that interop check for this review.
9. **`vendor/lzma-sdk` and third-party behaviour** — out of scope, untouched.
10. **C14, C13, architecture separation, the pre-existing O(N²) `RemoveUnpublishedStaged`** — per packet §5, not
    reviewed; I only confirmed that C10 does not claim any of them.