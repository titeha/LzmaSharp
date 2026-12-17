# C9a — autonomous contract: lazy owned targets in SubstreamRoutingWriter (writer only, caller unchanged)

> Card C9, step 1 of 2. Design verdict: **SOUND_WITH_CHANGES**
> (`.agent/reports/C9_DESIGN_REVIEW_deepseek-flash.md`, reviewer `deepseek/deepseek-flash`).
> This contract folds in the reviewer's required rules **R1–R5, R7** and test plan **T0**.
> The caller switch is step **C9b** — do NOT touch `SevenZipArchiveDecoder.cs` here.
>
> **Behaviour after this step is unchanged for every existing caller**: the fixed-target constructor
> is preserved and the writer never closes a fixed target. The new factory path is exercised only by
> the new unit tests until C9b wires it.
>
> **Language rule (owner, 2026-11-25):** report FILE in **English**; names and comments of NEW tests
> in **English**; do NOT translate or edit comments of EXISTING tests; messages to the owner in chat
> in **Russian**; production comments in **Russian**, verbatim below. **Re-read before writing tests.**
>
> General rules as in `tasks/C6_SPEC_PACK.md`: do not commit, do not push, do not modify existing
> tests, on an unexpected failure revert and return `BLOCKED`, report incrementally with status first
> to `.agent/reports/C9A_EXECUTOR_REPORT.md`.
>
> **Traps:** `git checkout <commit> -- <path>` updates the INDEX too — restore with
> `git checkout HEAD -- <path>` and verify `git status --short` shows ` M`, not `MM`. Always build the
> TEST project before `dotnet test --no-build`, and check the build error count before trusting green.

## 1. State

```text
Path:     W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:   fix/sec004-codec-limits (already active, do not switch)
HEAD:     4dbfcaf
Worktree: clean
Baseline: dotnet build -c Release -t:Rebuild → 0 errors / 67 warnings
          Lzma.Core.Tests → 1903 passed / 5 skipped / 1908
          Lzma.Ui.Tests   → 239 / 0 / 0
```

## 2. Allowlist (exactly two files)

```text
src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SubstreamRoutingWriter.Tests.cs
```

Do not touch `SevenZipArchiveDecoder.cs`, `StagedExtractionJournal.cs`, any workflow file, or any other
file. No public API change (`SubstreamRoutingWriter` and `Segment` are `internal`).

## 3. Required rules from the design review (implement exactly)

**R1 — one representation, one ownership rule.** Two constructors, **no precedence logic**:

```csharp
Segment(Stream target, long length, bool hasCrc, uint expectedCrc)      // fixed target, NOT owned
Segment(Func<Stream> open, long length, bool hasCrc, uint expectedCrc)  // owned: opened once, closed
```

Ownership rule, to be written verbatim into the XML doc (Russian):
«писатель закрывает только потоки, полученные из фабрики; фиксированный целевой поток не закрывается
никогда». A fixed target is never disposed — this is what keeps `Stream.Null` (a shared singleton)
and every existing test safe.

**R2 — single open point, single close point.** One private `EnsureCurrentOpen()` called at the **end**
of `AdvanceCompletedSegments` (the constructor already calls that method, so segment 0 and every
later segment, including length 0, go through exactly one code path). One private `CloseCurrent()`
called right after CRC validation and **before** `_index++`. Stated invariants (write them into the
XML doc):

- at most one target stream is open at any moment;
- a factory is invoked **exactly once** per segment, only when that segment becomes current;
- a length-0 segment is opened **and immediately closed** (the file is created exactly once), and its
  CRC is still validated (`Crc32.Finalize(InitialState) == 0 == Crc32.Compute([])`);
- a fixed-target segment (including `Stream.Null`) never triggers a factory and never creates a file.

Opening in `Advance` rather than "at first write" gives one call site instead of two and leaves `Write`
unchanged apart from reading a cached current-stream field.

**R3 — closure safety.** Factories must capture only per-iteration locals. This step does not build
factories in the caller, but the XML doc must state: «фабрика не должна ссылаться на переменную цикла
`i`, `plan[i]` или `fullPaths[i]` — только на снимки, сделанные в той же итерации». (C9b enforces it.)

**R4 — `Stream.Null` keeps CRC validation.** Fixed-target segments participate in CRC validation
exactly as today. Skipping them would drop the only structural validation of unselected substreams in
a partial extraction. Add a unit test for the Null variant (today's `НесовпадениеCrc_Помечается` uses a
real target, so the Null case is uncovered).

**R5 — disposal placement and error policy.** The writer becomes `IDisposable`:

- `Dispose()` is **idempotent** and **never throws**; it closes the owned current target (if any) and
  records the first close failure in a new `public Exception? CloseError { get; private set; }`.
- Errors from close-on-completion **inside `Write`/`Advance`** must NOT be caught — they propagate
  exactly like a write `IOException` does today.
- The caller-side placement (per-folder `try/finally`, `CloseError` check before publication) is C9b.

**R7 — do not change `FileStream` construction anywhere.** This step creates no `FileStream` at all;
the rule matters for C9b and for the tests: use the same `FileMode.Create, FileAccess.Write`, default
share and default buffer. `FileShare.None` / `WriteThrough` would change flush/close timing and make
the C9b observation channel vacuous.

## 4. Implementation sketch (follow the rules, not the letter of this sketch)

