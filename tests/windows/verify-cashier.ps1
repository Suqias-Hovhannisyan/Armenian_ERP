# Run from the repository root after publishing both projects as in windows-pos.yml.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Data
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$instance = 'RetailPosTest' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$base = 'http://127.0.0.1:5080'
$db = "Server=(localdb)\$instance;Integrated Security=True;Database=RetailPos;TrustServerCertificate=True"

function Invoke-Database($connectionString, $query) {
    $conn = New-Object System.Data.SqlClient.SqlConnection $connectionString
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;`n" + $query
        $cmd.ExecuteScalar()
    } finally { $conn.Dispose() }
}

function Invoke-Retail($method, $path, $body) {
    $params = @{ Uri = "$base$path"; Method = $method; Headers = $adminHeaders }
    if ($null -ne $body) {
        $params.Body = ConvertTo-Json -InputObject $body -Compress -Depth 6
        $params.ContentType = 'application/json'
    }
    Invoke-RestMethod @params
}

function Wait-For($action, $description) {
    $end = [datetime]::UtcNow.AddSeconds(45)
    do {
        $result = & $action
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    } while ([datetime]::UtcNow -lt $end)
    throw "Timed out waiting for $description"
}

function Get-Control($id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    Wait-For {
        $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element -and $element.Current.IsEnabled -and -not $element.Current.IsOffscreen) { $element }
    } "enabled control $id"
}

function Set-Text($id, $value) {
    $control = Get-Control $id
    $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}

function Click-Control($id) {
    $control = Get-Control $id
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Open-Cashier {
    $script:cashier = Start-Process -PassThru -FilePath (Resolve-Path 'dist/pos/Retail.Pos.Windows.exe')
    $script:window = Wait-For {
        $cashier.Refresh()
        if ($cashier.HasExited) { throw "Cashier exited at startup: $($cashier.ExitCode)" }
        if ($cashier.MainWindowHandle -ne [intptr]::Zero) {
            [System.Windows.Automation.AutomationElement]::FromHandle($cashier.MainWindowHandle)
        }
    } 'the published cashier window'
}

$localDb = Get-Command SqlLocalDB -ErrorAction SilentlyContinue
if (!$localDb) {
    $localDb = Get-ChildItem "$env:ProgramFiles\Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe" |
        Sort-Object FullName -Descending | Select-Object -First 1
}
if (!$localDb) { throw 'SQL Server LocalDB runtime missing.' }
$sqlLocalDb = $localDb.Source
if (!$sqlLocalDb) { $sqlLocalDb = $localDb.FullName }

try {
    & $sqlLocalDb create $instance -s
    if ($LASTEXITCODE -ne 0) { throw 'Could not start LocalDB.' }
    Invoke-Database ($db.Replace('Database=RetailPos','Database=master')) 'CREATE DATABASE RetailPos'
    foreach ($file in (Get-ChildItem src/Retail.Api/Database/*.sql | Sort-Object Name)) {
        $sql = Get-Content $file.FullName -Raw -Encoding UTF8
        foreach ($batch in ($sql -split '(?im)^\s*GO\s*$')) {
            if ($batch.Trim()) { Invoke-Database $db $batch }
        }
    }
    $env:ConnectionStrings__Retail = $db
    $env:RetailAccess__AdminToken = [guid]::NewGuid().ToString('N')
    $adminHeaders = @{ Authorization = "Bearer $env:RetailAccess__AdminToken" }
    $env:ASPNETCORE_URLS = $base
    $api = Start-Process -FilePath (Resolve-Path 'dist/api/Retail.Api.exe') -PassThru
    Wait-For {
        if ($api.HasExited) { throw "API exited at startup: $($api.ExitCode)" }
        try { $null = Invoke-Retail GET '/api/products'; $true } catch { $false }
    } 'SQL-backed API readiness' | Out-Null

    $email = 'cashier@example.test'
    $password = 'Desk1!' + [guid]::NewGuid().ToString('N')
    $ordinary = Invoke-Retail POST '/api/products' @{
        requestId = [guid]::NewGuid(); sku = 'ORD'; name = 'Bread'; unitPriceAmd = 150
    }
    $marked = Invoke-Retail POST '/api/products' @{
        requestId = [guid]::NewGuid(); sku = 'DM'; name = 'Marked unit'; unitPriceAmd = 450
    }
    $barcode = '1234567890128'
    $gtin = '04006381333931'
    $unit = "01${gtin}21WINDOWSQA"
    Invoke-Retail PUT "/api/products/$($ordinary.id)/identifiers" @{ barcode = $barcode; requiresMarking = $false }
    Invoke-Retail PUT "/api/products/$($marked.id)/identifiers" @{ gtin = $gtin; requiresMarking = $true }
    Invoke-Retail POST '/api/receipts' @{ requestId = [guid]::NewGuid(); productId = $ordinary.id; quantity = 2 }
    Invoke-Retail POST '/api/receipts' @{ requestId = [guid]::NewGuid(); productId = $marked.id; quantity = 1; markingCodes = @($unit) }

    $env:RetailApi__BaseUrl = $base
    Open-Cashier
    Set-Text Email $email
    Set-Text Password $password
    Click-Control Register
    $account = Wait-For {
        Invoke-Retail GET '/api/auth/accounts' | ForEach-Object { $_ } | Where-Object email -eq $email
    } 'the newly registered account'
    Set-Text Password $password
    Click-Control SignIn
    $null = Get-Control RefreshAccess
    Invoke-Retail PUT "/api/auth/accounts/$($account.id)/role" @{ role = 'Cashier' }
    Click-Control RefreshAccess
    $null = Get-Control Scanner

    # Relaunch the actual published binary using the same Windows profile.
    if (!$cashier.CloseMainWindow() -or !$cashier.WaitForExit(10000)) { throw 'Cashier did not close.' }
    Open-Cashier
    foreach ($scan in @($barcode, $unit)) {
        Set-Text Scanner $scan
        Click-Control ScanItem
        Wait-For {
            ((Get-Control Scanner).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '')
        } 'scan to be accepted' | Out-Null
    }
    Click-Control CheckoutButton
    $receiptBox = Get-Control ReceiptText
    $receiptText = $receiptBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ($receiptText -notmatch '600') { throw 'Receipt does not display the expected 600 AMD.' }

    $grouped = Invoke-Database $db @'
SELECT COUNT(*) FROM dbo.PosReceipts r
WHERE (SELECT COUNT(*) FROM dbo.PosReceiptLines l WHERE l.ReceiptId = r.Id) = 2
'@
    if ($grouped -ne 1) { throw 'Expected a single two-line receipt in the database.' }
    $plainStock = Invoke-Retail GET "/api/products/$($ordinary.id)/stock"
    $markedStock = Invoke-Retail GET "/api/products/$($marked.id)/stock"
    if ($plainStock.quantity -ne 1 -or $markedStock.quantity -ne 0) { throw 'Incorrect post-sale stock.' }
    Click-Control LogoutButton
    $null = Get-Control SignIn
    Write-Output 'PASS: native Windows registration, pending approval, sign-in, session restore after relaunch, mixed 600 AMD checkout, stock and logout.'
} finally {
    if ($cashier -and !$cashier.HasExited) { Stop-Process -Id $cashier.Id -Force }
    if ($api -and !$api.HasExited) { Stop-Process -Id $api.Id -Force }
    & $sqlLocalDb stop $instance -k
    & $sqlLocalDb delete $instance
}
