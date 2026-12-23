S="$(cygpath -m "$TEMP")/filehub-tests"
cd "$(git rev-parse --show-toplevel)"
export FILEHUB_INSTANCE=lane-zip FILEHUB_DATA="$S/data" FILEHUB_LIBRARY="$(cygpath -w "$PWD/FileHub-Library")" MSYS_NO_PATHCONV=1
EXE=src/FileHub/bin/Debug/net10.0-windows/win-x64/FileHub.exe
b() { dotnet build src/FileHub/FileHub.csproj -v q -nologo > $S/build.txt 2>&1; local c=$?; grep -E "error|warning" $S/build.txt | sort -u | cut -c1-300 | head -20; [ $c = 0 ] && ! grep -q ": warning" $S/build.txt; }
st() { rm -f $S/selftest.txt; "$EXE" --test --selftest "$S/selftest.txt" > /dev/null; echo "exit $?"; grep -E "FAIL|passed|stopped" $S/selftest.txt | cut -c1-2500; }
