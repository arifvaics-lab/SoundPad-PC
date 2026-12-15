@echo off
setlocal
echo Starting Local Network (LAN) Auto-Update Server on port 8765...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$rel = '%~dp0release'; " ^
  "if (!(Test-Path \"$rel\Soundpad.exe\")) { Write-Host 'Run publish_update.bat first!'; exit 1 }; " ^
  "$ip = (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -notmatch 'Loopback' -and $_.IPAddress -notmatch '^169\.254\.' } | Select-Object -First 1 -ExpandProperty IPAddress); " ^
  "if (!$ip) { $ip = '127.0.0.1' }; " ^
  "$verLine = (Get-Content \"$rel\version.txt\" | Select-Object -First 1).Trim(); " ^
  "$manifest = \"$verLine`r`nhttp://${ip}:8765/Soundpad.exe\"; " ^
  "Write-Host \"UpdateManifestUrl for User\\soundpad_config.xml:\"; " ^
  "Write-Host \"  http://${ip}:8765/version.txt\" -ForegroundColor Green; " ^
  "Write-Host 'Press Ctrl+C to stop server.'; " ^
  "$listener = New-Object System.Net.HttpListener; " ^
  "$listener.Prefixes.Add('http://+:8765/'); " ^
  "try { $listener.Start() } catch { Write-Host 'Run as Administrator or use localhost if port binding is blocked.'; exit 1 }; " ^
  "while ($listener.IsListening) { " ^
  "  $ctx = $listener.GetContext(); " ^
  "  $req = $ctx.Request.RawUrl; " ^
  "  $res = $ctx.Response; " ^
  "  if ($req -eq '/version.txt') { " ^
  "    $bytes = [System.Text.Encoding]::UTF8.GetBytes($manifest); " ^
  "    $res.ContentType = 'text/plain'; $res.ContentLength64 = $bytes.Length; $res.OutputStream.Write($bytes, 0, $bytes.Length); " ^
  "  } elseif ($req -eq '/Soundpad.exe') { " ^
  "    $bytes = [System.IO.File]::ReadAllBytes(\"$rel\Soundpad.exe\"); " ^
  "    $res.ContentType = 'application/octet-stream'; $res.ContentLength64 = $bytes.Length; $res.OutputStream.Write($bytes, 0, $bytes.Length); " ^
  "  } else { $res.StatusCode = 404 }; " ^
  "  $res.Close(); " ^
  "}"
endlocal
