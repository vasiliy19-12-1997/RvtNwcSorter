param(
    [string]$RevitPath = 'D:\Programs\Revit 2024'
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $output -Force | Out-Null

$source = Join-Path $PSScriptRoot 'Sorter.cs'
$settings = Join-Path $PSScriptRoot 'FolderSettings.cs'
$picker = Join-Path $PSScriptRoot 'WindowsFolderPicker.cs'
$common = @('/nologo', '/codepage:65001', '/optimize+', '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll')
& $compiler @common /target:winexe "/out:$output\RvtNwcSorter.exe" $source $settings $picker
if ($LASTEXITCODE -ne 0) { throw 'EXE build failed.' }

$api = Join-Path $RevitPath 'RevitAPI.dll'
$apiUi = Join-Path $RevitPath 'RevitAPIUI.dll'
$command = Join-Path $PSScriptRoot 'RevitCommand.cs'
& $compiler @common /target:library /platform:x64 /define:REVIT "/reference:$api" "/reference:$apiUi" "/out:$output\RvtNwcSorter2024.dll" $source $settings $picker $command
if ($LASTEXITCODE -ne 0) { throw 'Revit DLL build failed.' }
