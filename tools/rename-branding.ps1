$ErrorActionPreference = 'Stop'

$root = Join-Path $PSScriptRoot '..\src\BandcampDownloader'

$files = Get-ChildItem -Path $root -Recurse -Filter *.xaml

foreach ($file in $files) {
    $path = $file.FullName
    $content = [System.IO.File]::ReadAllText($path)
    $updated = $content.Replace('BandcampDownloader;component', 'FetchMax;component')
    $updated = $updated.Replace('DefaultAssembly="BandcampDownloader"', 'DefaultAssembly="FetchMax"')

    if ($updated -ne $content) {
        $utf8Bom = New-Object System.Text.UTF8Encoding $true
        [System.IO.File]::WriteAllText($path, $updated, $utf8Bom)
        Write-Output "Updated: $path"
    }
}

Write-Output 'Rename complete.'
