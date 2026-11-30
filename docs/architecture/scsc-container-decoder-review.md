# ScsC Read-Only Decoder Architecture Self-Review

## Review status

Documented architecture self-review by the implementation agent; **not an
independent review**. No Architect tool is available in this session.

## Evidence

- The repository decodes plain-text SII bytes, raw BSII payloads, and the outer
  `ScsC` container in memory. One user-supplied ETS2 copy was read-only decoded
  into 19,354 BSII blocks; this confirms that sample only.
- Published community [format notes](https://github.com/Istarlabs/istar-truckdata/blob/78c382a72dcae02a50cbd175a45d6230409d721a/docs/save-game-format.md)
  describe `ScsC` as an AES-256-CBC payload containing a zlib stream, with the
  inflated byte length in the header. The corresponding
  [reference reader](https://github.com/Istarlabs/istar-truckdata/blob/a5e0c39d3eaae1e1905b8fd7bea19b726af772c2/src/truckdata/savegame/savegamefile.cpp)
  supplies the shared key and explicitly does not verify the HMAC.
- One explicitly supplied genuine ETS2 backup was inspected read-only. Its
  `ScsC` HMAC was not verified and it was not copied into the repository.
  Synthetic tests remain the only evidence for container edge cases.

## Proposed boundary

- Keep file access outside this decoder; the caller supplied a file copy for
  read-only validation, and the decoder operates on in-memory bytes.
- Decode known `ScsC` inputs in memory; pass raw `BSII` payloads to the
  bounded BSII reader and `SiiN` text to the strict text parser in a separate
  composition step. Reject unknown signatures and unsupported legacy forms.
- Bound encrypted input and announced/inflated output before allocating. Require
  AES block alignment and an exact decompressed length; reject short or
  oversized output and malformed zlib data.
- Use CBC with padding disabled because the zlib stream is followed by block
  padding bytes. Do not treat those bytes as part of the SII payload.
- Report container authentication as **unverified**. CBC is unauthenticated in
  this reader and the HMAC is not checked; decoded bytes remain untrusted.
- Keep `ScsC` reconstruction and game-save export disabled. The real-copy
  decode does not verify HMAC, test unchanged container roundtrips, establish
  game compatibility, or satisfy an independent security review. The desktop
  may show read-only structural diagnostics without authorizing writes.

## Experimental BSII-to-text conversion

- `ExperimentalBinarySiiTextSerializer` now converts the decoder's supported
  BSII v1-v3 value types to a plain `SiiNunit` text representation in memory.
  It consumes every declared field's raw bytes, rejects invalid references,
  unresolved ordinals, unsupported string values, trailing field bytes, and
  unsupported types, then reparses the entire output and checks each block,
  field name, array count/index, and emitted value against a second bounded
  decode of the original field bytes. The verification retains only per-block
  field counts rather than a second document-sized list of expected values.
  It does not create files or serialize a ScsC container.
- The type formatting was cross-checked against public implementations and
  format notes: [avoinescu/ets2-decrypt](https://github.com/avoinescu/ets2-decrypt)
  documents a decoder tested against real 1.61/1.62 saves, and
  [scs_tools FORMAT.md](https://github.com/Wilps93/scs_tools/blob/main/FORMAT.md)
  documents the packed placement bias and SII text conventions. These are
  community sources, not an SCS specification. This repository has not yet
  compared generated output byte-for-byte or semantically against either
  implementation on the supplied sample.
- This conversion is not yet evidence of lossless game semantics. Boolean
  bytes are rendered as `true`/`false`; v2/v3 placements apply the documented
  position bias and omit its packed component in the text representation.
  Those transformations need cross-implementation and game-load validation.
  Therefore all file export and save-edit UI gates remain disabled.
- The experimental converter and its synthetic parser/format tests passed the
  seven-target GitHub Actions matrix on commit `baeac8e` (run `46135418631`).
  This verifies only the tested synthetic cases; it does not replace comparison
  against an independent decoder or an in-game load. The architecture
  self-review is not an independent review.
- The field/value reparse verification passed the .NET 10 suite on commit
  `3fadc9e` (613 tests, zero failures on Linux x64). The complete seven-job
  matrix passed after one macOS DMG creation retry; the first attempt failed
  with `hdiutil: create failed - Resource busy`. This remains syntax/output
  verification only, not semantic equivalence or game acceptance.

## Bounded fixture-inspector integration

- `SiiFixtureInspector` now invokes the existing bounded read-only decoder for
  recognized `ScsC`, `BSII`, and `3nK` inputs. It reports only aggregate format,
  version, block-count, and authentication-state metadata; it does not return
  field values or enable writes. Malformed wrappers and binary payloads remain
  explicit unsupported reports with categorized errors.
- Synthetic tests cover an encrypted ScsC-wrapped BSII document and a truncated
  ScsC prefix. CI passed on all seven targets on commit `6d65357` (run
  `46136419118`). A hash-verified copy of that build's inspector was run against
  the user-authorized `save/1` files: the 448,952-byte ScsC backup reported
  version 3 and 19,354 binary blocks after two reads with matching size and
  SHA-256. Experimental conversion of that real BSII payload also completed
  and its generated text passed the SII syntax parser. The report explicitly
  says ScsC authentication was unverified and writing disabled. The 0-byte
  primary file reported invalid syntax. Neither file was modified. This checks
  syntax coverage only; binary/text semantic equivalence and game acceptance
  remain unverified.
- A second hash-verified inspector build exercised `LegacyBinaryProfilePreview`
  on the same ScsC backup entirely in memory. Money, XP, and existing Coaches
  XP scalar changes passed exact payload undo/redo checks; six existing
  candidate Coach skill fields were found and one field passed its own exact
  undo/redo check. A final two-read source-hash comparison matched. The command
  reports no profile values or identifiers and has no file-writing path. This
  verifies editor preview behavior on this sample only, not file export or game
  acceptance.

## Risks and open questions

- Without checking the header HMAC, a crafted or damaged container may decrypt
  to attacker-controlled bytes. Bounds, zlib checks and downstream syntax
  checks limit resource and parsing risk but do not prove origin or integrity.
- The shared game key and container description come from unofficial community
  sources; there is no vendor specification and the genuine fixture is not
  checked into this repository.
- Exact compatibility with other ETS2/ATS releases, Coaches binary saves and
  the game's HMAC verification behavior remains unverified.
- No encryption, container reconstruction or save write is in scope for this
  read-only stage.

## Required validation before integration

- Synthetic AES/zlib fixtures for valid data, altered announced size, truncated
  headers, misaligned ciphertext, malformed compression, short output, excess
  output and input/output limit boundaries.
- Real, explicitly approved copies for each claimed game/version, tested
  read-only and with no source save modified.
- Independent security/architecture review before any write or editor
  integration.

## Architecture self-review — BSII ordinal preservation

No Architect tool is available. This is an implementation-agent self-review,
not an independent review. The experimental BSII-to-text converter previously
rendered every value of the field names `lashing_method` and
`lashing_gear_type` as `none`, bypassing the ordinal names stored in the BSII
field definition. That could silently replace a non-`none` value. The converter
now uses only the explicit ordinal mapping and rejects values without a mapping
as `UnresolvedOrdinal`. Synthetic tests cover both fields with a declared
mapping and with missing mapping metadata. They do not establish real Coaches
semantics or game compatibility, and no game-save writer was enabled.

The local .NET 10 SDK reports version 10.0.404, but its installation is missing
the workload resolver SDK directories required by MSBuild. The targeted test
run therefore failed before compilation or test discovery. CI validation is

## Raw BSII diagnostic artifact boundary

An internal experimental file writer, currently reachable only from the
integration-test assembly, can emit a `.bsii-diagnostic` artifact for
inspection. There is no application or UI export call. It accepts only a new
destination with that explicit suffix, never overwrites the source or an
existing destination, checks the source
against the preview before and immediately before publishing, stages in the
destination directory, flushes and decodes the staged bytes, then performs a
no-overwrite move. Candidate bytes are limited to the existing money, XP and
present Coaches scalar allowlist; structural bytes and unknown field bytes
must remain unchanged.

This artifact is the unwrapped BSII payload, **not an ETS2/ATS save copy**. It
does not reconstruct ScsC or authenticate its HMAC, and the editor exposes no
game-save export path. The extension guard prevents this diagnostic artifact
writer from creating a file named `.sii`; `GameLoadCompatibilityVerified`
remains false. Current regression cases use synthetic fixtures. No output was
written from the user's real save, no in-game load has been attempted, and no
stable or game-compatibility claim follows.

Self-review by the implementation agent (not independent): validation checks
the source both before and after staging, re-decodes the staged BSII payload,
compares all bytes outside the approved scalar spans, and uses a no-overwrite
publish operation. These checks reduce accidental source or structural
changes; they do not establish container authentication or game acceptance.

The change was pushed as commit `b4893880c923276f357be6511c51662f82866b02`.
GitHub Actions run [46149263778](https://github.com/Reina-Kousaka1/TS-SE-Tool/actions/runs/46149263778)
passed all seven jobs. The Linux x64 .NET 10 suite reported 625 passed and 0
failed; Windows x64/ARM64, Linux x64/ARM64, macOS x64 and Fedora RPM x64/ARM64
also completed successfully. This validates the synthetic diagnostic writer
tests and the existing platform/package checks, not a real-save export or an
in-game load.

## Internal BSII-to-text candidate writer

An additional writer is internal to `TSSE.GameAdapters` and is reachable from
the integration-test assembly through the existing `InternalsVisibleTo` rule;
there is no application or desktop call site. Given an explicitly supplied
binary preview, it decodes the source file again, requires its payload to match
the supplied original, applies the existing BSII byte-span allowlist, converts
both original and edited payloads through the experimental BSII-to-SII text
serializer, and rejects any syntax difference outside the approved money, XP,
or existing Coaches skill fields. It stages a new `.sii` file beside the
chosen destination, flushes and reparses it, re-reads the source, and publishes
with a no-overwrite move. It never serializes a new BSII or ScsC container.

The synthetic integration cases cover raw BSII and ScsC-wrapped BSII inputs,
money/XP/Coaches scalar edits, preservation of fixture `mod_blob` fields,
unchanged source bytes, source-preview mismatch, unchanged candidates,
unknown-field mutation rejection, disallowed extensions, and existing output
protection. An opt-in local smoke test also read the user-supplied 448,952-byte
ScsC backup without writing to it, changed money, XP and one present candidate
Coaches skill in memory, wrote a separate temporary `.sii` candidate, reparsed
it, confirmed the source hash was unchanged, and deleted the temporary output.
For ScsC, the result explicitly reports authentication as unverified. The
writer does not prove complete semantic preservation or that the game accepts
the text output. The isolated launch noted below selected a cloned profile but
never loaded the candidate, so game compatibility remains unverified. Keep
this route test-only until ScsC integrity, full semantic roundtrips, version
coverage, and game acceptance are established.

Architecture self-review by the implementation agent (not independent): the
writer is not wired into the desktop or a public editing API; source bytes are
matched to the preview before and after staging; the binary validator rejects
structural and unknown-byte mutations; syntax comparison constrains rendered
field changes; staged text is parsed before a no-overwrite publish. Remaining
risks are explicit: the ScsC HMAC is not checked, serializer output is not a
game-semantic roundtrip, and the game has not loaded a generated file. With the
real-copy smoke test explicitly configured, the complete `TSSE.NextGen.sln`
suite passed locally: 632 passed, zero failed on Windows x64. Without the
environment variable, 631 passed and that one real-copy test was skipped.
Branch CI run [46154603968](https://github.com/Reina-Kousaka1/TS-SE-Tool/actions/runs/46154603968)
passed all seven jobs for the opt-in test change; CI skipped the real-copy case
because no user save path is configured. Neither local test run establishes
in-game loading or Stable readiness.

## User-supplied save-copy validation update (2026-11-30)

On Windows x64 with .NET SDK 10.0.404, the opt-in ScsC integration test was run
against the explicitly supplied `save/1/game_backup.sii` copy. It decoded the
448,952-byte container, applied the existing money and XP preview changes (and
an existing candidate Coaches skill only if present), and produced a separate
6,379,339-byte plain-text `.sii` candidate under the system temporary
directory. The source-hash assertion passed. This candidate is not a ScsC
container and is not a verified game save.

The opt-in Coaches tests were run against the supplied `save/autosave/game_backup.sii`
plain-text copy (6,571,174 bytes). Both tests passed: strict text parse/serialize
was byte-identical; the profile inspector found at least one existing candidate
skill field; and the job inspector resolved the observed bus-job stage and
passenger references. The tests checked that the source remained unchanged.
This confirms only the observed text syntax and reference shapes for this one
copy; it does not establish field semantics, broader DLC/version compatibility,
or edit support for those Coach structures.

The complete `dotnet test --solution TSSE.NextGen.sln --configuration Release`
run used both explicitly supplied copies and a fresh temporary output path. It
passed 638/638 tests with zero skips. Branch CI on the tested code commit
`bdd7a82ae8d1850611a102dbb92e51a34f2e684d` passed all seven jobs in workflow
run [46427075472](https://github.com/Reina-Kousaka1/TS-SE-Tool/actions/runs/46427075472).

An isolated ETS2 launch used a cloned profile beneath a temporary `-homedir`.
The game selected that cloned profile, but the captured game window remained
black and the logs did not show a save being loaded. No in-game compatibility
pass is claimed. Steam Cloud was already disabled in the local client
configuration; this run did not change that setting. The supplied ScsC source
hash remained unchanged, and its original zero-byte `save/1/game.sii` remained
zero bytes. The isolated game process was stopped after the failed visual
verification.

Architecture self-review by the implementation agent (not independent): the
local tests establish a real text-save parse/serialize roundtrip and produce a
separate text candidate from one real ScsC backup, while preserving both source
copies. They do not authenticate the ScsC header, serialize BSII back into a
container, prove full semantic preservation, load the candidate in game, or
exercise recovery. The black game window blocked the required manual save-load
check, and the ScsC HMAC derivation remains undocumented in the consulted
sources. Keep the writer test-only, save writes disabled, and this goal
incomplete until those requirements are resolved and verified.

## Career-skill preview self-review (2026-11-30)

No Architect tool is available. This is an implementation-agent self-review,
not an independent review. The added career-skill preview is limited to the six
legacy profile field names already used by the original TS-SE Tool. It accepts
only fields present exactly once in the selected profile, preserves their
existing signed/unsigned 32-bit BSII type, enforces the historical rank bounds,
and changes only the selected scalar bytes. Missing, malformed, nil, unknown,
or out-of-range fields fail closed; the UI remains limited to an explicitly
selected unwrapped text-SII copy and memory-only undo/redo. The diagnostic
candidate writers still do not authenticate ScsC or create game-loadable
containers.

The first CI attempt on commit `03680cfea91a603808231097c9a7f1269258592c`
exposed a C# 14 compiler collision: a local named `field` inside the
`CareerSkills` property accessor was parsed as the new backing-field keyword.
The local has been renamed to `rawField`; the correction is awaiting the next
CI run. This compile finding does not change the save-format or authorization
boundary. No real-copy run or in-game compatibility claim is made for the new
career-skill path.

The follow-up CI run `46439088716` compiled the changes but found one desktop
test assertion that expected the historical-bound explanation in the status
label. The UI intentionally places that explanation in the disabled value
field and reports editability separately; the assertion now checks both
visible strings. This is an implementation-agent self-review, not an
independent review.

The latest CI run [46439881542](https://github.com/Reina-Kousaka1/TS-SE-Tool/actions/runs/46439881542)
used commit `efb8b24bd60fdb26695d0ec2e7ab378d48ec6f43` on the existing feature
branch and passed all seven jobs. Its self-contained Windows x64 fixture
inspector was then verified against the explicitly supplied ScsC test copy.
The tool changed money/XP/Coaches XP and one of six present candidate Coaches
skill fields only in memory, restored each exact payload with undo/redo, and
confirmed the source bytes stayed stable. It explicitly reported unverified
container authentication, no game compatibility, and save writing disabled.

## ScsC authentication research update (2026-11-30)

The consulted [`scs_tools` format notes](https://github.com/Wilps93/scs_tools/blob/main/FORMAT.md#92-scsc)
describe the 32-byte ScsC HMAC field but state that its derivation is
undocumented and that the reference readers do not verify it. The historical
[`SII_Decrypt` implementation](https://raw.githubusercontent.com/TheLazyTomcat/SII_Decrypt/master/Source/SII_Decrypt_Decryptor.pas)
declares that header field and decrypts with the published AES key, but its
decrypt path does not calculate or verify an HMAC. No authenticated writer or
vendor specification was found in the inspected sources. A separate community
[ScsC encoder](https://github.com/Yasser5711/ets2-ats-save-editor/blob/c50b34710b74d8a026c0c2f4ccdc783dd82e284f/packages/core/src/crypto.ts)
was found; its implementation zero-fills the HMAC field and says the game does
not verify it. That is an unauthenticated writer and a community claim, not an
in-game result from this project. Reusing it would fail the requested container
authentication requirement. Reusing a guessed HMAC formula would also fail
that guarantee, so no ScsC writer was added and product save writing remains
disabled.

Architecture self-review by the implementation agent (not independent): the
real-copy preview evidence is read-only at the filesystem boundary, while
mutations stay in disposable in-memory payloads. No Architect tool was
available. Actual HMAC verification, a validated BSII serializer, recovery,
semantic roundtrip evidence, and successful in-game loading are still absent;
Phase 2 and this goal remain incomplete.
