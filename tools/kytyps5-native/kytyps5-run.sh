#!/bin/bash
# Plays a PS5 game in KytyPS5-Native from a Steam shortcut (the Decky plugin adds them).
# Usage (Steam launch options): kytyps5-run.sh "<game folder or .zar>" [--keep-steam] [--console-language=<0-29>]
#                                [--addcont-dir=<folder>]
#        (the launcher's Run): kytyps5-run.sh "<game>" --launcher -- <the emulator's arguments, --game included>
#
# --launcher: started from the launcher window. The game gets what a Steam shortcut gives it (the title defaults, the
# env file, the in-game menu's last choices, the patch file, HLX's setup) with the launcher's own settings (screen,
# present mode, add-ons, cheats) as the launcher passes them; Steam, Decky and the videos are left alone, and the game
# runs from the launcher's folder, where its saves are. Without it the launcher ran the emulator directly and the game
# started without any of the former.
#
# By default Steam is unloaded while the game runs: Steam and its web helpers hold 2-3 GB of RAM that a
# big PS5 game needs (Gran Turismo 7 uses ~12.6 of 14.8 GB). It comes back on any exit. --keep-steam
# leaves Steam running (enough for smaller games; its overlay and menu stay).
# With Steam unloaded, Decky's plugins are turned off too, through Decky's own disable call (the one its
# plugin menu makes), and back on when the game is left: kytyps5-decky.py. ~/.config/KytyPS5-Native/keep-plugins
# lists plugin names to leave on (one a line; * leaves them all on). KytyPS5-Native itself always stays on.
# ~/.config/KytyPS5-Native/boot.webm plays before the game and exit.webm when the game is left from the
# in-game menu (PS button). A missing file plays nothing. Games run in HDR when gamescope outputs it;
# ~/.config/KytyPS5-Native/sdr (the plugin's HDR toggle turned off) keeps them in SDR.
# ~/.config/KytyPS5-Native/addcont/<title id> lists the game's add-ons (DLC and licences), a line each:
# <label> or <label>=<folder with its data>; a # starts a comment. A game can wait for one of them
# forever (Ghost of Yotei stays on a black loading screen without its two).
# <game folder>/addcont: a folder of add-on packages (each with its sce_sys/param.json), passed as
# --addcont-dir, the way the launcher's add-ons folder setting does. A .zar cannot hold one the emulator
# sees: --addcont-dir=<folder> names it (kytyps5-steam-sync writes the addcont folder of a folder named
# as the .zar without .zar, beside it).
# ~/.config/KytyPS5-Native/present-mode/<title id> holds the game's present mode while it is not Kyty's
# default (Mailbox): the word Fifo or Immediate on its first line. The plugin's game page writes it.
# ~/.config/KytyPS5-Native/vblank/<title id> and ~/.config/KytyPS5-Native/vblank-default hold the refresh
# rate Kyty gives the game, in Hz (--vblank-frequency, 30 to 360; Kyty's default is 60). The game's file wins
# over the global one. The plugin writes them.
# ~/.config/KytyPS5-Native/audio/<title id> and ~/.config/KytyPS5-Native/audio-default hold the audio
# output's channels (KYTY_AUDIO_CHANNELS): 2, 6 or 8, or auto for what the device reports. The game's
# file wins over the global one. The plugin writes them.
# ~/.config/KytyPS5-Native/hdr/<title id> holds on or off: the game's HDR, over the plugin's switch for all
# games ($CONFIG/sdr). The plugin's game page writes it.
# Saves: ~/.local/share/KytyPS5-Native/data. Log: ~/.local/share/KytyPS5-Native/logs/<title id>.log
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
EMU=$HERE/kyty_emulator
GAME=${1:?game folder}
KEEP_STEAM=0
LAUNCHER=0
LAUNCHER_ARGS=()
LANGUAGE_ARGS=
ADDCONT_DIRS=()
rest=0
for arg in "${@:2}"; do
	if [ "$rest" = 1 ]; then
		LAUNCHER_ARGS+=("$arg")
		continue
	fi
	case $arg in
	--keep-steam) KEEP_STEAM=1 ;;
	--launcher) LAUNCHER=1 KEEP_STEAM=1 ;;
	--) [ "$LAUNCHER" = 1 ] && rest=1 ;;
	--addcont-dir=*) ADDCONT_DIRS+=("${arg#*=}") ;;
	--console-language=*) LANGUAGE_ARGS="--console-language ${arg#*=}" ;;
	esac
done
# A shortcut to a .zar whose game was unpacked into a folder of the same name (the .zar removed since): the folder.
# Without this the title would be the .zar's name and nothing of the game's own (log, patches, env) would be found.
if [ ! -e "$GAME" ] && [ "${GAME%.zar}" != "$GAME" ] && [ -d "${GAME%.zar}" ]; then
	GAME=${GAME%.zar}
fi
# The title id (the log and the unit are named by it): from the game's param.json, inside the archive for
# a .zar, else the folder name.
if [ -f "$GAME" ]; then
	PARAM=$("$EMU" --zar-cat "$GAME" sce_sys/param.json 2>/dev/null)
else
	PARAM=$(cat "$GAME/sce_sys/param.json" 2>/dev/null)
fi
TITLE=$(printf '%s' "$PARAM" | grep -o '"titleId" *: *"[^"]*"' | head -1 | sed 's/.*"\([^"]*\)"$/\1/')
TITLE=${TITLE:-$(basename "$GAME" .zar)}
CONFIG=${XDG_CONFIG_HOME:-$HOME/.config}/KytyPS5-Native
SHARE=${XDG_DATA_HOME:-$HOME/.local/share}/KytyPS5-Native
mkdir -p "$SHARE/data" "$SHARE/logs"
LOG=$SHARE/logs/$TITLE.log
ADDCONT_ARGS=()
if [ -f "$CONFIG/addcont/$TITLE" ]; then
	while IFS= read -r line || [ -n "$line" ]; do
		line=$(printf '%s' "${line%%#*}" | sed 's/^[[:space:]]*//; s/[[:space:]]*$//')
		[ -n "$line" ] && ADDCONT_ARGS+=(--addcont "$line")
	done < "$CONFIG/addcont/$TITLE"
fi
[ -d "$GAME/addcont" ] && ADDCONT_ARGS+=(--addcont-dir "$GAME/addcont")
for dir in "${ADDCONT_DIRS[@]}"; do
	[ -d "$dir" ] && ADDCONT_ARGS+=(--addcont-dir "$dir")
