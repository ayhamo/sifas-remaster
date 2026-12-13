"""The effects the arcade's StageController starts by itself (not a gimmick row, not an outfit) -> ArcadeStages/_ctrl/efx/ for
ArcStageEffects.cs (switch -arcstage).

Traced (ll3.exe RVAs; notes/arcade_coverage/efx_more/NOTES.md 13, hooked with efx_more/hook/kirahook.cpp):
  AppealTimeController 1281c0 (chart channel 5 events): slot 9, the final appeal, calls 1282f0: Scorer +0xa0 >=
  s_CommonParam +0x11c and the clock has reached the appeal's frame -> 128350 kind 4 (sticky: 128350 refuses any change after
  4) -> StageController slot 14 (13ef60, vtable 72e700) -> 13f5c0: efx 4 (ef_004_kiraloop) from ef.pac, flags +0x48 = 0x8009,
  Start; no SetMatrix (the arcade origin), no colour; never stopped before the live ends.
Written into <out>/_ctrl/efx/: ef_004.efx, its textures and efx.json {"v":1,"effects":[...],"outfits":[]} (efx_export.export_effect).

usage: efx_ctrl_export.py <out dir>   (the ArcadeStages folder to stage from; never unity/Build)
Python: python -I -X utf8 tools/arcade/efx/efx_ctrl_export.py <out>
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [HERE]
import efx_export  # noqa: E402

IDS = [4]   # 13f5c0: r9d = 4 (the only efx the StageController loads by a constant id)


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 1
    out = os.path.join(argv[1], "_ctrl", "efx")
    assert "unity/build" not in os.path.abspath(out).replace("\\", "/").lower(), "never write into unity/Build"
    os.makedirs(out, exist_ok=True)
    effects = []
    for eid in IDS:
        e = efx_export.export_effect(out, eid)
        assert e is not None, "ef_%03d not in ef.pac" % eid
        effects.append(e)
    with open(os.path.join(out, "efx.json"), "w", encoding="utf-8") as f:
        json.dump(dict(v=1, effects=effects, outfits=[]), f, indent=1)
    print("%s: %d effects" % (out, len(effects)))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
