# Run the isolated Koda build, or open it in Windows Sandbox when installed.
[CmdletBinding()]
param(
    [switch]$Sandbox,
    [switch]$PrepareOnly,
    [string]$DotNet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $repository '.scratchpad\Koda-Preview'
$app = Join-Path $folder 'app'
$exe = Join-Path $app 'Koda.exe'
$project = Join-Path $repository 'src\Koda\Koda.csproj'
$running = Get-Process -Name Koda -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($running) {
    throw 'Close Koda Preview before rebuilding it. Your regular Koda can stay open.'
}

& $DotNet publish $project -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:KodaPreview=true -o $app
if ($LASTEXITCODE -ne 0) { throw 'Preview build failed.' }

# The disposable guest sees only the application files. Its own profile starts empty.
$config = Join-Path $folder 'Koda Preview.wsb'
$hostFolder = [System.Security.SecurityElement]::Escape($app)
@"
<Configuration>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$hostFolder</HostFolder>
      <SandboxFolder>C:\KodaPreview</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>C:\KodaPreview\Koda.exe</Command></LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath $config -Encoding UTF8

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $folder 'Koda Preview.lnk'))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $app
$shortcut.Description = 'Koda Preview'
$shortcut.Save()

if (!$PrepareOnly) {
    if ($Sandbox) {
        Start-Process -FilePath $config
    } else {
        Start-Process -FilePath $exe -WorkingDirectory $app
    }
}
