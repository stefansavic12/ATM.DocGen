param(
    [Parameter(Mandatory = $true)][string] $InputDocx,
    [Parameter(Mandatory = $true)][string] $CliHtml
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$renderer = Join-Path $root 'src\Atm.DocGen.Renderer\bin\Debug\net10.0\Atm.DocGen.Renderer.dll'
if (-not (Test-Path -LiteralPath $renderer -PathType Leaf)) { throw 'Build the renderer first.' }
$docx = [System.IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $InputDocx))
$expectedHtml = [System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $CliHtml), [System.Text.Encoding]::UTF8)
$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$key = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$saved = @{}
$settings = @{
    'ASPNETCORE_URLS' = "http://127.0.0.1:$port"
    'ASPNETCORE_ENVIRONMENT' = 'Development'
    'DocGen__ServiceKey' = $key
    'DocGen__WordImport__MaxFileSizeBytes' = '20000'
    'DocGen__Storage__DocumentsRoot' = (Join-Path ([System.IO.Path]::GetTempPath()) ("unused-docgen-" + [guid]::NewGuid().ToString('N')))
}
foreach ($name in $settings.Keys) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
}
$process = $null
$client = $null
$logPrefix = Join-Path ([System.IO.Path]::GetTempPath()) ("docgen-word-check-" + [guid]::NewGuid().ToString('N'))
$stdout = "$logPrefix.out"
$stderr = "$logPrefix.err"
try {
    $process = Start-Process dotnet -ArgumentList @("`"$renderer`"", '--api') -PassThru -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $client = [System.Net.Http.HttpClient]::new()
    $client.BaseAddress = [Uri]"http://127.0.0.1:$port"
    $ready = $false
    for ($i = 0; $i -lt 100; $i++) {
        if ($process.HasExited) { throw "DocGen stopped before becoming ready (exit $($process.ExitCode))." }
        try {
            $openApi = $client.GetAsync('/openapi/v1.json').GetAwaiter().GetResult()
            $ready = $openApi.IsSuccessStatusCode
            if ($ready) {
                $spec = $openApi.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                if (-not $spec.paths.'/api/documents/word-import'.post.requestBody.content.'multipart/form-data') {
                    throw 'OpenAPI does not describe the multipart Word import.'
                }
            }
            $openApi.Dispose()
            if ($ready) { break }
        } catch [System.Net.Http.HttpRequestException] { }
        Start-Sleep -Milliseconds 200
    }
    if (-not $ready) { throw 'DocGen did not become ready.' }

    function Invoke-Import([byte[]] $bytes, [bool] $authorized, [bool] $twoFiles = $false) {
        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, '/api/documents/word-import')
        $form = [System.Net.Http.MultipartFormDataContent]::new()
        $request.Content = $form
        $part = [System.Net.Http.ByteArrayContent]::new($bytes)
        $part.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/vnd.openxmlformats-officedocument.wordprocessingml.document')
        $form.Add($part, 'file', 'synthetic.docx')
        if ($twoFiles) {
            $extra = [System.Net.Http.ByteArrayContent]::new($bytes)
            $extra.Headers.ContentType = $part.Headers.ContentType
            $form.Add($extra, 'file', 'extra.docx')
        }
        if ($authorized) { $request.Headers.Add('X-DocGen-Service-Key', $key) }
        try { return $client.SendAsync($request).GetAwaiter().GetResult() }
        finally { $request.Dispose() }
    }

    $response = Invoke-Import $docx $true
    try {
        if ([int]$response.StatusCode -ne 200) { throw "Valid DOCX returned $([int]$response.StatusCode)." }
        $result = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        if ($result.html -cne $expectedHtml) { throw 'HTTP and CLI HTML drafts differ.' }
        if (-not ($result.warnings -match 'Unmapped Synthetic Style')) { throw 'Mammoth warning is missing.' }
    } finally { $response.Dispose() }
    $corruptStream = [System.IO.MemoryStream]::new()
    $corruptStream.Write($docx, 0, $docx.Length)
    $corruptZip = [System.IO.Compression.ZipArchive]::new($corruptStream, [System.IO.Compression.ZipArchiveMode]::Update, $true)
    try {
        $corruptZip.GetEntry('word/document.xml').Delete()
        $writer = [System.IO.StreamWriter]::new($corruptZip.CreateEntry('word/document.xml').Open())
        try { $writer.Write('<invalid') } finally { $writer.Dispose() }
    } finally { $corruptZip.Dispose() }
    $corruptDocx = $corruptStream.ToArray()
    $corruptStream.Dispose()
    $minimalStream = [System.IO.MemoryStream]::new()
    $minimalZip = [System.IO.Compression.ZipArchive]::new($minimalStream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        [void]$minimalZip.CreateEntry('[Content_Types].xml')
        [void]$minimalZip.CreateEntry('word/document.xml')
    } finally { $minimalZip.Dispose() }
    $minimalDocx = $minimalStream.ToArray()
    $minimalStream.Dispose()
    foreach ($case in @(
        @{ Name = 'missing service key'; Bytes = $docx; Auth = $false; Two = $false; Status = 401 },
        @{ Name = 'invalid DOCX'; Bytes = [byte[]](1, 2, 3); Auth = $true; Two = $false; Status = 400 },
        @{ Name = 'malformed document XML'; Bytes = $corruptDocx; Auth = $true; Two = $false; Status = 400 },
        @{ Name = 'incomplete DOCX package'; Bytes = $minimalDocx; Auth = $true; Two = $false; Status = 400 },
        @{ Name = 'multiple files'; Bytes = $docx; Auth = $true; Two = $true; Status = 400 },
        @{ Name = 'oversized file'; Bytes = [byte[]]::new(20001); Auth = $true; Two = $false; Status = 400 }
    )) {
        $response = Invoke-Import $case.Bytes $case.Auth $case.Two
        try {
            if ([int]$response.StatusCode -ne $case.Status) {
                throw "$($case.Name) returned $([int]$response.StatusCode), expected $($case.Status)."
            }
        } finally { $response.Dispose() }
    }
    Write-Host 'PASS: HTTP draft matches CLI HTML; Mammoth warning is present.'
    Write-Host 'PASS: missing key, invalid DOCX, multiple files and configured size limit.'
} catch {
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id
        $process.WaitForExit()
    }
    foreach ($log in @($stdout, $stderr)) {
        if (Test-Path -LiteralPath $log) {
            $text = [System.IO.File]::ReadAllText($log).Replace($key, '[redacted]')
            if ($text) { Write-Host $text }
        }
    }
    throw
} finally {
    if ($client) { $client.Dispose() }
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id
        $process.WaitForExit()
    }
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($log in @($stdout, $stderr)) { if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log } }
}
