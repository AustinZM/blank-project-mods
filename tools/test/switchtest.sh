# Every way between the three newest versions, on the test copy: each switch must leave the same Game folder as a
# fresh install of that version, and Restore the original. Give a scratch folder and the clean copy's snapshot
# (snap.py), then the versions, newest first, then one older than those.
#     bash tools/test/switchtest.sh <scratch> <clean.json> 0.3.11 0.3.10 0.3.9 0.3.8
cd "$(dirname "$0")/../.."; W="$1"; CLEAN="$2"; A=$3; B=$4; D=$5; OLD=$6
C="C:/Claude Workspace/BP Mod Test/Blank Project Launcher"; mkdir -p "$W"; rm -f "$W"/game-*.json
python -I tools/test/rangeserver.py 2>/dev/null & SRV=$!; trap 'kill $SRV' EXIT; sleep 1
t(){ powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/test/modtest.ps1 -Mode $1 -Version $2 2>&1 | tail -3; }
same(){ python -I tools/test/modcheck.py $1 "$C"; echo "  Game folder: $(python -I tools/test/snap.py "$C/Game" "$W/game-$1.json")"; grep -o '"ModVersion":"[^"]*"' "$C/Mod Backup/install-state.json"; }
restore(){ t restore $A; echo "  whole copy: $(python -I tools/test/snap.py "$C" "$CLEAN")"; }
echo "clean start: $(python -I tools/test/snap.py "$C" "$CLEAN")"
for v in $A $B $D; do echo "# fresh $v"; t installsmall $v; same $v; restore; done
echo "# fresh $OLD, then $B"; t installsmall $OLD; t update $B; same $B
for v in $D $A $D $B $A $B; do echo "# to $v"; t update $v; same $v; done
echo "# repair $B: one file damaged, one deleted"
f=$(python -I -c "import json,sys;s=json.load(open(sys.argv[1]));print(s['Added'][0]);print(s['Replaced'][0])" "$C/Mod Backup/install-state.json" | tr -d '\r')
echo "$f" | sed -n 1p | while read -r p; do rm "$C/Game/$p"; done; echo "$f" | sed -n 2p | while read -r p; do printf 'x' | dd of="$C/Game/$p" bs=1 seek=100 conv=notrunc 2>/dev/null; done
echo "  before: $(python -I tools/test/modcheck.py $B "$C")"; t update $B; same $B
restore; echo finished
