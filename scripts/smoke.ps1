$base = "http://localhost:5119"

function Call($method, $path, $bodyObj) {
    $p = @{ Uri = "$base$path"; Method = $method; ContentType = "application/json" }
    if ($bodyObj) { $p.Body = ($bodyObj | ConvertTo-Json -Depth 5) }
    try {
        $r = Invoke-WebRequest @p -UseBasicParsing
        [pscustomobject]@{ Status = [int]$r.StatusCode; Body = $r.Content }
    } catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        [pscustomobject]@{ Status = $code; Body = $_.ErrorDetails.Message }
    }
}

$cash = Call POST "/accounts" @{ code="cash-$(Get-Random)"; name="Cash";    kind="asset";   currency="USD" }
$rev  = Call POST "/accounts" @{ code="rev-$(Get-Random)";  name="Revenue"; kind="revenue"; currency="USD" }
$cashId = ($cash.Body | ConvertFrom-Json).id
$revId  = ($rev.Body  | ConvertFrom-Json).id
"accounts        : $($cash.Status) $($rev.Status)   expect 201 201"

$key  = "demo-$(Get-Random)"
$good = @(
    @{ accountId=$cashId; currency="USD"; amountMinor =  2500 },
    @{ accountId=$revId;  currency="USD"; amountMinor = -2500 })

$first  = Call POST "/entries" @{ idempotencyKey=$key; description="sale"; lines=$good }
$replay = Call POST "/entries" @{ idempotencyKey=$key; description="sale"; lines=$good }
$sameId = ($first.Body | ConvertFrom-Json).id -eq ($replay.Body | ConvertFrom-Json).id

"first entry     : $($first.Status)   expect 201"
"retry replayed  : $($replay.Status)   same id: $sameId   expect 200 True"

$different = @(
    @{ accountId=$cashId; currency="USD"; amountMinor =  999 },
    @{ accountId=$revId;  currency="USD"; amountMinor = -999 })
"key reused      : $((Call POST '/entries' @{ idempotencyKey=$key; description='other'; lines=$different }).Status)   expect 409"

$bad = @(
    @{ accountId=$cashId; currency="USD"; amountMinor =  2500 },
    @{ accountId=$revId;  currency="USD"; amountMinor = -2400 })
"unbalanced      : $((Call POST '/entries' @{ idempotencyKey="demo-$(Get-Random)"; description='wrong'; lines=$bad }).Status)   expect 422"

"balance         : $((Call GET "/accounts/$cashId/balance" $null).Body)"
"unknown account : $((Call GET "/accounts/$([guid]::NewGuid())/balance" $null).Status)   expect 404"
"reconciliation  : $((Call GET '/reconciliation' $null).Body)"