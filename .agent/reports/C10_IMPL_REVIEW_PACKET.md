# Review packet: C10 implementation — public opt-in memory limits (5 commits)

> Role: **independent cross-family reviewer** (`deepseek/deepseek-flash`, agent `oracle`).
> Standard tools (`read`, `grep`, `find`, `ls`) plus **`bash`**: you MAY build, run tests and make
> scratch copies OUTSIDE the repository. Serena MCP is unavailable in child sessions — do not attempt it.
> The repository itself is **READ-ONLY**: no edits, no commits, no pushes, no configuration changes.
> Report file: `.agent/reports/C10_IMPL_REVIEW_deepseek-flash.md` (the harness writes your final message
> there; make it self-contained). Report language: English or Russian. Chat messages: Russian.
>
> Your own DESIGN review is the baseline: `.agent/reports/C10_DESIGN_REVIEW_deepseek-flash.md`
> (SOUND_WITH_CHANGES, rules R1–R10, blocking flaws B1–B3, test plan). Judge whether the implementation
> satisfies it.

## 1. Scope

```text
Repository: W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec004-codec-limits
Base:       f5cdff9      HEAD: 6b91178
Commits:    eaeb706  C10a1  SevenZipDecodeOptions: two init-only properties + validation in init
            f5a0cbe  C10a2  policy resolvers + both RES-002 sites + public BCJ2 overload
            3c82691  C10a3  seven codec-buffer sites wired; B2 wiring test added
            bd9123b  C10b   ZipReadOptions (ONE knob) + additive Read overload + both ZIP sites
            35ca730  C10c   LzmaAloneIncrementalDecoder: explicit parameterless ctor + overload
            6b91178  C10d   docs (SDL/CWS); budget+ceiling moved to card C14
Contracts:  tasks/C10A1_SPEC_PACK.md, C10A2, C10A3, C10B, C10C
```

## 2. What the owner asked for and what must not have changed

Owner's principle: **do not break what works**. The security phase refused three classes of LEGITIMATE
archives; C10 gives them a supported opt-in path. Approved approach В1 (2026-10-12): additive init-only
properties, **default = current policy**, so default behaviour must be unchanged.

**Verify by measurement that the default path is byte-for-byte unchanged**: the whole existing suite
must pass without edits, and a set of representative archives must decode identically with `Default`
and with the pre-C10 code (use a scratch copy of the base commit).

## 3. Facts measured by the team lead (you may re-run them)

```text
dotnet build -c Release -t:Rebuild   → 0 errors / 67 warnings (= baseline, no new warnings)
Lzma.Core.Tests                      → 1962 passed / 5 skipped / 1967
Lzma.Ui.Tests                        → 239 / 0 / 0
Mutation checks performed by the team lead (each restored byte-for-byte afterwards):
  C10a1: validation of MaxCodecBufferBytes removed → 5 validation tests FAILED
  C10a2: options replaced by Default at the BCJ2 call → whole suite still GREEN (gap found)
  C10a3: same mutation after wiring the producer codec checks → the new B2 test FAILED (gap closed)
  C10b : total site stripped of the option → C10_Zip_TotalSite FAILED
  C10c : option disconnected from the check → C10_Alone_LoweredLimit FAILED
Team-lead doводка (disclosed in commits):
  C10a2: ResolveMaxCodecBufferBytes was missing from the executor's work; added by the team lead.
  C10b : the additive overload made <see cref="ZipReader.Read"/> ambiguous in ZipExtractor.cs:21
         → CS0419, warnings 68 vs baseline 67; cref disambiguated (comment-only, one line outside
         the allowlist, disclosed).
```

## 4. Questions to answer (verdict + `file:line` each)

1. **Binary compatibility (R6).** `LzmaAloneIncrementalDecoder` had an IMPLICIT parameterless ctor.
   Verify an explicit `public LzmaAloneIncrementalDecoder()` exists with metadata signature `void .ctor()`,
   and that no existing public signature/enum/property changed anywhere in the five commits. Check
   `ZipReader.Read` and `TryDecodeBcj2InputStreamsToArrays` old overloads still exist and delegate.
2. **Default path unchanged.** Prove by measurement (scratch copy of the base) that `Default` behaves
   identically to pre-C10 on representative archives across all routes.
3. **All 12 policy sites wired.** 7 codec-buffer + 2 RES-002 + 2 ZIP + 1 LZMA-Alone. Verify none is left
   on the raw constant, and that no check moved relative to the allocation it guards. Verify the codecs
   themselves were NOT modified.
4. **B2 wiring is genuinely covered.** The C10a3 test must fail when the BCJ2 call passes `Default`.
   Re-run that mutation yourself. Also check whether any OTHER call site that forwards options has the
   same unobservable-wiring risk (e.g. the private helpers receiving a resolved long).
5. **R1 one ZIP knob.** Verify `ZipReadOptions` has exactly one property applied to both sites, that the
   per-entry check is kept (SEC-017 pre-pass gives only a lower bound on a malformed record), and that
   the `uncompSize > int.MaxValue` guard still runs BEFORE the policy check.
6. **Validation (R3).** init-accessor / ctor validation with the null-first pattern; invalid values throw
   at construction, not later; `Default` singletons stay policy-bound and are not mutated by constructing
   configured instances.
7. **Representability guards intact.** With a raised option, dictionaries ≥ 2 GiB and ZIP entries
   declaring > `int.MaxValue` are still refused. The option must not bypass them.
8. **Reset semantics.** `LzmaAloneIncrementalDecoder.Reset()` must not clear the limit. Verify by test
   and by reading.
9. **Honest boundaries in docs (R7/R8/R9).** SDL/CWS must say the restore is only (1 GiB, 2 GiB), that
   `NotSupported` is overloaded, that there is no absolute operation ceiling (card C14), and must not
   contain forbidden wording. Check the "37–39" overstatement was corrected.
10. **Test quality.** Any vacuous assertion among the ~34 new tests? Any test that would pass with the
    option disconnected? Compare against the cheap-pattern requirement (lower the limit on an archive
    that decodes at Default) and the no-gigabyte-allocation rule.
11. **Security regression.** Can any DEFAULT path be weakened by the new code? Can an option value
    re-open the original DoS, and is that plainly documented as the consumer's explicit choice?
12. **Anything missed** — e.g. a route that still refuses a legitimate archive with no option available,
    or an option that silently does nothing on some route.

## 5. Out of scope

C14 (unified operation budget + absolute ceiling), C13 (UI), architecture separation, P/Invoke/`unsafe`,
test seams, changing approved policy numbers, and the pre-existing O(N²) `RemoveUnpublishedStaged`.

## 6. Report format

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING / MAJOR / MINOR: counts and lists
ANSWERS TO QUESTIONS 1–12: one section each, file:line evidence
DEFAULT-PATH MEASUREMENT: what you ran and the actual numbers
WHAT I DID NOT VERIFY: honest list
```

Every finding: `file:line`, reproduction, BLOCKING/MAJOR/MINOR, minimal fix. Mark assumptions.
Forbidden wording: "fully safe", "protection guaranteed", "any size", "DoS eliminated", "works
everywhere". Do not claim dictionaries ≥ 2 GiB are restored, and do not claim an absolute ceiling exists.
