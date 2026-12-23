. "$(dirname "$0")/zip-env.sh"
U="$(cygpath -w "$TEMP")\filehub-tests\ui"
lz() { python -c "
import zipfile,sys;z=zipfile.ZipFile(sys.argv[1]);print([ (i.filename) for i in z.infolist()], z.testzip())" "$1"; }
lg() { grep -h "Test pane files\|Test undo\|Slow folder\|List changed\|ERROR\|WARN\| E \| W " $S/data/logs/*.log | tail -${1:-6} | cut -c1-330; }
