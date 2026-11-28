$ErrorActionPreference = 'Stop'
$base = 'http://localhost'
$inbox = 'http://localhost:8099'

function Wait-Otp([string]$purpose, [int]$timeoutSeconds = 10) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $messages = Invoke-RestMethod "$inbox/sms/inbox"
        $message = $messages | Where-Object { $_.purpose -eq $purpose } | Select-Object -First 1
        if ($message) {
            $match = [regex]::Match($message.body, '\b(\d{6})\b')
            if ($match.Success) { return $match.Groups[1].Value }
        }
        Start-Sleep -Milliseconds 400
    }
    throw "No OTP with purpose $purpose arrived"
}

function Post-Json([string]$uri, $body, $session, $headers) {
    $params = @{
        Uri = $uri
        Method = 'Post'
        ContentType = 'application/json'
        Body = ($body | ConvertTo-Json -Depth 5)
    }
    if ($session) { $params.WebSession = $session }
    if ($headers) { $params.Headers = $headers }
    Invoke-RestMethod @params
}

Write-Host '1. Web OTP request'
Post-Json "$base/web/auth/otp/request" @{ phone = '+15551234567' } $null $null | Out-Null
$webOtp = Wait-Otp 'OtpWebLogin'
Write-Host "   OTP received: $webOtp"

Write-Host '2. Web OTP verify'
$web = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$webSession = Post-Json "$base/web/auth/otp/verify" @{ phone = '+15551234567'; code = $webOtp } $web $null
Write-Host "   signed in as $($webSession.displayName) ($($webSession.role))"

Write-Host '3. Load entities and contacts'
$entities = Invoke-RestMethod "$base/web/v1/entities" -WebSession $web
$contacts = Invoke-RestMethod "$base/web/v1/contacts" -WebSession $web
$entity = $entities | Select-Object -First 1
$contact = $contacts | Where-Object { $_.isSupervisor } | Select-Object -First 1
Write-Host "   entity=$($entity.name) supervisor=$($contact.displayName)"

Write-Host '4. Create alert'
$alert = Post-Json "$base/web/v1/alerts" @{
    severity = 'Critical'
    title = 'Smoke test checkout failure'
    message = 'End-to-end lab smoke test. Verify SMS hotlink and supervisor view.'
    entityId = $entity.id
    contactId = $contact.id
} $web @{ 'Idempotency-Key' = [guid]::NewGuid().ToString('N') }
Write-Host "   alert=$($alert.id) status=$($alert.status)"

Write-Host '5. Wait for dispatcher and delivery receipt'
$detail = $null
for ($i = 0; $i -lt 20; $i++) {
    Start-Sleep -Milliseconds 500
    $detail = Invoke-RestMethod "$base/web/v1/alerts/$($alert.id)" -WebSession $web
    if ($detail.status -eq 'Delivered') { break }
}
Write-Host "   alert status=$($detail.status) sent=$($detail.sentAt) delivered=$($detail.deliveredAt)"
if ($detail.status -ne 'Delivered') { throw 'Alert did not reach Delivered' }

Write-Host '6. Read alert SMS and extract hotlink'
$inboxMessages = Invoke-RestMethod "$inbox/sms/inbox"
$alertSms = $inboxMessages | Where-Object { $_.purpose -eq 'AlertNotification' } | Select-Object -First 1
$link = [regex]::Match($alertSms.body, 'https?://\S+').Value
$token = [regex]::Match($link, '/n/([a-f0-9]+)').Groups[1].Value
if (-not $token) { throw "No hotlink token in SMS: $($alertSms.body)" }
Write-Host "   hotlink=$link"

Write-Host '7. Mobile OTP request and verify'
Post-Json "$base/mobile/auth/otp/request" @{ phone = '+15557654321' } $null $null | Out-Null
$mobileOtp = Wait-Otp 'OtpMobileLogin'
$mobile = Post-Json "$base/mobile/auth/otp/verify" @{ phone = '+15557654321'; code = $mobileOtp } $null $null
Write-Host "   mobile role=$($mobile.role)"

Write-Host '8. Resolve hotlink through mobile API'
$mobileDetail = Invoke-RestMethod "$base/mobile/v1/notifications/by-token/$token" -Headers @{ Authorization = "Bearer $($mobile.token)" }
Write-Host "   supervisor sees: $($mobileDetail.alert.title) [$($mobileDetail.alert.status)]"

Write-Host ''
Write-Host 'SMOKE TEST PASSED'
Write-Host "  web login:     $($webSession.role)"
Write-Host "  alert:         $($detail.id) $($detail.status)"
Write-Host "  sms purpose:   $($alertSms.purpose)"
Write-Host "  hotlink token: $token"
Write-Host "  mobile view:   $($mobileDetail.alert.title)"
