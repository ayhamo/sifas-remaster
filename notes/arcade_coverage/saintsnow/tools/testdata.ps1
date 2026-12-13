# Data folders of a test build with the Saint Snow stage (notes/arcade_coverage/saintsnow/NOTES.md), nothing in unity/Build written:
#   ArcadeMV, ArcadeStages, BakeCache, library: junctions to the installed unity/Build (AGENT_RULES.md)
#   Arcade: a folder; every live a junction to the installed one, except the Saint Snow lives (91380 91900 91910 91930 91940):
#           a copy of the installed folder with the staged hd files added; song_table.json copied
#   ArcadeOutfits: a folder; every outfit folder a junction, the files copied, index.json the staged one (d260 name)
#   ArcadeMembers: a copy with the staged members.json (suit names)
# usage: powershell -File testdata.ps1 setup|remove <build dir> <stage dir (notes/arcade_test/ss_hd)>
param([string]$mode, [string]$build, [string]$stage)
$I = "${SIFAS_DEV:?set SIFAS_DEV to this repository}\unity\Build"
$ss = @('91380', '91900', '91910', '91930', '91940')
function Remove-Tree([string]$p) {
    # junctions first ($_.Delete() on items with a LinkType: the link only, never its target; setup makes them only one level
    # down, and the enumeration does not recurse, so it never walks into installed data), then the plain rest (copies)
    if (-not (Test-Path $p)) { return }
    Get-ChildItem -LiteralPath $p -Force | ForEach-Object { if ($_.LinkType) { $_.Delete() } }
    if (Get-ChildItem -LiteralPath $p -Force | Where-Object { $_.LinkType }) { throw "links left under $p" }
    Remove-Item -LiteralPath $p -Recurse -Force
}
if ($mode -eq 'remove') {
    foreach ($n in 'Arcade', 'ArcadeMV', 'ArcadeMembers', 'ArcadeOutfits', 'ArcadeStages', 'BakeCache', 'library') {
        $p = Join-Path $build $n
        if (Test-Path $p) { $it = Get-Item -LiteralPath $p -Force; if ($it.LinkType) { $it.Delete() } else { Remove-Tree $p } }
    }
    "removed data folders of $build"; return
}
foreach ($n in 'ArcadeMV', 'ArcadeStages', 'BakeCache', 'library') { New-Item -ItemType Junction -Path (Join-Path $build $n) -Target (Join-Path $I $n) | Out-Null }
$A = Join-Path $build 'Arcade'; New-Item -ItemType Directory -Path $A | Out-Null
Get-ChildItem -LiteralPath (Join-Path $I 'Arcade') -Force | ForEach-Object {
    if ($_.PSIsContainer) {
        if ($ss -contains $_.Name) {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $A $_.Name) -Recurse
            Copy-Item -Path (Join-Path (Join-Path $stage $_.Name) 'hd\*') -Destination (Join-Path (Join-Path $A $_.Name) 'hd') -Recurse -Force
        } else { New-Item -ItemType Junction -Path (Join-Path $A $_.Name) -Target $_.FullName | Out-Null }
    } else { Copy-Item -LiteralPath $_.FullName -Destination $A }
}
$O = Join-Path $build 'ArcadeOutfits'; New-Item -ItemType Directory -Path $O | Out-Null
Get-ChildItem -LiteralPath (Join-Path $I 'ArcadeOutfits') -Force | ForEach-Object {
    if ($_.PSIsContainer) { New-Item -ItemType Junction -Path (Join-Path $O $_.Name) -Target $_.FullName | Out-Null }
    else { Copy-Item -LiteralPath $_.FullName -Destination $O }
}
Copy-Item -LiteralPath (Join-Path $stage 'stage_outfits\index.json') -Destination $O -Force
Copy-Item -LiteralPath (Join-Path $I 'ArcadeMembers') -Destination (Join-Path $build 'ArcadeMembers') -Recurse
Copy-Item -LiteralPath (Join-Path $stage 'stage_members\members.json') -Destination (Join-Path $build 'ArcadeMembers') -Force
"set up data folders of $build"
