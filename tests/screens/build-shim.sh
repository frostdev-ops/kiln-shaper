#!/usr/bin/env bash
# Builds the drawing library for Shaper's screen pictures (tests/ScreenPicturesTests.cs): Kiln's own offline UI preview
# (tools/ui-preview: real Dear ImGui and Kiln's real drawing code, drawn to pixels in memory) at the Kiln version Shaper
# builds against, plus shim_extra.cpp. No game file is read and nothing is written outside <out>. Three things in Kiln's
# preview are changed in the copy it builds from:
# - it always says that Kiln's own menu is open and has the mouse. Here no menu is open, and a window has the mouse only while
#   one that takes clicks is up (Kiln.Ui's own count), as in the game. Without this Shaper hides its side panel, the area, the
#   corners and everything it draws at the aim.
# - it takes no pictures made of pixels, which is how item pictures come.
# - its stand-in serif is Noto Serif as it is; here the copy narrowed to the game's text widths (game_width_fonts.py).
#   tests/screens/build-shim.sh <kiln repository> <out folder> [kiln tag]
# Linux or macOS. Where there is no Kiln repository, a folder with that version's files (the paths of git archive below) will do.
# SHAPER_SCREEN_FONTS: a folder with NotoSerif-{Regular,Bold,Italic,BoldItalic}.ttf, NotoSans-Regular.ttf and
# LiberationSans-{Regular,Bold}.ttf where the system has none (macOS). With the files of korean_letters.py in it too, Korean words
# have their letters.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
kiln=$1 out=$2 tag=${3:-v0.2.0-dev.33.7}
mkdir -p "$out"
so=$out/libshaper_screens.so
# the fonts by themselves: a new Korean letter needs no new library
shopt -s nullglob
letters=$(cat "$here/game_width_fonts.py" ${SHAPER_SCREEN_FONTS:+"$SHAPER_SCREEN_FONTS"/Korean-*.ttf} | sha256sum)
if [[ $(cat "$out/fonts/key" 2>/dev/null) != "$letters" ]]; then
  python3 -I "$here/game_width_fonts.py" "$out/fonts"
  echo "$letters" > "$out/fonts/key"
fi
shopt -u nullglob
key=$(cat "$here/shim_extra.cpp" "$here/build-shim.sh" <(echo "$tag $out ${SHAPER_SCREEN_FONTS:-}") | sha256sum)
if [[ -f $so && $(cat "$so.key" 2>/dev/null) == "$key" ]]; then echo "$so"; exit 0; fi
src=$(mktemp -d); trap 'rm -rf -- "$src"' EXIT
if [[ -e $kiln/.git ]]; then
  git -C "$kiln" archive "$tag" tools/ui-preview native/services native/core/abi native/third_party/imgui native/third_party/bc7enc native/third_party/stb | tar -x -C "$src"
else cp -R "$kiln/tools" "$kiln/native" "$src/"; fi
# change <file> <old text> <new text>: exactly one place, or stop
change() {
  python3 -I - "$@" <<'PY'
import pathlib, sys
p, old, new = pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3]
text = p.read_text()
if text.count(old) != 1: sys.exit(f"{p.name}: expected once, found {text.count(old)} times: {old}")
p.write_text(text.replace(old, new))
PY
}
shim=$src/tools/ui-preview/shim.cpp
change "$shim" 'uint64_t g_frame = 0;' 'uint64_t g_frame = 0;
uint32_t g_shaper_capture = 0;
void KILN_CALL p_set_capture(uint32_t n) { g_shaper_capture = n; }
KilnHandle KILN_CALL p_image_load_rgba(KilnOwner o, const uint8_t* rgba, uint32_t w, uint32_t h) { return kui::image_load_rgba(o, rgba, w, h); }
int32_t KILN_CALL p_image_state(KilnHandle h) { return kui::image_state(h); }'
change "$shim" 'out->menu_open = out->capturing = 1;' 'out->menu_open = 0, out->capturing = g_shaper_capture ? 1 : 0;'
change "$shim" 't.set_capture = &p_u32;' 't.set_capture = &p_set_capture;'
change "$shim" 't.image_load = &p_image_load;' 't.image_load = &p_image_load;
    t.image_load_rgba = &p_image_load_rgba;
    t.image_state = &p_image_state;'
change "$shim" 'f.capturing = 1;' 'f.capturing = menu_open || g_shaper_capture ? 1 : 0;'
change "$src/native/services/ui/tests/render_harness/placeholders.h" 'const char* dirs[] = {' "const char* dirs[] = {\"$out/fonts/StandIn-\", "
[[ -z ${SHAPER_SCREEN_FONTS:-} ]] || change "$shim" '{base_font, ' "{base_font, \"$out/fonts/Plain.ttf\", "
b=$src/obj; mkdir -p "$b"
whole=(-Wl,--no-undefined); [[ $(uname) != Darwin ]] || whole=() # macOS always asks for every name
im=$src/native/third_party/imgui ui=$src/native/services/ui
inc=(-I"$ui/tests/stubs" -I"$ui" -I"$src/native/core/abi" -I"$im" -I"$im/vulkan-headers/include" -I"$src/native/third_party"
     -I"$src/native/services" -I"$ui/tests/render_harness" -DVK_NO_PROTOTYPES)
objs=() pids=()
cc() {
  local s=$1 o=$b/$2.o; shift 2
  objs+=("$o")
  if ((${#pids[@]} >= 4)); then wait "${pids[0]}"; pids=("${pids[@]:1}"); fi
  c++ -std=c++20 -O2 -fPIC -w -c "$s" -o "$o" "$@" & pids+=($!)
}
for f in imgui imgui_draw imgui_tables imgui_widgets; do cc "$im/$f.cpp" "$f" -I"$im"; done
for f in bc7decomp rgbcx; do cc "$src/native/third_party/bc7enc/$f.cpp" "$f"; done
cc "$src/tools/ui-preview/shim.cpp" shim "${inc[@]}"
cc "$src/tools/ui-preview/theme_shim.cpp" theme_shim "${inc[@]}" -Dkiln_preview_theme_backdrop=kiln_preview_plate_backdrop
cc "$here/shim_extra.cpp" shim_extra "${inc[@]}"
for f in style theme game_art ui_scale render window_skin; do cc "$ui/$f.cpp" "ui-$f" "${inc[@]}"; done
for f in "$ui"/widgets*.cpp; do cc "$f" "ui-$(basename "$f" .cpp)" "${inc[@]}"; done
rc=0; for p in "${pids[@]}"; do wait "$p" || rc=1; done; ((rc == 0)) || exit 1
c++ -shared -pthread "${whole[@]}" "${objs[@]}" -lz -o "$so.$$"
mv "$so.$$" "$so"
echo "$key" > "$so.key"
echo "$so"
