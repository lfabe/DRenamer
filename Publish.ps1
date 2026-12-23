param(
    [string]$VcRedistDirectory,
    [string]$Output = "$PSScriptRoot/artifacts/DrawingRenamer-win-x64",
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'

# The app's profile depends on its marker, not its SemVer label. Fail before publishing anything.
[xml]$project = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'src/DrawingRenamer/DrawingRenamer.csproj')
$versionNode = $project.SelectSingleNode('/Project/PropertyGroup/Version')
if ($null -ne $versionNode -and $versionNode.InnerText.Contains('-') -and -not $Preview) {
    throw 'Версия предварительная. Запустите Publish.ps1 с параметром -Preview и укажите новую пустую папку через -Output.'
}

# Never import another installation's settings mode or unlisted user files into a preview.
# Stable publication remains opt-in-free, but refuses to repack a marked preview directory.
$marker = Join-Path $Output 'DrawingRenamer.preview'
if ($Preview -and (Test-Path -LiteralPath $Output) -and (Get-ChildItem -LiteralPath $Output -Force | Select-Object -First 1)) {
    throw 'Для Preview укажите новую пустую папку через -Output.'
}
if (-not $Preview -and (Test-Path -LiteralPath $marker)) {
    throw 'Выходная папка принадлежит Preview. Для обычной сборки выберите новую пустую папку.'
}

if (-not $VcRedistDirectory) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($installation) {
            $VcRedistDirectory = Get-ChildItem -Path "$installation/VC/Redist/MSVC/*/x64/Microsoft.VC143.CRT" -Directory |
                Sort-Object { [version]$_.Parent.Parent.Name } -Descending |
                Select-Object -First 1 -ExpandProperty FullName
        }
    }
}
if (-not $VcRedistDirectory) {
    throw 'Укажите папку Microsoft.VC143.CRT для x64 через -VcRedistDirectory.'
}

$crtFiles = 'msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll'
foreach ($file in $crtFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $VcRedistDirectory $file) -PathType Leaf)) {
        throw "В папке Visual C++ Runtime отсутствует $file."
    }
}

# Both executables use the same self-contained win-x64 .NET runtime.
dotnet publish "$PSScriptRoot/src/DrawingRenamer.Updater" -c Release -p:RestoreLockedMode=true -o $Output
if ($LASTEXITCODE -ne 0) { throw 'Ошибка публикации модуля обновления.' }
dotnet publish "$PSScriptRoot/src/DrawingRenamer" -c Release -p:RestoreLockedMode=true -o $Output
if ($LASTEXITCODE -ne 0) { throw 'Ошибка публикации Drawing Renamer.' }

foreach ($file in $crtFiles) {
    Copy-Item -LiteralPath (Join-Path $VcRedistDirectory $file) -Destination $Output -Force
}
Copy-Item -LiteralPath "$PSScriptRoot/README.md" -Destination $Output -Force
Copy-Item -LiteralPath "$PSScriptRoot/LICENSE" -Destination $Output -Force
$docs = New-Item -ItemType Directory -Path (Join-Path $Output 'docs') -Force
Copy-Item -LiteralPath "$PSScriptRoot/docs/screenshot.jpg" -Destination $docs.FullName -Force
Copy-Item -LiteralPath "$PSScriptRoot/docs/readme" -Destination $docs.FullName -Recurse -Force
Copy-Item -LiteralPath "$PSScriptRoot/docs/auto-pdf-workers.md" -Destination $docs.FullName -Force
Copy-Item -LiteralPath "$PSScriptRoot/docs/template-example.json" -Destination $docs.FullName -Force
$licenseDocs = New-Item -ItemType Directory -Path (Join-Path $docs.FullName 'licenses') -Force
Copy-Item -LiteralPath "$PSScriptRoot/docs/licenses/README.md" -Destination $licenseDocs.FullName -Force

$required = @('DrawingRenamer.exe', 'DrawingRenamer.pri', 'coreclr.dll', 'pdfium.dll',
    'DrawingRenamer.Updater.exe', 'DrawingRenamer.Updater.dll', 'DrawingRenamer.Updater.runtimeconfig.json',
    'onnxruntime.dll', 'onnxruntime_providers_shared.dll',
    'ppocr/en_PP-OCRv5_rec_mobile.onnx', 'ppocr/eslav_PP-OCRv5_rec_mobile.onnx',
    'licenses/ppocr.txt', 'licenses/onnxruntime/LICENSE.txt', 'licenses/onnxruntime/ThirdPartyNotices.txt')
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $Output $file) -PathType Leaf)) {
        throw "В публикации отсутствует $file."
    }
}

if ($Preview) {
    $version = (Get-Item -LiteralPath (Join-Path $Output 'DrawingRenamer.dll')).VersionInfo.ProductVersion
    "Drawing Renamer preview: $version" | Set-Content -LiteralPath $marker -Encoding utf8NoBOM
}
$root = (Resolve-Path -LiteralPath $Output).Path
$files = Get-ChildItem -LiteralPath $root -File -Recurse | ForEach-Object {
    [IO.Path]::GetRelativePath($root, $_.FullName)
}
@($files + 'release-files.txt') | Sort-Object -Unique | Set-Content -LiteralPath (Join-Path $root 'release-files.txt') -Encoding utf8NoBOM
