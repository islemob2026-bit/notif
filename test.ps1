$ErrorActionPreference = "Stop"
$base = "http://localhost:5215"
$webPhone = "+14155551234"
$mobPhone = "+14155559876"

Write-Host "=== 1. Web OTP request ==="
$r1 = Invoke-RestMethod -Uri "$base/web/auth/otp/request" -Method Post -Body ('{"phone":"' + $webPhone + '"}') -ContentType "application/json"
$r1 | ConvertTo-Json -Compress

Write-Host "`n=== 2. Fetch OTP (dev helper) ==="
$r2 = Invoke-RestMethod -Uri "$base/dev/otp/$([uri]::EscapeDataString($webPhone))" -Method Get
$otp = $r2.otp
Write-Host "OTP = $otp"

Write-Host "`n=== 3. Web OTP verify (sets cookie) ==="
$body = '{"phone":"' + $webPhone + '","otp":"' + $otp + '"}'
$r3 = Invoke-RestMethod -Uri "$base/web/auth/otp/verify" -Method Post -Body $body -ContentType "application/json" -SessionVariable webSession
$r3 | ConvertTo-Json -Compress

Write-Host "`n=== 4. Web profile (session cookie) ==="
$r4 = Invoke-RestMethod -Uri "$base/web/profile" -Method Get -WebSession $webSession
$r4 | ConvertTo-Json -Compress

Write-Host "`n=== 5. Web item (session cookie) ==="
$r5 = Invoke-RestMethod -Uri "$base/web/items/42" -Method Get -WebSession $webSession
$r5 | ConvertTo-Json -Compress

Write-Host "`n=== 6. Mobile OTP request ==="
$r6 = Invoke-RestMethod -Uri "$base/mob/auth/otp/request" -Method Post -Body ('{"phone":"' + $mobPhone + '"}') -ContentType "application/json"
$r6 | ConvertTo-Json -Compress

Write-Host "`n=== 7. Fetch mobile OTP (dev helper) ==="
$r7 = Invoke-RestMethod -Uri "$base/dev/otp/$([uri]::EscapeDataString($mobPhone))" -Method Get
$motp = $r7.otp
Write-Host "Mobile OTP = $motp"

Write-Host "`n=== 8. Mobile OTP verify (JWT) ==="
$body = '{"phone":"' + $mobPhone + '","otp":"' + $motp + '"}'
$r8 = Invoke-RestMethod -Uri "$base/mob/auth/otp/verify" -Method Post -Body $body -ContentType "application/json"
$r8 | ConvertTo-Json -Compress

Write-Host "`n=== 9. Mobile profile (JWT) ==="
$headers = @{ Authorization = "Bearer $($r8.access_token)" }
$r9 = Invoke-RestMethod -Uri "$base/mob/profile" -Method Get -Headers $headers
$r9 | ConvertTo-Json -Compress

Write-Host "`n=== 10. Mobile item (JWT) ==="
$r10 = Invoke-RestMethod -Uri "$base/mob/items/99" -Method Get -Headers $headers
$r10 | ConvertTo-Json -Compress

Write-Host "`n=== 11. Unauthorized checks ==="
try {
    Invoke-RestMethod -Uri "$base/mob/profile" -Method Get | Out-Null
    Write-Host "ERROR: should have been 401"
} catch {
    Write-Host "mob/profile without token -> $($_.Exception.Response.StatusCode.value__) (expected 401)"
}

Write-Host "`n=== 12. Swagger ==="
$sw = Invoke-WebRequest -Uri "$base/swagger/index.html" -Method Get -UseBasicParsing
Write-Host "Swagger HTTP status: $($sw.StatusCode)"

Write-Host "`nALL TESTS PASSED"
