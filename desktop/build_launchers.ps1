$ErrorActionPreference = 'Stop'
Import-Module ([IO.Path]::Combine($PSHOME, 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1')) -Force
Import-Module ([IO.Path]::Combine($PSHOME, 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1')) -Force
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$Compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$CommonArgs = @('/nologo','/target:winexe','/platform:anycpu','/optimize+',
    '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll',
    '/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$Sources = @('Launcher.cs','NetworkSupport.cs','TailscaleInstaller.cs','Uninstaller.cs','Updater.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
foreach ($Entry in @(@('Program','小组工单.exe'),@('UninstallProgram','卸载小组工单.exe'),@('UpdateProgram','desktop\更新助手.exe'))) {
    & $Compiler @CommonArgs "/main:$($Entry[0])" "/out:$(Join-Path $ProjectRoot $Entry[1])" @Sources
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $($Entry[1])" }
}
Write-Host 'Built launcher, standalone uninstaller and update helper. Python runtime unchanged.'
