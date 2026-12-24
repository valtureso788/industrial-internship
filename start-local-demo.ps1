$ErrorActionPreference = "Stop"

Push-Location $PSScriptRoot
try
{
    $composeFiles = @("-f", "docker-compose.yml", "-f", "docker-compose.local-demo.yml")
    $composeJson = & docker compose @composeFiles config --format json
    if ($LASTEXITCODE -ne 0)
    {
        throw "Could not read Docker Compose configuration."
    }

    $composeConfig = $composeJson | ConvertFrom-Json
    $password = $composeConfig.services.database.environment.POSTGRES_PASSWORD
    if ([string]::IsNullOrWhiteSpace($password))
    {
        throw "POSTGRES_PASSWORD is missing from .env."
    }

    & docker compose @composeFiles stop api nginx
    if ($LASTEXITCODE -ne 0)
    {
        throw "Could not stop the API and nginx containers."
    }

    & docker compose @composeFiles up -d database
    if ($LASTEXITCODE -ne 0)
    {
        throw "Could not start PostgreSQL."
    }

    $databaseReady = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++)
    {
        & docker compose @composeFiles exec -T database pg_isready -U apicatalog -d apicatalog | Out-Null
        if ($LASTEXITCODE -eq 0)
        {
            $databaseReady = $true
            break
        }

        Start-Sleep -Seconds 2
    }

    if (-not $databaseReady)
    {
        throw "PostgreSQL did not become ready in time."
    }

    $env:ASPNETCORE_ENVIRONMENT = "Production"
    $env:ASPNETCORE_URLS = "http://0.0.0.0:8080"
    $env:ConnectionStrings__DefaultConnection =
        "Host=127.0.0.1;Port=5433;Database=apicatalog;Username=apicatalog;Password=$password"
    $env:Access__AdminIps = "127.0.0.1,::1"
    $env:Access__TrustedProxyIps = ""

    & dotnet run --project .\ApiCatalog.Api --no-launch-profile
    if ($LASTEXITCODE -ne 0)
    {
        throw "The local API exited with an error."
    }
}
finally
{
    Pop-Location
}
