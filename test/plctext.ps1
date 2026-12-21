# plctext.ps1 - compila ed esegue le prove di src\PlcText.cs, senza TIA Portal.
#
#   .\test\plctext.ps1
#
# Usa il csc di .NET Framework 4.x, come build.ps1. I file di prova sono in
# test\fixtures\plctext (rigenerabili con test\fixtures\make_plctext.py).

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

$out = Join-Path ([IO.Path]::GetTempPath()) 'tia-mcp-plctext-tests.exe'
& $csc -nologo -target:exe "-out:$out" `
    (Join-Path $root 'src\PlcText.cs') (Join-Path $root 'src\Json.cs') (Join-Path $root 'test\PlcTextTests.cs')
if ($LASTEXITCODE -ne 0) { throw "Compilazione delle prove fallita." }

& $out (Join-Path $root 'test\fixtures\plctext')
$code = $LASTEXITCODE
Remove-Item $out -ErrorAction SilentlyContinue
exit $code
