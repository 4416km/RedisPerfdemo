param(
    [string]$BaseUrl = 'http://localhost:8080/api/redis'
)

$ErrorActionPreference = 'Stop'
$prefix = 'redis-perf-api-test:' + [guid]::NewGuid().ToString('N')
$keys = @("$prefix`:string", "$prefix`:hash", "$prefix`:list", "$prefix`:set", "$prefix`:sorted")

function Request([string]$Method, [string]$Path, $Body = $null) {
    $args = @{ Method = $Method; Uri = "$BaseUrl$Path"; Headers = @{ Accept = 'application/json' } }
    if ($null -ne $Body) {
        $args.ContentType = 'application/json'
        $args.Body = ConvertTo-Json -InputObject $Body -Compress
    }
    Invoke-RestMethod @args
}

function Check([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function ExpectStatus([int]$Status, [scriptblock]$Operation) {
    try { & $Operation | Out-Null }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $Status) { return }
        throw
    }
    throw "Expected HTTP $Status."
}

try {
    $string = [uri]::EscapeDataString($keys[0])
    $hash = [uri]::EscapeDataString($keys[1])
    $list = [uri]::EscapeDataString($keys[2])
    $set = [uri]::EscapeDataString($keys[3])
    $sorted = [uri]::EscapeDataString($keys[4])

    Check ((Request GET '/ping').milliseconds -ge 0) 'PING failed'
    Check ((Request PUT '/strings' @{ key = $keys[0]; value = ''; expirySeconds = 60 }).stored) 'String SET failed'
    Check ((Request GET "/strings?key=$string").value -ceq '') 'Empty string did not round-trip'
    Check ((Request GET "/keys/exists?key=$string").exists) 'Key existence failed'
    Check ((Request PUT '/keys/expiry' @{ key = $keys[0]; seconds = 120 }).updated) 'Expiry failed'
    $ttl = (Request GET "/keys/ttl?key=$string").milliseconds
    Check ($ttl -gt 0 -and $ttl -le 120000) 'Key TTL failed'
    ExpectStatus 400 { Request PUT '/strings' @{ key = $keys[0]; value = 'x'; expirySeconds = 0 } }
    ExpectStatus 400 { Request GET '/strings' }
    ExpectStatus 400 { Request GET "/lists?key=$list&start=0&stop=1000" }
    ExpectStatus 400 { Request POST '/lists/push' @{ key = $keys[2]; value = 'x'; side = 'middle' } }
    ExpectStatus 400 { Request PUT '/sorted-sets' @{ key = $keys[4]; member = 'm' } }
    ExpectStatus 409 { Request GET "/hashes?key=$string&field=wrongtype" }
    Check ((Request PUT '/strings' @{ key = $keys[0]; value = '10' }).stored) 'Counter SET failed'
    Check ((Request POST '/strings/increment' @{ key = $keys[0]; amount = 5 }).value -eq 15) 'String increment failed'
    Check ((Request GET "/keys/ttl?key=$string").milliseconds -eq -1) 'String overwrite should clear expiry'

    Check ((Request PUT '/hashes' @{ key = $keys[1]; field = 'f'; value = 'one' }).added) 'Hash add failed'
    Check (-not (Request PUT '/hashes' @{ key = $keys[1]; field = 'f'; value = 'two' }).added) 'Hash update flag incorrect'
    Check ((Request GET "/hashes?key=$hash&field=f").value -ceq 'two') 'Hash GET failed'
    Check ((Request DELETE "/hashes?key=$hash&field=f").deleted) 'Hash delete failed'
    ExpectStatus 404 { Request GET "/hashes?key=$hash&field=f" }

    Check ((Request POST '/lists/push' @{ key = $keys[2]; value = 'a'; side = 'left' }).length -eq 1) 'List push failed'
    Check ((Request POST '/lists/push' @{ key = $keys[2]; value = 'b'; side = 'right' }).length -eq 2) 'List push failed'
    Check (((Request GET "/lists?key=$list").values -join ',') -ceq 'a,b') 'List range failed'
    Check ((Request POST '/lists/pop' @{ key = $keys[2]; side = 'right' }).value -ceq 'b') 'List pop failed'
    Check ((Request POST '/lists/pop' @{ key = $keys[2]; side = 'left' }).value -ceq 'a') 'List pop failed'
    ExpectStatus 404 { Request POST '/lists/pop' @{ key = $keys[2]; side = 'left' } }

    Check ((Request PUT '/sets' @{ key = $keys[3]; member = 'm' }).added) 'Set add failed'
    Check ((Request GET "/sets/contains?key=$set&member=m").contains) 'Set contains failed'
    Check ((Request GET "/sets/sample?key=$set&count=1").members[0] -ceq 'm') 'Set sample failed'
    Check ((Request DELETE "/sets?key=$set&member=m").removed) 'Set remove failed'

    Check ((Request PUT '/sorted-sets' @{ key = $keys[4]; member = 'm'; score = 1.5 }).added) 'Sorted set add failed'
    Check ((Request GET "/sorted-sets/score?key=$sorted&member=m").score -eq 1.5) 'Sorted set score failed'
    $entry = (Request GET "/sorted-sets?key=$sorted").entries[0]
    Check ($entry.member -ceq 'm' -and $entry.score -eq 1.5) 'Sorted set range failed'
    Check ((Request DELETE "/sorted-sets?key=$sorted&member=m").removed) 'Sorted set remove failed'
    ExpectStatus 404 { Request GET "/sorted-sets/score?key=$sorted&member=m" }
    Write-Output 'Redis Web API smoke tests passed.'
}
finally {
    foreach ($key in $keys) {
        $escaped = [uri]::EscapeDataString($key)
        Request DELETE "/keys?key=$escaped" | Out-Null
    }
}
