# Installs the Verdict relay as a Windows service (docs/relay.md, "Install"). Run in an elevated PowerShell from
# the folder that holds verdict-relay.exe and appsettings.json, for example C:\Program Files\VerdictRelay.
$ErrorActionPreference = 'Stop'
$folder = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $folder 'verdict-relay.exe'
if (-not (Test-Path $exe)) { throw "verdict-relay.exe not found next to this script" }
$data = Join-Path $env:ProgramData 'VerdictRelay'
New-Item -ItemType Directory -Force -Path $data | Out-Null
# The service reads its settings from the machine environment (Relay__DataFolder, Relay__BackupFolder).
[Environment]::SetEnvironmentVariable('Relay__DataFolder', $data, 'Machine')
[Environment]::SetEnvironmentVariable('Relay__BackupFolder', (Join-Path $data 'backups'), 'Machine')
sc.exe create VerdictRelay binPath= "`"$exe`"" start= delayed-auto DisplayName= "Verdict relay"
sc.exe description VerdictRelay "Mailbox for sealed Verdict messages (docs/relay.md)"
sc.exe failure VerdictRelay reset= 86400 actions= restart/5000/restart/5000/restart/60000
# Restart also when the service stops itself with a non-zero exit code: after a self-update the relay exits with 75
# and the failure actions start the new executable (docs/relay.md, "Updates").
sc.exe failureflag VerdictRelay 1
sc.exe start VerdictRelay
