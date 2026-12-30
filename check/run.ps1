$ErrorActionPreference = 'Stop'
$w = "$env:RUNNER_TEMP\c"; ni -it d $w -f | Out-Null; $out = "$pwd\result"; ni -it d $out -f | Out-Null
# ---- a made-up call, spoken by Windows' own voices
Add-Type -AssemblyName System.Speech
$lines = 'We lose a day a week building the same report by hand.', 'There are six of us in operations, and our finance lead also needs the numbers every Monday.', 'Our director signs it off. She wants something running before the end of March.', 'The budget is not fixed yet, but it has to be less than what we pay the agency today.'
$i = 0; foreach ($l in $lines) { $s = New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.SetOutputToWaveFile("$w\$i.wav"); $s.Speak($l); $s.Dispose(); $i++ }
function Say($n) { (New-Object System.Media.SoundPlayer "$w\$n.wav").PlaySync() }
# ---- speech server
Start-Process -FilePath (gci "$env:RUNNER_TEMP\whisper" -r -filter whisper-server.exe)[0].FullName -ArgumentList '-m', "$env:RUNNER_TEMP\ggml-base.en.bin", '--port', '9102', '-t', '4', '--inference-path', '/v1/audio/transcriptions' -RedirectStandardError "$out\whisper.txt" -RedirectStandardOutput "$w\w.txt" -WindowStyle Hidden
# ---- agent
$cfg = Get-Content agent-src/agent/PhoneBox.Agent/config.default.json -Raw
@"
{ "coach": { "speechUrl": "http://127.0.0.1:9102" }, "updates": { "auto": false }, "pages": [ { "id": "call", "title": "Call", "icon": "", "enabled": true, "widgets": [ { "id": "c", "type": "coach", "x": 0, "y": 0, "w": 12, "h": 6, "options": { "control": true, "topics": ["Problem", "Team", "Budget", "Date"] } } ] } ] }
"@ | Set-Content "$w\config.json"
$exe = (gci agent-src/agent/PhoneBox.Agent/bin/Release/net10.0-windows10.0.19041.0 -r -filter PhoneBoxAgent.exe)[0].FullName
Start-Process $exe -ArgumentList '--config', "$w\config.json" -RedirectStandardOutput "$out\agent.txt" -RedirectStandardError "$out\agent-err.txt"
$b = 'http://127.0.0.1:8765'; $q = 'widget=call%2Fc'
foreach ($n in 1..30) { try { $r = irm "$b/api/coach?$q"; break } catch { sleep 1 } }
"BEFORE: $($r | ConvertTo-Json -Compress)"
try { $a = irm "$b/api/state"; } catch {}
# ---- the phone's screen, in a phone-size browser
$shot = Start-Process node -ArgumentList 'check/phone.js' -PassThru -NoNewWindow -RedirectStandardOutput "$out\phone.txt" -RedirectStandardError "$out\phone-err.txt"
foreach ($n in 1..40) { if ((irm "$b/api/coach?$q").state -eq 'listening') { break }; sleep 1 }
sleep 2
function Wait-For($word, $sec) { $t = Get-Date; while (((Get-Date) - $t).TotalSeconds -lt $sec) { $s = irm "$b/api/coach?$q"; if (($s.said.text -join ' ') -match $word) { return "HEARD '$word' after $([int]((Get-Date) - $t).TotalSeconds) s" }; sleep -m 500 }; "NOT HEARD '$word': $($s | ConvertTo-Json -Compress -Depth 5)" }
Say 0; Wait-For 'report' 40
Say 1; Wait-For 'finance|six' 40
# ---- another default output during the call, as when headphones go in
function Outs { $st = irm "$b/api/controls/state"; $d = if ($st.audio) { $st.audio.devices } else { $st.devices }; @($d | ? direction -eq 'output') }
$dev = Outs
"OUTPUTS: $(($dev | % { "$($_.name)$(if ($_.default) { ' [default]' })" }) -join ' | ')"
$other = @($dev | ? { -not $_.default })
if ($other.Count) {
  "SWITCH: $(irm -Method Post "$b/api/controls/command/default?id=$([uri]::EscapeDataString($other[0].id))" | ConvertTo-Json -Compress)"; sleep 3
  "DEFAULT NOW: $((Outs | ? default).name)"; Say 2; Wait-For 'director|March' 40
} else { 'ONLY ONE OUTPUT: the switch was not tried' }
Say 3; Wait-For 'budget|agency' 40
$shot.WaitForExit(60000) | Out-Null
"AFTER STOP: $((irm "$b/api/coach?$q").state)"
gc "$out\agent.txt" | sls 'coach|warn|fail'
gc "$out\phone.txt", "$out\phone-err.txt"
