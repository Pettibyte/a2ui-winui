# Basic functions

Use `{"@call":"name","args":{...}}` in a dynamic property or check.
The examples below show the **args object** for each call. Fields marked
`?` in a signature are optional. A binding or nested call can supply a
dynamic argument. Resolve it in the caller's [scope](data-and-actions.md).
Reevaluate when its dependencies change, not when an unrelated row changes.

The 14 Basic functions comprise five validators, three logical operations,
five formatters and one action. `@index` belongs to the runtime and has
no Basic catalog entry. In a mixed tree, an ordinary call uses its own
`catalogId` or the surface default, not the component’s `@catalogId`.
Inside `${...}`, non-system calls use the catalog selected for the enclosing
`formatString`. System calls such as `@index` need no catalog. Registering
a [host component](host-catalogs.md) does not grant function permissions.

## Validation results

Validators return an object with a Boolean `valid` field. A failed predicate
is a result, not a malformed expression. A missing required argument, an
unsupported pattern or an invalid argument shape can instead prevent
evaluation. Do not treat a missing result as approval.

| Function and arguments | Example | Result and boundary |
| --- | --- | --- |
| `required(value)` | `{"value":false}` | Valid. Null, the empty string and an empty array fail. Zero and whitespace are present. |
| `length(value, min?, max?)` | `{"value":"A😀","max":2}` | Valid. Count Unicode scalar values or array entries, not UTF-16 units. Bounds are inclusive nonnegative integers. |
| `numeric(value, min?, max?)` | `{"value":{"@path":"/age"},"min":18}` | A resolved 18 passes. A numeric field can supply parseable numeric text. Reject Booleans, missing values and nonfinite numbers. Bounds are inclusive. |
| `email(value)` | `{"value":"ada@example.org"}` | Valid. Require a nonempty local part, one `@`, a domain and a suffix of at least two characters. Whitespace fails. Invalid addresses return `INVALID_EMAIL`. This is not a delivery check. |
| `regex(value, pattern)` | `{"value":"AB","pattern":"^[A-Z]+$"}` | Valid. Use anchors for a whole-string match. Use a literal pattern in the portable subset, not platform-specific backtracking syntax. |

Windows limits a regex pattern to 256 Unicode scalars and the input to
4,096. Overlong input fails the predicate. Unsupported syntax or unsafe
repetition can reject the expression. Do not retry it in a different engine.

For `length`, WinUI counts Unicode scalar values. The counts for `😀`,
`e` plus a combining acute accent, and `👩‍💻` are 1, 2 and 3. Web and Dart
count UTF-16 units (2, 2 and 5). Swift counts grapheme clusters (1, 1 and 1).
If a limit must agree across clients, specify the unit and validate again
at the receiving application. Basic `length` does not set JSON Schema limits.

## Boolean results

The dynamic Boolean conversion recognizes true, a nonzero number, the
case-insensitive string `"true"`, or a result with Boolean `valid:true`.
Other inputs convert to false. This rule does not make an arbitrary string
a valid Boolean literal in a component definition.

| Function | Example | Result |
| --- | --- | --- |
| `and(values)` | `{"values":[true,false]}` | False. Every operand must pass. |
| `or(values)` | `{"values":[false,true]}` | True. At least one operand must pass. |
| `not(value)` | `{"value":false}` | True. Negates one operand. |

Supply at least two operands to `and` and `or`. To combine validators, pass
their calls, not the strings `"valid"` or `"invalid"`:

```json
{"@call":"and","args":{"values":[{"@call":"required","args":{"value":{"@path":"/name"}}},{"@call":"email","args":{"value":{"@path":"/email"}}}]}}
```

## String results

Set a known host locale, time zone and clock in tests. The examples use
US English and UTC. Do not parse a localized display value back into a model.

| Function | Example | Result and boundary |
| --- | --- | --- |
| `formatString(value)` | `{"value":"Hello ${/name}"}` | `Hello Ada` when `/name` is Ada. A bound template can change which paths are watched. Use `Total ${/amount} USD`, not `Total ${} USD`. WinUI rejects an empty expression even where Web substitutes empty text. Objects and arrays display as JSON with readable Unicode and escaped quotes, backslashes and controls. |
| `formatNumber(value, decimals?, grouping?)` | `{"value":1234.5,"decimals":2}` | `1,234.50`. Grouping defaults to true. Without `decimals`, WinUI shows up to three fractional digits without padding (`1.23456` becomes `1.235` in en-US). Set `decimals` for portable precision. Explicit precision rounds midpoints away from zero within the numeric rounding range. |
| `formatCurrency(value, currency, decimals?, grouping?)` | `{"value":12,"currency":"USD"}` | `$12.00`. Use a known ISO 4217 code. Grouping defaults to true. An invalid amount yields empty text, not a zero balance. |
| `formatDate(value, format)` | `{"value":"2026-09-04T12:00:00Z","format":"yyyy-MM-dd"}` | `2026-09-04`. Supply an ISO string or epoch milliseconds. Use a supported Unicode TR35 pattern or `ISO` for UTC with milliseconds. An impossible date yields empty text. |
| `pluralize(value, other, zero?, one?, two?, few?, many?)` | `{"value":1,"one":"item","other":"items"}` | `item`. Select a localized branch. The required `other` covers missing categories. |

For exact counts 0, 1 and 2, `pluralize` first looks for `zero`, `one`
or `two`, respectively. An empty string counts as an explicit form. Without
that form, WinUI uses the locale category and then `other`. For example,
Russian 2 selects `two` when supplied and `few` otherwise. Omit `two` to
keep the same category for 2 and 22.

## Host action

`openUrl(url)` returns no display value. Use it in an action, not in a
property that reevaluates automatically. Example arguments:
`{"url":"https://example.org/help"}`. A relative link requires a host
`LinkBase`. Allow only HTTP(S) targets approved by the host. Without a
current physical gesture and a host `OpenUrl` callback, do not navigate.
The renderer never launches a browser process. See [action policy](data-and-actions.md#event-or-function).
