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
the text output; no in-game test has occurred. Keep this route test-only until
ScsC integrity, full semantic roundtrips, version coverage, and game acceptance
are established.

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
Branch CI run [46153311859](https://github.com/Reina-Kousaka1/TS-SE-Tool/actions/runs/46153311859)
passed all seven jobs before the opt-in real-copy test was added; the current
test change still needs a new branch-CI run. Neither local test run establishes
in-game loading or Stable readiness.
