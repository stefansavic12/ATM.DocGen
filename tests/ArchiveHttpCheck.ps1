$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http

$workspace = Split-Path -Parent $PSScriptRoot
$assembly = Join-Path $workspace 'output\archive-http-build\bin\Atm.DocGen.Renderer\debug\Atm.DocGen.Renderer.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
    throw "Build the renderer with --artifacts-path output\archive-http-build first."
}

$root = Join-Path $workspace ("output\archive-http-check-" + [Guid]::NewGuid().ToString('N'))
$cliRoot = Join-Path $workspace ("output\auth-cli-check-" + [Guid]::NewGuid().ToString('N'))
$id = [Guid]::NewGuid()
$missingId = [Guid]::NewGuid()
$serviceKey = [Guid]::NewGuid().ToString('N')
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(5)
$process = $null
$rendererJob = $null

function New-TestPdf([string] $label) {
    $stream = [System.IO.MemoryStream]::new()
    try {
        $offsets = [System.Collections.Generic.List[long]]::new()
        function Write-Ascii([string] $text) {
            $bytes = [System.Text.Encoding]::ASCII.GetBytes($text)
            $stream.Write($bytes, 0, $bytes.Length)
        }
        function Write-Object([int] $number, [string] $body) {
            $offsets.Add($stream.Position)
            Write-Ascii "$number 0 obj`n$body`nendobj`n"
        }
        Write-Ascii "%PDF-1.4`n"
        Write-Object 1 '<< /Type /Catalog /Pages 2 0 R >>'
        Write-Object 2 '<< /Type /Pages /Kids [3 0 R] /Count 1 >>'
        Write-Object 3 '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>'
        $content = "BT /F1 10 Tf 10 50 Td ($label) Tj ET`n"
        $length = [System.Text.Encoding]::ASCII.GetByteCount($content)
        Write-Object 4 "<< /Length $length >>`nstream`n${content}endstream"
        Write-Object 5 '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'
        $xref = $stream.Position
        Write-Ascii "xref`n0 6`n0000000000 65535 f `n"
        foreach ($offset in $offsets) {
            Write-Ascii ($offset.ToString('D10', [System.Globalization.CultureInfo]::InvariantCulture) + " 00000 n `n")
        }
        Write-Ascii "trailer`n<< /Size 6 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n"
        return ,$stream.ToArray()
    }
    finally {
        $stream.Dispose()
    }
}

