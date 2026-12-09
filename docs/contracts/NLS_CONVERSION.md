# NLS Conversion Boundary (Task131 / Task132 / Task133 / C4)

Status: **Proposed — Not Approved — Not Frozen**

This document describes the conversion boundary implemented in
`builder/NlsConversion.cs` and `builder/NlsCodeTranspiler.cs`, the IR source-text
snapshot added for C4, and the fidelity limits the implementation deliberately keeps.
It records a bounded proposal; it is not a language specification and not a decision.

## 1. Scope

The converter accepts exactly one of three inputs:

1. a source text plus a source language (`gml`, `lua`, `ntl`, `dialogue`),
2. an `NlsFrontendResult` (optionally with its `NlsSourceText`),
3. an `NlsIrDocument`.

It produces an `NlsConversionResult` with:

- `Status`: `Succeeded`, `Partial` (a preview exists but is not deliverable), or `None`;
- `Deliverable`: true only when the conversion succeeded **and** the generated text was
  re-parsed by the target frontend **and** the output IR was mapped from that re-parse;
- `OutputText` / `OutputIr`: the bounded output and its re-parsed IR;
- `Diagnostics`: conversion diagnostics plus the carried-over diagnostics of the source
  and target frontends;
- `PrimaryFailureCode`: the first `nls-convert-*` error, falling back to the first
  carried-over error when the conversion layer itself produced none.

The failure contract is strict: on failure `OutputText` and `OutputIr` are `null` and
`Deliverable` is false. A `Partial` result keeps a preview text but is never reported as
deliverable; callers must not write it back. The converter never returns a fixed success
object and never drops an unsupported construct silently.

## 2. Supported conversion matrix

| Source \ Target | gml | lua | ntl | dialogue |
| --- | --- | --- | --- | --- |
| gml | yes | yes | no | no |
| lua | yes | yes | no | no |
| ntl | no | no | line-preserving | no |
| dialogue | no | no | no | line-preserving |

Every `no` cell fails with `nls-convert-unsupported-pair` and a reason naming the missing
specification (for example, `dialogue` to a code language requires formal dialogue-script
semantics, which do not exist yet). `ntl` and `dialogue` are line-oriented formats; their
same-language path is a line-preserving round trip described in section 4.

## 3. Task132: bounded gml/lua transpilation

The transpiler works on the **IR node kinds that both existing frontends produce**, and it
re-validates every name, operator, number and string it writes.

Supported units: `root`, `function`, `parameters`, `parameter`, `block`, `variable`,
`assignment`, `if`, `else-if`, `else`, `return`, `expression`, `call`, `identifier`,
`string`, `number`, `boolean`, `nil`, `binary`, `unary`, `member`, `comment`.

Emitted form (deliberately regular, not format-preserving):

- GML: statements end with `;`, blocks use `{ }`, conditional expressions are parenthesised,
  `else if` chains are emitted from flattened IR else-if units;
- Lua: no statement terminators, `if ... then ... elseif ... else ... end`, `local` for
  variables, `and`/`or`/`not`/`~=`;
- all emitted expressions are fully parenthesised, so the text is more regular than the
  source but the parsed structure is unchanged;
- comments are carried as units: single-line payloads become `//` or `--`, multi-line
  payloads become `/* */` or `--[[ ]]`. Comments live only on the IR root, so a comment
  inside a function may move after the function in the emitted text. This is a documented
  bounded-formatting effect, not a semantic change.

Refusals (with a specific `nls-convert-*` diagnostic, never silent deletion):

| Construct | Code |
| --- | --- |
| Lua `..` concatenation, Lua `^` power, any operator pair without a target equivalent | `nls-convert-unrepresentable-binary` |
| Lua `#`, GML unary `+` (no Lua equivalent), any other unrepresentable unary | `nls-convert-unrepresentable-unary` |
| GML exponent notation delivered to Lua (Lua has no exponent literal) | `nls-convert-unrepresentable-number` |
| Lua `...` parameter delivered to GML | `nls-convert-unrepresentable-parameter` |
| unrepresentable string escape | `nls-convert-unrepresentable-string` |
| block comment containing the target comment terminator | `nls-convert-comment-unrepresentable` |
| non-root top-level unit, standalone block, statement the target language lacks | `nls-convert-unsupported-unit` |
| source frontend already failed | `nls-convert-source-parse-failed` |
| IR fails structural validation | `nls-convert-ir-invalid` |
| generated text does not re-parse | `nls-convert-output-unparseable` (result downgraded to `Partial`) |

Round-trip verification (implemented in the test, and available through
`NlsIrShape.Equivalent`): the output is re-parsed by the target frontend and the IR shape
sequence is compared with the source IR. The shape comparison ignores spans, source
language and the `syntaxKind` attribute; it normalises `&&`/`and`, `||`/`or`, `!`/`not`
and `!=`/`~=`, normalises `undefined` with `nil`, flattens the GML `else`-wrapped nested
`if` and the Lua `elseif` into the same else-if chain, and compares string values, numeric
raw text, call names, member chains and comment payloads.

**This is a structural comparison, not a semantic-equivalence proof.** There is no type
system, no evaluation, and no side-effect model in this toolchain; the conversion therefore
claims only "the same bounded syntax tree", never "the same program behaviour".

## 4. Task133: dialogue line boundary

The existing dialogue frontend classifies lines only: speaker, text, option, control and
blank. It is not a formal dialogue-script implementation and there is no `\F`/`\E`
semantic specification in this repository.

The implemented boundary:

- dialogue text → IR: each classified node is mapped into the IR; the IR document keeps the
  full source snapshot (section 5);
- IR → dialogue (same language only): the converter rebuilds each line from the raw line
  stored in the source snapshot and re-emits the exact line ending, so a dialogue input is
  reproduced byte for byte, including `\r\n` and a missing final newline;
