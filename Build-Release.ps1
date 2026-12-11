
[CmdletBinding()]
param([string] $OutputDirectory = (Join-Path $PSScriptRoot '..\release'))
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Flooxfluid.csproj'
[xml] $xml = Get-Content -LiteralPath $project -Raw
$version = $xml.Project.PropertyGroup.Version
$out = [IO.Path]::GetFullPath($OutputDirectory)
$folder = Join-Path $out "Flooxfluid-$version-win-x64"
$zip = "$folder.zip"
if ((Test-Path -LiteralPath $folder) -or (Test-Path -LiteralPath $zip)) {
    throw "Output already exists; choose a new output directory to keep the earlier build."
}
dotnet publish $project -c Release -r win-x64 --self-contained false -o $folder
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
Rename-Item -LiteralPath (Join-Path $folder 'Flooxfluid.exe') -NewName 'Flooxfluid.scr'
foreach ($name in @('README.md','THIRD-PARTY-NOTICES.md','Licenses','Settings.cmd','Preview.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $folder -Recurse
}
Compress-Archive -LiteralPath $folder -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $([IO.Path]::GetFileName($zip))" -Encoding ascii
Write-Output "$zip"
