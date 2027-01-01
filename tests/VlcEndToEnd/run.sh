#!/usr/bin/env bash
# Runs the VLCLR sample plugins inside a real VLC 4 on this machine.
#
# Publishes GaussianBlur, Yadif, VideoOverlay, SubtitleRenderer, McpRemote,
# Gain, MuLaw and Y4mDemux with Native AOT for the host, checks their VLC entry points, then runs
# generated I420 clips and WAV tones through each filter:
#   - dotnet_gaussianblur must give the output of VLC's own gaussianblur on
#     every frame (VLC transcodes the clip through each filter, twice),
#   - dotnet_yadif must give the output of VLC's deinterlace filter in yadif
#     mode on every frame of an interlaced clip, the same way,
#   - dotnet_gain must give the output of VLC's gain audio filter on every
#     sample of a stereo and a 5.1 tone,
#   - dotnet_mulaw must give the output of VLC's g711 decoder on every sample,
#   - dotnet_y4m must give the output of VLC's rawvid demuxer on every frame,
#     from the start and after a seek,
#   - dotnet_overlay must process every frame and change the picture,
#   - dotnet_subtitle must render the subtitles,
#   - no video or audio filter may allocate on the managed heap per frame after its
#     warm-up (the plugins are built with VLCLRFrameAllocationCheck, which
#     logs what the frames allocated when a filter closes),
#   - dotnet_mcp must answer each of its MCP tools as expected
#     (mcp-check.py), and stop with VLC,
#   - tests/PackagePlugin, built from the NuGet package of src/VLCLR alone,
#     must give the output of VLC's invert filter,
#   - the zero-mode samples (samples/Zero, no .NET runtime), built where
#     Zero C# builds libraries (Linux x64 and arm64, macOS arm64, Windows
#     x64): zero_gaussianblur, zero_yadif and zero_gain must give VLC's output
#     too.
# A struct layout that does not match the platform ABI makes these fail
# (the filter refuses the formats it is given, or reads garbage).
#
# Usage: tests/VlcEndToEnd/run.sh <vlc-executable> [work-dir]
# The executable must start as is: set LD_LIBRARY_PATH or similar first.
# The zero-mode samples link with libvlccore: lib/libvlccore.lib on Windows,
# elsewhere VLC_CORE_LIBRARY, or the first libvlccore.so or .dylib found next
# to the executable (download-vlc.sh's layout).
# PYTHON overrides the Python 3 interpreter (default: python3).
set -euo pipefail

if [ $# -lt 1 ]; then
    sed -n '2,15p' "$0" >&2
    exit 2
fi
vlc="$1"
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
work="${2:-$repo/artifacts/vlc-e2e}"
python="${PYTHON:-python3}"
width=320
height=240
failures=0

rm -rf "$work"
mkdir -p "$work/plugins" "$work/out"
# Absolute: NuGet resolves a relative folder from the project it restores.
work="$(cd "$work" && pwd)"

fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}

native_path() {
    if command -v cygpath > /dev/null; then cygpath -w "$1"; else echo "$1"; fi
}

# A path inside a --sout chain, where backslashes are escapes.
sout_path() {
    if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi
}

case "$(uname -s)" in
    Linux) library_suffix=so ;;
    Darwin) library_suffix=dylib ;;
    *) library_suffix=dll ;;
esac

echo "== Publishing plugins"
for sample in GaussianBlur Yadif VideoOverlay SubtitleRenderer McpRemote Gain MuLaw Y4mDemux; do
    dotnet publish "$repo/samples/$sample" -c Release -o "$work/plugins/$sample" --nologo -v quiet \
        -p:VLCLRFrameAllocationCheck=true \
        > "$work/publish-$sample.log" 2>&1 \
        || { grep -E ' error ' "$work/publish-$sample.log" | sort -u; fail "publishing $sample"; continue; }
    plugin="$(find "$work/plugins/$sample" -maxdepth 1 -name "lib*_plugin.$library_suffix" | head -n 1)"
    if [ -z "$plugin" ]; then
        fail "$sample: no lib*_plugin.$library_suffix in the publish output"
        continue
    fi
    echo "   $(basename "$plugin")"
    case "$library_suffix" in
        so) exports="$(nm -D --defined-only "$plugin")" ;;
        dylib) exports="$(nm -gU "$plugin" | sed 's/ _/ /')" ;;
        *) exports="" ;;
    esac
    if [ -n "$exports" ]; then
        for symbol in vlc_entry vlc_entry_api_version vlc_entry_copyright; do
            grep -qw "$symbol" <<< "$exports" || fail "$sample: missing export $symbol"
        done
    fi