```csharp
internal sealed class SubstreamRoutingWriter : Stream, IDisposable
{
  internal readonly struct Segment
  {
    // R1: ровно одно представление на сегмент.
    public Stream? Target { get; }        // фиксированный, НЕ владеет
    public Func<Stream>? Open { get; }    // фабрика, владеет
    public long Length { get; }
    public bool HasCrc { get; }
    public uint ExpectedCrc { get; }

    public Segment(Stream target, long length, bool hasCrc, uint expectedCrc) { ... }
    public Segment(Func<Stream> open, long length, bool hasCrc, uint expectedCrc) { ... }
  }

  private Stream? _current;       // кэш открытого владемого потока
  private bool _currentOwned;     // закрывать ли его
  private bool _disposed;

  public Exception? CloseError { get; private set; }
  ...
}
```

`Write` keeps its present logic (overflow flag, strict-mode throw from C8, `take`, CRC update,
`AdvanceCompletedSegments`) but writes to the cached current stream. `AdvanceCompletedSegments`
validates CRC, calls `CloseCurrent()`, advances `_index`, resets CRC state, then calls
`EnsureCurrentOpen()`.

Keep the C8 behaviour intact: `SizeOverflow` is still set before the strict-mode throw, and
`SubstreamRoutingOverflowException` still propagates.

## 5. Tests — T0 from the design review (add to `SubstreamRoutingWriter.Tests.cs`)

Add a **test-local** `TrackingStream : Stream` that records `Open/Write/Close` events into a shared
list, can be constructed to throw on `Dispose`, and exposes how many instances are currently open.
No production seam. Existing tests and helpers must not be modified.

Required cases (English names/comments):

1. **Exactly-once + one-at-a-time.** Three factory segments → event order
   `open0, w0…, close0, open1, w1…, close1, open2, w2…, close2`; `maxConcurrentOpen == 1`; each factory
   invoked once. This kills double-open/truncation, which CRC cannot detect.
2. **`Stream.Null` CRC still validated (R4).** `new Segment(Stream.Null, 3, hasCrc: true,
   expectedCrc: Crc32.Compute([]))`, write 3 bytes → `CrcMismatch == true`; no factory involved.
3. **Leading zero-length factory segment.** `(factory, length: 0, hasCrc: true, Crc32.Compute([]))` →
   factory invoked exactly once, stream closed before any write, `IsComplete` immediately,
   `CrcMismatch == false`; with `expectedCrc: 0xDEADBEEF` → `CrcMismatch == true`.
4. **Trailing zero-length segments.** Segment k filled exactly, k+1..n length 0 → a factory fires for
   each, all closed, `IsComplete`.
5. **Overflow in strict mode.** After `SubstreamRoutingOverflowException`, `SizeOverflow` stays true
   and `Dispose()` leaves no open tracking stream.
6. **`Dispose` idempotent.** Twice → one close event, factory not re-invoked.
7. **Close-error policy (R5).** A tracking stream whose `Dispose` throws → writer `Dispose()` does not
   throw, `CloseError` is set, previously completed segments stay closed.
8. **Underrun.** Partial write then `Dispose` → `IsComplete == false`, current stream closed, no later
   segment opened.
9. **Fixed target never disposed.** A tracking stream passed as a fixed target → after writer
   `Dispose()` the tracking stream is NOT closed (ownership rule R1).

New tests: 8–9. Expected full run: **1911 / 5 / 1916** … **1912 / 5 / 1917**; state the actual number.

## 6. Order of work

1. Read `SubstreamRoutingWriter.cs` fully and the design review sections B1–B4 and R1–R7. Read the
   existing writer tests. **Re-read the language rule before writing tests.**
2. Baseline: build the TEST project, run `SubstreamRoutingWriter*` and record.
3. Write the T0 tests. They will not compile against the old `Segment` (no factory ctor) — that is the
   expected RED for the new API; record it honestly. If you prefer a behavioural RED first, add the
   factory ctor minimally and show the one-at-a-time/exactly-once assertions failing before the
   open/close discipline is implemented; describe whichever order you used.
4. Implement §3/§4. All new tests green; **all existing tests green without edits** (the fixed-target
   path must behave exactly as before).
5. Targeted regression:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SubstreamRoutingWriter|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~SevenZipExtract|FullyQualifiedName~C8_|FullyQualifiedName~C8B_"`
   — the C8/C8b tests must stay green, including the C8b progress-count assertion (2 with wiring,
   threshold 4). If that count changes, STOP and report it: C9b would need a re-measured threshold.
6. Full run; UI run; `dotnet build -c Release -t:Rebuild` → 0 errors, ≤ 67 warnings.
7. `git status --short` (` M`), `git diff --numstat` → exactly two files.
8. Report `.agent/reports/C9A_EXECUTOR_REPORT.md` **in English**, status first. Do NOT commit/push.

## 7. Acceptance criteria (team lead)

- Two constructors, no precedence logic; fixed targets never disposed; factories invoked exactly once.
- At most one owned stream open at any moment; zero-length segments create-and-close exactly once with
  CRC validated; `Stream.Null` keeps CRC validation.
- `Dispose` idempotent, never throws, records `CloseError`; close errors inside `Write` propagate.
- C8 strict-mode abort and `SizeOverflow` semantics unchanged; C8b progress-count assertion unchanged.
- Existing tests green without edits; no public API change; no `FileStream` construction added.
- Full run number stated; UI 239/0/0; rebuild 0/≤67; `CheckForOverflowUnderflow` not enabled.

## 8. Forbidden wording

"fully safe", "protection guaranteed", "any size", "DoS eliminated", "works everywhere". Do not claim
the peak open-file count is bounded yet — that is C9b, and it must be measured there.
