$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$root = Split-Path -Parent $PSScriptRoot
$importer = Join-Path $root 'src\Atm.DocGen.WordImporter\bin\Debug\net10.0\Atm.DocGen.WordImporter.dll'
if (-not (Test-Path -LiteralPath $importer -PathType Leaf)) {
    throw 'Build the importer before running this check.'
}

$directory = Join-Path $root ("output\word-import-check-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
$inputPath = Join-Path $directory 'synthetic.docx'
$outputPath = Join-Path $directory 'synthetic.html'

Add-Type -AssemblyName System.IO.Compression
$stream = [System.IO.File]::Open($inputPath, [System.IO.FileMode]::CreateNew)
$archive = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    function Add-XmlEntry([string] $name, [string] $content) {
        $entry = $archive.CreateEntry($name)
        $writer = [System.IO.StreamWriter]::new($entry.Open(), [System.Text.UTF8Encoding]::new($false))
        try { $writer.Write($content) } finally { $writer.Dispose() }
    }

    Add-XmlEntry '[Content_Types].xml' @'
<?xml version="1.0" encoding="UTF-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/></Types>
'@
    Add-XmlEntry '_rels/.rels' @'
<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
'@
    Add-XmlEntry 'word/_rels/document.xml.rels' @'
<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rIdStyles" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/><Relationship Id="rIdImage" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image.png"/></Relationships>
'@
    Add-XmlEntry 'word/styles.xml' @'
<?xml version="1.0" encoding="UTF-8"?>
<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/></w:style><w:style w:type="paragraph" w:styleId="Unmapped"><w:name w:val="Unmapped Synthetic Style"/></w:style></w:styles>
'@
    Add-XmlEntry 'word/document.xml' @'
<?xml version="1.0" encoding="UTF-8"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture">
<w:body>
<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Probni obrazac čćšžđ</w:t></w:r></w:p>
<w:p><w:pPr><w:pStyle w:val="Unmapped"/></w:pPr><w:r><w:t>Broj dokumenta: {{ document_number }}</w:t></w:r></w:p>
<w:p><w:r><w:t xml:space="preserve">Polje: {{ header.</w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>document_number }}</w:t></w:r><w:r><w:t xml:space="preserve">; {{ item.item_code }}; {{ header.nepoznato }}; {{ header.sender | html.escape }}</w:t></w:r></w:p>
<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Artikal</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Količina</w:t></w:r></w:p></w:tc></w:tr><w:tr><w:tc><w:p><w:r><w:t>Podloška</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>24</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
<w:p><w:r><w:drawing><wp:inline><wp:extent cx="9525" cy="9525"/><wp:docPr id="1" name="Synthetic image" descr="{{ item.attribute_only }}"/><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:blipFill><a:blip r:embed="rIdImage"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
<w:sectPr/></w:body></w:document>
'@
    $image = $archive.CreateEntry('word/media/image.png')
    $imageStream = $image.Open()
    try {
        $bytes = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lXcAAAAASUVORK5CYII=')
        $imageStream.Write($bytes, 0, $bytes.Length)
    } finally { $imageStream.Dispose() }
} finally {
    $archive.Dispose()
    $stream.Dispose()
}

$messages = & dotnet $importer $inputPath $outputPath 2>&1
if ($LASTEXITCODE -ne 0) { throw "Import failed: $messages" }
if (-not ($messages -match 'Conversion warning:.*Unmapped Synthetic Style')) {
    throw "Expected Mammoth conversion warning was not reported: $messages"
}
$html = [System.IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8)
foreach ($expected in @('<h1>Probni obrazac čćšžđ</h1>', '<table>', 'Količina', 'Podloška', '{{ document_number }}', 'data:image/png;base64,')) {
    if (-not $html.Contains($expected, [StringComparison]::Ordinal)) {
        throw "HTML does not contain expected content: $expected"
    }
}