done

echo "== Publishing a plugin from the NuGet package"
# The package is restored to the work folder, everything else from the usual one.
packages="$(dotnet nuget locals global-packages --list | sed 's/^[^:]*: *//' | tr -d '\r')"
dotnet pack "$repo/src/VLCLR" -c Release -p:Version=0.0.0-e2e -o "$work/package" --nologo -v quiet \
    > "$work/publish-package.log" 2>&1 \
    && cp -R "$repo/tests/PackagePlugin" "$work/PackagePlugin" \
    && rm -rf "$work/PackagePlugin/bin" "$work/PackagePlugin/obj" \
    && dotnet publish "$work/PackagePlugin" -c Release --use-current-runtime -o "$work/plugins/PackagePlugin" --nologo -v quiet \
        -p:VLCLRFrameAllocationCheck=true \
        -p:RestoreAdditionalProjectSources="$(native_path "$work/package")" \
        -p:RestorePackagesPath="$(native_path "$work/package/restored")" -p:RestoreFallbackFolders="$packages" \
        >> "$work/publish-package.log" 2>&1 \
    || { grep -E 'error|warn' "$work/publish-package.log" | sort -u; fail "publishing tests/PackagePlugin"; }
ls "$work/plugins/PackagePlugin/"lib*_plugin.$library_suffix > /dev/null 2>&1 || fail "no plugin from the package"

# Zero C# builds libraries for these systems only.
case "$(uname -s)-$(uname -m)" in
    Linux-x86_64 | Linux-aarch64 | Darwin-arm64 | MINGW*-x86_64 | MSYS*-x86_64 | CYGWIN*-x86_64) zero=yes ;;
    *) zero="" ;;
esac
if [ -n "$zero" ]; then
    echo "== Building the zero-mode plugins"
    vlccore="${VLC_CORE_LIBRARY:-}"
    if [ -z "$vlccore" ] && [ "$library_suffix" != dll ]; then
        vlccore="$(find "$(dirname "$vlc")" -name "libvlccore.$library_suffix*" \( -type f -o -type l \) | sort | head -n 1)"
        [ -n "$vlccore" ] || fail "no libvlccore.$library_suffix next to $vlc: set VLC_CORE_LIBRARY"
    fi
    # Absolute: MSBuild resolves a relative path from the project's folder.
    [ -z "$vlccore" ] || vlccore="$(cd "$(dirname "$vlccore")" && pwd)/$(basename "$vlccore")"
    for sample in Gain GaussianBlur Yadif; do
        project="$repo/samples/Zero/$sample"
        rm -rf "$project/bin" "$project/obj"
        dotnet build "$project" -c Release --nologo -v quiet ${vlccore:+"-p:VlcCoreLibrary=$(native_path "$vlccore")"} \
            > "$work/build-zero-$sample.log" 2>&1 \
            || { grep -E ' error ' "$work/build-zero-$sample.log" | sort -u; fail "building samples/Zero/$sample"; continue; }
        plugin="$(find "$project/bin/Release" -path '*/native/*' -name "lib*_plugin.$library_suffix" | head -n 1)"
        if [ -z "$plugin" ]; then
            fail "samples/Zero/$sample: no lib*_plugin.$library_suffix in the build output"
            continue
        fi
        mkdir -p "$work/plugins/Zero$sample"
        cp "$plugin" "$work/plugins/Zero$sample/"
        echo "   $(basename "$plugin"): $(wc -c < "$plugin" | tr -d ' ') bytes"
        case "$library_suffix" in
            so) exports="$(nm -D --defined-only "$plugin")" ;;
            dylib) exports="$(nm -gU "$plugin" | sed 's/ _/ /')" ;;
            *) exports="" ;;
        esac
        if [ -n "$exports" ]; then
            for symbol in vlc_entry vlc_entry_api_version vlc_entry_copyright; do
                grep -qw "$symbol" <<< "$exports" || fail "samples/Zero/$sample: missing export $symbol"
            done
        fi
    done
