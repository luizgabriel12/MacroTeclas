param(
    [string]$Destination = (Join-Path $PSScriptRoot 'dist\MacroTeclas.exe')
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$sourceFiles = @('Program.cs', 'MacroForm.cs', 'Macros.cs', 'Keyboard.cs', 'Playback.cs', 'PlaybackTimer.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$null = [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($Destination))

& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ /codepage:65001 `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll `
    "/out:$Destination" $sourceFiles
if ($LASTEXITCODE -ne 0) { throw "Falha na compilação do MacroTeclas ($LASTEXITCODE)." }