$validationOutput = Join-Path $directory 'validated.html'
$validation = & dotnet $importer $inputPath $validationOutput --validate 'packing-list/v1' 2>&1
if ($LASTEXITCODE -eq 0 -or -not (Test-Path -LiteralPath $validationOutput)) {
    throw "Invalid markers did not produce a failing exit code and saved draft: $validation"
}
foreach ($expected in @(
    'Valid field marker: {{ header.document_number }}',
    'Valid field marker: {{ item.item_code }}',
    'Unknown field marker: {{ document_number }}',
    'Unknown field marker: {{ header.nepoznato }}',
    'Complex or invalid field marker: {{ header.sender | html.escape }}'
)) {
    if (-not (($validation -join "`n").Contains($expected, [StringComparison]::Ordinal))) {
        throw "Validation did not report: $expected. Output: $validation"
    }
}
if (($validation -join "`n").Contains('attribute_only', [StringComparison]::Ordinal)) {
    throw 'Validation examined an HTML attribute instead of text.'
}
if ([System.IO.File]::ReadAllText($validationOutput, [System.Text.Encoding]::UTF8) -cne $html) {
    throw 'Validation changed the draft.'
}

$validInput = Join-Path $directory 'valid.docx'
[System.IO.File]::Copy($inputPath, $validInput)
$validStream = [System.IO.File]::Open($validInput, [System.IO.FileMode]::Open)
$validArchive = [System.IO.Compression.ZipArchive]::new($validStream, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    $document = $validArchive.GetEntry('word/document.xml')
    $reader = [System.IO.StreamReader]::new($document.Open(), [System.Text.Encoding]::UTF8)
    try { $xml = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $document.Delete()
    $xml = $xml.Replace('{{ document_number }}', '{{ header.document_date_text }}')
    $xml = $xml.Replace('{{ header.nepoznato }}', '{{ weights.net_weight_kg }}')
    $xml = $xml.Replace('{{ header.sender | html.escape }}', '{{ packaging.description }}')
    $writer = [System.IO.StreamWriter]::new($validArchive.CreateEntry('word/document.xml').Open(), [System.Text.UTF8Encoding]::new($false))
    try { $writer.Write($xml) } finally { $writer.Dispose() }
} finally {
    $validArchive.Dispose()
    $validStream.Dispose()
}
$validOutput = Join-Path $directory 'valid.html'
$validResult = & dotnet $importer $validInput $validOutput --validate 'packing-list/v1' 2>&1
if ($LASTEXITCODE -ne 0 -or -not ($validResult -match 'Valid field marker: {{ weights.net_weight_kg }}')) {
    throw "Known model fields were not accepted: $validResult"
}

$missingOutput = Join-Path $directory 'missing.html'
$missing = & dotnet $importer (Join-Path $directory 'missing.docx') $missingOutput 2>&1
if ($LASTEXITCODE -eq 0 -or -not ($missing -match 'not found') -or (Test-Path -LiteralPath $missingOutput)) {
    throw "Missing input was not rejected correctly: $missing"
}
$wrongType = & dotnet $importer (Join-Path $directory 'wrong.txt') $missingOutput 2>&1
if ($LASTEXITCODE -eq 0 -or -not ($wrongType -match 'must be a .docx')) {
    throw "Wrong input format was not rejected correctly: $wrongType"
}
$invalidPath = Join-Path $directory 'invalid.docx'
[System.IO.File]::WriteAllText($invalidPath, 'not a docx')
try {
    $invalid = & dotnet $importer $invalidPath $missingOutput 2>&1
    $invalidExitCode = $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalidPath
}
if ($invalidExitCode -eq 0 -or -not ($invalid -match 'conversion failed') -or (Test-Path -LiteralPath $missingOutput)) {
    throw "Invalid DOCX was not rejected correctly: $invalid"
}
$protected = & dotnet $importer $inputPath (Join-Path $root 'Templates\word-import-check.html') 2>&1
if ($LASTEXITCODE -eq 0 -or -not ($protected -match 'inside the draft directory')) {
    throw "Approved templates directory was not protected: $protected"
}

Write-Host "PASS: heading, Serbian text, table, placeholder, embedded image and conversion warning."
Write-Host "PASS: model and item fields, unknown and complex markers, inline formatting and text-only validation."
Write-Host "PASS: validation retains the unchanged draft; known fields exit successfully."
Write-Host "PASS: missing input, wrong extension, invalid DOCX and protected template directory."
Write-Host "Synthetic input: $inputPath"
Write-Host "HTML draft: $outputPath"
Write-Host "Validated draft: $validationOutput"