fi

clip="$work/clip.y4m"
"$python" -I "$here/make-y4m.py" "$clip" $width $height 25
subtitles="$work/clip.srt"
printf '1\n00:00:00,000 --> 00:00:10,000\nVLCLR end-to-end\n' > "$subtitles"

# run_vlc NAME OPTIONS...: runs VLC on the clip, logging to out/NAME.log.
# Audio is off, unless the caller sets audio_option (empty to leave it on).
run_vlc() {
    local name="$1"
    shift
    # The launcher turns the media library on. It and preparsing run in
    # vlc-preparser child processes, which the macOS arm64 nightly fails to
    # spawn; the test needs neither.
    VLC_PLUGIN_PATH="$(native_path "$work/plugins")" "$vlc" -I dummy --ignore-config --no-plugins-cache \
        --no-media-library --no-auto-preparse ${audio_option-"--no-audio"} -vv "$@" > "$work/out/$name.log" 2>&1 &
    local pid=$!
    (sleep 120 && kill -9 "$pid" 2> /dev/null) &
    local watchdog=$!
    local status=0
    wait "$pid" || status=$?
    kill "$watchdog" 2> /dev/null || true
    [ "$status" -eq 0 ] || fail "$name: VLC exited with status $status (see $work/out/$name.log)"
}

# play NAME CHAIN [OPTIONS...]: plays the clip through the video filter chain,
# snapshot of the last frame in out/NAME/f.png.
play() {
    local name="$1" chain="$2"
    shift 2
    local out="$work/out/$name"
    mkdir -p "$out"
    run_vlc "$name" --vout=vdummy --video-filter="$chain" \
        --scene-format=png --scene-path="$(native_path "$out")" --scene-prefix=f --scene-ratio=1 --scene-replace \
        --play-and-exit "$@" "$(native_path "$clip")"
    [ -f "$out/f.png" ] || fail "$name: no snapshot written"
}

# transcode NAME FILTER [OPTIONS...]: every frame of the clip through the
# video filter (none if empty), as raw I420 in out/NAME.yuv. Transcoding
# follows no clock, so no frame is dropped; the subtitles next to the clip
# stay out of the file.
transcode() {
    local name="$1" filter="$2"
    shift 2
    local out="$work/out/$name.yuv"
    run_vlc "$name" --no-sout-spu --no-sout-audio "$@" "$(native_path "$clip")" \
        --sout "#transcode{vcodec=I420${filter:+,vfilter=$filter}}:std{access=file,mux=dummy,dst=\"$(sout_path "$out")\"}" \
        vlc://quit
    [ -s "$out" ] || fail "$name: no frames written"
}

expect_log() {
    grep -aqE "$2" "$work/out/$1.log" || fail "$1: $3 (see $work/out/$1.log)"
}

