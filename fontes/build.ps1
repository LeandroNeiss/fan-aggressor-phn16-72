param([string]$Destination = (Join-Path $PSScriptRoot 'FanAggressor.exe'))
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x não encontrado.' }
$target = [IO.Path]::GetFullPath($Destination)
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /reference:System.Management.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Core.dll /reference:Microsoft.CSharp.dll "/win32res:$(Join-Path $PSScriptRoot 'app.res')" "/resource:$(Join-Path $PSScriptRoot 'fan.ico'),FanAggressor.fan.ico" "/out:$target" $sources
if ($LASTEXITCODE -ne 0) { throw 'Falha na compilação.' }
Write-Output $target
# Instalador (opcional): com o NSIS instalado, gere com
#   & "${env:ProgramFiles(x86)}\NSIS\makensis.exe" (Join-Path $PSScriptRoot '..\instalador\FanAggressor.nsi')
