# Turns a design you saved in the game into one that ships with the plugin.
#   add-default.ps1 -Design "My outpost"                                     adds it to the bar
#   add-default.ps1 -Design "My outpost" -Replaces "World/Grid name"         and takes that vanilla one off
#   add-default.ps1 -Design "My tank" -Unit                                  a unit, not a building
#   add-default.ps1 -Design "Blue Ship Damaged" -Unit -Scenery               the wreck near the start, not on the bar
# The names for -Replaces are in Game\VanillaGrids.cs. Run run-game.ps1 afterwards to build it in.
param([Parameter(Mandatory)][string]$Design, [string]$Replaces = "", [switch]$Unit, [switch]$Scenery)
$ErrorActionPreference = "Stop"
$from = Join-Path $env:APPDATA "SpaceEngineers2\AppData\Blueprints\$Design"
if (-not (Test-Path -LiteralPath $from)) { throw "There is no saved design at $from" }
if ($Replaces -and -not (Select-String -LiteralPath (Join-Path $PSScriptRoot "Game\VanillaGrids.cs") -SimpleMatch ('"' + $Replaces.Replace('/', '", "') + '"'))) {
    throw "`"$Replaces`" is not in Game\VanillaGrids.cs"
}
$meta = (Get-Content -LiteralPath (Join-Path $from ".container-info") -Raw -Encoding UTF8 | ConvertFrom-Json).'$Value'.Meta
$to = Join-Path $PSScriptRoot "Defaults\$Design"
New-Item -ItemType Directory -Force $to | Out-Null
foreach ($file in "grid.json.vrb", "snapshot.vrb", "icon.png") { Copy-Item -LiteralPath (Join-Path $from $file) $to -Force }
$info = [ordered]@{
    Name = $meta.BaseMetadata.Title; Building = -not $Unit; Scenery = [bool]$Scenery; Replaces = $Replaces
    GameVersion = $meta.GameVersion; GameBuildNumber = $meta.GameBuildNumber
    # As text: the plugin compares it with the player's own copy, which then isn't shown twice.
    LastEdited = [regex]::Match((Get-Content -LiteralPath (Join-Path $from ".container-info") -Raw), '"LastEdited":\s*"([^"]+)"').Groups[1].Value
}
[IO.File]::WriteAllText((Join-Path $to "default.json"), ($info | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Write-Host "Added $to"