# parity NAME VLC_FILTER DOTNET_FILTER VLC_OPTION DOTNET_OPTION [FRAMEDIFF
# OPTIONS...]: the ported filter must give the output of VLC's on every frame
# of the clip, and change it (out/$unfiltered.yuv is the clip unfiltered).
# Each runs twice:
# values that change between two runs of VLC's filter (a read of
# uninitialized padding) are left out of the comparison; any that change
# between two runs of the ported filter fail it.
parity() {
    local name="$1" vlc_filter="$2" dotnet_filter="$3" vlc_option="$4" dotnet_option="$5" run
    shift 5
    for run in 1 2; do
        transcode "$name-vlc-$run" "$vlc_filter" $vlc_option
        transcode "$name-dotnet-$run" "$dotnet_filter" $dotnet_option
    done
    expect_log "$name-vlc-1" "using video filter module \"$vlc_filter\"" "VLC's filter did not open"
    expect_log "$name-dotnet-1" 'Filter [A-Za-z]+ initialized successfully' "filter did not open"
    local out="$work/out/$name" result status=0
    "$python" -I "$here/framediff.py" $width $height "$work/out/$unfiltered.yuv" "$out-dotnet-1.yuv" \
        --expect-different > /dev/null || fail "$name: $dotnet_filter left the video unchanged"
    result="$("$python" -I "$here/framediff.py" $width $height "$out-vlc-1.yuv" "$out-dotnet-1.yuv" \
        --again "$out-vlc-2.yuv" "$out-dotnet-2.yuv" "$@")" || status=$?
    echo "   $name: $result"
    [ "$status" -eq 0 ] || fail "$name: $dotnet_filter does not give the output of VLC's $vlc_filter"
}

# zero_parity NAME ZERO_FILTER ZERO_OPTION [FRAMEDIFF OPTIONS...]: after
# parity NAME, the zero-mode filter must give the output of VLC's filter in
# both of that run's VLC transcodes. Zero-mode plugins log nothing: VLC's
# "using video filter module" line shows it opened.
zero_parity() {
    local name="$1" zero_filter="$2" zero_option="$3" run
    shift 3
    [ -n "$zero" ] || return 0
    for run in 1 2; do
        transcode "$name-zero-$run" "$zero_filter" $zero_option
    done
    expect_log "$name-zero-1" "using video filter module \"$zero_filter\"" "filter did not open"
    local out="$work/out/$name" result status=0
    result="$("$python" -I "$here/framediff.py" $width $height "$out-vlc-1.yuv" "$out-zero-1.yuv" \
        --again "$out-vlc-2.yuv" "$out-zero-2.yuv" "$@")" || status=$?
    echo "   $name (zero): $result"
    [ "$status" -eq 0 ] || fail "$name: $zero_filter does not give the output of VLC's filter"
}

echo "== Comparing the ported filters with VLC's in $("$vlc" --version 2> /dev/null | head -n 1 || echo VLC)"
transcode unfiltered ""
unfiltered=unfiltered

# dotnet_gaussianblur's sigma defaults to 2: this run also checks that a
# float config default reaches VLC.
parity blur-2 gaussianblur dotnet_gaussianblur --gaussianblur-sigma=2 ""
expect_log blur-2-dotnet-1 'distribution is 13 pixels wide' "the sigma default (a float config value) did not reach VLC"
parity blur-0.5 gaussianblur dotnet_gaussianblur --gaussianblur-sigma=0.5 --dotnet-gaussianblur-sigma=0.5
parity blur-6 gaussianblur dotnet_gaussianblur --gaussianblur-sigma=6 --dotnet-gaussianblur-sigma=6
# Without the option, blur-2 also checks zero_gaussianblur's sigma default.
zero_parity blur-2 zero_gaussianblur ""
zero_parity blur-0.5 zero_gaussianblur --zero-gaussianblur-sigma=0.5
zero_parity blur-6 zero_gaussianblur --zero-gaussianblur-sigma=6

# Yadif on a moving, interlaced clip: VLC's first picture is X's, the
# second is dropped, then each output is yadif's of the previous input.
# Yadif reads three samples past each end of the lines it rebuilds, in the
# picture padding: those columns are left out.
progressive_clip="$clip"
clip="$work/interlaced.y4m"
"$python" -I "$here/make-y4m.py" "$clip" $width $height 25 interlaced
transcode unfiltered-interlaced ""
unfiltered=unfiltered-interlaced
parity yadif deinterlace dotnet_yadif --sout-deinterlace-mode=yadif "" --skip-edges 3
expect_log yadif-vlc-1 'using yadif deinterlace method' "VLC's deinterlace filter did not use yadif"
zero_parity yadif zero_yadif "" --skip-edges 3
clip="$progressive_clip"