done
# Shipped PS Patch System files (patches/ next to this script, or /usr/share/kytyps5-native/patches from the package):
# a game without a patch file of its own gets the one naming its title id, copied to $CONFIG/patches/<title id>.xml with
# none of its patches on (the in-game menu, or <title id>.xml.enabled, turns them on). A copy left as it was follows the
# shipped file's later versions ($CONFIG/patches/.<title id>.xml.shipped holds its checksum); an edited one stays.
for shipped in "$HERE"/patches/*.xml /usr/share/kytyps5-native/patches/*.xml; do
	[ -f "$shipped" ] && grep -q "<ID>$TITLE</ID>" "$shipped" || continue
	mine=$CONFIG/patches/$TITLE.xml
	stamp=$CONFIG/patches/.$TITLE.xml.shipped
	[ -e "$CONFIG/patches/$TITLE.json" ] && break
	if [ ! -e "$mine" ] || { [ -f "$stamp" ] && [ "$(sha256sum < "$mine" | cut -d' ' -f1)" = "$(cat "$stamp")" ]; }; then
		if ! cmp -s "$shipped" "$mine"; then
			mkdir -p "$CONFIG/patches" && cp "$shipped" "$mine.new" && mv "$mine.new" "$mine" &&
				sha256sum < "$mine" | cut -d' ' -f1 > "$stamp"
		fi
	fi
	break
done
# Patches switched on in the Decky plugin. Kyty stops a game given patches for another version of
# it (the game was updated since): then they are left out.
PATCH_ARGS=()
PATCH=$CONFIG/patches/$TITLE.json
if [ -f "$PATCH" ]; then
	version_of() { grep -o "\"$1\" *: *\"[^\"]*\"" | head -1 | sed 's/.*"\([^"]*\)"$/\1/'; }
	game_version=$(printf '%s' "$PARAM" | version_of contentVersion)
	patch_version=$(version_of version < "$PATCH")
	[ -n "$patch_version" ] && [ "$patch_version" = "$game_version" ] && PATCH_ARGS=(--game-patch "$PATCH")
elif [ -f "$CONFIG/patches/$TITLE.xml" ]; then
	# A PS Patch System XML file as downloaded; the patches that are on are the names in $TITLE.xml.enabled. Kyty
	# leaves out patches for another version of the game itself (patches by pattern work on any version).
	PATCH=$CONFIG/patches/$TITLE.xml
	PATCH_ARGS=(--game-patch "$PATCH")
fi
# The game's present mode, when its page in the Decky plugin sets one; Kyty's default otherwise.
PRESENT_ARGS=()
PRESENT=$CONFIG/present-mode/$TITLE
present_mode=
if [ -f "$PRESENT" ]; then
	present_mode=$(head -1 "$PRESENT" | tr -d '[:space:]')
	case $present_mode in
	Fifo | Mailbox | Immediate) PRESENT_ARGS=(--present-mode "$present_mode") ;;
	esac
fi
# The refresh rate (--vblank-frequency) from the plugin's settings: the game's own file, else the global one.
VBLANK_ARGS=()
VBLANK_FILE=
vblank_hz=
for f in "$CONFIG/vblank/$TITLE" "$CONFIG/vblank-default"; do
	if [ -f "$f" ]; then
		VBLANK_FILE=$f
		vblank_hz=$(head -1 "$f" | tr -d '[:space:]')
		break
	fi
done
case $vblank_hz in
[0-9] | [0-9][0-9] | [0-9][0-9][0-9]) [ "$vblank_hz" -ge 30 ] && [ "$vblank_hz" -le 360 ] && VBLANK_ARGS=(--vblank-frequency "$vblank_hz") ;;
esac
# The audio output's channels (KYTY_AUDIO_CHANNELS: 2, 6 or 8) from the plugin's audio settings: the
# game's own file, else the global one; "auto" or no file leaves what the output device reports.
AUDIO_FILE=
audio_channels=
for f in "$CONFIG/audio/$TITLE" "$CONFIG/audio-default"; do
	if [ -f "$f" ]; then
		AUDIO_FILE=$f
		audio_channels=$(head -1 "$f" | tr -d '[:space:]')
		break
	fi
done
case $audio_channels in
2 | 6 | 8) export KYTY_AUDIO_CHANNELS=$audio_channels ;;
esac
# Games run on the gamescope Xwayland Steam gives them, the base layer is set on the root one (:0).
# Kyty reads gamescope's state (VRR, refresh rate) on the root one too.
export DISPLAY=${DISPLAY:-:1}
export KYTYPS5_ROOT_DISPLAY=${KYTYPS5_ROOT_DISPLAY:-:0}
ROOT_DISPLAY=$KYTYPS5_ROOT_DISPLAY

# One game at a time: two Kyty on the native path fight over the same GPU queues. The lock is held
# for the whole session (the exit video too); a second launch leaves at once, Steam untouched.
exec 9>"$SHARE/.running"
if ! flock -n 9; then
	echo "== $(date) $GAME: another game is running" >> "$LOG"
	exit 1
fi

steam_unit_active() { [ "$(systemctl --user is-active steam-launcher.service 2>/dev/null)" = active ]; }

# Unloading Steam: the rest runs in a systemd unit of its own, outside Steam's process tree (Steam is
# stopped by it), and this call returns at once, so Steam sees the shortcut as ended.
if [ "$KEEP_STEAM" = 0 ] && [ -z "${KYTYPS5_DETACHED:-}" ] && steam_unit_active; then
	unit=kytyps5-$TITLE
	systemctl --user reset-failed "$unit" 2>/dev/null
	# The unit takes the lock itself: let it go here.
	exec 9>&-
	# MemorySwapMax=0: the emulator's own memory (heaps, thread stacks, the guest program, ~0.7 GB) stays
	# in RAM. With the GPU holding ~12 GiB the kernel swapped ~0.4 GB of it to disk and every touch was a
	# 0.1-0.25 ms disk read on a game thread: dozens per frame in the heaviest scenes. Page cache (game
	# data) is still reclaimable. KYTYPS5_SWAP=1 lets it swap again.
	swap=MemorySwapMax=0
	[ "${KYTYPS5_SWAP:-0}" = 1 ] && swap=MemorySwapMax=infinity
	# Preserve the Gamescope HDR socket when Steam supplies it directly.
	hdr_env=()
	if [ -n "${GAMESCOPE_WAYLAND_DISPLAY:-}" ]; then
		hdr_env+=(-E "GAMESCOPE_WAYLAND_DISPLAY=$GAMESCOPE_WAYLAND_DISPLAY")
	fi
	exec systemd-run --user --collect --quiet --unit="$unit" -p "$swap" -E KYTYPS5_DETACHED=1 -E DISPLAY="$DISPLAY" "${hdr_env[@]}" \
		-E KYTYPS5_ROOT_DISPLAY="$KYTYPS5_ROOT_DISPLAY" -E HOME="$HOME" "$0" "$@"
fi
# ~/.config/KytyPS5-Native/env/<title id>: environment variables for this game's Kyty only, a NAME=VALUE a
# line (# starts a comment). Read here, after the detach above, which passes on only HOME and DISPLAY.
if [ -f "$CONFIG/env/$TITLE" ]; then
	while IFS= read -r line || [ -n "$line" ]; do
		line=$(printf '%s' "${line%%#*}" | sed 's/^[[:space:]]*//; s/[[:space:]]*$//')
		printf '%s' "$line" | grep -Eq '^[A-Za-z_][A-Za-z0-9_]*=' && export "$line"
	done < "$CONFIG/env/$TITLE"
fi

APPID=${SteamAppId:-${SteamGameId:-0}}
if [ -n "${KYTYPS5_DETACHED:-}" ]; then
	# The plugins come back first, so that Steam's frontend finds them when it connects to Decky. The
	# timeout keeps a Decky that does not answer from holding Steam back.
	restore_steam() {
		systemd-run --user --collect --quiet /bin/sh -c \
			'timeout 90 python3 "$1" enable >> "$2" 2>&1; systemctl --user unmask --runtime steam-launcher.service; systemctl --user start steam-launcher.service' \
			sh "$HERE/kytyps5-decky.py" "$LOG"
	}
	trap restore_steam EXIT
	# A stop sends SIGTERM, on which bash may skip the EXIT trap: restore there too.
	trap 'trap - EXIT; restore_steam; exit 143' TERM INT HUP
	# Steam stopped while it is still starting hangs in its stop: let it have been up for 20 s first.
	started=$(systemctl --user show steam-launcher.service -p ActiveEnterTimestampMonotonic --value)
	if [ "${started:-0}" -gt 0 ]; then
		up=$(( $(awk '{printf "%d", $1 * 1000000}' /proc/uptime) - started ))
		[ "$up" -lt 20000000 ] && sleep $(( (20000000 - up) / 1000000 + 1 ))
	fi
	systemctl --user mask --runtime steam-launcher.service
	systemctl --user stop steam-launcher.service
	systemctl --user stop gamescope-mangoapp.service 2>/dev/null
	# Decky and its plugins run without Steam and hold memory the game needs: Decky turns them off, as
	# its plugin menu does (see kytyps5-decky.py), and they come back when the game is left. Steam is
	# stopped by now, so no frontend holds Decky's websocket.
	timeout 90 python3 "$HERE/kytyps5-decky.py" disable >> "$LOG" 2>&1
