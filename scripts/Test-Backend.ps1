$password = Read-Host "Enter test database password" -AsSecureString

$credential = [PSCredential]::new(
    "rooted_hearths_test_app", $password)

$connection = New-Object System.Data.Common.DbConnectionStringBuilder

$connection["Host"] = "localhost"
$connection["Port"] = 5432
$connection["Database"] = "rooted_hearths_test"
$connection["Username"] = "rooted_hearths_test_app"
$connection["Password"] = $credential.GetNetworkCredential().Password

Remove-Item Env:ROOTED_HEARTHS_TEST_CONNECTION `
    -ErrorAction SilentlyContinue

$env:PGPASSWORD = $connection["Password"]

try {
    & "C:\Program Files\PostgreSQL\17\bin\psql.exe" `
        -h localhost `
        -U rooted_hearths_test_app `
        -d rooted_hearths_test `
        -w `
        -c "SELECT current_database(), current_user;"

    if ($LASTEXITCODE -ne 0) {
        throw "Test database authentication failed."
    }

    $env:ROOTED_HEARTHS_TEST_CONNECTION =
        $connection.ConnectionString

    dotnet test
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    Remove-Variable password, credential, connection
}