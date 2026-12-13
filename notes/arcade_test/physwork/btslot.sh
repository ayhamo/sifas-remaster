# Player slots (user-approved 2026-11-25 for two; third added 2026-11-26 with the machine at 43% CPU / 16% GPU under four players):
# frame-based renders / shots / dumps / gate runs may run three at a time.
# Source this file, then:  bt_take   (blocks until bt.lock, bt2.lock or bt3.lock is free; sets BT_SLOT)   ...run...   bt_release
# Timing runs (perf_run.sh, anything reporting ms) must hold ALL slots: bt_take_all ... bt_release_all.
BT_DIR=/d/Programs/Projects/sifas-remaster-dev/notes/arcade_test   # slots = _lock.1 .. _lock.10 (rules 2026-11-28: free RAM >= 3.2 GB, CPU < 90%, free commit >= 20 GB); the old .worktrees/saintsnow bt*.lock dir is gone
bt_take() { local _bt_i; while :; do for _bt_i in 1 2 3 4 5 6 7 8 9 10; do [ "$(powershell -NoProfile -Command '$m=[int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1024); $v=[int]((Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory/1024); $c=(Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average; if ($m -ge 3277 -and $c -lt 90 -and $v -ge 20480) {1} else {0}' | tr -d '')" = 1 ] || break
  mkdir "$BT_DIR/_lock.$_bt_i" 2>/dev/null && { BT_SLOT=$BT_DIR/_lock.$_bt_i; _bt_trap bt_release; return 0; }; done; sleep 5; done; }
# a script killed (interrupt, TERM) between bt_take and bt_release releases its slot: an EXIT trap, unless the caller has its own
_bt_trap() { [ -n "$(trap -p EXIT)" ] || trap "$1" EXIT; }
bt_release() { [ -n "$BT_SLOT" ] && rmdir "$BT_SLOT" 2>/dev/null; BT_SLOT=; }
bt_take_all() { local _bt_i; for _bt_i in 1 2 3 4 5 6 7 8 9 10; do until mkdir "$BT_DIR/_lock.$_bt_i" 2>/dev/null; do sleep 5; done; done; _bt_trap bt_release_all; }
bt_release_all() { local _bt_i; for _bt_i in 1 2 3 4 5 6 7 8 9 10; do rmdir "$BT_DIR/_lock.$_bt_i" 2>/dev/null; done; }
