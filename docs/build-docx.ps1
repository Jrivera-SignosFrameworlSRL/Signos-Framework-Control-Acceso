#Requires -Version 5.1
<#
.SYNOPSIS
  Convierte docs/Procesos-SenseFace-2A.md a .docx.

.DESCRIPTION
  Estrategia:
    Plan A — si pandoc está en PATH, lo usa directamente (mejor calidad).
    Plan B — fallback: genera HTML desde el markdown y lo abre con Word.Application
             (Office COM) para guardar como .docx.

.NOTES
  Requiere Windows con Office instalado (Plan B), o pandoc en PATH (Plan A).
#>

[CmdletBinding()]
param(
    [string]$InputPath  = (Join-Path $PSScriptRoot 'Procesos-SenseFace-2A.md'),
    [string]$OutputPath = (Join-Path $PSScriptRoot 'Procesos-SenseFace-2A.docx')
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $InputPath)) {
    throw "No se encontró el archivo de entrada: $InputPath"
}

# ── Plan A: pandoc ────────────────────────────────────────────────────────────
$pandoc = Get-Command pandoc -ErrorAction SilentlyContinue
if ($pandoc) {
    Write-Host "[Plan A] Usando pandoc ($($pandoc.Source))..." -ForegroundColor Cyan
    & pandoc $InputPath -o $OutputPath --from gfm --to docx --standalone
    if ($LASTEXITCODE -eq 0 -and (Test-Path $OutputPath)) {
        Write-Host "Generado: $OutputPath" -ForegroundColor Green
        return
    }
    Write-Warning "pandoc falló (exit $LASTEXITCODE). Probando fallback con Word COM..."
}

# ── Plan B: HTML + Word.Application COM ──────────────────────────────────────
Write-Host "[Plan B] Convirtiendo a HTML y abriendo con Word..." -ForegroundColor Cyan

