param(
    [string]$Command = "migrate",
    [string]$Config = "flyway.conf",
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs
)

$flyway = Get-Command flyway -ErrorAction SilentlyContinue
if (-not $flyway)
{
    Write-Error "Flyway CLI not found. Install it or add it to PATH."
    exit 1
}

if (-not (Test-Path $Config))
{
    Write-Error "Missing $Config. Copy flyway.conf.example to flyway.conf and edit."
    exit 1
}

& $flyway.Path "-configFiles=$Config" $Command @ExtraArgs
