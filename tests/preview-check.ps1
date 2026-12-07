$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$importer = Join-Path $root 'src\Atm.DocGen.WordImporter\bin\Debug\net10.0\Atm.DocGen.WordImporter.dll'
if (-not (Test-Path -LiteralPath $importer -PathType Leaf)) { throw 'Build the importer first.' }
$directory = Join-Path $root ("output\preview-check-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
Add-Type -AssemblyName System.IO.Compression

function New-TestDocument([string] $path, [string] $rowField, [string] $imageAlt = 'Slika') {
    $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::CreateNew)
    $archive = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        function Add-Xml([string] $name, [string] $content) {
            $writer = [System.IO.StreamWriter]::new($archive.CreateEntry($name).Open(), [System.Text.UTF8Encoding]::new($false))
            try { $writer.Write($content) } finally { $writer.Dispose() }
        }
        Add-Xml '[Content_Types].xml' @'
<?xml version="1.0" encoding="UTF-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
'@
        Add-Xml '_rels/.rels' @'
<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
'@
        Add-Xml 'word/_rels/document.xml.rels' @'
<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rIdImage" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image.png"/></Relationships>
'@
        Add-Xml 'word/document.xml' @"
<?xml version="1.0" encoding="UTF-8"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><w:body>
<w:p><w:r><w:t xml:space="preserve">Broj: {{ header.</w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>document_number }}</w:t></w:r><w:r><w:t xml:space="preserve"> Datum: {{ header.document_date_text }}</w:t></w:r></w:p>
<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Paleta</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Količina</w:t></w:r></w:p></w:tc></w:tr>
<w:tr><w:tc><w:p><w:r><w:t>[[repeat:palletRows]] $rowField</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{{ item.quantity }} / {{ item.net_weight_kg }} / {{ item.is_last_row }}</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
<w:p><w:r><w:drawing><wp:inline><wp:extent cx="9525" cy="9525"/><wp:docPr id="1" name="Synthetic image" descr="$imageAlt"/><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:blipFill><a:blip r:embed="rIdImage"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
<w:sectPr/></w:body></w:document>
"@
        $image = $archive.CreateEntry('word/media/image.png')
        $imageStream = $image.Open()
        try {
            $bytes = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lXcAAAAASUVORK5CYII=')
            $imageStream.Write($bytes, 0, $bytes.Length)
        } finally { $imageStream.Dispose() }
    } finally { $archive.Dispose(); $stream.Dispose() }
}