function Convert-MarkdownToHtml {
    param([string]$md)

    # Helper: escapa entidades HTML
    function _esc([string]$s) {
        return $s -replace '&', '&amp;' -replace '<', '&lt;' -replace '>', '&gt;'
    }

    # Helper: formato inline (negrita, código, links)
    function _inline([string]$s) {
        $s = _esc $s
        $s = [regex]::Replace($s, '`([^`]+)`',                 '<code>$1</code>')
        $s = [regex]::Replace($s, '\*\*([^*]+)\*\*',           '<strong>$1</strong>')
        $s = [regex]::Replace($s, '(?<!\*)\*([^*]+)\*(?!\*)',  '<em>$1</em>')
        $s = [regex]::Replace($s, '\[([^\]]+)\]\(([^)]+)\)',   '<a href="$2">$1</a>')
        return $s
    }

    $lines  = $md -split "`r?`n"
    $html   = New-Object System.Text.StringBuilder
    [void]$html.AppendLine('<!DOCTYPE html><html><head><meta charset="utf-8"/>')
    [void]$html.AppendLine('<style>')
    [void]$html.AppendLine('  body { font-family: Calibri, Arial, sans-serif; font-size: 11pt; line-height: 1.4; }')
    [void]$html.AppendLine('  h1 { font-size: 22pt; color: #1F3864; border-bottom: 2px solid #1F3864; padding-bottom: 4pt; }')
    [void]$html.AppendLine('  h2 { font-size: 16pt; color: #1F3864; margin-top: 18pt; }')
    [void]$html.AppendLine('  h3 { font-size: 13pt; color: #2E74B5; margin-top: 12pt; }')
    [void]$html.AppendLine('  h4 { font-size: 11.5pt; color: #2E74B5; }')
    [void]$html.AppendLine('  table { border-collapse: collapse; width: 100%; margin: 8pt 0; }')
    [void]$html.AppendLine('  th, td { border: 1px solid #BFBFBF; padding: 4pt 8pt; vertical-align: top; }')
    [void]$html.AppendLine('  th { background: #D9E1F2; text-align: left; }')
    [void]$html.AppendLine('  pre { background: #F2F2F2; border: 1px solid #BFBFBF; padding: 8pt; font-family: Consolas, monospace; font-size: 9.5pt; white-space: pre-wrap; }')
    [void]$html.AppendLine('  code { font-family: Consolas, monospace; font-size: 9.5pt; background: #F2F2F2; padding: 1pt 3pt; }')
    [void]$html.AppendLine('  hr { border: none; border-top: 1px solid #BFBFBF; margin: 12pt 0; }')
    [void]$html.AppendLine('  blockquote { border-left: 3px solid #2E74B5; padding-left: 10pt; color: #595959; }')
    [void]$html.AppendLine('</style></head><body>')

    $i        = 0
    $inFence  = $false
    $inTable  = $false
    $inList   = $false
    $listType = $null # 'ul' | 'ol'

    while ($i -lt $lines.Count) {
        $line = $lines[$i]

        # Bloques de código ```
        if ($line -match '^```') {
            if (-not $inFence) {
                if ($inList)  { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }
                if ($inTable) { [void]$html.AppendLine('</table>');     $inTable = $false }
                [void]$html.AppendLine('<pre><code>')
                $inFence = $true
            } else {
                [void]$html.AppendLine('</code></pre>')
                $inFence = $false
            }
            $i++; continue
        }
        if ($inFence) {
            [void]$html.AppendLine((_esc $line))
            $i++; continue
        }

        # Tablas (líneas con | y al menos 2 columnas)
        if ($line -match '^\s*\|.*\|\s*$') {
            if ($inList)  { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }

            # Línea separadora |---|---|
            if ($line -match '^\s*\|[\s\-:|]+\|\s*$') { $i++; continue }

            $cells = $line.Trim().TrimStart('|').TrimEnd('|') -split '\|' | ForEach-Object { $_.Trim() }

            if (-not $inTable) {
                [void]$html.AppendLine('<table>')
                # Si la siguiente línea es separadora, esta es header
                $next = if ($i+1 -lt $lines.Count) { $lines[$i+1] } else { '' }
                $isHeader = $next -match '^\s*\|[\s\-:|]+\|\s*$'
                $tag = if ($isHeader) { 'th' } else { 'td' }
                [void]$html.Append('<tr>')
                foreach ($c in $cells) { [void]$html.Append("<$tag>$(_inline $c)</$tag>") }
                [void]$html.AppendLine('</tr>')
                $inTable = $true
            } else {
                [void]$html.Append('<tr>')
                foreach ($c in $cells) { [void]$html.Append("<td>$(_inline $c)</td>") }
                [void]$html.AppendLine('</tr>')
            }
            $i++; continue
        } elseif ($inTable) {
            [void]$html.AppendLine('</table>')
            $inTable = $false
        }

        # Headings
        if ($line -match '^(#{1,6})\s+(.+)$') {
            if ($inList) { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }
            $level = $matches[1].Length
            $text  = _inline $matches[2]
            [void]$html.AppendLine("<h$level>$text</h$level>")
            $i++; continue
        }

        # Regla horizontal
        if ($line -match '^---+\s*$') {
            if ($inList) { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }
            [void]$html.AppendLine('<hr/>')
            $i++; continue
        }

        # Listas con guion
        if ($line -match '^\s*[-*+]\s+(.+)$') {
            if (-not $inList -or $listType -ne 'ul') {
                if ($inList) { [void]$html.AppendLine("</$listType>") }
                [void]$html.AppendLine('<ul>')
                $inList = $true; $listType = 'ul'
            }
            [void]$html.AppendLine("<li>$(_inline $matches[1])</li>")
            $i++; continue
        }

        # Listas numeradas
        if ($line -match '^\s*\d+\.\s+(.+)$') {
            if (-not $inList -or $listType -ne 'ol') {
                if ($inList) { [void]$html.AppendLine("</$listType>") }
                [void]$html.AppendLine('<ol>')
                $inList = $true; $listType = 'ol'
            }
            [void]$html.AppendLine("<li>$(_inline $matches[1])</li>")
            $i++; continue
        }

        # Línea en blanco
        if ($line -match '^\s*$') {
            if ($inList) { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }
            $i++; continue
        }

        # Blockquote
        if ($line -match '^>\s?(.*)$') {
            [void]$html.AppendLine("<blockquote>$(_inline $matches[1])</blockquote>")
            $i++; continue
        }

        # Párrafo normal
        if ($inList) { [void]$html.AppendLine("</$listType>"); $inList = $false; $listType = $null }
        [void]$html.AppendLine("<p>$(_inline $line)</p>")
        $i++
    }

    if ($inList)  { [void]$html.AppendLine("</$listType>") }
    if ($inTable) { [void]$html.AppendLine('</table>') }
    if ($inFence) { [void]$html.AppendLine('</code></pre>') }
    [void]$html.AppendLine('</body></html>')
    return $html.ToString()
}

$mdContent = Get-Content -Path $InputPath -Raw -Encoding UTF8
$html      = Convert-MarkdownToHtml -md $mdContent

# Escribir HTML temporal con BOM UTF-8 (Word lo respeta para acentos)
$tempHtml = [System.IO.Path]::Combine($env:TEMP, "senseface-docs-$(Get-Random).html")
$utf8Bom  = New-Object System.Text.UTF8Encoding $true
[System.IO.File]::WriteAllText($tempHtml, $html, $utf8Bom)
Write-Host "HTML temporal: $tempHtml" -ForegroundColor DarkGray

$word = $null
$doc  = $null
try {
    $word = New-Object -ComObject Word.Application
    $word.Visible = $false
    $word.DisplayAlerts = 0  # wdAlertsNone

    $doc = $word.Documents.Open([ref]$tempHtml, [ref]$false, [ref]$true)  # ConfirmConversions=false, ReadOnly=true
    # 16 = wdFormatDocumentDefault (.docx)
    $doc.SaveAs([ref]$OutputPath, [ref]16)
    $doc.Close([ref]$false)
    $word.Quit()
    Write-Host "Generado: $OutputPath" -ForegroundColor Green
} finally {
    if ($doc)  { [System.Runtime.InteropServices.Marshal]::ReleaseComObject($doc)  | Out-Null }
    if ($word) { [System.Runtime.InteropServices.Marshal]::ReleaseComObject($word) | Out-Null }
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    if (Test-Path $tempHtml) { Remove-Item $tempHtml -Force -ErrorAction SilentlyContinue }
}