echo "== Comparing the ported audio filters with VLC's"
# transcode_audio NAME TONE FILTER [OPTIONS...]: the tone through the audio
# filter (none if empty), as 32-bit float in out/NAME.wav; no video.
# transcode_options adds to the transcode{} options (e.g. channels=2).
transcode_audio() {
    local name="$1" tone="$2" filter="$3" audio_option=""
    shift 3
    local out="$work/out/$name.wav"
    run_vlc "$name" --no-video "$@" "$(native_path "$tone")"         --sout "#transcode{acodec=f32l${transcode_options:+,$transcode_options}${filter:+,afilter=$filter}}:std{access=file,mux=wav,dst=\"$(sout_path "$out")\"}"         vlc://quit
    [ -s "$out" ] || fail "$name: no samples written"
}

# audio_parity NAME TONE VLC_FILTER DOTNET_FILTER VLC_OPTION DOTNET_OPTION:
# the ported filter must give the samples of VLC's, and change the tone.
audio_parity() {
    local name="$1" tone="$2" vlc_filter="$3" dotnet_filter="$4" vlc_option="$5" dotnet_option="$6"
    local out="$work/out/$name" result status=0
    transcode_audio "$name-none" "$tone" ""
    transcode_audio "$name-vlc" "$tone" "$vlc_filter" $vlc_option
    transcode_audio "$name-dotnet" "$tone" "$dotnet_filter" $dotnet_option
    expect_log "$name-vlc" "using audio filter module \"$vlc_filter\"" "VLC's filter did not open"
    expect_log "$name-dotnet" 'Filter [A-Za-z]+ initialized successfully' "filter did not open"
    "$python" -I "$here/wavdiff.py" "$out-none.wav" "$out-dotnet.wav" --expect-different > /dev/null         || fail "$name: $dotnet_filter left the samples unchanged"
    result="$("$python" -I "$here/wavdiff.py" "$out-vlc.wav" "$out-dotnet.wav")" || status=$?
    echo "   $name: $result"
    [ "$status" -eq 0 ] || fail "$name: $dotnet_filter does not give the output of VLC's $vlc_filter"
}

# zero_audio_parity NAME TONE ZERO_FILTER ZERO_OPTION: after audio_parity
# NAME on the same tone, the zero-mode filter must give the samples of VLC's,
# and change the tone.
zero_audio_parity() {
    local name="$1" tone="$2" zero_filter="$3" zero_option="$4"
    [ -n "$zero" ] || return 0
    local out="$work/out/$name" result status=0
    transcode_audio "$name-zero" "$tone" "$zero_filter" $zero_option
    expect_log "$name-zero" "using audio filter module \"$zero_filter\"" "filter did not open"
    "$python" -I "$here/wavdiff.py" "$out-none.wav" "$out-zero.wav" --expect-different > /dev/null \
        || fail "$name: $zero_filter left the samples unchanged"
    result="$("$python" -I "$here/wavdiff.py" "$out-vlc.wav" "$out-zero.wav")" || status=$?
    echo "   $name (zero): $result"
    [ "$status" -eq 0 ] || fail "$name: $zero_filter does not give the output of VLC's filter"
}

