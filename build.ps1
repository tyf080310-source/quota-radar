param([switch]$Test)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if ($Test) {
  & $csc /nologo /target:exe "/out:$(Join-Path $here 'QuotaRadarTest.exe')" /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll (Join-Path $here 'QuotaLinks.cs') (Join-Path $here 'QuotaCore.cs') (Join-Path $here 'TestConsole.cs')
  exit $LASTEXITCODE
}
$refs = @(
  'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
  'System.Web.Extensions.dll', 'System.Net.Http.dll'
) | ForEach-Object { '/r:' + $_ }
& $csc /nologo /target:winexe "/out:$(Join-Path $here 'QuotaRadar.exe')" "/win32icon:$(Join-Path $here 'app.ico')" "/win32manifest:$(Join-Path $here 'app.manifest')" @refs (Join-Path $here 'QuotaLinks.cs') (Join-Path $here 'QuotaCore.cs') (Join-Path $here 'Program.cs')
exit $LASTEXITCODE
