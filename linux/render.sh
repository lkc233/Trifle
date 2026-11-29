#!/bin/bash
# Export a Trifle video on a Linux machine without a display (e.g. a server or CI runner).
#
# Usage: linux/render.sh <out.mp4> --midi song.mid [--audio song.wav] [--preset look.json] [options...]
#   The options are listed at the top of app/Main.Cli.cs (--project, --height, --fps, --start, --end, ...).
#
# Needs: Godot 4.7.2 .NET ($GODOT, or `godot` on PATH), the .NET 8 SDK (`dotnet` on PATH),
#        ffmpeg and ffprobe on PATH, Xvfb (`xvfb-run`), and a Vulkan driver.
#
# Rendering uses Forward+ on Vulkan. Without a GPU, use Mesa's lavapipe (CPU): Mesa 21 or newer can
# present to Xvfb; older lavapipe needs DRI3, which Xvfb lacks. Point $MESA_PREFIX at a Mesa install
# to use its lavapipe instead of the system Vulkan driver. The OpenGL compatibility renderer also
# starts, but draws the HDR 2D pipeline wrongly (washed-out colours, no glow), so it is not used.
set -euo pipefail
REPO=$(cd "$(dirname "$0")/.." && pwd)
OUT=${1:?usage: linux/render.sh <out.mp4> --midi song.mid [options...]}; shift
GODOT=${GODOT:-$(command -v godot || true)}
[ -x "$GODOT" ] || { echo "Godot 4.7.2 .NET not found: set GODOT=/path/to/Godot_v4.7.2-stable_mono_linux.x86_64" >&2; exit 1; }
for tool in dotnet ffmpeg ffprobe xvfb-run; do
  command -v "$tool" >/dev/null || { echo "$tool not found on PATH" >&2; exit 1; }
done
if [ -n "${MESA_PREFIX:-}" ]; then
  export VK_ICD_FILENAMES=$(ls "$MESA_PREFIX"/share/vulkan/icd.d/lvp_icd.*.json | head -1)
  export LD_LIBRARY_PATH=$MESA_PREFIX/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}
  export LP_NUM_THREADS=${LP_NUM_THREADS:-32}
fi
export DOTNET_ROOT=${DOTNET_ROOT:-$(dirname "$(readlink -f "$(command -v dotnet)")")}
# A fresh checkout has no imported assets; the C# build is incremental and takes seconds when nothing changed.
[ -d "$REPO/.godot/imported" ] || "$GODOT" --headless --path "$REPO" --import >/dev/null 2>&1 || true
dotnet build "$REPO/Trifle.sln" -nologo -v quiet >/dev/null || { echo "dotnet build failed" >&2; exit 1; }
exec xvfb-run -a -s "-screen 0 1280x720x24" "$GODOT" --path "$REPO" --display-driver x11 \
  --rendering-driver vulkan --audio-driver Dummy -- --export "$OUT" "$@"
