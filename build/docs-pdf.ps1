<#
.SYNOPSIS
Turns the quick guides into A4 PDFs: docs/guida-rapida.md (Italian) and docs/quick-guide.md (English).

.DESCRIPTION
PowerShell converts the Markdown to HTML, the pictures are embedded in it, and Microsoft Edge prints it to an A4 PDF
in headless mode with a temporary profile: no window opens and the everyday Edge profile is not touched. The title of
each PDF is the first heading of its guide. Without -Source both guides are converted; with -Source only that one,
in the given -Language.

.EXAMPLE
pwsh -NoProfile -File build/docs-pdf.ps1

.EXAMPLE
pwsh -NoProfile -File build/docs-pdf.ps1 -Source docs/quick-guide.md -Output docs/PrintMelody-Quick-guide.pdf -Language en
#>
param(
    [string]$Source,
    [string]$Output,
    [ValidateSet('it', 'en')]
    [string]$Language = 'it'
)

$ErrorActionPreference = 'Stop'
$docs = Join-Path $PSScriptRoot '..\docs'
$edge = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),
    (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($null -eq $edge) { throw 'Microsoft Edge was not found.' }

$footers = @{
    it = 'Creality SPARKX Melody Studio 1.7 · strumento della comunità, non affiliato a Creality · generato da docs/{0}'
    en = 'Creality SPARKX Melody Studio 1.7 · community tool, not affiliated with Creality · generated from docs/{0}'
}

$style = @'
<style>
  @page { size: A4; margin: 16mm 17mm 18mm 17mm; }
  body { font-family: "Segoe UI", Arial, sans-serif; font-size: 10pt; line-height: 1.45; color: #1f2328; }
  h1 { font-size: 20pt; margin: 0 0 4pt 0; color: #0b3d2e; border-bottom: 3px solid #10b981; padding-bottom: 6pt; }
  h2 { font-size: 13pt; margin: 14pt 0 4pt 0; color: #0b3d2e; break-after: avoid; }
  p, li { margin: 3pt 0; }
  ul, ol { padding-left: 16pt; }
  code { font-family: Consolas, monospace; font-size: 9pt; background: #eef6f2; padding: 0 3px; border-radius: 3px; }
  strong { color: #0b3d2e; }
  img { display: block; width: 100%; margin: 8pt 0 2pt 0; border: 1px solid #c9d6cf; border-radius: 4px; }
  table { border-collapse: collapse; width: 100%; margin-top: 4pt; font-size: 9.5pt; break-inside: avoid; }
  th, td { border: 1px solid #d0d7de; padding: 3pt 6pt; text-align: left; vertical-align: top; }
  th { background: #10b981; color: white; }
  tr:nth-child(even) td { background: #f3faf7; }
  li, tr { break-inside: avoid; }
  .footer { margin-top: 14pt; font-size: 8pt; color: #6e7781; border-top: 1px solid #d0d7de; padding-top: 4pt; }
</style>
'@

function Convert-Guide([string]$Markdown, [string]$Pdf, [string]$Lang) {
    $source = (Resolve-Path $Markdown).Path
    $output = [System.IO.Path]::GetFullPath($Pdf)
    $folder = Split-Path $source
    $heading = (Get-Content -LiteralPath $source -Encoding utf8 | Where-Object { $_ -match '^# ' } | Select-Object -First 1)
    $title = [System.Net.WebUtility]::HtmlEncode(($heading -replace '^# ', '').Trim())
    $footer = [System.Net.WebUtility]::HtmlEncode(($footers[$Lang] -f (Split-Path $source -Leaf)))

    $body = (ConvertFrom-Markdown -Path $source).Html
    # Embed every picture, so the page needs nothing beside it.
    $body = [regex]::Replace($body, '<img src="([^"]+)"', {
        param($match)
        $picture = Join-Path $folder ([System.Uri]::UnescapeDataString($match.Groups[1].Value))
        $data = [System.Convert]::ToBase64String([System.IO.File]::ReadAllBytes($picture))
        '<img src="data:image/png;base64,' + $data + '"'
    })

    $page = @"
<!DOCTYPE html>
<html lang="$Lang">
<head><meta charset="utf-8"><title>$title</title>$style</head>
<body>
$body
<p class="footer">$footer</p>
</body>
</html>
"@

    $work = Join-Path ([System.IO.Path]::GetTempPath()) ('printmelody-guide-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    try {
        $html = Join-Path $work 'guide.html'
        [System.IO.File]::WriteAllText($html, $page, [System.Text.UTF8Encoding]::new($false))
        $pdf = Join-Path $work 'guide.pdf'
        $arguments = @(
            '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--no-pdf-header-footer',
            "--user-data-dir=`"$(Join-Path $work 'profile')`"", "--print-to-pdf=`"$pdf`"", ([System.Uri]$html).AbsoluteUri
        )
        Start-Process -FilePath $edge -ArgumentList $arguments -Wait -WindowStyle Hidden
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while (-not (Test-Path $pdf) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
        if (-not (Test-Path $pdf)) { throw "Edge did not write the PDF of $source." }
        Copy-Item $pdf $output -Force
        "$output  $((Get-Item $output).Length) bytes"
    }
    finally {
        Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
    }
}

if ($Source) {
    if (-not $Output) { $Output = [System.IO.Path]::ChangeExtension($Source, '.pdf') }
    Convert-Guide $Source $Output $Language
}
else {
    Convert-Guide (Join-Path $docs 'guida-rapida.md') (Join-Path $docs 'PrintMelody-Guida-rapida.pdf') 'it'
    Convert-Guide (Join-Path $docs 'quick-guide.md') (Join-Path $docs 'PrintMelody-Quick-guide.pdf') 'en'
}
