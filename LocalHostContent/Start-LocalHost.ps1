param(
    [int]$Port = 8080
)

$root = $PSScriptRoot
Write-Host "Serving localhost content from: $root"
Write-Host "Target URL: http://localhost:$Port/manifest.json"

$python = Get-Command python -ErrorAction SilentlyContinue
$pyLauncher = Get-Command py -ErrorAction SilentlyContinue
$npx = Get-Command npx -ErrorAction SilentlyContinue

Push-Location $root
try {
    if ($python) {
        & $python.Source -m http.server $Port
        exit $LASTEXITCODE
    }

    if ($pyLauncher) {
        & $pyLauncher.Source -m http.server $Port
        exit $LASTEXITCODE
    }

    if ($npx) {
        & $npx.Source http-server . -p $Port --cors
        exit $LASTEXITCODE
    }

    Write-Error "Couldn't find python, py, or npx. Install Python or Node.js, then re-run this script."
    exit 1
}
finally {
    Pop-Location
}

