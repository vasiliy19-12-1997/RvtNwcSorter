param(
    [string]$RevitPath,
    [ValidateSet('2022', '2024')]
    [string]$RevitVersion = '2024',
    [string]$MSBuildPath
)

$ErrorActionPreference = 'Stop'
if (-not $RevitPath) {
    $RevitPath = "D:\Programs\Revit $RevitVersion"
}

foreach ($assembly in 'RevitAPI.dll', 'RevitAPIUI.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $RevitPath $assembly) -PathType Leaf)) {
        throw "Cannot find $assembly in '$RevitPath'. Use -RevitPath for your Revit installation."
    }
}

if (-not $MSBuildPath) {
    $command = Get-Command MSBuild.exe -ErrorAction SilentlyContinue
    if ($command) {
        $MSBuildPath = $command.Source
    } else {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path -LiteralPath $vswhere) {
            $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' |
                Select-Object -First 1
        }
    }
}
if (-not $MSBuildPath) {
    throw 'MSBuild was not found. Use Visual Studio Developer PowerShell or pass -MSBuildPath.'
}

$solution = Join-Path $PSScriptRoot 'RevitNwcExportTool.sln'
& $MSBuildPath $solution /nologo /v:minimal /p:Configuration=Release /p:Platform=x64 "/p:RevitVersion=$RevitVersion" "/p:RevitApiDir=$RevitPath"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