stereo_tone="$work/stereo.wav"
surround_tone="$work/surround.wav"
"$python" -I "$here/make-wav.py" "$stereo_tone" stereo
"$python" -I "$here/make-wav.py" "$surround_tone" 5.1
audio_parity gain-stereo "$stereo_tone" gain dotnet_gain --gain-value=0.5 --dotnet-gain-value=0.5
audio_parity gain-5.1 "$surround_tone" gain dotnet_gain --gain-value=1.7 --dotnet-gain-value=1.7
expect_log gain-5.1-dotnet 'Format: 48000 Hz, 6 to 6 channels' "the filter did not get the 6 channels"
# VLC proposes the layout of what follows the filters: the encoder's here.
expect_log gain-5.1-dotnet '6 to 6 channels \(6 proposed\)' "the filter was not proposed the encoder's 6 channels"
transcode_options=channels=2 transcode_audio gain-5.1-to-stereo "$surround_tone" dotnet_gain
expect_log gain-5.1-to-stereo '6 to 6 channels \(2 proposed\)' "the filter was not proposed the encoder's stereo"
# The gain defaults to 1 (a float config default): the tone comes out as it went in.
transcode_audio gain-default "$stereo_tone" dotnet_gain
"$python" -I "$here/wavdiff.py" "$work/out/gain-stereo-none.wav" "$work/out/gain-default.wav" > /dev/null     || fail "gain-default: the gain default (a float config value) did not reach VLC"
zero_audio_parity gain-stereo "$stereo_tone" zero_gain --zero-gain-value=0.5
zero_audio_parity gain-5.1 "$surround_tone" zero_gain --zero-gain-value=1.7
if [ -n "$zero" ]; then
    transcode_audio gain-default-zero "$stereo_tone" zero_gain
    "$python" -I "$here/wavdiff.py" "$work/out/gain-stereo-none.wav" "$work/out/gain-default-zero.wav" > /dev/null \
        || fail "gain-default-zero: zero_gain's default (a float config value) did not reach VLC"
fi

echo "== Comparing the plugin built from the package with VLC's"
parity invert invert my_filter "" ""
expect_log invert-dotnet-1 'Made for VLC [0-9a-f]{8}, running in [0-9].*-g[0-9a-f]{7}' "VLC's version is not known"

echo "== Comparing the audio decoder with VLC's"
mulaw_tone="$work/mulaw.wav"
"$python" -I "$here/make-wav.py" "$mulaw_tone" mulaw
transcode_audio mulaw-vlc "$mulaw_tone" "" --codec=g711
transcode_audio mulaw-dotnet "$mulaw_tone" "" --codec=dotnet_mulaw
expect_log mulaw-vlc 'using audio decoder module "g711"' "VLC's decoder did not open"
expect_log mulaw-dotnet 'using audio decoder module "dotnet_mulaw"' "decoder did not open"
status=0
result="$("$python" -I "$here/wavdiff.py" "$work/out/mulaw-vlc.wav" "$work/out/mulaw-dotnet.wav")" || status=$?
echo "   mulaw: $result"
[ "$status" -eq 0 ] || fail "mulaw: dotnet_mulaw does not give the output of VLC's g711"

echo "== Comparing the demuxer with VLC's"
progressive_clip="$clip"
clip="$work/interlaced.y4m" # every frame is different
# rawvid refuses a Y4M file without --rawvid-fps: unset, it overwrites the rate of the header.
for start in 0 0.4; do
    transcode "y4m-vlc-$start" "" --demux=rawvid --rawvid-fps=25/1 --start-time=$start
    transcode "y4m-dotnet-$start" "" --demux=dotnet_y4m --start-time=$start
    expect_log "y4m-vlc-$start" 'using demux module "rawvid"' "VLC's demuxer did not open"
    expect_log "y4m-dotnet-$start" 'using demux module "dotnet_y4m"' "demuxer did not open"
    cmp "$work/out/y4m-vlc-$start.yuv" "$work/out/y4m-dotnet-$start.yuv" \
        || fail "y4m: dotnet_y4m does not give the output of VLC's rawvid from $start s"
done
# The seek must have skipped frames.
[ "$(wc -c < "$work/out/y4m-dotnet-0.4.yuv")" -lt "$(wc -c < "$work/out/y4m-dotnet-0.yuv")" ] || fail "y4m: did not seek"
echo "   y4m: same frames, from the start and after a seek"
clip="$progressive_clip"

echo "== Playing the clip"
play original "scene"