- the output IR annotates every line node with `rawLine`, `lineEnding` and `lineClass`
  attributes so line identity survives the conversion;
- opaque content is preserved verbatim and never rewritten. Control lines (`/command`),
  backslash codes such as `\F` and `\E`, `%` templates and `&` separators are kept as
  written and reported with Info diagnostics:
  `nls-convert-dialogue-command-opaque`, `nls-convert-dialogue-control-opaque`,
  `nls-convert-dialogue-template-opaque`, `nls-convert-dialogue-separator-opaque`;
- when the IR has no source snapshot, lines are rebuilt from the node text, one `\n` per
  line, with a `nls-convert-raw-line-rebuilt` warning; this is explicit and never silent;
- line loss is refused: a line count that does not match the IR line nodes fails with
  `nls-convert-line-count-mismatch`; a non-line IR unit fails with
  `nls-convert-unsupported-line`;
- the `ntl` same-language path uses the same line-preserving mechanism.

**BLOCKED (cannot be completed without a formal specification):**

- `\F` / `\E` semantics and any dialogue-command semantics: no dialogue-script
  specification exists in the repository, so the converter keeps them opaque and reports
  them; interpreting or reordering them would be a guess;
- dialogue → gml/lua and gml/lua → dialogue: blocked on the same missing semantics and on
  the absence of a runtime dialogue model;
- rewriting, translating or re-emitting control codes in a different order: blocked, would
  change content the frontend only classifies.

Task133 is therefore **partially implemented**: the line-structure conversion boundary and
its tests exist; the control-code semantics are explicitly BLOCKED and are not claimed.

## 5. C4: IR source-text fidelity boundary

`NlsIrDocument` now carries:

- `SourceText`: the exact source text the IR was mapped from (`null` when unavailable);
- `IrVersion`: the IR content version, `2` for documents created by this build,
  `1` when read from a file written before this change;
- `CurrentIrVersion = 2` and `LegacyIrVersion = 1` constants.

`NlsIrSerializer` writes `irVersion` after `version` and `sourceText` after `sourceFile`
(2-space indentation, `\n` newlines, stable top-level key order `format, version, irVersion,
language, sourceFile, sourceText, diagnostics, units`). Compatibility policy:

- the serialization **format version remains `1`**; `irVersion`/`sourceText` are additive
  fields, so readers that predate this change ignore them;
- a new reader reads old documents that lack both fields: `IrVersion` degrades to `1` and
  `SourceText` to `null`; the document stays fully readable;
- an `irVersion` outside `1..2`, a non-integer value, or a non-string/non-null
  `sourceText` fails with `NlsIrFormatException`; unknown fields are still ignored;
- `format` must still be `ntl-nls-ir` and `version` must still be `1`.

**Fidelity statement (one self-consistent position):** the IR keeps a source-text snapshot
and the converter uses it for line-preserving formats, **but no conversion is claimed to be
a lossless write-back**. Code output is deliberately bounded and may be reformatted
(parentheses inserted, statement terminators normalised, comments repositioned to the root
ordering); the snapshot is provenance and line-preservation data, not a guarantee that a
converted file is textually identical to its source. Callers that publish converted code
must treat the snapshot as an audit aid and validate the output, not assume byte fidelity.

## 6. Diagnostics introduced

`nls-convert-null-request`, `nls-convert-missing-input`, `nls-convert-null-source`,
`nls-convert-source-parse-failed`, `nls-convert-source-language-mismatch`,
`nls-convert-unsupported-pair`, `nls-convert-ir-invalid`, `nls-convert-unsupported-unit`,
`nls-convert-unsupported-line`, `nls-convert-unrepresentable-binary`,
`nls-convert-unrepresentable-unary`, `nls-convert-unrepresentable-number`,
`nls-convert-unrepresentable-parameter`, `nls-convert-unrepresentable-string`,
`nls-convert-unrecognized-comment`, `nls-convert-comment-unrepresentable`,
`nls-convert-line-root-mismatch`, `nls-convert-line-count-mismatch`,
`nls-convert-raw-line-rebuilt` (warning), `nls-convert-output-unparseable`, and the
dialogue opacity Info diagnostics listed in section 4.

## 7. Verification

`tools/nls-conversion-test.ps1` links only `builder/Nls*.cs` into a throwaway `net9.0`
project and runs real checks (no mocks, no fixed success):

- C4: snapshot and `irVersion` round trip, escaped source text, top-level key order, legacy
  JSON read, `irVersion 3` rejection;
- C1: null request, unsupported pairs with reasons, failed parse result, IR error
  diagnostics, empty root deliverability, request construction guards, target parsing and
  matrix;
- C2: real gml→lua and lua→gml output, target re-parse, shape equivalence, both two-hop
  round trips, and every refusal listed in section 3;
- C3: dialogue byte-for-byte round trip with CRLF and a missing final newline, line
  attributes, opaque-control diagnostics, rebuilt-line warning, line-count mismatch,
  unsupported line unit, dialogue→gml refusal, ntl round trip.

The script prints `RESULT: OK checks=N failures=0` and exits 0 on success.

## 8. Explicitly not implemented

- semantic equivalence, evaluation, type checking, or execution of converted programs;
- dialogue → code conversion, `\F`/`\E` interpretation, dialogue command semantics;
- gml/lua constructs the existing frontends reject (loops, switches, tables, varargs in
  GML, ...); they fail at the source frontend with the frontend diagnostic plus
  `nls-convert-source-parse-failed`;
- preservation of original formatting, whitespace, comment positions, or expression
  parentheses in code output;
- any approval, freezing, or status change of the Owner decisions; this document is
  `Proposed` only.
