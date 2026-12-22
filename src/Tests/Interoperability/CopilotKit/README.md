# Refresh the CopilotKit test catalog

The contract tests read the exported JSON and its reviewed inventory offline.
Do not install packages in the checkout. Use the Node and npm versions in
`source.lock.json`. From this directory in PowerShell:

```powershell
$work = Join-Path $env:TEMP ([guid]::NewGuid())
Copy-Item Refresh $work -Recurse
Push-Location $work
try {
    npm ci --ignore-scripts --no-audit --no-fund
    if ($LASTEXITCODE) { throw "Restore failed" }
    node export.mjs
    if ($LASTEXITCODE) { throw "Export failed" }
    Get-FileHash standard-catalog.json -Algorithm SHA256
} finally { Pop-Location }
```

Compare the hash with the lock. For a deliberate upgrade, review the exact
stable release, npm integrity, dependency lock, license and export diff in the
temporary directory first. Check the complete inventory and the test messages.
Keep the producer output unchanged, including line endings. Update both locks,
the manifest, export and license notice together. Never copy installed modules.

## Verify two packages

Use two new exports of the same renderer tree without build outputs. Omit this
fixture directory from the second export. Run the first rehearsal normally.
Run the second with `-DistributionOnly`. Use different destinations, for
example `D:/proof/J1` and `D:/proof/J2`. Both rehearsals build the clean
consumer without launching it.

With desktop permission, run this command from this folder in the first export:

```powershell
./Test-Packages.ps1 -Interop D:/proof/J1 -Distribution D:/proof/J2 -Destination D:/proof/drivers
```

The script builds a separate test app for each package, verifies its package
hash and opens its window. It checks both mixed surfaces, then compares the
public APIs, assembly resources, references and uncompressed archive entries.
No test app or fixture goes into the clean sample.