function Start-DocGen([string] $documentsRoot, [string] $rendererUrl) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $baseUrl = "http://127.0.0.1:$port"
    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = 'dotnet'
    $info.Arguments = "`"$assembly`" --api"
    $info.WorkingDirectory = $workspace
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['ASPNETCORE_URLS'] = $baseUrl
    $info.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
    $info.EnvironmentVariables['Logging__LogLevel__Default'] = 'Warning'
    $info.EnvironmentVariables['DocGen__ServiceKey'] = $serviceKey
    if ($rendererUrl) {
        $info.EnvironmentVariables['GotenbergBaseUrl'] = $rendererUrl
    }
    if ($documentsRoot) {
        $info.EnvironmentVariables['DocGen__Storage__DocumentsRoot'] = $documentsRoot
    }
    else {
        $info.EnvironmentVariables.Remove('DocGen__Storage__DocumentsRoot')
    }
    $script:process = [System.Diagnostics.Process]::Start($info)
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($script:process.HasExited) { throw "DocGen exited during startup: $($script:process.ExitCode)." }
        try {
            $response = $client.GetAsync("$baseUrl/openapi/v1.json").GetAwaiter().GetResult()
            try {
                if (-not $response.IsSuccessStatusCode) { throw "OpenAPI returned $($response.StatusCode)." }
                $openapi = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                if (-not $openapi.Contains('/api/documents/archive/{documentType}/{archiveId}')) {
                    throw 'Archive route missing from OpenAPI.'
                }
                return $baseUrl
            }
            finally { $response.Dispose() }
        }
        catch [System.Net.Http.HttpRequestException] {
            Start-Sleep -Milliseconds 100
        }
    }
    throw 'DocGen did not become ready.'
}

function Stop-DocGen {
    if ($null -ne $script:process) {
        if (-not $script:process.HasExited) {
            Stop-Process -Id $script:process.Id
            $script:process.WaitForExit()
        }
        $stdout = $script:process.StandardOutput.ReadToEnd()
        $stderr = $script:process.StandardError.ReadToEnd()
        if ($stdout) { Write-Host $stdout }
        if ($stderr) { Write-Host $stderr }
        $script:process.Dispose()
        $script:process = $null
    }
}

function Send-Archive([string] $method, [string] $url, [byte[]] $body, [string] $contentType, [string] $key = $serviceKey) {
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($method), $url)
    try {
        if ($key) { $request.Headers.Add('X-DocGen-Service-Key', $key) }
        if ($null -ne $body) {
            $request.Content = [System.Net.Http.ByteArrayContent]::new($body)
            $request.Content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($contentType)
        }
        return $client.SendAsync($request).GetAwaiter().GetResult()
    }
    finally { $request.Dispose() }
}

function Expect-Status($response, [int] $status) {
    if ([int]$response.StatusCode -ne $status) {
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        throw "Expected HTTP $status, received $([int]$response.StatusCode): $body"
    }
}

function Expect-Problem($response, [int] $status) {
    Expect-Status $response $status
    if ($response.Content.Headers.ContentType.MediaType -ne 'application/problem+json') {
        throw "HTTP $status did not return ProblemDetails."
    }
}

function Expect-Pdf($response, [byte[]] $expected) {
    Expect-Status $response 200
    $actual = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    if ($response.Content.Headers.ContentType.MediaType -ne 'application/pdf' -or
        [Convert]::ToBase64String($actual) -ne [Convert]::ToBase64String($expected)) {
        throw 'Returned PDF content or content type differs.'
    }
}

function Invoke-WithoutKey([string] $arguments) {
    $info = [System.Diagnostics.ProcessStartInfo]::new()
    $info.FileName = 'dotnet'
    $info.Arguments = "`"$assembly`" $arguments"
    $info.WorkingDirectory = $workspace
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['DocGen__ServiceKey'] = ''
    $child = [System.Diagnostics.Process]::Start($info)
    try {
        if (-not $child.WaitForExit(15000)) {
            Stop-Process -Id $child.Id
            $child.WaitForExit()
            throw 'DocGen process timed out.'
        }
        return @{
            ExitCode = $child.ExitCode
            Output = $child.StandardOutput.ReadToEnd() + $child.StandardError.ReadToEnd()
        }
    }
    finally { $child.Dispose() }
}

