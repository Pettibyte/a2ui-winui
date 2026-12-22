# Third-party notices

## JSON Schema validation

The renderer package includes JsonSchema.Net, JsonPointer.Net and Json.More
compiled from [json-everything source](https://github.com/json-everything/json-everything/tree/13fe1f8f63cfc878650efa0c6951c5b74b438d93).
The source is MIT-licensed. See `licenses/json-everything/LICENSE` in the
package. NuGet restores the separate MIT-licensed Humanizer.Core dependency.

## A2UI

The embedded Basic schema is a reduced projection of Google LLC's A2UI
Basic catalog and common types at revision
[02da109a](https://github.com/a2ui-project/a2ui/tree/02da109ace10e40f8914c24580cc5dfa54a631f1).
It omits descriptions and unused definitions. The embedded catalog sources
also include the unabridged 0.8 and 1.0 Basic declarations from that revision.
WireSchemas.cs adapts the 0.8 and 1.0 message definitions and 1.0 common
types into local schema builders and retains the specification descriptions. The upstream Apache License
2.0 is included in the package as `LICENSE.upstream`.

These packages contain the MIT-licensed renderer. They do not bundle the
Windows App SDK or its build tools. NuGet restores those dependencies
under their own licenses. See [Windows App SDK notices](https://github.com/microsoft/WindowsAppSDK/blob/main/NOTICE.md).
