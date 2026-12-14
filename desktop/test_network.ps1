$ErrorActionPreference = 'Stop'
Import-Module ([IO.Path]::Combine($PSHOME, 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1')) -Force
Import-Module ([IO.Path]::Combine($PSHOME, 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1')) -Force
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$TestRoot = Join-Path ([IO.Path]::GetTempPath()) ('TeamTicket-Network-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $TestRoot | Out-Null
$Compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$TestExe = Join-Path $TestRoot 'NetworkTests.exe'
& $Compiler /nologo /target:exe /main:NetworkTests /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/out:$TestExe" (Join-Path $PSScriptRoot 'Launcher.cs') (Join-Path $PSScriptRoot 'NetworkSupport.cs') (Join-Path $PSScriptRoot 'TailscaleInstaller.cs') (Join-Path $PSScriptRoot 'Uninstaller.cs') (Join-Path $PSScriptRoot 'Updater.cs') (Join-Path $PSScriptRoot 'NetworkTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Network tests did not compile.' }
& $TestExe
if ($LASTEXITCODE -ne 0) { throw 'Network tests failed.' }
& $TestExe --cleanup-check
if ($LASTEXITCODE -ne 0) { throw 'Cleanup guard tests failed.' }
Write-Host "Test artifact: $TestRoot"
