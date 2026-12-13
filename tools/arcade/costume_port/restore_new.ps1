# Undo the "new costumes" install. Close SIFACMV.exe and the game first.
# Removes: d160 (c11-c19), d260 (c21-c22), d360 (c01-c09), d151-d156 (c11-c19), colour variants d303-d350 (c01-c09)
# and d405-d432 (c11-c19), their ui/member_card folders; restores the original common.pac and catalog.json.
$root = Split-Path $PSScriptRoot
$game = Join-Path $root 'Love Live! School idol festival ~after school ACTIVITY~'
$data = Join-Path $root 'viewer\SIFAC-MVViewer\data'
$new = @(160, 260, 360, 151, 152, 153, 155, 156, 303, 309, 323, 327, 350, 405, 407, 409, 414, 415, 432)

if (Test-Path "$game\common\common.pac.arcade") { Move-Item -Force "$game\common\common.pac.arcade" "$game\common\common.pac" }
if (Test-Path "$data\catalog.json.orig") { Move-Item -Force "$data\catalog.json.orig" "$data\catalog.json" }
foreach ($c in ((1..9) + (11..19) + @(21, 22))) {
    foreach ($d in $new) { Remove-Item -Recurse -Force -ErrorAction SilentlyContinue ("$game\chr\c{0:D2}\d{1:D3}" -f $c, $d) }
}
foreach ($d in $new) { Remove-Item -Recurse -Force -ErrorAction SilentlyContinue ("$game\ui\member_card\{0:D3}" -f $d) }
Write-Host 'Restored the original common.pac and catalog.json; removed the added costume and card-art folders.'
