$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$root = Split-Path -Parent $PSScriptRoot
$importer = Join-Path $root 'src\Atm.DocGen.WordImporter\bin\Debug\net10.0\Atm.DocGen.WordImporter.dll'
if (-not (Test-Path -LiteralPath $importer -PathType Leaf)) { throw 'Build the importer first.' }
$directory = Join-Path $root ("output\repeat-row-check-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
Add-Type -AssemblyName System.IO.Compression

function New-TestDocument([string] $path, [string] $outside, [string] $rowText, [string] $extraRow = '') {
    $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::CreateNew)
    $archive = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        function Add-Xml([string] $name, [string] $content) {
            $writer = [System.IO.StreamWriter]::new($archive.CreateEntry($name).Open(), [System.Text.UTF8Encoding]::new($false))
            try { $writer.Write($content) } finally { $writer.Dispose() }
        }
        Add-Xml '[Content_Types].xml' @'
<?xml version="1.0" encoding="UTF-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
'@
        Add-Xml '_rels/.rels' @'
<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
'@
        $document = @"
<?xml version="1.0" encoding="UTF-8"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
<w:p><w:r><w:t>$outside</w:t></w:r></w:p>
<w:tbl>
<w:tr><w:tc><w:p><w:r><w:t>QR paleta</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Količina</w:t></w:r></w:p></w:tc></w:tr>
<w:tr><w:tc><w:p>$rowText</w:p></w:tc><w:tc><w:p><w:r><w:t>{{ item.quantity }}</w:t></w:r></w:p></w:tc></w:tr>
$extraRow
<w:tr><w:tc><w:p><w:r><w:t>Završni red</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Kraj</w:t></w:r></w:p></w:tc></w:tr>
</w:tbl><w:sectPr/></w:body></w:document>
"@
        Add-Xml 'word/document.xml' $document
    } finally { $archive.Dispose(); $stream.Dispose() }
}

$marker = '[[repeat:palletRows]]'
$row = '<w:r><w:t>[[repeat:</w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>palletRows]]</w:t></w:r><w:r><w:t xml:space="preserve"> {{ item.</w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>pallet_code }}</w:t></w:r>'
$input = Join-Path $directory 'repeat.docx'
$draft = Join-Path $directory 'repeat.html'
New-TestDocument $input 'Proba paleta' $row
$messages = & dotnet $importer $input $draft --validate 'packing-list/v1' 2>&1
if ($LASTEXITCODE -ne 0) { throw "Repeat import failed: $messages" }
$draftHtml = [System.IO.File]::ReadAllText($draft)
foreach ($expected in @('{{ for item in model.pallet_rows }}', '{{ end }}', '{{ item.pallet_code }}', 'QR paleta', 'Završni red')) {
    if (-not $draftHtml.Contains($expected, [StringComparison]::Ordinal)) { throw "Draft lacks: $expected" }
}
if ($draftHtml.Contains($marker, [StringComparison]::Ordinal)) { throw 'Repeat marker remains in the draft.' }

$templateRoot = Join-Path $directory 'templates'
$templateDirectory = Join-Path $templateRoot 'packing-list'
New-Item -ItemType Directory -Path $templateDirectory -Force | Out-Null
[System.IO.File]::Copy($draft, (Join-Path $templateDirectory 'v1.html'))
$rendered = Join-Path $directory 'rendered.html'
$renderMessages = & dotnet run --project (Join-Path $PSScriptRoot 'RepeatRenderCheck\RepeatRenderCheck.csproj') -- $templateRoot (Join-Path $root 'examples\smoke\assets') $rendered 2>&1
if ($LASTEXITCODE -ne 0) { throw "Scriban render failed: $renderMessages" }
$html = [System.IO.File]::ReadAllText($rendered)
if (([regex]::Matches($html, '<tr(?:\s[^>]*)?>')).Count -ne 4) { throw "Expected header, two pallet rows, and footer: $html" }
foreach ($expected in @('QR-PAL-001', 'QR-PAL-002', 'QR paleta', 'Završni red', '>10<', '>20<')) {
    if (-not $html.Contains($expected, [StringComparison]::Ordinal)) { throw "Rendered output lacks: $expected" }
}
if ($html.Contains($marker, [StringComparison]::Ordinal) -or $html.Contains('{{', [StringComparison]::Ordinal)) {
    throw 'Rendered output contains a marker or Scriban expression.'
}

