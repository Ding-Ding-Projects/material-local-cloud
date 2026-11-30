# JSON types studio

Paste JSON and get matching types for C#, TypeScript, Python, Go, Java, Kotlin, Swift and Rust, or a JSON Schema (2020-12).
The generator is written for this project; no external generator is used or downloaded.

## How types are inferred

- Object fields become properties. Nested objects get type names from their property names (arrays use the singular form),
  with a numeric suffix when two names collide.
- Every element of an array is merged into one element shape. A field missing from some elements is optional; `null` makes a
  field nullable; integer and decimal numbers merge to a decimal; other mixed scalars become the language's "any" type.
- Wire names are kept exactly: C# gets `JsonPropertyName`, Go a `json` tag, Kotlin `SerialName`, Swift `CodingKeys`, Rust
  `serde(rename)`, and Java `JsonProperty`. Reserved words are escaped.

## Limits

2 MiB of JSON and a nesting depth of 64; larger or deeper input is refused with a message, not truncated.

## Tree editor

The same document as a tree. Select a node to set its value, add a property or an array item, or remove it. Each edit rewrites
the document text; a bare word that is not JSON is stored as a string.

## Gaps

Date and enum detection, union types and custom naming rules are not implemented. Swift represents an unknown value as a
string. No hidden-desktop capture yet.

## Verification

`dotnet run --project tests/LocalCloud.Features.A -- quicktype`.
