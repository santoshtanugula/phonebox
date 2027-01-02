#!/bin/bash
# A throwaway machine: the agent, a speech server and a made-up call, reachable for one phone check. No secrets here.
set -u; T=$RUNNER_TEMP; export XDG_RUNTIME_DIR=$T/run DBUS_SESSION_BUS_ADDRESS=unix:path=$T/run/bus; mkdir -p -m 700 $T/run $T/home/.config/PhoneBox
go() { setsid nohup "$@" >/dev/null 2>&1 & }
go dbus-daemon --session --address=$DBUS_SESSION_BUS_ADDRESS --nofork; sleep 1; go pipewire; sleep 1; go pipewire-pulse; go wireplumber; sleep 3
pactl load-module module-null-sink sink_name=speakers media.class=Audio/Sink >/dev/null; pactl set-default-sink speakers
ffmpeg -v error -y -i check/call.ogg $T/call.wav
go $T/whisper-server -m $T/ggml-base.en.bin --port 9102 -t 3 --inference-path /v1/audio/transcriptions
$T/cloudflared tunnel --no-autoupdate --url http://127.0.0.1:8770 >$T/cf.log 2>&1 &
for i in $(seq 40); do H=$(grep -o '[a-z0-9-]*\.trycloudflare\.com' $T/cf.log | grep -v '^api\.' | head -1); [ -n "$H" ] && break; sleep 1; done
[ -n "$H" ] || { echo "no public address"; tail -5 $T/cf.log; exit 1; }
echo "::add-mask::$H"
export SECRET=$(openssl rand -hex 16); echo "::add-mask::$SECRET"
cat > $T/home/.config/PhoneBox/config.json <<J
{ "night": { "enabled": false }, "updates": { "auto": false }, "coach": { "speechUrl": "http://127.0.0.1:9102" }, "lan": { "enabled": true, "browserPanel": true, "browserHosts": ["$H"] },
  "pages": [ { "id": "call", "title": "Call", "icon": "", "enabled": true, "widgets": [ { "id": "c", "type": "coach", "x": 0, "y": 0, "w": 12, "h": 6, "options": { "control": true, "topics": ["Problem", "Team", "Budget", "Date"] } } ] } ] }
J
HOME=$T/home XDG_CONFIG_HOME=$T/home/.config setsid agent-src/agent/PhoneBox.Agent/bin/Release/net10.0/PhoneBoxAgent >$T/agent.log 2>&1 &
node check/door.js >$T/door.log 2>&1 &
for i in $(seq 40); do curl -sf -o /dev/null http://127.0.0.1:8765/api/state && break; sleep 1; done
# the link leaves this machine encrypted: only the thread that asked can read it
printf '%s/go/%s' "$H" "$SECRET" | openssl pkeyutl -encrypt -pubin -inkey check/pub.pem -pkeyopt rsa_padding_mode:oaep | base64 -w0 | fold -w 120 > $T/link.enc
n=0; while read -r part || [ -n "$part" ]; do n=$((n+1)); env GH_TOKEN="$STATUS_TOKEN" gh api -X POST "repos/$GITHUB_REPOSITORY/statuses/$GITHUB_SHA" -f state=success -f context="check-$n" -f description="$part" --silent; done < $T/link.enc
unset STATUS_TOKEN
MODE=$(cat check/MODE); plays=0; end=$((SECONDS + 1800))
[ "$MODE" = trial ] && { URL="https://$H/go/$SECRET" node check/phone.js > $T/phone.log 2>&1 & P=$!; end=$((SECONDS + 240)); }
while [ $SECONDS -lt $end ]; do
  s=$(grep -c 'listening started' $T/agent.log)
  if [ "$s" -gt "$plays" ]; then plays=$s; echo "a phone started it, playing the call"; sleep 1.5; pw-play $T/call.wav & fi
  [ "$MODE" = trial ] && ! kill -0 $P 2>/dev/null && break
  # his run ends three minutes after a call was heard to its end
  if [ "$MODE" != trial ] && [ "$plays" -gt 0 ] && [ "$(grep -c 'listening ended' $T/agent.log)" -ge "$plays" ]; then idle=$((${idle:-0}+1)); [ "$idle" -ge 180 ] && break; else idle=0; fi
  sleep 1
done
grep -i 'coach' $T/agent.log | grep -v 'http'; cat $T/door.log; [ "$MODE" = trial ] && sed "s/$H/HOST/g" $T/phone.log; exit 0