fi

# The window is fullscreen at the connected display's native mode, so the swapchain matches the screen.
SCREEN=${KYTYPS5_SCREEN:-$(for st in /sys/class/drm/card*-*/status; do
	[ "$(cat "$st")" = connected ] && head -1 "$(dirname "$st")/modes" && break; done)}
SCREEN=${SCREEN:-1920x1080}
# Without Steam gamescope keeps the Xwayland at 1280x800: set it the way Steam does for a game.
[ -n "${KYTYPS5_DETACHED:-}" ] && DISPLAY=$ROOT_DISPLAY xprop -root -f GAMESCOPE_XWAYLAND_MODE_CONTROL 32c \
	-set GAMESCOPE_XWAYLAND_MODE_CONTROL "1,${SCREEN%x*},${SCREEN#*x},1" 2>/dev/null

# What gamescope shows: Kyty sets the app id in KYTY_GAMESCOPE_APPID on its window (gamescope shows only
# windows of the app in front). With Steam: the shortcut's app id. Without Steam: our own ids, and the
# base layer on the root window (:0) picks the one in front.
GAME_APPID=$APPID
VIDEO_APPID=$APPID
[ -n "${KYTYPS5_DETACHED:-}" ] && GAME_APPID=424242 VIDEO_APPID=424243
front() {
	[ -n "${KYTYPS5_DETACHED:-}" ] && DISPLAY=$ROOT_DISPLAY xprop -root -f GAMESCOPECTRL_BASELAYER_APPID 32co \
		-set GAMESCOPECTRL_BASELAYER_APPID "$1" 2>/dev/null
}
# Present while a video plays: the game is not brought back in front over it.
VIDEO_FLAG=$SHARE/.video
play_video() {
	[ "$LAUNCHER" = 0 ] && [ -f "$1" ] || return 0
	touch "$VIDEO_FLAG"
	front "$VIDEO_APPID"
	KYTY_GAMESCOPE_APPID=$VIDEO_APPID "$EMU" --play-video "$1" >> "$LOG" 2>&1
	rm -f "$VIDEO_FLAG"
}

if [ "$LAUNCHER" = 1 ]; then
	cd "$HERE"
	echo "KytyPS5-Native: $TITLE, log in $LOG"
else
	cd "$SHARE/data"
fi
play_video "$CONFIG/boot.webm"

# Notices Kyty shows in its trophy toast once the game is up, a line each.
NOTICE_TITLES=""
NOTICE_TEXTS=""
notice() {
	NOTICE_TITLES="${NOTICE_TITLES:+$NOTICE_TITLES$'\n'}$1"
	NOTICE_TEXTS="${NOTICE_TEXTS:+$NOTICE_TEXTS$'\n'}$2"
}
# On the PS5's APU: the kernel config the native backend wants (README, Requirements). The patched
# amdgpu (bc250_gfx_queues) brings its own queue options; GTT and the scheduler still count.
for dev in /sys/class/drm/card*/device; do
	case "$(cat "$dev/vendor" 2>/dev/null):$(cat "$dev/device" 2>/dev/null)" in
	0x1002:0x13fe | 0x1002:0x13da | 0x1002:0x13fc)
		param() { cat "/sys/module/amdgpu/parameters/$1" 2>/dev/null; }
		off=""
		# The limit ttm runs with: a command line can hold ttm.pages_limit twice and the last one wins.
		[ "$(cat /sys/module/ttm/parameters/pages_limit 2>/dev/null)" = 3670016 ] || off="$off, GTT 14 GiB"
		[ "$(param sched_policy)" = 2 ] || off="$off, sched_policy=2"
		if [ ! -e /sys/module/amdgpu/parameters/bc250_gfx_queues ]; then
			[ "$(param vm_update_mode)" = 0 ] || off="$off, vm_update_mode=0"
			[ "$(param cwsr_enable)" = 0 ] || off="$off, cwsr_enable=0"
		fi
		[ -n "$off" ] && notice "Not the recommended kernel config" "Off: ${off#, }. Kernel config in the Decky plugin"
		break ;;
	esac
done
# The Decky plugin leaves this when a newer release is out.
[ -s "$CONFIG/update-available" ] &&
	notice "KytyPS5-Native update available" "$(head -1 "$CONFIG/update-available"): update it in the Decky plugin"
[ -n "$NOTICE_TITLES" ] && export KYTY_NOTICE_TITLE="$NOTICE_TITLES" KYTY_NOTICE_TEXT="$NOTICE_TEXTS"

