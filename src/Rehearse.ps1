# Build an export and a package-only copy of Sample. Never publish or start the apps.
# Usage: ./Rehearse.ps1 -Revision $env:GITHUB_SHA
#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string] $Revision,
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
    dotnet restore A2UI.slnx --configfile $config
    dotnet build A2UI.slnx -c Release --no-restore
    dotnet test Tests/Contract.Tests -c Release --no-build --logger 'trx;LogFileName=contracts.trx' --results-directory $root
    dotnet pack A2UI.WinUI.csproj -c Release --no-build -o $feed "-p:RepositoryCommit=$Revision"
    $id = 'A2UI.WinUI'
    $archive = [IO.Compression.ZipFile]::OpenRead("$feed/$id.$version.nupkg")
    try {
        $archive.Entries.FullName | Set-Content "$root/files.txt"
        foreach ($file in 'LICENSE', 'LICENSE.upstream', 'README.md', 'THIRD-PARTY-NOTICES.md') {
            if (!$archive.GetEntry($file)) { throw "Missing $file in $id" }
        }
        $entry = $archive.GetEntry("$id.nuspec")
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$root/$id.nuspec")
        $metadata = ([xml](Get-Content "$root/$id.nuspec" -Raw)).package.metadata
        if ($metadata.repository.commit -ne $Revision) { throw 'Incorrect repository revision' }
        $dependencies = @($metadata.dependencies.group.dependency)
        if ($dependencies.Count -ne 1 -or $dependencies[0].id -ne 'Microsoft.WindowsAppSDK') {
            throw 'Expected only the Windows App SDK as a direct dependency'
        }
        $libraries = @($archive.Entries.FullName -like '*.dll')
        if ($libraries.Count -ne 1 -or $libraries[0] -notlike "lib/*/$id.dll") {
            throw 'Expected one renderer assembly'
        }
    }
    finally { $archive.Dispose() }
    Get-FileHash "$feed/*" | Select-Object Hash, Path | Export-Csv "$root/checksums.csv"
    Copy-Item Sample/Fixtures, Sample/Program.cs -Destination $consumer -Recurse
    $project = [xml](Get-Content Sample/Sample.csproj -Raw)
    $reference = $project.Project.ItemGroup.ProjectReference
    $package = $project.CreateElement('PackageReference')
    $package.SetAttribute('Include', $id)
    $package.SetAttribute('Version', "[$version]")
    $null = $reference.ParentNode.ReplaceChild($package, $reference)
    $project.Project.PropertyGroup.AppendChild($project.CreateElement('ImplicitUsings')).InnerText = 'enable'
    $project.Project.PropertyGroup.AppendChild($project.CreateElement('Nullable')).InnerText = 'enable'
    $project.Save("$consumer/Consumer.csproj")
    Set-Location $consumer
    dotnet restore --packages "$root/packages" --configfile $config --no-http-cache
    dotnet build --no-restore -c Release
    dotnet list package --no-restore --include-transitive | Tee-Object "$root/dependencies.txt"
    $assets = Get-Content obj/project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    if ($assets.libraries.Keys -match 'OpenClaw|Reactor') { throw 'Unexpected host dependency' }
    if ($assets.libraries["$id/$version"].type -ne 'package') { throw "Expected package $id" }
    $local = (Get-FileHash "$feed/$id.$version.nupkg").Hash
    $restored = (Get-FileHash "$root/packages/$id/$version/$id.$version.nupkg").Hash
    if ($local -ne $restored) { throw "Wrong package restored for $id" }
    Write-Host "Evidence: $root"
    Write-Host "Consumer: dotnet run --project $consumer -c Release --no-build"
}
finally { Pop-Location }
