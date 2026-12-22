#!/usr/bin/env bash
# Shaper's screens as pictures, without the game (tests/ScreenPicturesTests.cs says what is real in them):
#   tests/screens/pictures.sh <kiln repository> <out folder> [scenes, comma separated: 01,04,17] [language: ko]
# Writes <out>/now-*.png with a caption under each, and <out>/raw/ with the bare pictures and the measured windows.
# In Korean every scene comes at both sizes and its files end in -ko. Its letters: korean_letters.py.
# <kiln repository> can be a folder with its files (build-shim.sh). SHAPER_SCREEN_BUILD: where the library is kept (<out>/build).
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
kiln=$1 out=$2 scenes=${3:-} language=${4:-}
lib=$(bash "$here/build-shim.sh" "$kiln" "${SHAPER_SCREEN_BUILD:-$out/build}" | tail -1)
cd "$root"
dotnet build tests/KilnShaper.Tests.csproj -c Release -v quiet -nologo -clp:ErrorsOnly
rc=0 drawing=()
# the two screens beside each other: each is a process with its own files
for screen in "1920x1080 100" "1280x720 140"; do
  read -r size text <<<"$screen"
  SHAPER_SCREEN_PICTURES=$out SHAPER_SCREEN_LIB=$lib SHAPER_SCREEN_SIZE=$size SHAPER_SCREEN_TEXT=$text SHAPER_SCREEN_SCENES=$scenes SHAPER_SCREEN_LANGUAGE=$language \
    dotnet test tests/KilnShaper.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~ScreenPicturesTests" &
  drawing+=($!)
done
for one in "${drawing[@]}"; do wait "$one" || rc=$?; done
python3 -I "$here/captions.py" "$out"
exit $rc