# HDR, unless the Decky plugin's HDR toggle is off ($CONFIG/sdr; on by default again since ASTRO BOT's
# washed-out HDR, issue #7, was fixed in c7fe8da4): when gamescope outputs HDR (Steam's display setting),
# Kyty gets an HDR10 swapchain.
# With Steam stopped, the gamescope WSI layer (which offers the HDR10 formats) is asked for here; Kyty
# falls back to SDR when the surface offers no HDR10 format.
HDR_ARGS=
hdr_want=1
[ -e "$CONFIG/sdr" ] && hdr_want=0
case $(head -1 "$CONFIG/hdr/$TITLE" 2>/dev/null | tr -d '[:space:]') in
on) hdr_want=1 ;;
off) hdr_want=0 ;;
esac
if [ "$hdr_want" = 1 ] &&
	[ "$(DISPLAY=$ROOT_DISPLAY xprop -root GAMESCOPE_DISPLAY_HDR_ENABLED 2>/dev/null | awk '{print $NF}')" = 1 ]; then
	# The layer talks to gamescope over its own Wayland socket: Steam gives a game its name, this
	# unit (Steam stopped) reads it where gamescope-session leaves its environment.
	: "${GAMESCOPE_WAYLAND_DISPLAY:=$(sed -n 's/^GAMESCOPE_WAYLAND_DISPLAY=//p' \
		"${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/gamescope-environment" 2>/dev/null)}"
	if [ -n "$GAMESCOPE_WAYLAND_DISPLAY" ]; then
		HDR_ARGS=--hdr
		export ENABLE_GAMESCOPE_WSI=1 GAMESCOPE_WAYLAND_DISPLAY
	fi
fi
# A game with a tested upscaler profile (title-profiles/*.json naming its title id, or one of its other regions' in
# the profile's "title_ids", and its version; the one made from this very executable first) runs with it: Kyty hooks
# the game's TAA or FSR3 there and checks the live bindings before it replaces anything. The profile is copied to the
# user's profile store (upscaler-profiles/tested), where Kyty keeps its calibration and runtime results next to it.
# title-defaults/<title id>.json says what is on by default (the in-game menu's last choice wins over it): upscaler, preset, output, frame generation, present mode,
# native ray tracing ("nativeRt"), and variables of its own ("env"; "env_framegen" when frame generation is on). A
# profile with render presets (runtime.taa.startup_render_presets) renders the preset's size: its patch is applied
# when an HLX upscaler runs and the executable holds the bytes the patch replaces.
# HLX: the helper (hlx/ next to this script, built with the package or the AppImage), the official HelixSR release
# (helixsr/ next to this script in the AppImage, else the helixsr package's /usr/share/helixsr; its FSR 4 DLL is
# unpacked into ~/.local/share/KytyPS5-Native/hlx) and Proton 11.0 (proton-cachyos-native-bc250, or Steam's Proton 11.0). Without them an HLX upscaler falls back to the game's own.
# Variables from the env file above win.
EXTRA_ARGS=()
SETUP=$(HDR=$HDR_ARGS HERE=$HERE CONFIG=$CONFIG SHARE=$SHARE TITLE=$TITLE GAME=$GAME EMU=$EMU PRESENT_SET=${#PRESENT_ARGS[@]} \
	python3 -I - "$PARAM" 2>>"$LOG" <<'PY'
import filecmp, glob, hashlib, json, os, shlex, shutil, subprocess, sys, time, zipfile
E = os.environ
user_upscaler = E.get('KYTY_UPSCALER', '')  # from the env file: the player's choice, kept as it is
here, config, share, title, game = E['HERE'], E['CONFIG'], E['SHARE'], E['TITLE'], E['GAME']
out = []
def export(name, value, force=False):
    if force or not E.get(name):
        E[name] = str(value)
        out.append('export %s=%s' % (name, shlex.quote(str(value))))
def load(path):
    try:
        with open(path, encoding='utf-8') as f: return json.load(f)
    except (OSError, ValueError): return None
# The in-game menu's last choice of upscaler, frame generation and flip rate cap (Kyty writes $CONFIG/menu/<title id> when they are
# switched there): it wins over title-defaults; the env file wins over it.
menu = os.path.join(config, 'menu', title)
export('KYTY_MENU_SETTINGS', menu, force=True)
try:
    with open(menu, encoding='utf-8') as f:
        for line in f:
            k, _, v = line.strip().partition('=')
            if k in ('KYTY_UPSCALER', 'KYTY_FRAMEGEN', 'KYTY_FLIP_RATE') and v and not E.get(k):
                export(k, v)
                if k == 'KYTY_UPSCALER': user_upscaler = v
except OSError: pass
try: version = json.loads(sys.argv[1]).get('contentVersion', '')
except ValueError: version = ''
_exe = []
def executable():  # the game's eboot.bin (read once, only when needed)
    if not _exe:
        data = b''
        try:
            if game.endswith('.zar'):
                data = subprocess.run([E['EMU'], '--zar-cat', game, 'eboot.bin'], capture_output=True, timeout=120).stdout
            else:
                with open(os.path.join(game, 'eboot.bin'), 'rb') as f: data = f.read()
        except (OSError, subprocess.SubprocessError): pass
        _exe.append(data)
    return _exe[0]

# HLX FSR 4 Full (KYTY_UPSCALER=hlx_fsr4_full, opt-in): HelixSR's full FSR 4.1.2 network, from the release's HelixSR
# Scaler folder (3.4.0 and later: one D3D12 DLL for every RDNA card), into dlls/hlx-full with its hlx_fsr4.ini
# (DeepReuse; the DLL reads it next to itself). Own release stamp, so a home set up before this unpacks it too. An ini
# the player changed is kept: the release's copy goes there only when there is none or it is the copy a previous release
# put there (hlx_fsr4.ini.release). A release without it: no DLL, and Kyty falls back to HLX FSR 4 when it is asked for.
HLX_FULL = 'helixsr-scaler/OptiScaler/custom/HLX FSR 4 Full/ffx/'
def hlx_full_setup(archive, release, dlls):
    stamp = os.path.join(dlls, '.release')
    try:
        if os.path.exists(stamp) and open(stamp).read().strip() == release: return
        with zipfile.ZipFile(archive) as z:
            names = set(z.namelist())
            src = '%s/%samd_fidelityfx_upscaler_dx12.dll' % (release, HLX_FULL)
            if src not in names: return
            os.makedirs(dlls, exist_ok=True)
            dll = os.path.join(dlls, 'amd_fidelityfx_upscaler_dx12.dll')
            with z.open(src) as s, open(dll + '.new', 'wb') as d: shutil.copyfileobj(s, d)
            os.replace(dll + '.new', dll)
            ini_src = '%s/%shlx_fsr4.ini' % (release, HLX_FULL)
            if ini_src in names:
                ini, shipped = os.path.join(dlls, 'hlx_fsr4.ini'), os.path.join(dlls, 'hlx_fsr4.ini.release')
                new = z.read(ini_src)
                if not os.path.exists(ini) or (os.path.exists(shipped) and filecmp.cmp(ini, shipped, False)):
                    with open(ini + '.new', 'wb') as d: d.write(new)
                    os.replace(ini + '.new', ini)
                else:
                    print('kytyps5-run: HLX FSR 4 Full keeps your %s' % ini, file=sys.stderr)
                with open(shipped + '.new', 'wb') as d: d.write(new)
                os.replace(shipped + '.new', shipped)
        with open(stamp, 'w') as f: f.write(release + '\n')
    except (OSError, KeyError, zipfile.BadZipFile) as e:
        print('kytyps5-run: HLX FSR 4 Full not set up (%s); HLX FSR 4 stays available' % e, file=sys.stderr)

# HLX home: the helper, the FSR 4 DLL out of the HelixSR release, Proton 11.0.
def hlx_setup():
    if E.get('KYTY_HLX_HOME'):
        return os.path.isfile(os.path.join(E['KYTY_HLX_HOME'], 'helper/hlx_server.exe.so'))
    helper = os.path.join(here, 'hlx')
    # The AppImage's copy next to this script, or the helixsr package's.
    zips = sorted(glob.glob(os.path.join(here, 'helixsr/HelixSR-*.zip'))) or sorted(glob.glob('/usr/share/helixsr/HelixSR-*.zip'))
    protons = [E.get('KYTY_HLX_PROTON', ''), '/usr/share/steam/compatibilitytools.d/proton-cachyos-native-bc250/files',
               os.path.expanduser('~/.local/share/Steam/steamapps/common/Proton 11.0/files')]
    proton = next((p for p in protons if p and os.access(os.path.join(p, 'bin/wine'), os.X_OK)), None)
    if not (os.path.isfile(os.path.join(helper, 'hlx_server.exe.so')) and zips and proton):
        return False
    home = os.path.join(share, 'hlx')
    release = os.path.basename(zips[-1])[:-4]
    dlls = os.path.join(home, 'dlls/hlx')
    stamp = os.path.join(dlls, '.release')
    try:
        os.makedirs(dlls, exist_ok=True)
        for d in ('logs/ngx', 'cache/hlx-game/vkd3d', 'cache/hlx-game/mesa'):
            os.makedirs(os.path.join(home, d), exist_ok=True)
        link = os.path.join(home, 'helper')
        if os.path.realpath(link) != os.path.realpath(helper):
            if os.path.islink(link) or os.path.isfile(link): os.remove(link)
            elif os.path.isdir(link): shutil.rmtree(link)
            os.symlink(helper, link)
        current = open(stamp).read().strip() if os.path.exists(stamp) else ''
        if current != release:
            with zipfile.ZipFile(zips[-1]) as z:
                for member in ('HLX-FSR4/amd_fidelityfx_upscaler_dx12.dll', 'HLX-FSR4/HLX-FSR4-built.txt'):
                    with z.open('%s/%s' % (release, member)) as src, open(os.path.join(dlls, os.path.basename(member)) + '.new', 'wb') as dst:
                        shutil.copyfileobj(src, dst)
                    os.replace(os.path.join(dlls, os.path.basename(member)) + '.new', os.path.join(dlls, os.path.basename(member)))
            with open(stamp, 'w') as f: f.write(release + '\n')
    except (OSError, KeyError, zipfile.BadZipFile) as e:
        print('kytyps5-run: HLX could not be set up (%s); games keep their own upscaler' % e, file=sys.stderr)
        return False
    hlx_full_setup(zips[-1], release, os.path.join(home, 'dlls/hlx-full'))
    # The helper's Wine prefix, made once before the game starts: Kyty waits 40 s for the helper, less than a first
    # prefix takes beside a loading game.
    prefix = os.path.join(home, 'wine-prefix')
    if not os.path.isfile(os.path.join(prefix, 'system.reg')):
        env = {k: v for k, v in E.items() if not k.startswith('WINE')}
        env.update(WINEPREFIX=prefix, WINEDEBUG='-all', ENABLE_GAMESCOPE_WSI='0', DISPLAY='')
        try:
            subprocess.run([os.path.join(proton, 'bin/wine'), 'wineboot', '-u'], env=env, timeout=300,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except (OSError, subprocess.SubprocessError) as e:
            print('kytyps5-run: the HLX Wine prefix could not be made (%s)' % e, file=sys.stderr)
    # Proton's D3D12 (vkd3d-proton) and DXGI (DXVK), which Kyty asks for as native DLLs: plain wine leaves Wine's
    # placeholders in a new prefix (Proton's own script copies these; the helper exits without them).
    system32 = os.path.join(prefix, 'drive_c/windows/system32')
    for sub, name in (('vkd3d-proton', 'd3d12.dll'), ('vkd3d-proton', 'd3d12core.dll'), ('dxvk', 'dxgi.dll')):
        src = os.path.join(proton, 'lib/wine', sub, 'x86_64-windows', name)
        dst = os.path.join(system32, name)
        try:
            if os.path.isdir(system32) and os.path.isfile(src) and not (os.path.isfile(dst) and filecmp.cmp(src, dst, False)):
                shutil.copyfile(src, dst + '.new'); os.replace(dst + '.new', dst)
        except OSError as e:
            print('kytyps5-run: %s not copied into the HLX prefix (%s)' % (name, e), file=sys.stderr)
    export('KYTY_HLX_HOME', home, force=True)
    export('KYTY_HLX_PROTON', proton, force=True)
    return True

# HLX FSR 4's skip list. HelixSR tries its prebuilt shader sets ("tiers") in order; when the game ends while one is being
# built, the next start leaves that tier out for good: HLX_FSR_skip.txt next to its DLL, a line "tier <n> d3d12core
# <bytes>" each, <bytes> the size of the d3d12core.dll (vkd3d-proton) it ran on (HelixSR 3.4.1 README: "delete that file
# to try it again"). A tier 0 left out costs GTA VI 5.0 -> 10.4 ms a frame (tier 1, 1440p -> 4K). The d3d12core.dll HLX
# runs on is the one Wine finds first: next to the helper (helper/, where the beta packaging links Proton's), else the
# prefix's system32 copy (above, from Proton); a dangling link counts as none. KYTY_HLX_SKIP_GUARD=1 (default off): lines
# for another d3d12core.dll (a vkd3d-proton since replaced, which builds everything anew) are dropped, the file kept first
# as HLX_FSR_skip.txt.bak-<date>[-n] (every backup kept: none is ever removed or overwritten); lines for the current one
# stay (HelixSR wrote them after a real failure), as do lines of another form. Nothing is changed while any HLX helper
# runs (HelixSR reads and writes the list from its helper). Either way, a skip list left afterwards is named in the log.
# HLX FSR 4 Full has none.
def hlx_helper_running():
    for pid in os.listdir('/proc'):
        if not pid.isdigit(): continue
        try:
            with open('/proc/%s/cmdline' % pid, 'rb') as f:
                if b'hlx_server.exe' in f.read(4096).lower(): return True
        except OSError: pass
    return False
from pathlib import Path
def hlx_skip_guard(home, guard=None, now=None, retry=None):
    """HLX FSR 4's skip list (HelixSR 3.4.1 HLX_FSR_skip.txt next to its DLL; a line "tier <n> d3d12core <bytes>" for
    each shader set it leaves out because the game ended while that set was built; <bytes> the size of the
    d3d12core.dll it ran on). The same rules as kytyps5-run.sh hlx_skip_guard: the d3d12core.dll is the one Wine loads
    first, next to the helper (helper/, linked from Proton above), else the prefix's system32 copy; a dangling link
    counts as none. With KYTY_HLX_SKIP_GUARD=1 lines for another d3d12core.dll are dropped after a copy to
    HLX_FSR_skip.txt.bak-<date>[-n] (every backup kept: none removed or overwritten); lines for the current one and of
    another form stay; nothing changes while an HLX helper runs. A list left afterwards is named on stderr.
    With KYTY_HLX_SKIP_RETRY=1, retry a same-runtime tier once. Remember attempts in HLX_FSR_skip.kyty; clear
    an attempt when the most recent load reports that tier active, or d3d12core changes. Keep at most 32 attempts.
    Returns the backup's path, or None."""
    home = Path(home)
    skip = home / 'dlls/hlx/HLX_FSR_skip.txt'
    note = skip.with_name('HLX_FSR_skip.kyty')
    guard = E.get('KYTY_HLX_SKIP_GUARD') if guard is None else guard
    retry = E.get('KYTY_HLX_SKIP_RETRY') if retry is None else retry
    if not skip.is_file() and not (retry == '1' and note.is_file()): return None
    current = None
    for dll in (home / 'helper/d3d12core.dll', home / 'wine-prefix/drive_c/windows/system32/d3d12core.dll'):
        try: current = dll.stat().st_size; break
        except OSError: pass
    def read(path=skip):
        with path.open(encoding='utf-8', errors='replace') as f: return f.read(1 << 16).splitlines()
    def entry(line):  # (tier, d3d12core bytes), or None for a line of another form
        p = line.split()
        return (int(p[1]), int(p[3])) if len(p) == 4 and p[0] == 'tier' and p[2] == 'd3d12core' and p[1].isdigit() and p[3].isdigit() else None
    bak = None
    try:
        lines = read() if skip.is_file() else []
        stale = [l for l in lines if entry(l) and current is not None and entry(l)[1] != current] if guard == '1' else []
        fresh = []
        tried = None
        if retry == '1' and current is not None:
            try: tried = {e for e in map(entry, read(note)) if e and e[1] == current}
            except FileNotFoundError: tried = set()
            # A last-load success retires that tier's retry note; do not infer success from older loads.
            try:
                with (skip.parent / 'HLX_FSR.log').open('rb') as f:
                    f.seek(0, 2); f.seek(max(0, f.tell() - (1 << 16)))
                    log = f.read().decode('utf-8', 'replace')
                marker = log.rfind('HLX-FSR-4 loaded')
                if marker >= 0:
                    log = log[marker:]
                    at = log.rfind('own runtime active: ')
                    if at >= 0:
                        t = log[at:].split('\n', 1)[0].partition('(tier ')[2].partition(')')[0]
                        if t.isdigit(): tried.discard((int(t), current))
            except OSError: pass
            # At the cap, leave other tiers alone rather than repeatedly retrying unrecorded tiers.
            mine = {entry(l) for l in lines if entry(l) and entry(l)[1] == current}
            candidates = set(sorted(mine - tried)[:max(0, 32-len(tried))])
            fresh = [l for l in lines if entry(l) in candidates]
            kept = sorted(t for t, _ in mine & tried)
            if kept:
                print(f'kytyps5-run: HLX FSR 4 skip list: tier {", ".join(map(str, kept))} written again after retry; left out.', file=sys.stderr)
            tried |= candidates
        keep = [l for l in lines if l not in stale and l not in fresh]
        changed = len(keep) != len(lines)
        if changed or tried is not None:
            if hlx_helper_running():
                print('kytyps5-run: HLX FSR 4 skip list not changed: an HLX helper is running.', file=sys.stderr)
            else:
                if changed:
                    stamp = str(skip) + (now or time.strftime('.bak-%Y%m%d-%H%M%S'))
                    bak, n = stamp, 0
                    while os.path.lexists(bak):
                        n += 1; bak = f'{stamp}-{n}'
                    shutil.copy2(skip, bak)
                # Record attempts before removing lines. If saving notes fails, leave the original skip list.
                if tried is not None:
                    if tried:
                        tmp = note.with_name(note.name + '.new')
                        tmp.write_text(''.join(f'tier {t} d3d12core {d}\n' for t,d in sorted(tried)), encoding='utf-8')
                        os.replace(tmp, note)
                    elif note.is_file(): note.unlink()
                if changed:
                    if any(l.strip() for l in keep):
                        tmp = skip.with_name(skip.name + '.new')
                        tmp.write_text(''.join(l + '\n' for l in keep), encoding='utf-8')
                        os.replace(tmp, skip)
                    else:
                        skip.unlink()
                    if stale:
                        gone = sorted({entry(l)[0] for l in stale})
                        print(f'kytyps5-run: HLX FSR 4 skip list: tier {", ".join(map(str, gone))} dropped, written for another '
                              f'd3d12core.dll than this one ({current} bytes); the file was kept as {os.path.basename(bak)}.', file=sys.stderr)
                    if fresh:
                        gone = sorted({entry(l)[0] for l in fresh})
                        print(f'kytyps5-run: HLX FSR 4 skip list: tier {", ".join(map(str, gone))} given one more try; '
                              f'the file was kept as {os.path.basename(bak)}.', file=sys.stderr)
        if not skip.is_file(): return bak
        found = [e for e in map(entry, read()) if e]
    except OSError as error:
        print(f'kytyps5-run: HLX FSR 4 skip list {skip} not read ({error}).', file=sys.stderr)
        return bak
    tiers = sorted({t for t, _ in found})
    stale = sorted({t for t, b in found if current is not None and b != current})
    print(f'kytyps5-run: HLX FSR 4 skips tier {", ".join(map(str, tiers)) or "none"} (HLX_FSR_skip.txt; d3d12core '
          f'{", ".join(map(str, sorted({b for _, b in found}))) or "?"}, this one {current if current is not None else "?"})'
          + (f'; tier {", ".join(map(str, stale))} for another d3d12core.dll (KYTYPS5_HLX_SKIP_GUARD=1 drops those)' if stale else '')
          + ': deleting or moving the file aside lets it try them again.', file=sys.stderr)
    return bak


dirs = [os.path.join(here, 'title-profiles'), '/usr/share/kytyps5-native/title-profiles']
shipped = None
if not E.get('KYTY_UPSCALER_PROFILE'):
    found = []
    for d in dirs:
        for path in sorted(glob.glob(os.path.join(d, '*.json'))):
            if path.endswith(('.calibration.json', '.runtime.json')): continue
            prof = load(path)
            g = prof.get('game') if isinstance(prof, dict) and prof.get('schema') == 'kyty-upscaler-profile' else None
            if not isinstance(g, dict) or g.get('version') != version: continue
            if title != g.get('title_id') and title not in (g.get('title_ids') or []): continue
            found.append((path, g.get('sha256', '')))
        if found: break
    if found:
        if len(found) > 1:
            sha = hashlib.sha256(executable()).hexdigest()
            found.sort(key=lambda f: f[1] != sha)
        path = found[0][0]
        store = os.path.join(config, 'upscaler-profiles/tested')  # apart from the scanner's own profiles
        try:
            os.makedirs(store, exist_ok=True)
            dest = os.path.join(store, os.path.basename(path))
            if not os.path.exists(dest) or os.path.getmtime(dest) < os.path.getmtime(path): shutil.copy2(path, dest)
            cal = path[:-5] + '.calibration.json'
            if os.path.isfile(cal) and not os.path.exists(os.path.join(store, os.path.basename(cal))):
                shutil.copy2(cal, store)
            export('KYTY_UPSCALER_PROFILE', dest, force=True)
            shipped = path
        except OSError as e:
            print('kytyps5-run: profile %s not copied (%s)' % (path, e), file=sys.stderr)

# A kernel without the BC-250 page-table patches (a stock distro kernel; their marker is amdgpu's bc250_va_defer_tlb_flush)
# takes no AMDGPU_VM_EXPLICIT_SYNC on mappings. Deferred page-table updates and streamed DCBs count on it:
# without it the GPU reads pages whose updates are still pending (page faults) or the stream stalls, exit 70 (#22).
# Set here, before title-defaults, so they lose to nothing but the env file.
stock_kernel = os.path.isdir('/sys/module/amdgpu/parameters') and not os.path.exists('/sys/module/amdgpu/parameters/bc250_va_defer_tlb_flush')
if stock_kernel:
    print('kytyps5-run: this kernel has no BC-250 page-table patches; mapping calls wait for their updates and DCBs are not streamed '
          '(KYTY_NATIVE_GPU_VA_DEFER=0, KYTY_NATIVE_GPU_CHUNK=off; the env file overrides them)', file=sys.stderr)
    for k, v in (('KYTY_NATIVE_GPU_VA_DEFER', '0'), ('KYTY_NATIVE_GPU_CHUNK', 'off')): export(k, v)

defaults = None
for d in (os.path.join(here, 'title-defaults'), '/usr/share/kytyps5-native/title-defaults'):
    defaults = load(os.path.join(d, title + '.json'))
    if defaults is not None: break
if isinstance(defaults, dict):
    for k, v in (defaults.get('env') or {}).items(): export(k, v)
    # env_16cpu: only on a host with 16 or more CPUs for Kyty (an 8-core BC-250). A layout that keeps CPUs for Kyty's own
    # threads leaves a 6-core board (12 CPUs) too few for the game; those boards keep Kyty's default.
    try: ncpu = len(os.sched_getaffinity(0))
    except OSError: ncpu = os.cpu_count() or 0
    if ncpu >= 16:
        for k, v in (defaults.get('env_16cpu') or {}).items(): export(k, v)
    elif defaults.get('env_16cpu'):
        print('kytyps5-run: %d CPUs, title defaults for 16 CPUs left out (%s)' % (ncpu, ', '.join(defaults['env_16cpu'])), file=sys.stderr)
    # env_stock_kernel: only on a kernel without the BC-250 page-table patches (stock_kernel above), where DCBs are not
    # streamed; e.g. fixed-size chunks for a title whose compute waits behind whole graphics buffers there.
    if stock_kernel:
        for k, v in (defaults.get('env_stock_kernel') or {}).items(): export(k, v)
    # PPSA26344's profile is built into Kyty (nativeUpscaler.cpp Profiles::BuiltinYotei), with no file to find.
    if E.get('KYTY_UPSCALER_PROFILE') or title == 'PPSA26344':
        up = defaults.get('upscaler', '')
        hlx_ok = hlx_setup()  # also when the game starts with its own: the menu can switch to HLX during play
        if E.get('KYTY_UPSCALER', up).startswith('hlx_') and not hlx_ok:
            up = 'game'; E['KYTY_UPSCALER'] = 'game'; out.append('export KYTY_UPSCALER=game')
        if up: export('KYTY_UPSCALER', up)
        # A tested title's preset and output are HLX's (the menu's choice of HLX sticks, and they apply from the next
        # start): with the game's own upscaler, the default, the game keeps its own resolution, also where the profile
        # maps its resolution controller (ApplyLevel would otherwise fix the preset's render size under the game's TAA).
        if E.get('KYTY_UPSCALER', 'game').startswith('hlx_'):
            if defaults.get('upscale_preset'): export('KYTY_UPSCALE_PRESET', defaults['upscale_preset'])
            if defaults.get('upscale_output'): export('KYTY_UPSCALE_OUTPUT', str(defaults['upscale_output']).split('x')[-1])
        if defaults.get('framegen'): export('KYTY_FRAMEGEN', defaults['framegen'])
        if E.get('KYTY_FRAMEGEN', 'off') != 'off':
            for k, v in (defaults.get('env_framegen') or {}).items(): export(k, v)
    if defaults.get('present') in ('Fifo', 'Mailbox', 'Immediate') and E.get('PRESENT_SET') == '0':
        out.append('PRESENT_ARGS=(--present-mode %s)' % defaults['present'])
    if str(defaults.get('nativeRt', '0')) == '1' and E.get('KYTY_NATIVE_RT', '1') != '0':
        out.append('EXTRA_ARGS+=(--native-rt)')

# $CONFIG/env-default: values for every game (the Decky plugin's flag manager writes it; NAME=VALUE a line, # starts a
# comment). Below everything else: the game's env file, the in-game menu and the title's defaults win over it. The names
# this script decides itself (upscaler, frame generation, flip rate, ray tracing, profiles) are not taken from it.
OWN = {'KYTY_UPSCALER', 'KYTY_UPSCALE_PRESET', 'KYTY_UPSCALE_OUTPUT', 'KYTY_UPSCALER_PROFILE', 'KYTY_FRAMEGEN', 'KYTY_FLIP_RATE',
       'KYTY_NATIVE_RT', 'KYTY_MENU_SETTINGS', 'KYTY_RENDER_PRESET_PATCH'}
try:
    with open(os.path.join(config, 'env-default'), encoding='utf-8', errors='replace') as f:
        for line in f.read(1 << 20).splitlines():
            k, eq, v = line.split('#', 1)[0].strip().partition('=')
            if eq and k.isidentifier() and k.isascii() and k not in OWN: export(k, v.strip())
except OSError: pass
# HLX FSR 4's skip list (hlx_skip_guard): after env-default, which may hold KYTY_HLX_SKIP_GUARD; before the helper starts.
if E.get('KYTY_HLX_HOME'): hlx_skip_guard(E['KYTY_HLX_HOME'])

# HDR: the composite HLX hands its output to is the profile's SDR one (upscale_composite); a title's HDR output
# pass is another shader. Without one in the profile (upscale_composite.hdr) the game keeps its own TAA and size.
taa = (((load(shipped) or {}).get('runtime') or {}).get('taa') or {}) if shipped else {}
comp = taa.get('upscale_composite') or {}
if E.get('HDR') == '--hdr' and comp and not comp.get('hdr') and not user_upscaler.startswith('hlx_') \
        and E.get('KYTY_UPSCALER', 'game').startswith('hlx_'):
    print('kytyps5-run: HDR output, and the profile has no HDR composite: the game keeps its own TAA', file=sys.stderr)
    export('KYTY_UPSCALER', 'game', force=True)
# Render presets: the shipped profile's patch for the preset, when an HLX upscaler runs.
if shipped and not E.get('KYTY_RENDER_PRESET_PATCH') and E.get('KYTY_UPSCALER', 'game').startswith('hlx_'):
    rp = taa.get('startup_render_presets') or {}
    preset = E.get('KYTY_UPSCALE_PRESET', '')
    if preset not in ('quality', 'balanced', 'performance'): preset = 'quality'  # the presets fix the render size
    patch = os.path.join(os.path.dirname(shipped), rp['patch'].replace('<preset>', preset)) if rp.get('patch') else ''
    plan = load(patch) if patch else None
    if isinstance(plan, dict):
        exe = executable()
        ok = all(bytes.fromhex(m['off']) in exe for mod in plan.get('mods', []) if mod.get('enabled', True)
                 for m in mod.get('memory', []))
        if ok and exe:
            export('KYTY_RENDER_PRESET_PATCH', patch, force=True)
            if E.get('KYTY_UPSCALE_PRESET') != preset: export('KYTY_UPSCALE_PRESET', preset, force=True)
        else:
            print('kytyps5-run: %s does not match this executable; the game keeps its render size' % os.path.basename(patch), file=sys.stderr)
print('\n'.join(out))
PY
) && eval "$SETUP"
# HLX DLSS, once per PC, before the game: HelixSR's own setup builds its network here from NVIDIA's DLSS DLL (its
# files are never shipped). Unattended, behind a full-screen progress window (kyty_emulator --progress-screen; under
# gamescope in front like the videos), so nobody looks at a black screen. A failure (no network, ...) is shown for a
# few seconds, the game starts anyway, and the next start tries again. KYTYPS5_HLX_DLSS_AUTO=0 (the env file) skips it.
helix_dlss_first_start() {
	[ "${KYTYPS5_HLX_DLSS_AUTO:-1}" = 0 ] && return 0
	local hlx=$SHARE/hlx script status rc
	[ -f "$hlx/helper/hlx_server.exe.so" ] || return 0     # HLX is not set up here (no helper, release or Proton)
	[ -f "$hlx/dlls/hlx-dlss/helixsr.dll" ] && return 0     # built already
	for script in "$HERE/kytyps5-setup-helix-dlss.sh" /usr/lib/kytyps5-native/kytyps5-setup-helix-dlss.sh; do
		[ -x "$script" ] && break
	done
	[ -x "$script" ] || return 0
	status=$SHARE/.helix-dlss-status
	printf 'title=Setting up HLX DLSS (one time)\nstate=running\npercent=-1\ntext=Starting...\nnote=This happens once. The game starts by itself when it is done.\n' > "$status"
	touch "$VIDEO_FLAG"
	front "$VIDEO_APPID"
	KYTY_GAMESCOPE_APPID=$VIDEO_APPID "$EMU" --progress-screen "$status" >> "$LOG" 2>&1 &
	local screen=$!
	echo "== $(date) HLX DLSS: first-time setup ($hlx/logs/helix-dlss-setup.log)" >> "$LOG"
	rc=0
	"$script" --auto --status "$status" || rc=$?
	echo "== $(date) HLX DLSS setup: $([ $rc = 0 ] && echo ready || echo "failed (exit $rc), tried again at the next start")" >> "$LOG"
	# The screen closes by itself on done, a few seconds after failed; it never outlives this.
	( sleep 15; kill $screen 2>/dev/null ) &
	local guard=$!
	wait $screen 2>/dev/null
	kill $guard 2>/dev/null
	rm -f "$status" "$VIDEO_FLAG"
	return 0
}
helix_dlss_first_start
MARKER=$SHARE/data/.exit-$TITLE
rm -f "$MARKER" "$VIDEO_FLAG"
front "$GAME_APPID"
# KYTYPS5_OOM_ADJ=<n> (the env file, or env-default for every game; unset: off): Kyty and everything it starts get
# oom_score_adj <n> (-999 to 1000) instead of the session's 200, so that when RAM runs out the kernel's OOM killer picks
# another process first (a lower value is picked later; system services have 0). Called in the block below that runs
# Kyty: $BASHPID is that subshell, and the processes it starts inherit the value; this script, the videos and Steam's
# helpers keep theirs. HLX's helper still sets 1000 for itself (nativeUpscaler.cpp), so it stays first in line. A value
# below the current one needs root: choom then runs through sudo -n (never asks for a password; refused, the log says so
# and the game starts as before). -1000 (never killed) is refused: the kernel would kill everything else first.
# gamescope and its Xwayland servers (this user's) get the same value when it is lower than theirs (never raised): the
# game ends with them, and at the session's 200 they were next in line after HLX's helper. At the same value the kernel
# picks the process with more memory first (Kyty, several GB, before gamescope's ~50 MB), so a game that has to go goes
# before the display it runs on. They keep the value after the game: they are the session (Steam's UI runs on them), and
# the next start sets the same; a restarted gamescope session starts at 200 again.
oom_adj_display() { # <value>
	local p cur now
	for p in $(pgrep -u "$(id -u)" -x 'gamescope|gamescope-wl|Xwayland'); do
		cur=$(cat "/proc/$p/oom_score_adj" 2>/dev/null) || continue
		if [ "$cur" -le "$1" ]; then
			echo "oom_score_adj: $(cat "/proc/$p/comm" 2>/dev/null) $p left at $cur (not above $1)"
			continue
		fi
		"$choom" -n "$1" -p "$p" >/dev/null 2>&1 || sudo -n "$choom" -n "$1" -p "$p" >/dev/null 2>&1
		now=$(cat "/proc/$p/oom_score_adj" 2>/dev/null)
		echo "oom_score_adj: $(cat "/proc/$p/comm" 2>/dev/null) $p $([ "$now" = "$1" ] && echo "$now (was $cur)" || echo "not set, left at $now")"
	done
}
oom_adj() {
	local want=${KYTYPS5_OOM_ADJ:-} cur now choom
	[ -n "$want" ] || return 0
	cur=$(cat "/proc/$BASHPID/oom_score_adj" 2>/dev/null)
	case ${want#-} in '' | *[!0-9]*) want=x ;; *) [ ${#want} -gt 5 ] && want=x ;; esac
	[ "$want" = x ] || want=$(( ${want%%[0-9]*}10#${want#-} ))   # (10#: 0500 is 500, not octal)
	if [ "$want" = x ] || [ "$want" -lt -999 ] || [ "$want" -gt 1000 ]; then
		echo "oom_score_adj: KYTYPS5_OOM_ADJ='$KYTYPS5_OOM_ADJ' is not -999 to 1000: left at $cur"
		return 0
	fi
	choom=$(command -v choom || echo /usr/bin/choom)
	"$choom" -n "$want" -p "$BASHPID" >/dev/null 2>&1 || sudo -n "$choom" -n "$want" -p "$BASHPID" >/dev/null 2>&1
	now=$(cat "/proc/$BASHPID/oom_score_adj" 2>/dev/null)
	if [ "$now" = "$want" ]; then
		echo "oom_score_adj $now for Kyty and what it starts (KYTYPS5_OOM_ADJ; was $cur)"
	else
		echo "oom_score_adj: $want not set (KYTYPS5_OOM_ADJ; below $cur it needs sudo -n $choom): left at $now"
	fi
	oom_adj_display "$want"
}
{
	echo "== $(date) $GAME"
	oom_adj
	[ ${#ADDCONT_ARGS[@]} -gt 0 ] && echo "add-ons: ${ADDCONT_ARGS[*]}"
	if [ ${#PATCH_ARGS[@]} -gt 0 ]; then
		echo "patches from $PATCH"
	elif [ -f "$PATCH" ]; then
		echo "patches in $PATCH are for version '$patch_version', the game is '$game_version': left out"
	fi
	if [ ${#VBLANK_ARGS[@]} -gt 0 ]; then
		echo "refresh rate from $VBLANK_FILE: $vblank_hz Hz"
	elif [ -n "$VBLANK_FILE" ]; then
		echo "refresh rate in $VBLANK_FILE is '$vblank_hz', not 30 to 360: left out"
	fi
	if [ -n "${KYTY_AUDIO_CHANNELS:-}" ]; then
		echo "audio channels from $AUDIO_FILE: $KYTY_AUDIO_CHANNELS"
	elif [ -n "$AUDIO_FILE" ] && [ "$audio_channels" != auto ]; then
		echo "audio channels in $AUDIO_FILE are '$audio_channels', not 2, 6, 8 or auto: left out"
	fi
	if [ ${#PRESENT_ARGS[@]} -gt 0 ]; then
		echo "present mode from $PRESENT: $present_mode"
	elif [ -f "$PRESENT" ]; then
		echo "present mode in $PRESENT is '$present_mode', not Fifo, Mailbox or Immediate: left out"
	fi
	# KYTYPS5_LOG=0 (the env file): Kyty's own output is dropped and its diagnostics that cost time are off (the GEM
	# lock statistics, the page-table journal); this log keeps the start and exit lines.
	run_emu() {
		if [ "$LAUNCHER" = 1 ]; then
			# The launcher's arguments, then the title's patch file unless the launcher names one (its cheats) and
			# the title defaults' flags.
			local patch=("${PATCH_ARGS[@]}") a
			for a in "${LAUNCHER_ARGS[@]}"; do [ "$a" = --game-patch ] && patch=(); done
			SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS=1 KYTY_EXIT_MARKER="$MARKER" "$EMU" "${LAUNCHER_ARGS[@]}" "${patch[@]}" "${EXTRA_ARGS[@]}"
			return
		fi
		SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS=1 KYTY_EXIT_MARKER="$MARKER" KYTY_GAMESCOPE_APPID=$GAME_APPID "$EMU" --game "$GAME" \
			--screen-width "${SCREEN%x*}" --screen-height "${SCREEN#*x}" --fullscreen --no-splash --skip-notice-screen $HDR_ARGS $LANGUAGE_ARGS \
			"${ADDCONT_ARGS[@]}" "${PATCH_ARGS[@]}" "${PRESENT_ARGS[@]}" "${VBLANK_ARGS[@]}" "${EXTRA_ARGS[@]}"
	}
	# The mouse cursor hides after 2 s without mouse activity and a mouse brings it back; the controller's touch pad
	# moves no cursor, since kyty-lodhw holds it while the game runs. KYTYPS5_HIDE_CURSOR=0 (the env file) keeps it shown.
	[ "$LAUNCHER" = 1 ] || [ "${KYTYPS5_HIDE_CURSOR:-1}" = 0 ] || EXTRA_ARGS+=(--hide-cursor)
	if [ "${KYTYPS5_LOG:-1}" = 0 ]; then
		EXTRA_ARGS+=(--printf-direction Silent)
		export KYTY_GEM_LOCK_STATS=${KYTY_GEM_LOCK_STATS:-0} KYTY_NATIVE_GPU_VA_JOURNAL=${KYTY_NATIVE_GPU_VA_JOURNAL:-0}
		echo "logging off (KYTYPS5_LOG=0)"
		# KYTYPS5_STDERR=<file> (env file): keep raw stdout and stderr (native watch, stats, unresolved imports) while Kyty's printf stays silent.
		if [ -n "${KYTYPS5_STDERR:-}" ]; then run_emu >>"$KYTYPS5_STDERR" 2>&1; else run_emu >/dev/null 2>&1; fi
	else
		run_emu
	fi
	echo "== exit=$?"
} >> "$LOG" 2>&1 &
EMUPID=$!
# The exit video starts as soon as the user leaves from the menu, while the game shuts down.
( while :; do
	[ -e "$MARKER" ] && { play_video "$CONFIG/exit.webm"; rm -f "$MARKER"; break; }
	kill -0 $EMUPID 2>/dev/null || break
	sleep 0.1
done ) &
WATCH=$!
# Without Steam nothing else sets the base layer; keep the game in front unless the user left or a
# video plays.
while kill -0 $EMUPID 2>/dev/null; do
	sleep 2
	[ ! -e "$MARKER" ] && [ ! -e "$VIDEO_FLAG" ] && front "$GAME_APPID"
done
wait $EMUPID
wait $WATCH