try {
    $pdf = New-TestPdf 'Synthetic A'
    $otherPdf = New-TestPdf 'Synthetic B'
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $rendererPort = $listener.LocalEndpoint.Port
    $listener.Stop()
    $rendererJob = Start-Job -ArgumentList $rendererPort, ([Convert]::ToBase64String($pdf)) -ScriptBlock {
        param($port, $pdfBase64)
        $ErrorActionPreference = 'Stop'
        $pdfBytes = [Convert]::FromBase64String($pdfBase64)
        $listener = [System.Net.HttpListener]::new()
        $listener.Prefixes.Add("http://127.0.0.1:$port/")
        try {
            $listener.Start()
            Write-Output 'READY'
            $pending = $listener.GetContextAsync()
            if (-not $pending.Wait([TimeSpan]::FromSeconds(30))) {
                throw 'No request reached the simulated renderer.'
            }
            $context = $pending.GetAwaiter().GetResult()
            $reader = [System.IO.StreamReader]::new($context.Request.InputStream)
            try { $body = $reader.ReadToEnd() } finally { $reader.Dispose() }
            if ($context.Request.HttpMethod -ne 'POST' -or
                $context.Request.Url.AbsolutePath -ne '/forms/chromium/convert/html' -or
                -not $body.Contains('index.html') -or
                -not $body.Contains('src="atm-logo.svg"') -or
                $body -notmatch 'filename="?assets/atm-logo\.svg"?') {
                throw 'Unexpected simulated renderer request.'
            }
            $context.Response.ContentType = 'application/pdf'
            $context.Response.ContentLength64 = $pdfBytes.Length
            $context.Response.OutputStream.Write($pdfBytes, 0, $pdfBytes.Length)
            $context.Response.Close()
            Write-Output 'DONE'
        }
        finally { $listener.Close() }
    }
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if (@(Receive-Job $rendererJob) -contains 'READY') { $ready = $true; break }
        if ($rendererJob.State -ne 'Running') { throw 'Simulated renderer failed to start.' }
        Start-Sleep -Milliseconds 100
    }
    if (-not $ready) { throw 'Simulated renderer did not become ready.' }

    $baseUrl = Start-DocGen $root "http://127.0.0.1:$rendererPort/"
    $url = "$baseUrl/api/documents/archive/packing-list/$id"
    $renderUrl = "$baseUrl/api/documents/render"
    $example = Get-Content -Raw -Encoding UTF8 (Join-Path $workspace 'examples\http\render-packing-list-v1.http')
    $jsonStart = [regex]::Match($example, '(?m)^\{').Index
    $renderBody = [System.Text.Encoding]::UTF8.GetBytes($example.Substring($jsonStart))

    foreach ($badKey in @('', "$serviceKey-invalid")) {
        $response = Send-Archive 'POST' $renderUrl $renderBody 'application/json' $badKey
        try { Expect-Problem $response 401 } finally { $response.Dispose() }
        $response = Send-Archive 'POST' $url $pdf 'application/pdf' $badKey
        try { Expect-Problem $response 401 } finally { $response.Dispose() }
        $response = Send-Archive 'GET' $url $null '' $badKey
        try { Expect-Problem $response 401 } finally { $response.Dispose() }
    }
    if ($rendererJob.State -ne 'Running' -or (Test-Path -LiteralPath $root)) {
        throw 'An unauthorized request reached the renderer or archive.'
    }
    $response = Send-Archive 'POST' $renderUrl ([System.Text.Encoding]::ASCII.GetBytes('invalid')) 'text/plain' ''
    try { Expect-Problem $response 401 } finally { $response.Dispose() }
    $response = Send-Archive 'POST' $url $pdf 'text/plain' ''
    try { Expect-Problem $response 401 } finally { $response.Dispose() }
    $duplicate = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $url)
    try {
        $duplicate.Headers.Add('X-DocGen-Service-Key', [string[]]@($serviceKey, $serviceKey))
        $response = $client.SendAsync($duplicate).GetAwaiter().GetResult()
        try { Expect-Problem $response 401 } finally { $response.Dispose() }
    }
    finally { $duplicate.Dispose() }
    $response = Send-Archive 'POST' $renderUrl $renderBody 'application/json'
    try { Expect-Pdf $response $pdf } finally { $response.Dispose() }
    $null = Wait-Job $rendererJob -Timeout 10
    $rendererResult = @(Receive-Job $rendererJob)
    if ($rendererJob.State -ne 'Completed' -or $rendererResult -notcontains 'DONE') {
        throw 'Simulated renderer did not complete successfully.'
    }

    $response = Send-Archive 'POST' $url $pdf 'application/pdf'
    try {
        Expect-Status $response 200
        $key = ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).key
        if ($key -ne [System.IO.Path]::Combine('packing-list', "$id.pdf") -or [System.IO.Path]::IsPathRooted($key)) {
            throw "Unexpected archive key: $key"
        }
    }
    finally { $response.Dispose() }

    $response = Send-Archive 'GET' $url $null ''
    try { Expect-Pdf $response $pdf } finally { $response.Dispose() }

    $response = Send-Archive 'POST' $url $pdf 'application/pdf'
    try {
        Expect-Status $response 200
        $repeatKey = ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).key
        if ($repeatKey -ne $key) { throw 'Repeated write returned a different key.' }
    }
    finally { $response.Dispose() }

    $response = Send-Archive 'POST' $url $otherPdf 'application/pdf'
    try { Expect-Problem $response 409 } finally { $response.Dispose() }
    $response = Send-Archive 'GET' $url $null ''
    try { Expect-Pdf $response $pdf } finally { $response.Dispose() }
    if (@(Get-ChildItem -LiteralPath (Join-Path $root 'packing-list') -File).Count -ne 1) {
        throw 'Repeated or conflicting write left an extra file.'
    }

    $response = Send-Archive 'GET' "$baseUrl/api/documents/archive/packing-list/$missingId" $null ''
    try { Expect-Problem $response 404 } finally { $response.Dispose() }
    $response = Send-Archive 'GET' "$baseUrl/api/documents/archive/con/$id" $null ''
    try { Expect-Problem $response 400 } finally { $response.Dispose() }
    $response = Send-Archive 'GET' "$baseUrl/api/documents/archive/packing-list/not-a-guid" $null ''
    try { Expect-Problem $response 400 } finally { $response.Dispose() }
    $response = Send-Archive 'POST' $url ([System.Text.Encoding]::ASCII.GetBytes('not a PDF')) 'application/pdf'
    try { Expect-Problem $response 400 } finally { $response.Dispose() }
    $response = Send-Archive 'POST' $url $pdf 'text/plain'
    try { Expect-Status $response 415 } finally { $response.Dispose() }

    Stop-DocGen
    $baseUrl = Start-DocGen '' ''
    $url = "$baseUrl/api/documents/archive/packing-list/$id"
    $response = Send-Archive 'POST' $url $pdf 'application/pdf'
    try {
        Expect-Problem $response 503
        $detail = ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).detail
        if ($detail -notmatch 'DocGen:Storage:DocumentsRoot') { throw 'Missing configuration detail in POST response.' }
    }
    finally { $response.Dispose() }
    $response = Send-Archive 'GET' $url $null ''
    try {
        Expect-Problem $response 503
        $detail = ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).detail
        if ($detail -notmatch 'DocGen:Storage:DocumentsRoot') { throw 'Missing configuration detail in GET response.' }
    }
    finally { $response.Dispose() }
    $response = Send-Archive 'POST' "$baseUrl/api/documents/render" ([System.Text.Encoding]::UTF8.GetBytes('{}')) 'application/json'
    try { Expect-Problem $response 400 } finally { $response.Dispose() }

    Stop-DocGen
    $withoutKey = Invoke-WithoutKey '--api'
    if ($withoutKey.ExitCode -eq 0 -or $withoutKey.Output -notmatch 'DocGen:ServiceKey must be configured') {
        throw 'HTTP API did not fail clearly when the service key was missing.'
    }
    $cliFile = Join-Path $cliRoot 'packing-list.html'
    $cliResult = Invoke-WithoutKey "--templates-root `"$workspace\Templates`" --output `"$cliFile`""
    if ($cliResult.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $cliFile)) {
        throw "CLI failed without a service key: $($cliResult.Output)"
    }
    if (-not ([System.IO.File]::ReadAllText($cliFile).Contains('src="assets/atm-logo.svg"')) -or
        -not (Test-Path -LiteralPath (Join-Path $cliRoot 'assets\atm-logo.svg') -PathType Leaf)) {
        throw 'CLI output does not reference its copied logo.'
    }

    Write-Host 'PASS: all three operations reject missing/wrong keys and accept the correct key; simulated rendering, archive, missing configuration and CLI checks passed.'
}
finally {
    Stop-DocGen
    if ($null -ne $rendererJob) {
        if ($rendererJob.State -eq 'Running') { Stop-Job $rendererJob }
        Remove-Job $rendererJob
    }
    $client.Dispose()
    $file = Join-Path $root "packing-list\$id.pdf"
    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    $typeDirectory = Join-Path $root 'packing-list'
    if (Test-Path -LiteralPath $typeDirectory) { Remove-Item -LiteralPath $typeDirectory }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root }
    $cliFile = Join-Path $cliRoot 'packing-list.html'
    $cliLogo = Join-Path $cliRoot 'assets\atm-logo.svg'
    $cliAssets = Join-Path $cliRoot 'assets'
    if (Test-Path -LiteralPath $cliFile) { Remove-Item -LiteralPath $cliFile }
    if (Test-Path -LiteralPath $cliLogo) { Remove-Item -LiteralPath $cliLogo }
    if (Test-Path -LiteralPath $cliAssets) { Remove-Item -LiteralPath $cliAssets }
    if (Test-Path -LiteralPath $cliRoot) { Remove-Item -LiteralPath $cliRoot }
}