function Check-Rejected([string] $name, [string] $outside, [string] $rowText, [string] $extraRow, [string] $expectedError) {
    $path = Join-Path $directory "$name.docx"
    $raw = Join-Path $directory "$name-raw.html"
    $checked = Join-Path $directory "$name-checked.html"
    New-TestDocument $path $outside $rowText $extraRow
    $rawMessages = & dotnet $importer $path $raw 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Unvalidated import failed: $rawMessages" }
    $errors = & dotnet $importer $path $checked --validate 'packing-list/v1' 2>&1
    if ($LASTEXITCODE -eq 0 -or -not (($errors -join "`n").Contains($expectedError, [StringComparison]::Ordinal))) {
        throw "Expected rejection for $name`: $errors"
    }
    if ([System.IO.File]::ReadAllText($raw) -cne [System.IO.File]::ReadAllText($checked)) {
        throw "Rejected draft was modified for $name."
    }
}

Check-Rejected 'outside' $marker '<w:r><w:t>bez oznake</w:t></w:r>' '' 'must be inside one table cell'
$extraRow = '<w:tr><w:tc><w:p><w:r><w:t>[[repeat:palletRows]]</w:t></w:r></w:p></w:tc></w:tr>'
Check-Rejected 'multiple' 'Proba' $row $extraRow 'Only one palletRows repeat marker'
Check-Rejected 'unknown' 'Proba' '<w:r><w:t>[[repeat:palletRows]] {{ item.unknown }}</w:t></w:r>' '' 'invalid or non-pallet fields'
Check-Rejected 'wrong-model' 'Proba' '<w:r><w:t>[[repeat:palletRows]] {{ header.sender }}</w:t></w:r>' '' 'invalid or non-pallet fields'

$plainInput = Join-Path $directory 'plain.docx'
$plainRaw = Join-Path $directory 'plain-raw.html'
$plainChecked = Join-Path $directory 'plain-checked.html'
New-TestDocument $plainInput 'Proba' '<w:r><w:t>{{ item.pallet_code }}</w:t></w:r>'
$plainResult = & dotnet $importer $plainInput $plainRaw 2>&1
if ($LASTEXITCODE -ne 0) { throw "Plain conversion failed: $plainResult" }
$plainResult = & dotnet $importer $plainInput $plainChecked --validate 'packing-list/v1' 2>&1
if ($LASTEXITCODE -ne 0 -or [System.IO.File]::ReadAllText($plainRaw) -cne [System.IO.File]::ReadAllText($plainChecked)) {
    throw "Conversion without a repeat marker changed: $plainResult"
}

foreach ($name in @('outside', 'multiple', 'unknown', 'wrong-model', 'plain')) {
    foreach ($suffix in @('.docx', '-raw.html', '-checked.html')) {
        Remove-Item -LiteralPath (Join-Path $directory "$name$suffix")
    }
}
Remove-Item -LiteralPath (Join-Path $templateDirectory 'v1.html')
Remove-Item -LiteralPath $templateDirectory
Remove-Item -LiteralPath $templateRoot

Write-Host 'PASS: existing Scriban renderer produced two pallet rows and QR-PAL-001 / QR-PAL-002.'
Write-Host 'PASS: preserved header and footer; split marker and split item field; no repeat marker in render.'
Write-Host 'PASS: outside, multiple and invalid-row markers preserve raw drafts and fail.'
Write-Host 'PASS: unmarked documents and conversion without validation remain unchanged.'
Write-Host "Synthetic input: $input"
Write-Host "Template draft: $draft"
Write-Host "Rendered HTML: $rendered"
