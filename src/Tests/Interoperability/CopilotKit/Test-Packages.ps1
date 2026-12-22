# Interactive proof only. Pass the evidence directories from two independent rehearsals.
# Example: ./Test-Packages.ps1 -Interop D:/proof/J1 -Distribution D:/proof/J2 -Destination D:/proof/drivers
#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Interop,
    [Parameter(Mandatory)][string]$Distribution,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$roots = @((Resolve-Path $Interop).Path, (Resolve-Path $Distribution).Path)
if ($roots[0] -eq $roots[1]) { throw 'Expected independent proof lanes' }
$work = (New-Item -ItemType Directory $Destination).FullName
foreach ($index in 0, 1) {
    $root = $roots[$index]
    $driver = (New-Item -ItemType Directory "$work/$index").FullName
    Copy-Item "$root/consumer/app.manifest", "$PSScriptRoot/PackageDriver.cs",
        "$PSScriptRoot/../../WinUI.Tests/PartialCatalogTests.cs" $driver
    $fixture = New-Item -ItemType Directory "$driver/CopilotKit"
    Copy-Item "$PSScriptRoot/standard-catalog.json", "$PSScriptRoot/Surfaces/mixed.json" $fixture
    $pin = Get-Content "$PSScriptRoot/source.lock.json" -Raw | ConvertFrom-Json
    if ((Get-FileHash "$fixture/standard-catalog.json").Hash -ne $pin.sha256) { throw 'Fixture drift' }
    $project = [xml](Get-Content "$root/consumer/Consumer.csproj" -Raw)
    foreach ($node in $project.SelectNodes('//ProjectReference|//Compile|//Content')) {
        $null = $node.ParentNode.RemoveChild($node)
    }
    $project.Project.PropertyGroup.OutputType = 'Exe'
    $content = $project.CreateElement('Content')
    $content.SetAttribute('Include', 'CopilotKit/*.json')
    $content.SetAttribute('CopyToOutputDirectory', 'Always')
    $null = $project.SelectSingleNode('//ItemGroup').AppendChild($content)
    $project.Save("$driver/Driver.csproj")
    Push-Location $driver
    try {
        dotnet restore --packages "$work/cache-$index" --configfile "$root/NuGet.Config" --no-http-cache
        $package = Get-Item "$root/feed/*.nupkg"
        $installed = Get-Item "$work/cache-$index/a2ui.winui/*/*.nupkg"
        if ((Get-FileHash $package).Hash -ne (Get-FileHash $installed).Hash) { throw 'Driver package mismatch' }
        dotnet run -c Release --no-restore
        if (!(Test-Path api.txt)) { throw 'Missing driver evidence' }
    } finally { Pop-Location }
}
foreach ($file in 'nupkg.txt', 'snupkg.txt', 'assembly.txt', 'lookup.txt') {
    if (Compare-Object (Get-Content "$Interop/$file") (Get-Content "$Distribution/$file")) {
        throw "Lane difference: $file"
    }
}
if (Compare-Object (Get-Content "$work/0/api.txt") (Get-Content "$work/1/api.txt")) { throw 'Different public APIs' }
Write-Host 'Both package drivers passed. Public API, assembly references, resources and archive inventories agree.'