play dotnet-overlay "dotnet_overlay:scene"
expect_log dotnet-overlay 'Filter VideoOverlayFilter initialized successfully' "filter did not open"
expect_log dotnet-overlay 'processed [1-9][0-9]* frames' "filter processed no frames"
expect_log dotnet-overlay 'opacity=1\.00' "the opacity default (a float config value) did not reach VLC"
if [ -f "$work/out/dotnet-overlay/f.png" ]; then
    "$python" -I "$here/pngdiff.py" "$work/out/original/f.png" "$work/out/dotnet-overlay/f.png" \
        --expect-different > /dev/null || fail "dotnet_overlay left the picture unchanged"
fi

play dotnet-subtitle "scene" --text-renderer=dotnet_subtitle --sub-file="$(native_path "$subtitles")"
expect_log dotnet-subtitle 'Renderer SubtitleTextRenderer initialized successfully' "renderer did not open"
expect_log dotnet-subtitle 'rendered [1-9][0-9]* subtitles' "renderer rendered nothing"

echo "== Per-frame allocations"
expect_log blur-2-dotnet-1 'GaussianBlurPlugin: Frame allocations: none in [1-9]' "allocations were not measured"
expect_log yadif-dotnet-1 'YadifPlugin: Frame allocations: none in [1-9]' "allocations were not measured"
expect_log dotnet-overlay 'VideoOverlayFilter: Frame allocations: none in [1-9]' "allocations were not measured"
expect_log gain-stereo-dotnet 'GainPlugin: Frame allocations: none in [1-9]' "allocations were not measured"
expect_log mulaw-dotnet 'MuLawDecoder: Frame allocations: none in [1-9]' "allocations were not measured"
expect_log y4m-dotnet-0 'Y4mDemuxer: Frame allocations: none in [1-9]' "allocations were not measured"
# Any filter, decoder or demuxer, in any run above, whose frames allocated.
while IFS= read -r line; do
    fail "${line#*\[VLCLR\] }"
done < <(grep -ahE '\[VLCLR\] [A-Za-z0-9_]+: Frame allocations: [0-9]+ bytes' "$work"/out/*.log | grep -v ' renders ' | sort -u)

echo "== Controlling VLC over MCP"
# dotnet_mcp serves VLC's player as MCP tools; mcp-check.py calls each one as
# an agent would, on a tone with subtitles next to it. On Linux, VLC's ALSA
# output on the null device has a (software) volume, so the volume is checked;
# other runners may have no audio device, and it is checked only when VLC
# finds an output with a volume.
mcp="$work/mcp"
"$python" -I "$here/mcp-check.py" media "$(native_path "$mcp")"
case "$library_suffix" in
    so) audio=(--aout=alsa --alsa-audio-device=null); volume=required ;;
    *) audio=(); volume=optional ;;
esac
port=18765
VLC_PLUGIN_PATH="$(native_path "$work/plugins")" "$vlc" -I dummy --extraintf=dotnet_mcp --mcp-port=$port \
    --ignore-config --no-plugins-cache --no-media-library --no-auto-preparse --vout=vdummy ${audio[@]+"${audio[@]}"} \
    --play-and-exit -vv > "$work/out/mcp.log" 2>&1 &
vlc_pid=$!
(sleep 120 && kill -9 "$vlc_pid" 2> /dev/null) &
watchdog=$!
# VLC exits once the tone has played; after a failure the tone may not play.
"$python" -I "$here/mcp-check.py" check "http://127.0.0.1:$port/mcp" "$(native_path "$mcp")" --volume $volume \
    || { fail "mcp: a tool did not answer as expected (see $work/out/mcp.log)"; kill "$vlc_pid" 2> /dev/null || true; }
status=0
wait "$vlc_pid" || status=$?
kill "$watchdog" 2> /dev/null || true
[ "$status" -eq 0 ] || fail "mcp: VLC exited with status $status (see $work/out/mcp.log)"
expect_log mcp '\[McpRemote\] MCP server on' "the MCP server did not start"
expect_log mcp '\[McpRemote\] MCP server stopped' "the MCP server did not stop with VLC"

if [ "$failures" -ne 0 ]; then
    echo "== $failures check(s) failed; logs and snapshots in $work"
    exit 1
fi
echo "== All VLC end-to-end checks passed"
