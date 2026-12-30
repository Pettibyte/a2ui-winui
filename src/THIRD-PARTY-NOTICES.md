# Third-party notices

Protocol/Xid.cs contains ranges derived from Unicode 17.0.0 DerivedCoreProperties.txt.

```
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
```

## JSON Schema validation

The renderer package includes JsonSchema.Net, JsonPointer.Net and Json.More
compiled from [json-everything source](https://github.com/json-everything/json-everything/tree/13fe1f8f63cfc878650efa0c6951c5b74b438d93).
The source is MIT-licensed. See `licenses/json-everything/LICENSE` in the
package. NuGet restores the separate MIT-licensed Humanizer.Core dependency.

## A2UI

The embedded Basic schema is a reduced projection of Google LLC's A2UI
Basic catalog and common types at revision
[1ff5fdafe](https://github.com/a2ui-project/a2ui/tree/1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d).
It omits descriptions and unused definitions. The embedded catalog sources
also include the unabridged 0.8 and 1.0 Basic declarations from that revision.
WireSchemas.cs adapts the 0.8 and 1.0 message definitions and 1.0 common
types into local schema builders and retains the specification descriptions.
The portable regex parser and static safety analyzer in `Expressions/RegexSubset.cs`
are adapted from Google LLC's A2UI `regex_subset.ts` at revision
[1ff5fdafe](https://github.com/a2ui-project/a2ui/tree/1ff5fdafe9b0d2d8ea310ef5e7ebc7742e12bd9d).
The upstream Apache License 2.0 is included in the package as `LICENSE.upstream`.

These packages contain the MIT-licensed renderer. They do not bundle the
Windows App SDK or its build tools. NuGet restores those dependencies
under their own licenses. See [Windows App SDK notices](https://github.com/microsoft/WindowsAppSDK/blob/main/NOTICE.md).
