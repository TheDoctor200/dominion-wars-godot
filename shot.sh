#!/bin/bash
# Renders a screen off-screen to a PNG: ./shot.sh out.png [--screen=Name ...]. Build first (dotnet build DominionWars.csproj).
# GODOT: the Godot 4.8 .NET program, if it isn't "godot". DW_DATA: the installation of the game, if it isn't the one chosen in the game.
# FPS=60: every frame counts as 1/60 s however long it takes, for sequences (--shots=N,STEP).
cd "$(dirname "$0")"
out="$1"; shift
timeout "${T:-30}" "${GODOT:-godot}" --path . \
  --position -20000,-20000 --resolution "${RES:-1280x720}" --audio-driver Dummy ${FPS:+--fixed-fps $FPS} \
  -- ${DW_DATA:+"--data=$DW_DATA"} "--shot=$out" "$@"
