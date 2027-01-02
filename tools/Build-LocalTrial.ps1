# Build offline by default. -Deploy updates the existing Dalamud development slot.
[CmdletBinding()]
param([switch]$Deploy)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/SMSM.Dalamud'
$stage = Join-Path $project 'obj/local-trial'
$live = Join-Path $root 'artifacts/r18-r1-trial'

dotnet build $project -c Release -o $stage
if ($LASTEXITCODE -ne 0) { throw 'Trial build failed. Live DLL unchanged.' }

$dll = 'SMSM.Dalamud.dll'
$payload = @('SMSM.Dalamud.json', 'SMSM.Dalamud.deps.json', 'SMSM.Dalamud.pdb')
$payload += Get-ChildItem -LiteralPath (Join-Path $project 'Shaders') -File -Filter '*.bin' |
    ForEach-Object { Join-Path 'Shaders' $_.Name }
# Do not copy stale files from a previous build. Update the watched DLL last.
$payload += $dll
foreach ($name in $payload) {
    $file = Join-Path $stage $name
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing build output: $name" }
}
if (!$Deploy) {
    Write-Host "Offline build only: $stage"
    return
}
foreach ($folder in @((Join-Path $root 'artifacts'), $live, (Join-Path $live 'Shaders'))) {
    $item = Get-Item -LiteralPath $folder
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected deployment path: $folder"
    }
}
foreach ($name in $payload) {
    $src = Join-Path $stage $name
    $dst = Join-Path $live $name
    $hash = (Get-FileHash -LiteralPath $src).Hash
    if (Test-Path -LiteralPath $dst) {
        $item = Get-Item -LiteralPath $dst
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected deployment target: $dst"
        }
        if ((Get-FileHash -LiteralPath $dst).Hash -eq $hash) { continue }
    }
    Copy-Item -LiteralPath $src -Destination $dst -ErrorAction Stop
    if ((Get-FileHash -LiteralPath $dst).Hash -ne $hash) { throw "Copy verification failed: $name" }
    Write-Host "Updated $name"
}
Get-FileHash -LiteralPath (Join-Path $live $dll)