$data = Join-Path $directory 'data.json'
[System.IO.File]::WriteAllText($data, @'
{
  "header": {
    "documentNumber": "PL & <čelik>", "documentDate": "2026-12-05", "workOrder": "RN-1",
    "sender": "ATM", "recipient": "Kupac", "deliveryLocation": "Novi Sad"
  },
  "palletRows": [
    { "palletCode": "PAL-1 & <A>", "lineNumber": "1", "itemCode": "ART-1",
      "itemDescription": "Prva", "quantity": 10, "unit": "kom", "lot": "L1",
      "netWeightKg": 1.5, "grossWeightKg": 2, "isLastRow": false },
    { "palletCode": "PAL-2 & <B> {{ 1+1 }}", "lineNumber": "2", "itemCode": "ART-2",
      "itemDescription": "Druga", "quantity": 20, "unit": "kom", "lot": "L2",
      "netWeightKg": 3, "grossWeightKg": 4, "isLastRow": true }
  ],
  "packaging": { "palletCount": 2, "itemCount": 2, "description": "Palete" },
  "weights": { "netWeightKg": 4.5, "grossWeightKg": 6 }
}
'@, [System.Text.UTF8Encoding]::new($false))
$input = Join-Path $directory 'sample.docx'
$draft = Join-Path $directory 'draft.html'
$preview = Join-Path $directory 'preview.html'
New-TestDocument $input '{{ item.pallet_code }}'
$result = & dotnet $importer $input $draft --validate 'packing-list/v1' --preview-data $data --preview-output $preview 2>&1
if ($LASTEXITCODE -ne 0) { throw "Preview failed: $result" }
$html = [System.IO.File]::ReadAllText($preview)
if (([regex]::Matches($html, '<tr(?:\s[^>]*)?>')).Count -ne 3) { throw "Expected a header and two rows: $html" }
foreach ($expected in @('PL &amp; &lt;čelik&gt;', '05.12.2026', 'PAL-1 &amp; &lt;A&gt;', 'PAL-2 &amp; &lt;B&gt; {{ 1+1 }}', '>10 /', '>20 /')) {
    if (-not $html.Contains($expected, [StringComparison]::Ordinal)) { throw "Missing encoded preview value: $expected" }
}
if ($html.Contains('[[repeat:palletRows]]') -or $html.Contains('{{ item.') -or $html.Contains('{{ header.')) {
    throw 'Preview contains template markers.'
}
$draftHtml = [System.IO.File]::ReadAllText($draft)
if (-not $draftHtml.Contains('{{ for item in model.pallet_rows }}') -or -not $draftHtml.Contains('{{ item.pallet_code }}')) {
    throw 'The draft does not contain the expected Scriban markers.'
}
$withoutPreview = Join-Path $directory 'draft-only.html'
$result = & dotnet $importer $input $withoutPreview --validate 'packing-list/v1' 2>&1
if ($LASTEXITCODE -ne 0 -or [System.IO.File]::ReadAllText($withoutPreview) -cne $draftHtml) {
    throw "Preview changed the draft: $result"
}
$plainOutput = Join-Path $directory 'plain.html'
$result = & dotnet $importer $input $plainOutput 2>&1
$plainHtml = [System.IO.File]::ReadAllText($plainOutput)
if ($LASTEXITCODE -ne 0 -or -not $plainHtml.Contains('[[repeat:palletRows]]') -or $plainHtml.Contains('{{ for item in model.pallet_rows }}')) {
    throw "Conversion without validation changed: $result"
}

function Check-Failure([string] $name, [string] $document, [string] $json, [string] $message) {
    $draftPath = Join-Path $directory "$name-draft.html"
    $previewPath = Join-Path $directory "$name-preview.html"
    $output = & dotnet $importer $document $draftPath --validate 'packing-list/v1' --preview-data $json --preview-output $previewPath 2>&1
    if ($LASTEXITCODE -eq 0 -or -not (($output -join "`n").Contains($message, [StringComparison]::Ordinal)) `
        -or -not (Test-Path -LiteralPath $draftPath) -or (Test-Path -LiteralPath $previewPath)) {
        throw "Expected draft without preview for $name`: $output"
    }
}

$unknown = Join-Path $directory 'unknown.docx'
New-TestDocument $unknown '{{ item.nepoznato }}'
Check-Failure 'unknown' $unknown $data 'Unknown field marker'
$complex = Join-Path $directory 'complex.docx'
New-TestDocument $complex '{{ item.pallet_code | html.escape }}'
Check-Failure 'complex' $complex $data 'Complex or invalid field marker'
$attribute = Join-Path $directory 'attribute.docx'
New-TestDocument $attribute '{{ item.pallet_code }}' '{{ 1 + 1 }}'
Check-Failure 'attribute' $attribute $data 'HTML attributes'
$invalidJson = Join-Path $directory 'invalid.json'
[System.IO.File]::WriteAllText($invalidJson, '{ not json }')
Check-Failure 'invalid-json' $input $invalidJson 'Invalid packing-list preview JSON'
$incompleteJson = Join-Path $directory 'incomplete.json'
[System.IO.File]::WriteAllText($incompleteJson, '{"palletRows":[]}')
Check-Failure 'incomplete-json' $input $incompleteJson 'Invalid packing-list preview JSON'

foreach ($name in @('unknown', 'complex', 'attribute')) { Remove-Item -LiteralPath (Join-Path $directory "$name.docx") }
foreach ($name in @('unknown', 'complex', 'attribute', 'invalid-json', 'incomplete-json')) {
    Remove-Item -LiteralPath (Join-Path $directory "$name-draft.html")
}
Remove-Item -LiteralPath $withoutPreview, $plainOutput, $invalidJson, $incompleteJson
Write-Host 'PASS: two populated rows, header and quantities; HTML encoding; original draft preserved.'
Write-Host 'PASS: unknown and complex fields, attribute expressions and invalid JSON leave a draft without a preview.'
Write-Host "Synthetic input: $input"
Write-Host "Test data: $data"
Write-Host "Draft: $draft"
Write-Host "Preview: $preview"
