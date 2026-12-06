# Saves the DB connection string to user-secrets for Rag.Ingestion, built from .env.
# Run from anywhere: .\scripts\set-user-secrets.ps1
$repo = Split-Path $PSScriptRoot -Parent
$envFile = Join-Path $repo '.env'
if (-not (Test-Path $envFile)) { throw "Missing $envFile (copy .env.example to .env first)" }

$e = @{}
Get-Content $envFile | ForEach-Object {
    if ($_ -match '^\s*([^#=]+)=(.*)$') { $e[$matches[1].Trim()] = $matches[2].Trim() }
}
foreach ($k in 'POSTGRES_DB', 'POSTGRES_USER', 'POSTGRES_PASSWORD') {
    if (-not $e[$k]) { throw "$k is missing in .env" }
}
$port = if ($e['POSTGRES_HOST_PORT']) { $e['POSTGRES_HOST_PORT'] } else { '5433' }

$cs = "Host=localhost;Port=$port;Database=$($e.POSTGRES_DB);Username=$($e.POSTGRES_USER);Password=$($e.POSTGRES_PASSWORD)"
dotnet user-secrets set "ConnectionStrings:Rag" $cs --project (Join-Path $repo 'src\Rag.Ingestion') | Out-Null

# Show what was saved, with the password masked
dotnet user-secrets list --project (Join-Path $repo 'src\Rag.Ingestion') |
    ForEach-Object { $_ -replace 'Password=[^;]+', 'Password=***' }
