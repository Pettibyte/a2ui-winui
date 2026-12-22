# Build an export and a package-only copy of Sample. Never publish or start the apps.
# Usage: ./Rehearse.ps1 -Revision $env:GITHUB_SHA
#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string] $Revision,
    [switch] $DistributionOnly,
    [string] $Destination = (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (New-Item -ItemType Directory -Path $Destination).FullName
$feed = (New-Item -ItemType Directory -Path "$root/feed").FullName
$consumer = (New-Item -ItemType Directory -Path "$root/consumer").FullName
$version = ([xml](Get-Content "$PSScriptRoot/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$config = "$root/NuGet.Config"
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="A2UI.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content $config

Push-Location $PSScriptRoot
try {
    if ($DistributionOnly -and (Test-Path Tests/Interoperability/CopilotKit)) {
        throw 'Distribution proof requires a clean export without the interoperability fixture.'
    }
    $target = if ($DistributionOnly) { 'A2UI.WinUI.csproj' } else { 'A2UI.slnx' }
    dotnet restore $target --configfile $config --packages "$root/build-packages" --no-http-cache
    dotnet build $target -c Release --no-restore -p:EmitCompilerGeneratedFiles=true
    if (!$DistributionOnly) {
        dotnet test Tests/Contract.Tests -c Release --no-build --logger 'trx;LogFileName=contracts.trx' --results-directory $root
    }
    dotnet pack A2UI.WinUI.csproj -c Release --no-build -o $feed "-p:RepositoryCommit=$Revision"
    $id = 'A2UI.WinUI'
    $archive = [IO.Compression.ZipFile]::OpenRead("$feed/$id.$version.nupkg")
    try {
        $archive.Entries.FullName | Set-Content "$root/files.txt"
        foreach ($file in 'LICENSE', 'LICENSE.upstream', 'licenses/json-everything/LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.md') {
            if (!$archive.GetEntry($file)) { throw "Missing $file in $id" }
        }
        $entry = $archive.GetEntry("$id.nuspec")
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$root/$id.nuspec")
        $metadata = ([xml](Get-Content "$root/$id.nuspec" -Raw)).package.metadata
        if ($metadata.repository.commit -ne $Revision) { throw 'Incorrect repository revision' }
        $dependencies = @($metadata.dependencies.group.dependency)
        if ($dependencies.Count -ne 2 -or $dependencies.id -notcontains 'Microsoft.WindowsAppSDK' -or
            $dependencies.id -notcontains 'Humanizer.Core') {
            throw 'Expected only the Windows App SDK and Humanizer.Core as direct dependencies'
        }
        $libraries = @($archive.Entries.FullName -like '*.dll')
        $jsonAssemblies = @('JsonSchema.Net.dll', 'JsonPointer.Net.dll', 'Json.More.dll')
        $renderer = @($libraries -like "lib/*/$id.dll")
        if ($renderer.Count -ne 1 -or $libraries.Count -ne 4) { throw 'Unexpected renderer package layout' }
        $lib = $renderer[0].Substring(0, $renderer[0].LastIndexOf('/') + 1)
        foreach ($dll in $jsonAssemblies) {
            if (!$archive.GetEntry("$lib$dll")) { throw "Missing source-built $dll" }
        }
    }
    finally { $archive.Dispose() }
    $forbidden = 'CopilotKit|standard-catalog|generate_basic|export\.mjs|package-lock\.json|BasicDefinitions\.g\.cs'
    foreach ($extension in 'nupkg', 'snupkg') {
        # Compare uncompressed bytes, not ZIP timestamps.
        $zip = [IO.Compression.ZipFile]::OpenRead("$feed/$id.$version.$extension")
        try {
            $zip.Entries | Sort-Object FullName | ForEach-Object {
                # WinRT emits equivalent type checks in nondeterministic order. Compare
                # the normalized generated input, resources and API separately for these.
                if ($_.Name -in "$id.dll", "$id.pdb") {
                    $_.FullName
                    return
                }
                $stream = $_.Open()
                try { "$([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)))  $($_.FullName)" }
                finally { $stream.Dispose() }
            } | Set-Content "$root/$extension.txt"
            if ($zip.Entries.FullName -match $forbidden) { throw "Unexpected test or generator file in $extension" }
        } finally { $zip.Dispose() }
    }
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes(
        (Resolve-Path "bin/Release/*/$id.dll").Path))
    $names = @($assembly.GetManifestResourceNames()) + @($assembly.GetReferencedAssemblies().FullName)
    $resources = foreach ($name in $assembly.GetManifestResourceNames()) {
        $stream = $assembly.GetManifestResourceStream($name)
        try { "$([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)))  $name" }
        finally { $stream.Dispose() }
    }
    $generated = @(Get-ChildItem obj/Release -Recurse -Filter WinRTGlobalVtableLookup.g.cs)
    if ($generated.Count -ne 1) { throw 'Expected the generated WinRT type lookup' }
    $lookup = Get-Content $generated[0].FullName -Raw
    # Normalize only adjacent disjuncts in the same equality check.
    $lookup = [regex]::Replace($lookup, 'if \(typeName == "[^"]+"(?:\s+\|\| typeName == "[^"]+")+', {
        param($match)
        $types = [regex]::Matches($match.Value, '"[^"]+"').Value | Sort-Object -CaseSensitive
        'if (typeName == ' + ($types -join ' || typeName == ')
    })
    $lookup | Set-Content "$root/lookup.txt"
    ($names + $resources) | Sort-Object | Set-Content "$root/assembly.txt"
    if ($names -match $forbidden) { throw 'Unexpected assembly resource or reference' }
    Get-FileHash "$feed/*" | Select-Object Hash, Path | Export-Csv "$root/checksums.csv"
    Copy-Item Sample/Fixtures, Sample/Program.cs, Sample/app.manifest -Destination $consumer -Recurse
    $null = New-Item -ItemType Directory -Path "$consumer/Controls"
    Copy-Item Sample/Controls/*.cs -Destination "$consumer/Controls"
    # Both the application and its independently compiled control library consume the local package.
    foreach ($pair in @(
        @{ Source = 'Sample/Sample.csproj'; Target = 'Consumer.csproj' },
        @{ Source = 'Sample/Controls/Controls.csproj'; Target = 'Controls/Controls.csproj' }
    )) {
        $project = [xml](Get-Content $pair.Source -Raw)
        $reference = $project.SelectSingleNode("//ProjectReference[contains(@Include,'A2UI.WinUI.csproj')]")
        $package = $project.CreateElement('PackageReference')
        $package.SetAttribute('Include', $id)
        $package.SetAttribute('Version', "[$version]")
        $null = $reference.ParentNode.ReplaceChild($package, $reference)
        $project.Project.PropertyGroup.AppendChild($project.CreateElement('ImplicitUsings')).InnerText = 'enable'
        $project.Project.PropertyGroup.AppendChild($project.CreateElement('Nullable')).InnerText = 'enable'
        $project.Save((Join-Path $consumer $pair.Target))
    }
    Set-Location $consumer
    dotnet restore --packages "$root/packages" --configfile $config --no-http-cache
    dotnet build --no-restore -c Release
    dotnet list package --no-restore --include-transitive | Tee-Object "$root/dependencies.txt"
    foreach ($project in '.', 'Controls') {
        $assets = Get-Content "$project/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
        if ($assets.libraries.Keys -match "OpenClaw|Reactor|$forbidden|^(JsonSchema|JsonPointer|Json\.More)\.Net/") { throw 'Unexpected dependency' }
        if ($assets.libraries["$id/$version"].type -ne 'package') { throw "Expected package $id in $project" }
    }
    if ((Get-ChildItem bin -File -Recurse).Name -match $forbidden) { throw 'Unexpected consumer asset' }
    # Verify the consumer actually received the locally compiled bits, not upstream NuGet binaries.
    $source = if ($env:JsonEverythingRoot) { $env:JsonEverythingRoot } else { "$PSScriptRoot/../../json-everything" }
    foreach ($dll in $jsonAssemblies) {
        $projectName = $dll -replace '(\.Net)?\.dll$', ''
        $compiled = Get-FileHash "$source/src/$projectName/bin/Release/net10.0/$dll"
        $installed = Get-FileHash "$root/packages/$id/$version/$lib$dll"
        if ($compiled.Hash -ne $installed.Hash) { throw "Wrong source assembly for $dll" }
    }
    $local = (Get-FileHash "$feed/$id.$version.nupkg").Hash
    $restored = (Get-FileHash "$root/packages/$id/$version/$id.$version.nupkg").Hash
    if ($local -ne $restored) { throw "Wrong package restored for $id" }
    Write-Host "Evidence: $root"
    Write-Host "Consumer: dotnet run --project $consumer -c Release --no-build"
}
finally { Pop-Location }
